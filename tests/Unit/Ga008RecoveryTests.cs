using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

/// <summary>
/// GA-008 재현/검증 테스트 — 복구 저널·크래시 복구 완성.
/// 현재 Restore는 최종 목적지 확정 전에 저널을 쓰고(충돌 시 저널·실제 불일치),
/// 이동 후 해시 재검증이 없으며, RESTORED 재호출은 존재 여부만 확인하고,
/// RESTORED op가 미완료로 재처리된다(감사 결함).
/// 크래시 상태는 저널·quarantine 상태를 조작해 크래시 직후와 동일하게 만들어 재개를 실측한다.
/// </summary>
public class Ga008RecoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-ga008r", Guid.NewGuid().ToString("N"), "src");
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-ga008r", Guid.NewGuid().ToString("N"), "quarantine");
    private readonly Database _db;
    private readonly string _dbPath;

    public Ga008RecoveryTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
        _dbPath = Path.Combine(Path.GetTempPath(), "vag-ga008r", Guid.NewGuid().ToString("N") + ".db");
        _db = Database.Open(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-ga008r"), recursive: true); } catch { }
    }

    private string PrepareAndQuarantine()
    {
        File.WriteAllBytes(Path.Combine(_root, "keeper.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "dup.mkv"), new byte[] { 1, 2, 3 });
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        Assert.True(new QuarantineViewModel(_db).Approve(plan.PlanId, plan.SnapshotDigest, _quarantine));
        var candidate = plan.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate);
        var outcome = new SafeExecutor(_db).ExecuteQuarantine(plan.PlanId, candidate.VersionId, _quarantine);
        Assert.True(outcome.Success, outcome.Error);
        return GetQuarantineId();
    }

    private string GetQuarantineId()
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT quarantine_id FROM quarantine ORDER BY rowid DESC LIMIT 1;";
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("quarantine 없음"));
    }

    private (string OpId, string Phase) GetOriginalOp(string quarantineId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT op_id, phase FROM operations WHERE op_id = (SELECT op_id FROM quarantine WHERE quarantine_id = $id);";
        cmd.Parameters.AddWithValue("$id", quarantineId);
        using var r = cmd.ExecuteReader();
        r.Read();
        return (r.GetString(0), r.GetString(1));
    }

    private (string DestPath, string RelatedOpId, string ExpectedHash) GetRestoreJournal(string restoreOpId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT dest_path, related_op_id, expected_hash FROM operations WHERE op_id = $id;";
        cmd.Parameters.AddWithValue("$id", restoreOpId);
        using var r = cmd.ExecuteReader();
        Assert.True(r.Read(), "복구 저널 없음");
        return (r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1), r.GetString(2));
    }

    private string? GetRestoreOpId(string originalOpId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT op_id FROM operations WHERE related_op_id = $id ORDER BY rowid DESC LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", originalOpId);
        return cmd.ExecuteScalar() as string;
    }

    [Fact]
    public void GA008_복구_저널은_최종_목적지_확정_후_작성되고_원본_op와_연결된다()
    {
        var qid = PrepareAndQuarantine();
        // 원래 경로 점유 — 충돌로 인해 최종 목적지가 -restored-xxx가 되는 시나리오
        File.WriteAllBytes(Path.Combine(_root, "dup.mkv"), new byte[] { 9, 9, 9 });

        var restoredPath = new Recovery(_db).Restore(qid);

        var (originalOpId, _) = GetOriginalOp(qid);
        var restoreOpId = GetRestoreOpId(originalOpId);
        Assert.NotNull(restoreOpId);
        var (journalDest, relatedOp, _) = GetRestoreJournal(restoreOpId!);
        // 저널의 목적지 == 실제 복구된 최종 경로(사전 저널·실제 불일치 제거)
        Assert.Equal(Path.GetFullPath(restoredPath), Path.GetFullPath(journalDest));
        // 원본 격이 op와 명시적 연결
        Assert.Equal(originalOpId, relatedOp);
    }

    [Fact]
    public void GA008_RESTORED_재호출은_해시와_신원을_확인한다()
    {
        var qid = PrepareAndQuarantine();
        var restoredPath = new Recovery(_db).Restore(qid);

        // 복구된 파일의 내용을 변경 — 존재 여부만 확인하면 무언가 잘못된 파일을 "복구됨"으로 반환하는 결함
        File.WriteAllBytes(restoredPath, new byte[] { 7, 7, 7 });

        Assert.ThrowsAny<Exception>(() => new Recovery(_db).Restore(qid));
    }

    [Fact]
    public void GA008_RESTORED_op은_미완료로_재처리되지_않는다()
    {
        var qid = PrepareAndQuarantine();
        new Recovery(_db).Restore(qid);

        var results = new Recovery(_db).ReconcileAll();

        // 복구 완료 op(및 그 quarantine)는 미완료 재처리 대상이 아니다
        Assert.DoesNotContain(results, r => r.Phase == "RESTORED" || r.Phase.StartsWith("RESTORE"));
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT state FROM quarantine WHERE quarantine_id = $id;";
        cmd.Parameters.AddWithValue("$id", qid);
        Assert.Equal("RESTORED", cmd.ExecuteScalar() as string);
    }

    [Fact]
    public async Task GA008_동일_복구의_동시_실행은_원자적_예약으로_이동이_정확히_1회다()
    {
        var qid = PrepareAndQuarantine();
        var quarantineFile = Directory.GetFiles(_quarantine).Single();

        var results = await Task.WhenAll(
            Task.Run(() => TryRestore(qid)),
            Task.Run(() => TryRestore(qid)));

        // 이동(실제 복구 수행)은 정확히 1회 — 나머지는 예약 충돌(실패) 또는 멱등 재진입(검증 후 동일 경로)
        var ok = results.Where(r => r.Ok).ToList();
        Assert.True(ok.Count is 1 or 2, $"ok={ok.Count}");
        Assert.False(File.Exists(quarantineFile)); // 격이 위치는 정확히 비었고
        // 중복 실행이었다면 -restored- 사본이 생겼을 것이다 — 없어야 한다(복제 금지)
        Assert.Empty(Directory.GetFiles(_root, "*-restored-*"));
        if (ok.Count == 2)
        {
            Assert.Equal(ok[0].Path, ok[1].Path); // 재진입은 동일 경로를 반환
        }
    }

    private (bool Ok, string Path) TryRestore(string qid)
    {
        try
        {
            using var conn = Database.Open(_dbPath);
            return (true, new Recovery(conn).Restore(qid));
        }
        catch
        {
            return (false, "");
        }
    }

    [Fact]
    public void GA008_RESTORE_PREPARED_크래시_후_재개되면_예약이_해제되고_재복구된다()
    {
        var qid = PrepareAndQuarantine();
        var destPath = Directory.GetFiles(_quarantine).Single();

        // 크래시 직후 상태 재현: 예약(RESTORING) + 복구 저널(RESTORE_PREPARED)만 있고 이동은 없음
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE quarantine SET state = 'RESTORING' WHERE quarantine_id = $id;";
            cmd.Parameters.AddWithValue("$id", qid);
            cmd.ExecuteNonQuery();
        }

        // Reconcile이 미완료 복구를 판정해 예약을 해제(재개 가능)해야 한다
        new Recovery(_db).ReconcileAll();

        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "SELECT state FROM quarantine WHERE quarantine_id = $id;";
            cmd.Parameters.AddWithValue("$id", qid);
            Assert.Equal("COMMITTED", cmd.ExecuteScalar() as string);
        }

        // 이후 복구 재호출 성공
        var restoredPath = new Recovery(_db).Restore(qid);
        Assert.True(File.Exists(restoredPath));
        Assert.False(File.Exists(destPath));
    }

    [Fact]
    public void GA008_COMMITTED와_quarantine_상태_불일치를_자동_발견한다()
    {
        var qid = PrepareAndQuarantine();
        var restoredPath = new Recovery(_db).Restore(qid);

        // 크래시 재현: 원본 op는 RESTORED로 갱신됐지만 quarantine 갱신은 누락(트랜잭션 사이 종료)
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE quarantine SET state = 'COMMITTED', restored_path = NULL WHERE quarantine_id = $id;";
            cmd.Parameters.AddWithValue("$id", qid);
            cmd.ExecuteNonQuery();
        }

        new Recovery(_db).ReconcileAll();

        using var cmd2 = _db.Connection.CreateCommand();
        cmd2.CommandText = "SELECT state, restored_path FROM quarantine WHERE quarantine_id = $id;";
        cmd2.Parameters.AddWithValue("$id", qid);
        using var r = cmd2.ExecuteReader();
        Assert.True(r.Read());
        Assert.Equal("RESTORED", r.GetString(0));
        Assert.Equal(Path.GetFullPath(restoredPath), Path.GetFullPath(r.GetString(1)));
    }

    [Fact]
    public void GA008_교차볼륨에서_source만_존재하면_재시도_가능으로_판정한다()
    {
        var qid = PrepareAndQuarantine();
        var (originalOpId, _) = GetOriginalOp(qid);

        // 교차 볼륨 복사 저널 재현: manifest에 cross-volume-copy 표기, dest(복사본) 소실, source(원본) 존재
        var sourcePath = Path.Combine(_root, "dup.mkv");
        File.WriteAllBytes(sourcePath, new byte[] { 1, 2, 3 });
        var missingDest = Path.Combine(_root, "missing-copy.mkv");

        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = """
                UPDATE operations SET source_path = $src, dest_path = $dst
                WHERE op_id = $id;
                """;
            cmd.Parameters.AddWithValue("$src", sourcePath);
            cmd.Parameters.AddWithValue("$dst", missingDest);
            cmd.Parameters.AddWithValue("$id", originalOpId);
            cmd.ExecuteNonQuery();
        }
        using (var cmd2 = _db.Connection.CreateCommand())
        {
            cmd2.CommandText = "UPDATE quarantine SET manifest = '{\"mode\":\"cross-volume-copy\"}' WHERE quarantine_id = $id;";
            cmd2.Parameters.AddWithValue("$id", qid);
            cmd2.ExecuteNonQuery();
        }
        using (var cmd3 = _db.Connection.CreateCommand())
        {
            cmd3.CommandText = "UPDATE operations SET phase = 'COPYING' WHERE op_id = $id;";
            cmd3.Parameters.AddWithValue("$id", originalOpId);
            cmd3.ExecuteNonQuery();
        }

        var results = new Recovery(_db).ReconcileAll();
        var mine = results.Single(r => r.OpId == originalOpId);

        // source(원본)가 존재하므로 "양쪽 소실"이 아니다 — 복사 재시도 가능 상태
        Assert.NotEqual(ReconcileVerdict.RecoveryRequired, mine.Verdict);
    }
}

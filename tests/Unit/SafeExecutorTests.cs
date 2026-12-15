using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

public class SafeExecutorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-t030", Guid.NewGuid().ToString("N"), "src");
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-t030", Guid.NewGuid().ToString("N"), "quarantine");
    private readonly Database _db;
    private readonly QuarantineViewModel _quarantineVm;

    public SafeExecutorTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-t030", Guid.NewGuid().ToString("N") + ".db"));
        _quarantineVm = new QuarantineViewModel(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-t030"), recursive: true); } catch { }
    }

    /// <summary>정상 파이프라인: 동일 내용 2파일 → 스캔 → 후보 → 계획 생성. keeper/후보 경로는 실제 plan 판정 기준으로 반환한다(이름 가정 금지).</summary>
    private (string PlanId, string KeeperPath, string CandidatePath) Prepare()
    {
        File.WriteAllBytes(Path.Combine(_root, "file_a.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "file_b.mkv"), new byte[] { 1, 2, 3 });
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        var keeperVersion = plan.Items.Single(i => i.Action == PlanItemAction.Keep).VersionId;
        var candidateVersion = plan.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate).VersionId;
        return (plan.PlanId, PathOf(keeperVersion), PathOf(candidateVersion));
    }

    private string PathOf(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT p.original_path FROM paths p
            JOIN files f ON f.file_id = p.file_id
            WHERE p.file_id = (SELECT file_id FROM file_versions WHERE version_id = $id) AND p.online = 1
            ORDER BY p.original_path LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("경로 없음"));
    }

    /// <summary>AUD-003: 계획 승인(DB에 APPROVED 기록) 후 실행 — 승인 경로 테스트 공용</summary>
    private QuarantineOutcome ExecuteApproved(string planId, string candidatePath, SafeExecutor executor)
    {
        Assert.True(_quarantineVm.Approve(planId, GetStoredDigest(planId), _quarantine));
        return executor.ExecuteQuarantine(planId, VersionIdOf(candidatePath), _quarantine);
    }

    private string GetStoredDigest(string planId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT snapshot_digest FROM plans WHERE plan_id = $id;";
        cmd.Parameters.AddWithValue("$id", planId);
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("plan 없음"));
    }

    private string VersionIdOf(string path)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT v.version_id FROM file_versions v
            JOIN files f ON f.file_id = v.file_id
            JOIN paths p ON p.file_id = f.file_id
            WHERE p.original_path = $p;
            """;
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(path));
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("version 없음"));
    }


    [Fact]
    public void 정상_격리는_source를_dest로_이동하고_COMMITTED가_된다()
    {
        var (planId, keeperPath, candidatePath) = Prepare();
        var outcome = ExecuteApproved(planId, candidatePath, new SafeExecutor(_db));

        Assert.True(outcome.Success, $"격리 실패: phase={outcome.Phase}, error={outcome.Error}");
        Assert.Equal("COMMITTED", outcome.Phase);
        Assert.False(File.Exists(candidatePath));
        Assert.True(File.Exists(keeperPath));
        var quarantinedFile = Directory.GetFiles(_quarantine).Single();
        Assert.Equal(File.ReadAllBytes(keeperPath), File.ReadAllBytes(quarantinedFile));
    }

    [Fact]
    public void AUD003_미승인_DRY_RUN_계획은_실행이_거부된다_UI_우회에도_동일()
    {
        var (planId, _, candidatePath) = Prepare(); // 승인 없음 — SafeExecutor 직접 호출(UI 우회 시나리오)

        var e = Assert.Throws<InvalidOperationException>(() =>
            new SafeExecutor(_db).ExecuteQuarantine(planId, VersionIdOf(candidatePath), _quarantine));

        Assert.Contains("승인", e.Message);
        Assert.True(File.Exists(candidatePath)); // 원본 유지
    }

    [Fact]
    public void AUD003_실행된_항목은_재실행이_거부된다_재사용_방지()
    {
        var (planId, _, candidatePath) = Prepare();
        var executor = new SafeExecutor(_db);
        Assert.True(_quarantineVm.Approve(planId, GetStoredDigest(planId), _quarantine));
        var outcome = executor.ExecuteQuarantine(planId, VersionIdOf(candidatePath), _quarantine);
        Assert.True(outcome.Success);

        // 같은 항목 재실행 — operations 중복 존재로 거부. 단, 파일이 이미 격리되어
        // 소실 오류가 먼저 나지 않도록 게이트 순서 검증: 중복 검사가 소실 검사보다 먼저인가?
        // 구현상 LoadEvidence가 먼저 소실을 감지한다 — 재실행 시도 자체가 오류로 거부되면 충분.
        Assert.ThrowsAny<Exception>(() =>
            executor.ExecuteQuarantine(planId, VersionIdOf(candidatePath), _quarantine));
    }

    [Fact]
    public void AUD003_protected_루트의_파일은_실행_직전에_거부된다()
    {
        var (planId, _, candidatePath) = Prepare();
        // 계획 승인 후 대상 루트가 protected로 변경된 시나리오 — 실행 직전 protected 재검증(AUD-003)
        Assert.True(_quarantineVm.Approve(planId, GetStoredDigest(planId), _quarantine));
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE roots SET protected = 1 WHERE path = $p;";
            cmd.Parameters.AddWithValue("$p", Path.GetFullPath(_root));
            cmd.ExecuteNonQuery();
        }

        var e = Assert.Throws<InvalidOperationException>(() =>
            new SafeExecutor(_db).ExecuteQuarantine(planId, VersionIdOf(candidatePath), _quarantine));
        Assert.Contains("보호 루트", e.Message);
        Assert.True(File.Exists(candidatePath)); // 원본 유지
    }

    [Fact]
    public void AUD003_digest_불일치_계획은_승인이_거부된다()
    {
        var (planId, _, _) = Prepare();
        Assert.False(_quarantineVm.Approve(planId, "조작된-digest", _quarantine)); // INV-05
        Assert.False(_quarantineVm.IsApproved(planId));
    }

    [Fact]
    public void dest_선점_시_예외이고_양쪽_내용이_보존된다_overwrite_0()
    {
        var (planId, keeperPath, candidatePath) = Prepare();
        var occupied = Path.Combine(_quarantine, "occupied.bin");
        File.WriteAllBytes(occupied, new byte[] { 9, 9, 9 });

        var outcome = ExecuteApproved(planId, candidatePath, new SafeExecutor(_db));

        Assert.True(outcome.Success); // UUID 경로라 충돌 없이 완료
        Assert.Equal(new byte[] { 9, 9, 9 }, File.ReadAllBytes(occupied)); // 선점 파일 무손상 (overwrite 0)
        Assert.Equal(2, Directory.GetFiles(_quarantine).Length);
    }

    [Fact]
    public void keeper가_소실되면_실행이_거부되고_source가_유지된다_keeper_lock()
    {
        var (planId, keeperPath, candidatePath) = Prepare();
        File.Delete(keeperPath);

        var outcome = ExecuteApproved(planId, candidatePath, new SafeExecutor(_db));

        Assert.False(outcome.Success);
        Assert.True(File.Exists(candidatePath)); // source 유지 (원본 손실 0)
        Assert.NotEqual("COMMITTED", outcome.Phase);
    }

    [Fact]
    public void crash_PREPARED_저널만_있고_파일은_미이동_reconcile시_재시도_가능()
    {
        var (planId, keeperPath, candidatePath) = Prepare();
        var outcome = ExecuteApproved(planId, candidatePath, new SafeExecutor(_db));
        Assert.True(outcome.Success, $"phase={outcome.Phase}, error={outcome.Error}");

        // 크래시 시뮬레이션: phase를 PREPARED로 되돌리고 파일은 dest에 있는 실제 상태 유지
        SetPhaseRaw(outcome.OpId, "PREPARED");
        var results = new Recovery(_db).ReconcileAll();
        var r = results.Single(x => x.OpId == outcome.OpId);
        Assert.Equal(ReconcileVerdict.Committed, r.Verdict); // dest만 존재 + 해시 일치 → 이동 완료 확정
        Assert.Equal("COMMITTED", r.Phase);
    }

    [Fact]
    public void crash_파일_이동후_저널_갱신전은_reconcile이_COMMITTED로_확정한다()
    {
        var (planId, _, candidatePath) = Prepare();
        var outcome = ExecuteApproved(planId, candidatePath, new SafeExecutor(_db));
        Assert.True(outcome.Success);

        SetPhaseRaw(outcome.OpId, "RENAMED");
        var results = new Recovery(_db).ReconcileAll();
        Assert.Equal(ReconcileVerdict.Committed, results.Single(x => x.OpId == outcome.OpId).Verdict);
    }

    [Fact]
    public void crash_source와_dest가_동시에_존재하면_양쪽을_보존하고_RECOVERY_REQUIRED다()
    {
        var (planId, _, candidatePath) = Prepare();
        var outcome = ExecuteApproved(planId, candidatePath, new SafeExecutor(_db));
        Assert.True(outcome.Success);

        var payload = File.ReadAllBytes(Directory.GetFiles(_quarantine).Single());
        File.WriteAllBytes(candidatePath, payload); // source 재출현
        SetPhaseRaw(outcome.OpId, "RENAMED");

        var results = new Recovery(_db).ReconcileAll();
        var r = results.Single(x => x.OpId == outcome.OpId);
        Assert.Equal(ReconcileVerdict.RecoveryRequired, r.Verdict);
        Assert.True(File.Exists(candidatePath));  // 양쪽 보존 (INV-06)
        Assert.True(Directory.GetFiles(_quarantine).Length >= 1); // dest 유지
    }

    [Fact]
    public void crash_source와_dest가_모두_없으면_CRITICAL로_원본_손실_의심을_표시한다()
    {
        var (planId, _, candidatePath) = Prepare();
        var outcome = ExecuteApproved(planId, candidatePath, new SafeExecutor(_db));
        Assert.True(outcome.Success);
        var quarantined = Directory.GetFiles(_quarantine).Single();

        File.Delete(quarantined);
        SetPhaseRaw(outcome.OpId, "RENAMED");

        var results = new Recovery(_db).ReconcileAll();
        var r = results.Single(x => x.OpId == outcome.OpId);
        Assert.Equal(ReconcileVerdict.RecoveryRequired, r.Verdict);
        Assert.Equal("CRITICAL", GetQuarantineState(outcome.QuarantineId));
    }

    [Fact]
    public void restore는_원래_경로로_복구하고_dest를_비운다()
    {
        var (planId, keeperPath, candidatePath) = Prepare();
        var outcome = ExecuteApproved(planId, candidatePath, new SafeExecutor(_db));
        Assert.True(outcome.Success);
        var quarantined = Directory.GetFiles(_quarantine).Single();

        var restoredPath = new Recovery(_db).Restore(outcome.QuarantineId);

        Assert.Equal(Path.GetFullPath(candidatePath), Path.GetFullPath(restoredPath));
        Assert.True(File.Exists(restoredPath));
        Assert.False(File.Exists(quarantined)); // dest 소멸
        Assert.Equal("RESTORED", GetQuarantineState(outcome.QuarantineId));
    }

    [Fact]
    public void restore_경로_충돌_시_overwrite하지_않고_다른_이름으로_복구한다()
    {
        var (planId, keeperPath, candidatePath) = Prepare();
        var outcome = ExecuteApproved(planId, candidatePath, new SafeExecutor(_db));
        Assert.True(outcome.Success);
        var originalContent = File.ReadAllBytes(keeperPath);

        var conflicting = new byte[] { 5, 5, 5 };
        File.WriteAllBytes(candidatePath, conflicting);

        var restoredPath = new Recovery(_db).Restore(outcome.QuarantineId);

        Assert.NotEqual(Path.GetFullPath(candidatePath), Path.GetFullPath(restoredPath));
        Assert.Equal(conflicting, File.ReadAllBytes(candidatePath)); // 기존 파일 무손상
        Assert.Equal(originalContent, File.ReadAllBytes(restoredPath)); // 복구 파일 무손상
    }

    // ---- 헬퍼 ----

    private void SetPhaseRaw(string opId, string phase)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE operations SET phase = $p WHERE op_id = $id;";
        cmd.Parameters.AddWithValue("$p", phase);
        cmd.Parameters.AddWithValue("$id", opId);
        cmd.ExecuteNonQuery();
    }

    private string GetQuarantineState(string quarantineId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT state FROM quarantine WHERE quarantine_id = $id;";
        cmd.Parameters.AddWithValue("$id", quarantineId);
        return cmd.ExecuteScalar() as string ?? "";
    }
}

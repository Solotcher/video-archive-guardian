using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

/// <summary>
/// GA-003 재현/검증 테스트 — 승인 스냅샷 완전성(경로·해시·정책·목적지 포함)과 원자적 실행 예약.
/// 현재 digest는 VersionId|Action|Reason만 포함하므로 경로·해시 변경이 감지되지 않는다(감사 결함).
/// </summary>
public class Ga003SnapshotTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-ga003", Guid.NewGuid().ToString("N"), "src");
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-ga003", Guid.NewGuid().ToString("N"), "quarantine");
    private readonly string _otherDest = Path.Combine(Path.GetTempPath(), "vag-ga003", Guid.NewGuid().ToString("N"), "other");
    private readonly Database _db;
    private readonly string _dbPath;
    private readonly QuarantineViewModel _vm;
    private readonly SafeExecutor _executor;

    public Ga003SnapshotTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
        Directory.CreateDirectory(_otherDest);
        _dbPath = Path.Combine(Path.GetTempPath(), "vag-ga003", Guid.NewGuid().ToString("N") + ".db");
        _db = Database.Open(_dbPath);
        _vm = new QuarantineViewModel(_db);
        _executor = new SafeExecutor(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-ga003"), recursive: true); } catch { }
    }

    private (string PlanId, string KeeperPath, string CandidatePath) Prepare(byte[] payload)
    {
        File.WriteAllBytes(Path.Combine(_root, "keeper.mkv"), payload);
        File.WriteAllBytes(Path.Combine(_root, "src.mkv"), payload);
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        var candidatePath = Path.Combine(_root, "src.mkv");
        var vm = new QuarantineViewModel(_db);
        Assert.True(vm.Approve(plan.PlanId, plan.SnapshotDigest, _quarantine));
        return (plan.PlanId, Path.Combine(_root, "keeper.mkv"), candidatePath);
    }

    private static string VersionIdOf(Database db, string path)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT f.current_version FROM files f
            JOIN paths p ON p.file_id = f.file_id
            WHERE p.original_path = $p;
            """;
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(path));
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("version 없음"));
    }

    [Fact]
    public void AUD003v2_승인_후_파일이_소실되면_실행이_거부된다()
    {
        var (planId, _, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        File.Delete(candidatePath); // 경로 소실 — 스냅샷 재계산이 달라짐

        var e = Assert.Throws<InvalidOperationException>(() =>
            _executor.ExecuteQuarantine(planId, VersionIdOf(_db, candidatePath), _quarantine));
        Assert.True(e.Message.Contains("소실") || e.Message.Contains("변경") || e.Message.Contains("digest"),
            $"예상된 거부 사유 아님: {e.Message}");
    }

    [Fact]
    public void AUD003v2_기대_해시가_변경되면_실행이_거부된다()
    {
        var (planId, keeperPath, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        // 파일 내용을 변경 + 재스캔 — sha256 캐시가 갱신되어 스냅샷이 달라짐
        File.WriteAllBytes(candidatePath, new byte[] { 9, 9, 9 });
        File.SetLastWriteTimeUtc(candidatePath, DateTime.UtcNow.AddMinutes(1));
        new Scanner(_db).Scan(new Scanner(_db).RegisterRoot(_root));

        var e = Assert.Throws<InvalidOperationException>(() =>
            _executor.ExecuteQuarantine(planId, VersionIdOf(_db, candidatePath), _quarantine));
        // 재스캔으로 새 버전이 생겨 계획에 없는 항목이거나, 현재 버전 검사 또는 digest 대조로 거부될 수 있다
        Assert.True(e.Message.Contains("변경") || e.Message.Contains("digest") || e.Message.Contains("거부")
            || e.Message.Contains("없는 항목") || e.Message.Contains("현재 버전"),
            $"예상된 거부 사유 아님: {e.Message}");
    }

    [Fact]
    public void AUD003v2_승인된_목적지와_다른_목적지로는_실행이_거부된다()
    {
        var (planId, _, candidatePath) = Prepare(new byte[] { 1, 2, 3 });

        var e = Assert.Throws<InvalidOperationException>(() =>
            _executor.ExecuteQuarantine(planId, VersionIdOf(_db, candidatePath), _otherDest));
        Assert.Contains("목적지", e.Message);
        Assert.True(File.Exists(candidatePath)); // 원본 유지
    }

    [Fact]
    public void AUD003v2_과거_버전으로는_실행이_거부된다()
    {
        var (planId, _, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        var currentVersion = VersionIdOf(_db, candidatePath);
        // 과거 버전(version_id 형식만 다른 가짜) 실행 시도 — current 검증
        var fakeOldVersion = "00000000000000000000000000000000";

        var e = Assert.Throws<InvalidOperationException>(() =>
            _executor.ExecuteQuarantine(planId, fakeOldVersion, _quarantine));
        Assert.False(string.IsNullOrEmpty(e.Message));
    }

    [Fact]
    public void AUD003v2_승인_만료후에는_실행이_거부된다()
    {
        var (planId, _, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        // 만료 시각을 과거로 조작 — 만료 정책 검증
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE plans SET expires_at_utc = '2020-01-01T00:00:00.0000000+00:00' WHERE plan_id = $id;";
            cmd.Parameters.AddWithValue("$id", planId);
            cmd.ExecuteNonQuery();
        }

        var e = Assert.Throws<InvalidOperationException>(() =>
            _executor.ExecuteQuarantine(planId, VersionIdOf(_db, candidatePath), _quarantine));
        Assert.Contains("만료", e.Message);
    }

    [Fact]
    public void AUD003v2_동일_항목_중복_실행은_원자적으로_차단된다()
    {
        var (planId, _, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        var versionId = VersionIdOf(_db, candidatePath);

        var first = _executor.ExecuteQuarantine(planId, versionId, _quarantine);
        Assert.True(first.Success, $"1차 실패: {first.Error}");

        // 복구 후 재실행 시도 — plan_items.state가 EXECUTED라 원자적으로 거부
        new Recovery(_db).Restore(GetQuarantineId(planId, versionId));
        var e = Assert.Throws<InvalidOperationException>(() =>
            _executor.ExecuteQuarantine(planId, versionId, _quarantine));
        Assert.Contains("실행", e.Message);
    }

    [Fact]
    public void AUD003v2_모든_후보_실행후_plan_status가_EXECUTED다()
    {
        var (planId, _, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        var versionId = VersionIdOf(_db, candidatePath);
        var first = _executor.ExecuteQuarantine(planId, versionId, _quarantine);
        Assert.True(first.Success, first.Error);

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT status FROM plans WHERE plan_id = $id;";
        cmd.Parameters.AddWithValue("$id", planId);
        Assert.Equal("EXECUTED", cmd.ExecuteScalar() as string);

        // KEEP 항목 PROPOSED 잔존 없음
        using var cmd2 = _db.Connection.CreateCommand();
        cmd2.CommandText = "SELECT COUNT(*) FROM plan_items WHERE plan_id = $id AND state = 'PROPOSED';";
        cmd2.Parameters.AddWithValue("$id", planId);
        Assert.Equal(0L, (long)(cmd2.ExecuteScalar() ?? 0L));
    }

    [Fact]
    public void AUD003v2_승인_이후_파일이_백업_루트로_변경되면_거부된다()
    {
        var (planId, keeperPath, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        // 승인 이후 파일의 루트를 보호 루트로 전환 — alias/보호 루트 관계 재검증(INV-02)
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE roots SET protected = 1 WHERE protected = 0;";
            cmd.ExecuteNonQuery();
        }

        var e = Assert.Throws<InvalidOperationException>(() =>
            _executor.ExecuteQuarantine(planId, VersionIdOf(_db, candidatePath), _quarantine));
        Assert.Contains("보호", e.Message);
        Assert.True(File.Exists(candidatePath));
    }

    [Fact]
    public async Task AUD003v2_서로_다른_연결의_동시_실행은_원자적으로_하만_허용된다()
    {
        var (planId, keeperPath, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        var versionId = VersionIdOf(_db, candidatePath);

        // 같은 DB 파일에 두 연결 — RequireNotExecuted 조회와 INSERT 사이 경쟁을 고유 제약이 차단하는지 실측
        var results = await Task.WhenAll(
            Task.Run(() => TryExecute(planId, versionId)),
            Task.Run(() => TryExecute(planId, versionId)));

        Assert.Equal(1, results.Count(r => r.Executed));
        Assert.Equal(1, results.Count(r => r.Threw));
        Assert.False(File.Exists(candidatePath)); // 격이는 정확히 1회 완료
    }

    private (bool Executed, bool Threw) TryExecute(string planId, string versionId)
    {
        try
        {
            // 각 스레드에 독립 연결(서로 다른 DB 연결 시나리오)
            using var conn = Database.Open(_dbPath);
            var executor = new SafeExecutor(conn);
            var outcome = executor.ExecuteQuarantine(planId, versionId, _quarantine);
            return (outcome.Success, false);
        }
        catch (InvalidOperationException)
        {
            return (false, true);
        }
    }

    [Fact]
    public void AUD003v2_승인시_만료_시각이_기록된다()
    {
        var (planId, _, _) = Prepare(new byte[] { 1, 2, 3 });
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT expires_at_utc, approved_at_utc FROM plans WHERE plan_id = $id;";
        cmd.Parameters.AddWithValue("$id", planId);
        using var r = cmd.ExecuteReader();
        Assert.True(r.Read());
        Assert.False(r.IsDBNull(0), "만료 시각 미기록");
        Assert.False(r.IsDBNull(1), "승인 시각 미기록");
    }

    private string GetQuarantineId(string planId, string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT quarantine_id FROM quarantine ORDER BY rowid DESC LIMIT 1;";
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("quarantine 없음"));
    }
}

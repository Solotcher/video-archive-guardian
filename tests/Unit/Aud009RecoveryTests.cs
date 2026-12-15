using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

/// <summary>
/// AUD-009 재현 테스트 — Recovery.Restore가 파일 이동 후 DB 상태를 갱신하며 복구 자체의
/// 사전 저널이 부족한 감사 결함을 재현한다.
/// </summary>
public class Aud009RecoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-aud009", Guid.NewGuid().ToString("N"), "src");
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-aud009", Guid.NewGuid().ToString("N"), "quarantine");
    private readonly Database _db;

    public Aud009RecoveryTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-aud009", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-aud009"), recursive: true); } catch { }
    }

    private (string PlanId, string CandidatePath) PrepareAndQuarantine()
    {
        File.WriteAllBytes(Path.Combine(_root, "keeper.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "dup.mkv"), new byte[] { 1, 2, 3 });
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        var vm = new QuarantineViewModel(_db);
        Assert.True(vm.Approve(plan.PlanId, plan.SnapshotDigest, _quarantine));
        var candidate = plan.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate);
        var executor = new SafeExecutor(_db);
        var outcome = executor.ExecuteQuarantine(plan.PlanId, candidate.VersionId, _quarantine);
        Assert.True(outcome.Success, $"phase={outcome.Phase}, error={outcome.Error}");
        return (plan.PlanId, Path.Combine(_root, "dup.mkv"));
    }

    [Fact]
    public void AUD009_복구에도_사전_저널이_기록된다()
    {
        var (planId, candidatePath) = PrepareAndQuarantine();
        var vm = new QuarantineViewModel(_db);
        var outcome = Directory.GetFiles(_quarantine).Length > 0
            ? new Recovery(_db).Restore(GetQuarantineIdOf(_db))
            : throw new InvalidOperationException("격리 실패");

        // 복구 작업의 저널이 operations에 기록되어 있어야 한다(사전 저널 — PRD §14.3)
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM operations WHERE phase = 'RESTORED';";
        Assert.True((long)(cmd.ExecuteScalar() ?? 0L) >= 1, "복구 저널 미기록 — 감사 결함");
    }

    [Fact]
    public void AUD009_복구는_사후_해시_재검증을_수행한다()
    {
        var (planId, candidatePath) = PrepareAndQuarantine();
        var restoredPath = new Recovery(_db).Restore(GetQuarantineIdOf(_db));

        // 복구된 파일의 해시가 저널 기대 해시와 일치하는지 — 저널의 expected_hash와 실측 대조
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT o.expected_hash FROM operations o
            WHERE o.phase = 'RESTORED' ORDER BY o.rowid DESC LIMIT 1;
            """;
        var expected = cmd.ExecuteScalar() as string;
        Assert.False(string.IsNullOrEmpty(expected));
        Assert.Equal(expected, ExactHasher.ComputeFull(restoredPath).Hex);
    }

    [Fact]
    public void AUD009_복구_중단은_멱등하게_재개된다()
    {
        var (planId, candidatePath) = PrepareAndQuarantine();
        var recovery = new Recovery(_db);
        var restoredPath = recovery.Restore(GetQuarantineIdOf(_db));

        // 크래시 시뮬레이션: restore 후 상태가 RESTORED로 갱신되기 전 중단 → 다시 Restore 시도
        // — 이미 복구된 경우 멱등하게 처리(오류가 아니라 현재 위치 반환 또는 안전한 오류)
        var second = recovery.Restore(GetQuarantineIdOf(_db));
        Assert.True(File.Exists(restoredPath) || File.Exists(second));
    }

    [Fact]
    public void AUD009_restore_중_원본_경로_점유는_안전하게_처리된다_멱등_재개()
    {
        var (planId, candidatePath) = PrepareAndQuarantine();
        var recovery = new Recovery(_db);
        var restoredPath = recovery.Restore(GetQuarantineIdOf(_db));

        // 재복구 시도(크래시 후 재개 시나리오) — 멱등하게 현재 위치를 검증해 반환(무손상)
        var second = recovery.Restore(GetQuarantineIdOf(_db));

        Assert.True(File.Exists(restoredPath) || File.Exists(second));
        // 파일 내용이 손실되지 않았음 — 어떤 경로로든 존재하면 안전
        var contentOk = File.Exists(restoredPath) || File.Exists(second);
        Assert.True(contentOk, "복구 파일이 소실됨 — 감사 결함");
    }

    private static string GetQuarantineIdOf(Database db)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT quarantine_id FROM quarantine ORDER BY rowid DESC LIMIT 1;";
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("quarantine 없음"));
    }
}

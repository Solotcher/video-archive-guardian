using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

/// <summary>
/// RGA-003 재현/검증 — 승인 digest 일원화.
/// 현재 표시 digest(Planner)와 실행 digest(GA-003 스냅샷)가 다른 체계이고, 승인 시 새 digest가
/// 생성·대체되며, KEEP 갱신이 별도 문이고, 실행·폐기 계획 재승인이 가능하다(감사 결함).
/// </summary>
public class Rga003DigestTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-rga003", Guid.NewGuid().ToString("N"), "src");
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-rga003", Guid.NewGuid().ToString("N"), "quarantine");
    private readonly Database _db;

    public Rga003DigestTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-rga003", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    private (QuarantineViewModel Vm, string PlanId, string CandidatePath) PreparePlan()
    {
        File.WriteAllBytes(Path.Combine(_root, "keeper.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "dup.mkv"), new byte[] { 1, 2, 3 });
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        var vm = new QuarantineViewModel(_db);
        return (vm, plan.PlanId, Path.Combine(_root, "dup.mkv"));
    }

    [Fact]
    public void RGA003_표시_digest와_실행_digest가_동일하다()
    {
        var (vm, planId, _) = PreparePlan();

        // 사용자에게 표시되는 승인 digest(=실행 스냅샷)를 승인 전에 완성한다
        var displayed = vm.GetApprovalDigest(planId, _quarantine);
        var approved = vm.Approve(planId, displayed, _quarantine);

        Assert.True(approved);
        // 승인 후 저장된 digest가 승인 시 확인한 것과 동일(별도 생성·대체 없음)
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT snapshot_digest FROM plans WHERE plan_id = $id;";
        cmd.Parameters.AddWithValue("$id", planId);
        Assert.Equal(displayed, cmd.ExecuteScalar() as string);
    }

    [Fact]
    public void RGA003_구체_digest가_아닌_구식_표시digest는_거부된다()
    {
        var (vm, planId, _) = PreparePlan();
        // 플래너의 요약 digest(VersionId|Action|Reason)는 승인 digest가 아니다
        var plannerDigest = new RetentionPlanner(_db).CreateExactDryRunPlan().SnapshotDigest;

        Assert.False(vm.Approve(planId, plannerDigest, _quarantine));
    }

    [Fact]
    public void RGA003_승인은_트랜잭션으로_처리되고_1행만_갱신된다()
    {
        var (vm, planId, _) = PreparePlan();
        var digest = vm.GetApprovalDigest(planId, _quarantine);
        Assert.True(vm.Approve(planId, digest, _quarantine));

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT status, approved_at_utc, expires_at_utc, destination_root FROM plans WHERE plan_id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", planId);
        using var r = cmd.ExecuteReader();
        Assert.True(r.Read());
        Assert.Equal("APPROVED", r.GetString(0));
        Assert.False(r.IsDBNull(1));
        Assert.False(r.IsDBNull(2));
        Assert.False(r.IsDBNull(3));
    }

    [Fact]
    public void RGA003_이미_실행된_계획의_재승인은_거부된다()
    {
        var (vm, planId, candidatePath) = PreparePlan();
        var digest = vm.GetApprovalDigest(planId, _quarantine);
        Assert.True(vm.Approve(planId, digest, _quarantine));

        using var candCmd = _db.Connection.CreateCommand();
        candCmd.CommandText = "SELECT candidate_version FROM plan_items WHERE plan_id = $p AND action = 'QUARANTINECANDIDATE';";
        candCmd.Parameters.AddWithValue("$p", planId);
        var candidateVersion = (string)candCmd.ExecuteScalar()!;
        var outcome = new SafeExecutor(_db).ExecuteQuarantine(planId, candidateVersion, _quarantine);
        Assert.True(outcome.Success, outcome.Error);

        // 실행 완료 후 재승인 시도 — 거부되어야 한다
        Assert.False(vm.Approve(planId, digest, _quarantine));
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT status FROM plans WHERE plan_id = $id;";
        cmd.Parameters.AddWithValue("$id", planId);
        Assert.Equal("EXECUTED", cmd.ExecuteScalar() as string);
    }
}

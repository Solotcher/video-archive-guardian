using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

/// <summary>
/// RGA-004/005 재현·검증 — 계획 간 예약·MinCopies·보호 정책 재검증.
/// ux_operations_item은 타 계획의 동일 파일 중복 실행을 막지 못하고(감사 결함),
/// 승인 후 보호·백업 정책 변경이 실행에서 검출되지 않는다.
/// </summary>
public class Rga004to005Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-rga045", Guid.NewGuid().ToString("N"), "src");
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-rga045", Guid.NewGuid().ToString("N"), "quarantine");
    private readonly Database _db;

    public Rga004to005Tests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-rga045", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    private string PrepareAndApprove(bool twoPlans = false)
    {
        File.WriteAllBytes(Path.Combine(_root, "keeper.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "dup.mkv"), new byte[] { 1, 2, 3 });
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var vm = new QuarantineViewModel(_db);

        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        Assert.True(vm.Approve(plan.PlanId, vm.GetApprovalDigest(plan.PlanId, _quarantine), _quarantine));
        if (twoPlans)
        {
            var plan2 = new RetentionPlanner(_db).CreateExactDryRunPlan();
            Assert.True(vm.Approve(plan2.PlanId, vm.GetApprovalDigest(plan2.PlanId, _quarantine), _quarantine));
            return plan2.PlanId;
        }
        return plan.PlanId;
    }

    private void BlockSource(string planId, string sourcePath)
    {
        // 다른 계획이 같은 파일을 예약·실행 중인 상태를 재현한다(활성 operation)
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO operations(op_id, source_path, phase)
            SELECT 'op-blocking-' || hex(randomblob(6)), $src, 'PREPARED'
            WHERE NOT EXISTS (SELECT 1 FROM operations WHERE source_path = $src AND phase NOT IN
                ('COMMITTED','RESTORED','RESTORE_DONE','RESTORE_ABORTED','RESTORE_FAILED'));
            """;
        cmd.Parameters.AddWithValue("$src", sourcePath);
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void RGA004_타_계획이_예약한_파일의_실행은_차단된다()
    {
        var planId = PrepareAndApprove(twoPlans: true);
        using var pc = _db.Connection.CreateCommand();
        pc.CommandText = "SELECT expected_path, candidate_version FROM plan_items WHERE plan_id = $p AND action = 'QUARANTINECANDIDATE';";
        pc.Parameters.AddWithValue("$p", planId);
        string sourcePath, versionId;
        using (var pr = pc.ExecuteReader())
        {
            Assert.True(pr.Read());
            sourcePath = pr.GetString(0);
            versionId = pr.GetString(1);
        }
        BlockSource(planId, sourcePath);

        // 저널 INSERT에서 원자적으로 차단된다(예외 — 파일 이동 전)
        var ex = Assert.Throws<InvalidOperationException>(() =>
            new SafeExecutor(_db).ExecuteQuarantine(planId, versionId, _quarantine));
        Assert.Contains("예약", ex.Message);
    }

    [Fact]
    public void RGA004_유효_keeper_수가_MinCopies_미달이면_거부된다()
    {
        var planId = PrepareAndApprove();
        using var vc = _db.Connection.CreateCommand();
        vc.CommandText = "SELECT candidate_version FROM plan_items WHERE plan_id = $p AND action = 'QUARANTINECANDIDATE';";
        vc.Parameters.AddWithValue("$p", planId);
        var versionId = (string)vc.ExecuteScalar()!;

        // MinCopies 요구를 2로 상향 조작 — 실제 유효 keeper는 1개뿐
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE plan_dependencies SET reserve_state = 'MINCOPIES=2;KEEPRESERVE=1' WHERE item_id IN (SELECT item_id FROM plan_items WHERE plan_id = $p);";
            cmd.Parameters.AddWithValue("$p", planId);
            cmd.ExecuteNonQuery();
        }

        var outcome = new SafeExecutor(_db).ExecuteQuarantine(planId, versionId, _quarantine);
        Assert.False(outcome.Success, "MinCopies 미달인데 격이 실행됨");
        Assert.Contains("MinCopies", outcome.Error ?? "");
    }

    [Fact]
    public void RGA005_승인_후_보호_상태가_변경되면_거부된다()
    {
        var planId = PrepareAndApprove();
        using var vc = _db.Connection.CreateCommand();
        vc.CommandText = "SELECT candidate_version FROM plan_items WHERE plan_id = $p AND action = 'QUARANTINECANDIDATE';";
        vc.Parameters.AddWithValue("$p", planId);
        var versionId = (string)vc.ExecuteScalar()!;

        // 승인 후 보호 상태 변경 시뮬레이션 — plan_items 기록과 현재 roots 값 불일치
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE roots SET protected = 1 WHERE protected = 0;";
            cmd.ExecuteNonQuery();
        }

        var ex = Assert.Throws<InvalidOperationException>(() =>
            new SafeExecutor(_db).ExecuteQuarantine(planId, versionId, _quarantine));
        Assert.Contains("보호", ex.Message);
    }

    [Fact]
    public void RGA005_보호_정책이_불명확하면_fail_closed_한다()
    {
        var planId = PrepareAndApprove();
        using var vc = _db.Connection.CreateCommand();
        vc.CommandText = "SELECT candidate_version FROM plan_items WHERE plan_id = $p AND action = 'QUARANTINECANDIDATE';";
        vc.Parameters.AddWithValue("$p", planId);
        var versionId = (string)vc.ExecuteScalar()!;

        // 계획 기록의 보호 플래그를 지운다 — 정책 불명확
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE plan_items SET protected_root = NULL WHERE plan_id = $p;";
            cmd.Parameters.AddWithValue("$p", planId);
            cmd.ExecuteNonQuery();
        }

        Assert.Throws<InvalidOperationException>(() =>
            new SafeExecutor(_db).ExecuteQuarantine(planId, versionId, _quarantine));
    }
}

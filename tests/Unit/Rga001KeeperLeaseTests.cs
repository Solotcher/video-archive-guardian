using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

/// <summary>
/// RGA-001 재현/검증 테스트 — keeper 잠금 수명.
/// 현재 keeperHandle이 foreach using으로 keeper 검증 직후 해제된다 — 검증↔COMMITTED 구간에서
/// 다른 프로세스가 keeper를 rename할 수 있다(감사 결함). 수정 후에는 저널 확정까지 잠금이 유지되어야 한다.
/// </summary>
public class Rga001KeeperLeaseTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-rga001", Guid.NewGuid().ToString("N"), "src");
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-rga001", Guid.NewGuid().ToString("N"), "quarantine");
    private readonly Database _db;

    public Rga001KeeperLeaseTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-rga001", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    private (string PlanId, string VersionId, string KeeperPath) PrepareAndApprove()
    {
        File.WriteAllBytes(Path.Combine(_root, "keeper.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "dup.mkv"), new byte[] { 1, 2, 3 });
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        Assert.True(new QuarantineViewModel(_db).Approve(plan.PlanId, PlanGate.RecomputeApprovalSnapshot(_db, plan.PlanId, _quarantine), _quarantine));
        var candidate = plan.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate);
        return (plan.PlanId, candidate.VersionId, Path.Combine(_root, "dup.mkv"));
    }

    [Fact]
    public void RGA001_keeper_검증_직후에도_잠금이_유지된다()
    {
        var (planId, versionId, keeperPath) = PrepareAndApprove();
        var executor = new SafeExecutor(_db);

        // keeper 검증 완료 시점(결함이 있다면 핸들이 이미 해제된 시점)에 rename 시도
        bool renameSucceeded = false;
        string? renameDetail = null;
        executor.OnKeeperVerifiedForTest = () =>
        {
            // 잠금 존재 자체를 직접 확인: 쓰기 오픈이 실패해야 잠금이 유지되는 것이다
            bool writeOpenFailed = false;
            string? writeOpenError = null;
            try
            {
                using var w = new FileStream(keeperPath, FileMode.Open, FileAccess.Write, FileShare.Read);
                w.Write(new byte[] { 9 });
            }
            catch (Exception wex)
            {
                writeOpenFailed = true;
                writeOpenError = wex.GetType().Name;
            }

            try
            {
                File.Move(keeperPath, keeperPath + ".stolen");
                renameSucceeded = true;
                renameDetail = $"File.Move 성공(쓰기오픈차단={writeOpenFailed}, {writeOpenError})";
            }
            catch (Exception ex)
            {
                renameDetail = $"{ex.GetType().Name}: {ex.Message} (쓰기오픈차단={writeOpenFailed})"; // 잠금 유지 중이면 공유 위반
            }
        };

        try
        {
            var outcome = executor.ExecuteQuarantine(planId, versionId, _quarantine);
            Assert.True(outcome.Success, $"격이 실패: {outcome.Error}");
            // 검증 직후 rename이 "성공"했다 = 잠금이 검증 직후 해제된 결함
            Assert.False(renameSucceeded, $"keeper 잠금이 검증 직후 해제됨 — {renameDetail}");
            if (renameSucceeded)
            {
                File.Move(keeperPath + ".stolen", keeperPath); // 정리
            }
        }
        finally
        {
            executor.OnKeeperVerifiedForTest = null;
        }
    }
}

using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

public class QuarantineViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-t061", Guid.NewGuid().ToString("N"), "src");
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-t061", Guid.NewGuid().ToString("N"), "quarantine");
    private readonly Database _db;

    public QuarantineViewModelTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-t061", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-t061"), recursive: true); } catch { }
    }

    /// <summary>정상 파이프라인: 동일 내용 2파일 → 스캔 → 후보 → 계획 (keeper, 격리 후보 반환)</summary>
    private (PlanDraft Plan, PlanItem Keeper, PlanItem Candidate) PreparePipeline()
    {
        File.WriteAllBytes(Path.Combine(_root, "keeper.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "dup.mkv"), new byte[] { 1, 2, 3 });
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        return (plan,
            plan.Items.Single(i => i.Action == PlanItemAction.Keep),
            plan.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate));
    }

    [Fact]
    public async Task 미승인_상태에서_실행하면_거부된다_INV04()
    {
        var (plan, _, candidate) = PreparePipeline();
        var vm = new QuarantineViewModel();

        var e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            vm.ExecuteAsync(candidate, _quarantine, new SafeExecutor(_db)));
        Assert.Contains("승인", e.Message);
        Assert.True(File.Exists(candidate.OriginalPath)); // 원본 유지
    }

    [Fact]
    public void digest가_일치하면_승인된다()
    {
        var (plan, _, _) = PreparePipeline();
        var vm = new QuarantineViewModel();

        vm.Approve(plan, plan.SnapshotDigest);

        Assert.True(vm.IsApproved);
        Assert.Equal(plan.SnapshotDigest, vm.ApprovedDigest);
    }

    [Fact]
    public void digest가_불일치하면_승인이_거부된다_INV05()
    {
        var (plan, _, _) = PreparePipeline();
        var vm = new QuarantineViewModel();

        vm.Approve(plan, "다른-digest");

        Assert.False(vm.IsApproved); // 표시된 계획과 실제 계획 불일치 — 승인 무효
    }

    [Fact]
    public async Task 승인_후_end_to_end_격리가_완료된다()
    {
        var (plan, keeper, candidate) = PreparePipeline();
        var vm = new QuarantineViewModel();
        vm.Approve(plan, plan.SnapshotDigest);

        var outcome = await vm.ExecuteAsync(candidate, _quarantine, new SafeExecutor(_db));

        Assert.True(outcome.Success);
        Assert.Equal("COMMITTED", outcome.Phase);
        Assert.False(File.Exists(candidate.OriginalPath)); // 격리됨
        Assert.True(File.Exists(keeper.OriginalPath));     // keeper 유지
    }

    [Fact]
    public async Task 승인을_철회하면_실행이_거부된다()
    {
        var (plan, _, candidate) = PreparePipeline();
        var vm = new QuarantineViewModel();
        vm.Approve(plan, plan.SnapshotDigest);
        vm.RevokeApproval();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            vm.ExecuteAsync(candidate, _quarantine, new SafeExecutor(_db)));
        Assert.True(File.Exists(candidate.OriginalPath));
    }

    [Fact]
    public async Task 격리_대상이_아닌_항목은_거부된다()
    {
        var (plan, keeper, _) = PreparePipeline();
        var vm = new QuarantineViewModel();
        vm.Approve(plan, plan.SnapshotDigest);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            vm.ExecuteAsync(keeper, _quarantine, new SafeExecutor(_db))); // KEEP 항목 격리 시도
    }

    [Fact]
    public async Task restore는_원래_경로로_복구한다_end_to_end()
    {
        var (plan, _, candidate) = PreparePipeline();
        var vm = new QuarantineViewModel();
        vm.Approve(plan, plan.SnapshotDigest);
        var executor = new SafeExecutor(_db);
        var outcome = await vm.ExecuteAsync(candidate, _quarantine, executor);
        Assert.True(outcome.Success);

        var restoredPath = await vm.RestoreAsync(outcome.QuarantineId, new Recovery(_db));

        Assert.Equal(Path.GetFullPath(candidate.OriginalPath), Path.GetFullPath(restoredPath));
        Assert.True(File.Exists(restoredPath));
        Assert.False(Directory.GetFiles(_quarantine).Any()); // dest 소멸
    }
}

public class ComparePreviewTests
{
    [Fact]
    public void MapAToB는_세그먼트_오프셋으로_B시각을_계산한다()
    {
        var vm = new ComparePreviewViewModel();
        vm.SetSegments([new AlignedSegment(3_600_000_000, 7_200_000_000, 0, 3_600_000_000, -3_600_000_000)]);

        var bTime = vm.MapAToB(3_700_000_000); // A 1h1m40s → B 1m40s

        Assert.Equal(100_000_000, bTime);
    }

    [Fact]
    public void 세그먼트_범위_밖은_null이다()
    {
        var vm = new ComparePreviewViewModel();
        vm.SetSegments([new AlignedSegment(3_600_000_000, 7_200_000_000, 0, 3_600_000_000, -3_600_000_000)]);

        Assert.Null(vm.MapAToB(100)); // A 0s — 세그먼트 밖
    }

    [Fact]
    public void 다중_세그먼트에서_올바른_세그먼트를_선택한다()
    {
        var vm = new ComparePreviewViewModel();
        vm.SetSegments(
        [
            new AlignedSegment(0, 600_000_000, 0, 600_000_000, 0),                     // A[0..10m] 오프셋 0
            new AlignedSegment(1_200_000_000, 1_800_000_000, 600_000_000, 1_200_000_000, -600_000_000), // A[20..30m] 오프셋 -10m
        ]);

        Assert.Equal(601_000_000, vm.MapAToB(1_201_000_000)); // 두 번째 세그먼트
        Assert.Equal(1000, vm.MapAToB(1000));                  // 첫 번째 세그먼트
        Assert.Null(vm.MapAToB(700_000_000));                  // 갭 구간
    }
}

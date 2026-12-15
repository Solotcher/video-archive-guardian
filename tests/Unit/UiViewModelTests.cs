using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

public class UiViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-t060", Guid.NewGuid().ToString("N"));
    private readonly Database _db;

    public UiViewModelTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-t060", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-t060"), recursive: true); } catch { }
    }

    private ScanControlViewModel NewViewModel() =>
        new(_db, new Scanner(_db), new ExactCandidateFinder(_db));

    [Fact]
    public void 존재하지_않는_경로는_추가되지_않고_오류메시지를_설정한다()
    {
        var vm = NewViewModel();
        vm.AddRoot(Path.Combine(_root, "없는-폴더"));

        Assert.Empty(vm.Roots);
        Assert.False(string.IsNullOrWhiteSpace(vm.ErrorMessage));
    }

    [Fact]
    public void 중복_경로는_거부된다()
    {
        var vm = NewViewModel();
        vm.AddRoot(_root);
        vm.AddRoot(_root);

        Assert.Single(vm.Roots);
        Assert.False(string.IsNullOrWhiteSpace(vm.ErrorMessage)); // 중복 안내
    }

    [Fact]
    public void 정상_경로는_Roots에_추가된다()
    {
        var vm = NewViewModel();
        vm.AddRoot(_root);

        var root = Assert.Single(vm.Roots);
        Assert.Equal(Path.GetFullPath(_root), root.Path);
        Assert.True(string.IsNullOrEmpty(vm.ErrorMessage));
    }

    [Fact]
    public async Task 루트가_없으면_스캔을_시작할_수_없다()
    {
        var vm = NewViewModel();
        await vm.StartScanAsync();

        Assert.Equal(0, vm.ProgressPercent);
        Assert.False(string.IsNullOrWhiteSpace(vm.ErrorMessage));
    }

    [Fact]
    public async Task 스캔_완료시_진행률이_100이다()
    {
        var vm = NewViewModel();
        File.WriteAllBytes(Path.Combine(_root, "sample.mkv"), new byte[] { 1, 2, 3 });
        vm.AddRoot(_root);

        await vm.StartScanAsync();

        Assert.Equal(100, vm.ProgressPercent);
        Assert.True(string.IsNullOrEmpty(vm.ErrorMessage));
    }

    [Fact]
    public void 읽기_전용_고지문이_존재한다_INV04()
    {
        var vm = NewViewModel();
        Assert.Contains("읽기 전용", vm.ReadOnlyNotice);
    }

    [Fact]
    public void 필터는_reason_code로_rows를_제한한다()
    {
        var vm = new ResultsViewModel();
        vm.SetRows(
        [
            new CandidateRow("v1", "a.mkv", "QuarantineCandidate", "CONTENT_MATCH", 1.0),
            new CandidateRow("v2", "b.mkv", "Conflict", "TRACK_MISMATCH", 0.8),
        ]);
        vm.FilterReasonCode = "CONTENT_MATCH";

        var row = Assert.Single(vm.FilteredRows);
        Assert.Equal("v1", row.VersionId);
    }

    [Fact]
    public void decision은_한글_라벨로_매핑된다()
    {
        Assert.Equal("격리 후보", ResultsViewModel.DecisionLabel("QuarantineCandidate"));
        Assert.Equal("유지", ResultsViewModel.DecisionLabel("Keep"));
        Assert.Equal("검토 필요", ResultsViewModel.DecisionLabel("Conflict"));
        Assert.Equal("보류", ResultsViewModel.DecisionLabel("Hold"));
    }
}

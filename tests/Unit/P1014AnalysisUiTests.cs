using Archive.Application;
using Archive.Desktop.ViewModels;

namespace Unit;

/// <summary>
/// P1-014 v1 — 실제 분석 결과와 UI 연결(next3 §9). AnalysisViewModel은 AnalysisPipeline(읽기 전용)을
/// UI 스레드 밖에서 실행하고 보고서를 한글 요약·보존 권장 목록으로 표시한다.
/// - 진행률·ETA는 미산출 상태를 그대로 표시한다(허위 진행률 금지 — next3 §485).
/// - 오류는 ErrorMessage로 표시(예외 전파 금지 — §13 안정성 우선).
/// - 파일 변경 명령은 포함하지 않는다(격리·삭제·복구 버튼 잠금 유지 — next3 §490).
/// </summary>
public class P1014AnalysisUiTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1014ui", Guid.NewGuid().ToString("N"));

    public P1014AnalysisUiTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        TestTemp.RemoveOwn(_root);
    }

    [Fact]
    public void LargeCount()
    {
        var report = SampleReport() with { FingerprintCandidates = 2147483648L, CrossConflicts = 2147483649L };
        Assert.Equal(2147483648L, report.FingerprintCandidates);
        Assert.Equal(2147483649L, report.CrossConflicts);
    }

    private static AnalysisReport SampleReport() => new(
        Files: 3,
        ExactGroups: [new ExactGroupReport("a.mkv <-> b.mkv", ["a.mkv", "b.mkv"])],
        Retentions:
        [
            new RetentionRecommendation(@"C:\lib\a.mkv", "KEEP", "EXACT_DUPLICATE_KEEPER"),
            new RetentionRecommendation(@"C:\lib\b.mkv", "QUARANTINE_CANDIDATE", "EXACT_DUPLICATE"),
            new RetentionRecommendation(@"C:\lib\c.mkv", "REVIEW", "TRACK_MISMATCH"),
        ],
        Unresolved: 0, Failed: 1, FingerprintCandidates: 4, CrossConflicts: 1,
        VerifiedPromotions: 2, TrackConflicts: 1,
        Coverage: new CoverageSummary(VerifiedIntervals: 5, VerifiedTotalUs: 90_000_000, CandidateIntervals: 3),
        MeasuredPairs: 2);

    [Fact]
    public void 요약은_보고서_지표를_한글_행으로_표시한다()
    {
        var rows = AnalysisViewModel.BuildSummary(SampleReport());

        var values = rows.ToDictionary(r => r.Metric, r => r.Value);
        Assert.Equal("3", values["분석 파일 수"]);
        Assert.Equal("1", values["정확 중복 그룹"]);
        Assert.Equal("4", values["지문 후보 쌍"]);
        Assert.Equal("1", values["교차 상충 쌍"]);
        Assert.Equal("2", values["검증 승격 구간"]);
        Assert.Equal("1", values["트랙 충돌 쌍"]);
        Assert.Equal("2", values["품질 실측 쌍"]);
        Assert.Contains("5개", values["검증 구간"]);
        Assert.Contains("90.0s", values["검증 구간"]);
        Assert.Contains("3개", values["검증 구간"]);
    }

    [Fact]
    public async Task 권장_목록은_보고서_순서를_유지하고_근거를_표시한다()
    {
        var vm = new AnalysisViewModel((_, _) => Task.FromResult(SampleReport()));
        vm.AddRoot(_root);

        await vm.RunAsync(AnalysisMode.Deep);

        Assert.Equal(3, vm.Recommendations.Count);
        Assert.Equal("REVIEW", vm.Recommendations[2].Decision);
        Assert.Equal("TRACK_MISMATCH", vm.Recommendations[2].Reason);
    }

    [Fact]
    public async Task 실행은_UI_스레드를_블록하지_않고_상태를_전이한다()
    {
        var started = new TaskCompletionSource();
        var vm = new AnalysisViewModel((_, _) => Task.Run(() =>
        {
            started.TrySetResult();
            Thread.Sleep(100); // 파이프라인이 느린 것을 재현 — UI 스레드라면 이 테스트가 멈춘다
            return SampleReport();
        }));
        vm.AddRoot(_root);

        var run = vm.RunAsync(AnalysisMode.Balanced);
        await started.Task; // 실행 시작 확인 — RunAsync가 동기 실행이면 이 라인에 도달 전 블록됨
        Assert.True(vm.IsRunning);
        Assert.Contains("분석", vm.StatusText);

        await run;
        Assert.False(vm.IsRunning);
        Assert.NotEmpty(vm.Summary);
        Assert.Contains("완료", vm.StatusText);
    }

    [Fact]
    public async Task 진행률과_ETA는_미산출로_표시한다_허위_진행_금지()
    {
        var vm = new AnalysisViewModel((_, _) => Task.FromResult(SampleReport()));
        vm.AddRoot(_root);
        await vm.RunAsync(AnalysisMode.Deep);

        Assert.Contains("미산출", vm.StatusText);
        Assert.True(vm.ProgressPercent is null, "측정되지 않은 진행률을 표시해서는 안 된다(next3 §485)");
    }

    [Fact]
    public async Task 파이프라인_오류는_전파되지_않고_표시된다()
    {
        var vm = new AnalysisViewModel((_, _) => throw new InvalidOperationException("DB 잠김"));
        vm.AddRoot(_root);

        await vm.RunAsync(AnalysisMode.Deep); // 예외 전파 없음

        Assert.Contains("DB 잠김", vm.ErrorMessage);
        Assert.False(vm.IsRunning);
    }

    [Fact]
    public async Task 존재하지_않는_루트는_실행을_거부한다()
    {
        var called = false;
        var vm = new AnalysisViewModel((_, _) => { called = true; return Task.FromResult(SampleReport()); });
        vm.AddRoot(Path.Combine(_root, "없는-하위"));

        await vm.RunAsync(AnalysisMode.Deep);

        Assert.False(called);
        Assert.False(string.IsNullOrWhiteSpace(vm.ErrorMessage));
    }

    [Fact]
    public async Task 루트가_없으면_실행을_거부한다()
    {
        var vm = new AnalysisViewModel((_, _) => Task.FromResult(SampleReport()));

        await vm.RunAsync(AnalysisMode.Deep);

        Assert.False(vm.IsRunning);
        Assert.False(string.IsNullOrWhiteSpace(vm.ErrorMessage));
    }
}

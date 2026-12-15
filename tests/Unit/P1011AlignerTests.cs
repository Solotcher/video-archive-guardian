using Archive.Application;
using Xunit.Abstractions;

namespace Unit;

/// <summary>
/// P1-011 재현/검증 테스트 — 시간축 정렬 알고리즘 개선.
/// 현재 오프셋 후보별 전체 히트 반복 탐색(O(D×N), D=서로 다른 오프셋 수)이라
/// 오프셋이 다양한 대량 히트에서 사실상 정지한다(감사 결함). 양자화 히스토그램으로 개선한다.
/// </summary>
public class P1011AlignerTests
{
    private const long Us = 1_000_000;

    private readonly ITestOutputHelper _out;

    public P1011AlignerTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void P1011_다양한_오프셋의_대량_히트에서도_빠르게_정렬한다()
    {
        // 60k 히트: 40k는 공통 오프셋(정렬 가능), 20k는 서로 다른 오프셋(노이즈)
        // 현재 구조: 서로 다른 오프셋 수만큼 전체 히트 반복(O(D×N)) → 수십 초(RED)
        var hits = new List<TemporalHit>(60_000);
        for (int i = 0; i < 40_000; i++)
        {
            hits.Add(new TemporalHit(i * 500_000L, i * 500_000L, 0)); // 오프셋 0
        }
        for (int i = 0; i < 20_000; i++)
        {
            var a = 40_000L * 500_000 + i * 500_000;
            hits.Add(new TemporalHit(a, a + 123_456_000L + i * 7919L, 0)); // 고유 오프셋 20k개
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = new TemporalAligner().Align(hits);
        sw.Stop();

        _out.WriteLine($"elapsed={sw.ElapsedMilliseconds}ms inliers={result.InlierCount} segments={result.Segments.Count}");
        Assert.True(sw.ElapsedMilliseconds < 5_000, $"정렬이 너무 느리다: {sw.ElapsedMilliseconds}ms — O(D×N) 탐색 결함");
        Assert.True(result.InlierCount >= 40_000);
    }

    [Fact]
    public void P1011_B_시간축이_역행하는_히트는_inlier에서_제외된다()
    {
        var hits = new List<TemporalHit>
        {
            new(0, 0, 0),
            new(1 * Us, 1 * Us, 0),
            new(2 * Us, 2 * Us, 0),
            new(3 * Us, 1 * Us, 0), // B 역행(3s 히트의 tB가 이전보다 작음)
            new(4 * Us, 4 * Us, 0),
            new(5 * Us, 5 * Us, 0),
        };

        var result = new TemporalAligner().Align(hits);

        Assert.Equal(5, result.InlierCount); // 역행 히트 제외
        Assert.Equal(1, result.OutlierCount);
    }

    [Fact]
    public void P1011_멀리_떨어진_히트는_하나의_연속_구간으로_연결되지_않는다()
    {
        // 동일 오프셋이지만 tA 간격이 120s — 연속 구간으로 묶으면 안 된다
        var hits = new List<TemporalHit>
        {
            new(0, 0, 0), new(1 * Us, 1 * Us, 0), new(2 * Us, 2 * Us, 0),
            new(120 * Us, 120 * Us, 0), new(121 * Us, 121 * Us, 0), new(122 * Us, 122 * Us, 0),
        };

        var result = new TemporalAligner().Align(hits, toleranceUs: 500_000); // maxHitGapUs 기본값 사용

        Assert.Equal(2, result.Segments.Count);
    }

    [Fact]
    public void P1011_무관한_영상의_우연한_일치는_세그먼트로_승격되지_않는다()
    {
        // 최소 히트 수(5) 미만의 우연 일치 — outlier로 유지
        var hits = new List<TemporalHit>
        {
            new(10 * Us, 500 * Us, 0),
            new(11 * Us, 501 * Us, 0),
            new(12 * Us, 502 * Us, 0),
        };

        var result = new TemporalAligner().Align(hits);

        Assert.Empty(result.Segments);
        Assert.Equal(0, result.InlierCount);
        Assert.Equal(3, result.OutlierCount);
    }
}

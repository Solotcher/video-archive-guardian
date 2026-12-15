using Archive.Application;
using Xunit.Abstractions;

namespace Unit;

/// <summary>
/// P1-011/012 보완 실측 — 10만 규모 시간·메모리(간단 힙 측정).
/// 지시서의 100만~1000만 지문 실측은 통합 파이프라인(P1-013) 이후 별도 환경에서 수행한다(문서화).
/// </summary>
public class P1012bScaleTests
{
    private readonly ITestOutputHelper _out;

    public P1012bScaleTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void P1011_10만_히트_정렬_실측()
    {
        var hits = new List<TemporalHit>(100_000);
        for (int i = 0; i < 60_000; i++)
        {
            hits.Add(new TemporalHit(i * 500_000L, i * 500_000L, 0));
        }
        for (int i = 0; i < 40_000; i++)
        {
            var a = 60_000L * 500_000 + i * 500_000;
            hits.Add(new TemporalHit(a, a + 98_765_432L + i * 104729L, 0)); // 고유 오프셋 4만
        }

        GC.Collect();
        var memBefore = GC.GetTotalMemory(true);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = new TemporalAligner().Align(hits);
        sw.Stop();
        var memUsed = GC.GetTotalMemory(false) - memBefore;

        _out.WriteLine($"[10만 히트] elapsed={sw.ElapsedMilliseconds}ms inliers={result.InlierCount} segs={result.Segments.Count} mem≈{memUsed / 1024}KB");
        Assert.True(sw.ElapsedMilliseconds < 10_000, $"느림: {sw.ElapsedMilliseconds}ms");
        Assert.True(result.InlierCount >= 60_000);
    }

    [Fact]
    public void P1012_10만_지문_색인과_검색_실측()
    {
        var index = new CandidateIndex(bands: 8, width: 8, maxPostingsPerBand: 100_000, topK: 20);
        var rng = new Random(2026);
        ulong H() { var b = new byte[8]; rng.NextBytes(b); return BitConverter.ToUInt64(b, 0); }

        GC.Collect();
        var memBefore = GC.GetTotalMemory(true);
        var swAdd = System.Diagnostics.Stopwatch.StartNew();
        for (int v = 0; v < 10_000; v++)
        {
            for (int f = 0; f < 10; f++)
            {
                index.AddFrame($"v{v}", f, H());
            }
        }
        swAdd.Stop(); // 10만 프레임(1만 버전 × 10)

        var swFind = System.Diagnostics.Stopwatch.StartNew();
        long p95Ticks = 0;
        var times = new List<long>();
        for (int q = 0; q < 200; q++)
        {
            var h = H();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            index.FindCandidates(h, threshold: 12);
            times.Add(sw.ElapsedTicks);
        }
        times.Sort();
        p95Ticks = times[(int)(times.Count * 0.95) - 1];
        swFind.Stop();
        var memUsed = GC.GetTotalMemory(false) - memBefore;

        _out.WriteLine($"[10만 지문] add={swAdd.ElapsedMilliseconds}ms find200={swFind.ElapsedMilliseconds}ms p95={p95Ticks * 1_000_000 / System.Diagnostics.Stopwatch.Frequency}µs mem≈{memUsed / 1024 / 1024}MB postings={index.PostingCount}");
        Assert.Equal(800_000, index.PostingCount); // 10만 프레임 × 8밴드
        Assert.True(swAdd.ElapsedMilliseconds < 30_000, $"색인 과다 지연: {swAdd.ElapsedMilliseconds}ms");
    }
}

using Archive.Application;

namespace Unit;

public class TemporalAlignerTests
{
    private const long Us = 1_000_000;

    private static List<TemporalHit> Hits(
        long aStartUs, long bStartUs, int count, long stepUs, long? noiseUs = null, Random? rng = null)
    {
        var hits = new List<TemporalHit>();
        for (int i = 0; i < count; i++)
        {
            var aT = aStartUs + i * stepUs;
            var bT = bStartUs + i * stepUs;
            if (noiseUs is { } n && rng is not null)
            {
                bT += rng.Next(-(int)(n / 1000), (int)(n / 1000) + 1) * 1000; // ms 단위 잡음
            }
            hits.Add(new TemporalHit(aT, bT, Hamming: 0));
        }
        return hits;
    }

    [Fact]
    public void trim은_단일_세그먼트와_일관된_오프셋을_만든다()
    {
        // B = A[1h..2h]의 시작 클립: B의 0s = A의 3600s → tB - tA = -3.6e9
        var hits = Hits(3_600 * Us, 0, count: 20, stepUs: 2 * Us);
        var result = new TemporalAligner().Align(hits);

        var segment = Assert.Single(result.Segments);
        Assert.Equal(-3_600 * Us, segment.OffsetUs);
        Assert.Equal(20, result.InlierCount);
        Assert.Equal(0, result.OutlierCount);
    }

    [Fact]
    public void split은_두_오프셋_그룹을_두_세그먼트로_표현한다()
    {
        // B = A[0..10min] ++ A[20..30min]: B측 0~10min 히트는 오프셋 0, B측 10~20min 히트는 오프셋 -10min
        var hits = new List<TemporalHit>();
        hits.AddRange(Hits(0, 0, count: 10, stepUs: 60 * Us));            // A 0..9min
        hits.AddRange(Hits(20 * 60 * Us, 10 * 60 * Us, count: 10, stepUs: 60 * Us)); // A 20..29min = B 10..19min

        var result = new TemporalAligner().Align(hits);

        Assert.Equal(2, result.Segments.Count);
        Assert.All(result.Segments, s => Assert.True(s.AStartUs <= s.AEndUs)); // 반열림 순서
        Assert.True(result.Segments[0].AStartUs < result.Segments[1].AStartUs); // 시간순 정렬
        Assert.Equal(20, result.InlierCount);
    }

    [Fact]
    public void repeat은_서로_다른_오프셋_가설을_별도_세그먼트로_표현한다()
    {
        // 동일 인트로: A 0s↔B 0s 그리고 A 500s↔B 0s (인트로가 A 중간에도 반복)
        var hits = new List<TemporalHit>();
        hits.AddRange(Hits(0, 0, count: 8, stepUs: 2 * Us));
        hits.AddRange(Hits(500 * Us, 0, count: 8, stepUs: 2 * Us));

        var result = new TemporalAligner().Align(hits);

        Assert.Equal(2, result.Segments.Count);
        var offsets = result.Segments.Select(s => s.OffsetUs).ToHashSet();
        Assert.Equal(2, offsets.Count);
    }

    [Fact]
    public void 작은_잡음은_tolerance_이내_단일_세그먼트를_유지한다()
    {
        var rng = new Random(42);
        var hits = Hits(0, 0, count: 20, stepUs: 2 * Us, noiseUs: 200_000, rng: rng); // ±200ms 흔들림
        var result = new TemporalAligner().Align(hits, toleranceUs: 500_000);
        Assert.Single(result.Segments); // tolerance 500ms — 잡음 흡수
        Assert.Equal(20, result.InlierCount);
    }

    [Fact]
    public void 이상치는_dominant_offset에서_제외되고_카운트된다()
    {
        var hits = Hits(0, 0, count: 20, stepUs: 2 * Us);
        // 무관 오프셋 이상치 3개
        hits.Add(new TemporalHit(1_000 * Us, 900_000 * Us, 0));
        hits.Add(new TemporalHit(1_100 * Us, 901_000 * Us, 0));
        hits.Add(new TemporalHit(1_200 * Us, 902_000 * Us, 0));

        var result = new TemporalAligner().Align(hits);

        Assert.Equal(20, result.InlierCount);
        Assert.Equal(3, result.OutlierCount);
        Assert.Single(result.Segments); // dominant 오프셋(0)만 세그먼트화
    }

    [Fact]
    public void 빈_hits는_빈_결과를_반환한다()
    {
        var result = new TemporalAligner().Align([]);
        Assert.Empty(result.Segments);
        Assert.Equal(0, result.InlierCount);
    }
}

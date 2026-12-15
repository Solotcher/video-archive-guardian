using Archive.Application;
using Archive.Domain;

namespace Unit;

/// <summary>
/// AUD-006 재현 테스트 — CoverageVerifier가 segments를 사용하지 않는 감사 결함을 재현한다.
/// </summary>
public class Aud006CoverageTests
{
    private const long Us = 1_000_000;

    private static AlignedSegment Segment(long aStart, long aEnd, long offset = 0) =>
        new(aStart, aEnd, aStart + offset, aEnd + offset, offset);

    private static IReadOnlyList<TemporalHit> Hits(params (long A, long B)[] pairs) =>
        pairs.Select(p => new TemporalHit(p.A, p.B, 0)).ToList();

    [Fact]
    public void AUD006_세그먼트_밖_히트는_verified_후보에서_제외된다()
    {
        var verifier = new CoverageVerifier();
        var segments = new[] { Segment(0, 10 * Us) };
        var hits = Hits((0, 0), (2 * Us, 2 * Us), (4 * Us, 4 * Us), (6 * Us, 6 * Us), (8 * Us, 8 * Us),
            (20 * Us, 20 * Us)); // 세그먼트 밖 히트 — 간격만 보면 짧지만 세그먼트에 속하지 않음

        var v = verifier.Verify(segments, hits, totalLengthUs: 30 * Us, durationBUs: 30 * Us, maxGapUs: 2 * Us);

        var covered = v.CandidateIntervals.Sum(i => i.LengthUs);
        Assert.Equal(8 * Us, covered); // 세그먼트 내 히트만 [0..8s] — 20s 히트 제외
        Assert.True(v.CandidateIntervals.All(i => i.EndUs <= 10 * Us));
    }

    [Fact]
    public void AUD006_오프셋_불일치_히트는_제외된다()
    {
        var verifier = new CoverageVerifier();
        var segments = new[] { Segment(0, 10 * Us, offset: 0) }; // 오프셋 0 가설
        var hits = Hits(
            (0, 0), (2 * Us, 2 * Us),
            (4 * Us, 4 * Us - 600 * Us)); // tB−tA = −600s — 세그먼트 오프셋과 불일치(역행성 히트)

        var v = verifier.Verify(segments, hits, totalLengthUs: 20 * Us, durationBUs: 20 * Us, maxGapUs: 2 * Us);

        // 불일치 히트는 후보에서 제외 — candidate는 일치 히트만
        Assert.All(v.CandidateIntervals, i => Assert.True(i.EndUs <= 2 * Us));
    }

    [Fact]
    public void AUD006_B_시각이_역행하는_히트는_제외된다()
    {
        var verifier = new CoverageVerifier();
        var segments = new[] { Segment(0, 10 * Us, offset: 0) };
        var hits = Hits(
            (2 * Us, 4 * Us),
            (4 * Us, 6 * Us),
            (6 * Us, 5 * Us)); // tB 역행(6s 히트의 B가 5s) — 단조성 위반

        var v = verifier.Verify(segments, hits, totalLengthUs: 20 * Us, durationBUs: 20 * Us, maxGapUs: 2 * Us);

        // 역행 히트 이후 구간은 신뢰 불가 — 역행 히트 자체는 후보에서 제외
        Assert.All(v.CandidateIntervals, i => Assert.True(i.EndUs <= 4 * Us + 1 * Us));
    }

    [Fact]
    public void AUD006_실제_길이를_벗어난_히트는_클리핑된다()
    {
        var verifier = new CoverageVerifier();
        var segments = new[] { Segment(0, 20 * Us) };
        var hits = Hits((0, 0), (8 * Us, 8 * Us), (25 * Us, 25 * Us)); // 25s — total 20s 초과

        var v = verifier.Verify(segments, hits, totalLengthUs: 20 * Us, durationBUs: 20 * Us, maxGapUs: 2 * Us);

        Assert.All(v.CandidateIntervals, i => Assert.True(i.EndUs <= 20 * Us));
        Assert.All(v.UnknownIntervals, i => Assert.True(i.EndUs <= 20 * Us));
        Assert.True(v.CoverageRatio is >= 0 and <= 1);
    }

    [Fact]
    public void AUD006_4종_구간이_분리된다_정밀검증과_고유는_미수행시_빈_목록이다()
    {
        var verifier = new CoverageVerifier();
        var segments = new[] { Segment(0, 10 * Us) };
        var hits = Hits((0, 0), (2 * Us, 2 * Us), (4 * Us, 4 * Us));
        var v = verifier.Verify(segments, hits, totalLengthUs: 20 * Us, durationBUs: 20 * Us, maxGapUs: 2 * Us);

        Assert.NotEmpty(v.CandidateIntervals);   // 히트 뒷받침 후보 일치 구간
        Assert.Empty(v.VerifiedIntervals);       // 정밀 검증(L6 경계 재검증) 미수행 — 빈 목록이 정직한 표현
        Assert.Empty(v.UniqueObservedIntervals); // 불일치 검증 미수행 — 미분석을 고유로 판정 금지(INV-01)
        Assert.NotEmpty(v.UnknownIntervals);
    }

    [Fact]
    public void AUD006_ratio는_0과_1_사이를_보장한다()
    {
        var verifier = new CoverageVerifier();
        var segments = new[] { Segment(0, 20 * Us) };
        var hits = Hits((0, 0), (8 * Us, 8 * Us), (25 * Us, 25 * Us));
        var v = verifier.Verify(segments, hits, totalLengthUs: 20 * Us, durationBUs: 20 * Us, maxGapUs: 2 * Us);
        Assert.True(v.CoverageRatio is >= 0.0 and <= 1.0);
    }
}

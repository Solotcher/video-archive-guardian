using Archive.Application;
using Archive.Domain;

namespace Unit;

public class CoverageVerifierTests
{
    private const long Us = 1_000_000;

    private static AlignedSegment Segment(long aStartUs, long aEndUs, long offsetUs = 0) =>
        new(aStartUs, aEndUs, aStartUs + offsetUs, aEndUs + offsetUs, offsetUs);

    private static IReadOnlyList<TemporalHit> HitsFor(params long[] timesA)
        => timesA.Select(t => new TemporalHit(t, t, 0)).ToList();

    [Fact]
    public void 연속_히트는_verified_합집합을_만들고_잔여는_unknown이다()
    {
        // 히트 간격 2s ≤ maxGap 2s → 연결, 커버 [0..10s)
        var verifier = new CoverageVerifier();
        var verification = verifier.Verify(
            [Segment(0, 10 * Us)],
            HitsFor(0, 2 * Us, 4 * Us, 6 * Us, 8 * Us),
            totalLengthUs: 20 * Us,
            maxGapUs: 2 * Us);

        var verified = Assert.Single(verification.VerifiedIntervals);
        // 경계는 히트 시각 기준 보수적 하한 — 마지막 히트 8s까지만(세그먼트 끝 10s로 확장하지 않음)
        Assert.Equal((0, 8 * Us), (verified.StartUs, verified.EndUs));

        var unknown = Assert.Single(verification.UnknownIntervals);
        Assert.Equal((8 * Us, 20 * Us), (unknown.StartUs, unknown.EndUs));
        Assert.Equal(0.4, verification.CoverageRatio);
    }

    [Fact]
    public void 히트_간격이_maxGap을_초과하면_연결하지_않고_unknown으로_분리한다_INV01()
    {
        // 히트: 0s, 2s, [12s gap], 14s — 2s~12s 사이는 Unknown이어야 한다 (짧은 gap 자동 무시 금지)
        var verifier = new CoverageVerifier();
        var verification = verifier.Verify(
            [Segment(0, 14 * Us)],
            HitsFor(0, 2 * Us, 14 * Us),
            totalLengthUs: 20 * Us,
            maxGapUs: 2 * Us);

        // Verified: [0..3s) (마지막 히트에 maxGap 절반 확장 없이 히트 시각 기준 보수적 하한)
        // 히트 0s,2s 연결 → [0..2s]; 14s 단독 → [14..14s) 빈 구간(제외)
        Assert.Contains(verification.VerifiedIntervals, v => v.StartUs == 0 && v.EndUs == 2 * Us);
        // Unknown: [2s..14s)와 [14s..20s)가 하나로 병합되거나 분리되어 전체 잔여를 덮는다
        var unknownTotal = verification.UnknownIntervals.Sum(u => u.LengthUs);
        Assert.Equal(18 * Us, unknownTotal);
        Assert.Equal(0.1, verification.CoverageRatio!.Value, precision: 5);
    }

    [Fact]
    public void 세그먼트가_없으면_전체가_unknown이고_ratio는_0이다()
    {
        var verifier = new CoverageVerifier();
        var verification = verifier.Verify([], [], totalLengthUs: 10 * Us, maxGapUs: 2 * Us);

        Assert.Empty(verification.VerifiedIntervals);
        var unknown = Assert.Single(verification.UnknownIntervals);
        Assert.Equal((0, 10 * Us), (unknown.StartUs, unknown.EndUs));
        Assert.Equal(0.0, verification.CoverageRatio);
    }

    [Fact]
    public void total이_0이면_ratio는_0이_아니라_측정_불가_null이다_INV01()
    {
        var verifier = new CoverageVerifier();
        var verification = verifier.Verify([], [], totalLengthUs: 0);
        Assert.Null(verification.CoverageRatio);
    }

    [Fact]
    public void partition은_완결된다_verified와_unknown의_합이_전체이고_겹침이_없다()
    {
        var verifier = new CoverageVerifier();
        var verification = verifier.Verify(
            [Segment(4 * Us, 9 * Us)],
            HitsFor(4 * Us, 6 * Us, 8 * Us),
            totalLengthUs: 15 * Us,
            maxGapUs: 2 * Us);

        var verifiedTotal = verification.VerifiedIntervals.Sum(v => v.LengthUs);
        var unknownTotal = verification.UnknownIntervals.Sum(u => u.LengthUs);
        Assert.Equal(15 * Us, verifiedTotal + unknownTotal); // 누수 없음 — INV-01

        // 겹침 없음 확인
        foreach (var v in verification.VerifiedIntervals)
        {
            Assert.DoesNotContain(verification.UnknownIntervals,
                u => v.StartUs < u.EndUs && u.StartUs < v.EndUs);
        }
    }

    [Fact]
    public void 경계는_히트_시각_기준_보수적_하한이다()
    {
        // 히트 0s, 2s → 연결 [0..2s). 히트 간 구간(2s~)을 검증됨으로 확장하지 않는다.
        var verifier = new CoverageVerifier();
        var verification = verifier.Verify(
            [Segment(0, 10 * Us)],
            HitsFor(0, 2 * Us),
            totalLengthUs: 10 * Us,
            maxGapUs: 2 * Us);

        var verified = Assert.Single(verification.VerifiedIntervals);
        Assert.Equal(2 * Us, verified.EndUs); // 마지막 히트 시각까지만 — 보수적 하한
    }
}

public class TrackVerifierTests
{
    [Fact]
    public void 영상_동일과_오디오_상이를_구분한다()
    {
        var a = new List<TrackInfo>
        {
            new("Video", "h264", null, null),
            new("Audio", "aac", 2, "kor"),
        };
        var b = new List<TrackInfo>
        {
            new("Video", "h264", null, null),
            new("Audio", "aac", 6, "kor"), // 채널 다름 — 오디오 상이
        };

        var result = new TrackVerifier().VerifyTracks(a, b);

        Assert.Equal(TrackPresence.Same, result.Video);
        Assert.Equal(TrackPresence.Different, result.Audio);
    }

    [Fact]
    public void 한쪽에만_있는_자막은_고유_트랙_플래그를_설정한다_INV02()
    {
        var a = new List<TrackInfo>
        {
            new("Video", "h264", null, null),
            new("Subtitle", "subrip", null, "kor"), // A에만 있는 자막 — 보존 대상
        };
        var b = new List<TrackInfo> { new("Video", "h264", null, null) };

        var result = new TrackVerifier().VerifyTracks(a, b);

        Assert.Equal(TrackPresence.OnlyInA, result.Subtitle);
        Assert.True(result.HasUniqueTrack); // INV-02 — 자동 처리 금지 근거
    }

    [Fact]
    public void 정보가_불충분한_트랙은_Unknown으로_판정한다_fail_closed()
    {
        var a = new List<TrackInfo> { new("Video", null, null, null) }; // 코덱 미확인
        var b = new List<TrackInfo> { new("Video", "h264", null, null) };

        var result = new TrackVerifier().VerifyTracks(a, b);

        Assert.Equal(TrackPresence.Unknown, result.Video); // Same 판정 금지
    }
}

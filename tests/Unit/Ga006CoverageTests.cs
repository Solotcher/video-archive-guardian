using Archive.Application;
using Archive.Domain;

namespace Unit;

/// <summary>
/// GA-006 재현/검증 테스트 — Coverage·실제 검증 구간 사용.
/// 현재 CoverageRatio가 CandidateIntervals 기준이라 후보 일치가 정밀 검증처럼 해석되고(감사 결함),
/// 서로 다른 세그먼트의 히트가 maxGap으로 하나의 연속 구간으로 연결되며, B 시간축이 검증되지 않는다.
/// </summary>
public class Ga006CoverageTests
{
    private const long Us = 1_000_000;

    private static AlignedSegment Seg(long aStart, long aEnd, long offset) =>
        new(aStart, aEnd, aStart + offset, aEnd + offset, offset);

    [Fact]
    public void GA006_높은_Candidate_커버리지도_Verified는_0이다()
    {
        var verifier = new CoverageVerifier();
        var segments = new[] { Seg(0, 10 * Us, 0) };
        var hits = new List<TemporalHit>();
        for (long t = 0; t < 10 * Us; t += Us)
        {
            hits.Add(new TemporalHit(t, t, 0));
        }

        var v = verifier.Verify(segments, hits, totalLengthUs: 10 * Us, durationBUs: 10 * Us);

        // 후보 커버리지는 높다(0.9 — 히트 시점 기준) — 그러나 정밀 검증은 수행되지 않았다(0%).
        // Candidate 100% / Verified 0% 조합의 플래너 판정은 다음 테스트가 담당한다.
        Assert.True(v.CoverageRatio > 0.8);
        Assert.Empty(v.VerifiedIntervals);
        Assert.Equal(0.0, v.VerifiedCoverageRatio);
    }

    [Fact]
    public void GA006_CoverageRatio1이어도_Verified가_비면_격리_후보가_아니다()
    {
        // 후보 일치 100% + 정밀 검증 0% — 안전한 표현은 Hold(검증 대기)다
        var coverage = new CoverageVerification(
            CandidateIntervals: [new Interval(0, 10 * Us)],
            VerifiedIntervals: [],
            UniqueObservedIntervals: [],
            UnknownIntervals: [],
            TotalLengthUs: 10 * Us,
            CoverageRatio: 1.0,
            VerifiedCoverageRatio: 0.0);

        var plan = new MultiFilePlanner().BuildPlan(
            [new RelationshipEvidence("B", "A", 10 * Us, coverage,
                new TrackComparison(TrackPresence.Same, TrackPresence.Same, TrackPresence.Same,
                    HasUniqueTrack: false, HasUncertainTrack: false, AudioContentVerified: true),
                new QualityComparison(QualityVerdict.SuperiorB, 0, 2, 0))],
            ["A"]);

        var b = plan.Items.Single(i => i.VersionId == "B");
        Assert.Equal(PlanDecision.Hold, b.Decision);
        Assert.Equal("VERIFICATION_PENDING", b.ReasonCode);
    }

    [Fact]
    public void GA006_UniqueObserved가_하나라도_있으면_격리_후보_판정_금지()
    {
        var coverage = new CoverageVerification(
            CandidateIntervals: [new Interval(0, 10 * Us)],
            VerifiedIntervals: [new Interval(0, 10 * Us)], // 정밀 검증 완료 가정
            UniqueObservedIntervals: [new Interval(2 * Us, 3 * Us)], // 검증된 고유 구간 존재
            UnknownIntervals: [],
            TotalLengthUs: 10 * Us,
            CoverageRatio: 1.0,
            VerifiedCoverageRatio: 1.0);

        var plan = new MultiFilePlanner().BuildPlan(
            [new RelationshipEvidence("B", "A", 10 * Us, coverage,
                new TrackComparison(TrackPresence.Same, TrackPresence.Same, TrackPresence.Same,
                    HasUniqueTrack: false, HasUncertainTrack: false, AudioContentVerified: true),
                new QualityComparison(QualityVerdict.SuperiorB, 0, 2, 0))],
            ["A"]);

        var b = plan.Items.Single(i => i.VersionId == "B");
        Assert.NotEqual(PlanDecision.QuarantineCandidate, b.Decision);
    }

    [Fact]
    public void GA006_서로_다른_세그먼트의_히트는_하나의_연속_구간으로_연결되지_않는다()
    {
        var verifier = new CoverageVerifier();
        // 세그먼트 1: [0, 4s] offset 0 / 세그먼트 2: [6s, 10s] offset 0 — 경로상 간격 2s(< maxGap 2s)
        var segments = new[] { Seg(0, 4 * Us, 0), Seg(6 * Us, 10 * Us, 0) };
        var hits = new List<TemporalHit>
        {
            new(0, 0, 0), new(1 * Us, 1 * Us, 0), new(2 * Us, 2 * Us, 0), new(4 * Us, 4 * Us, 0),
            new(6 * Us, 6 * Us, 0), new(8 * Us, 8 * Us, 0), new(9 * Us, 9 * Us, 0),
        };

        var v = verifier.Verify(segments, hits, totalLengthUs: 10 * Us, durationBUs: 10 * Us, maxGapUs: 2 * Us);

        // 세그먼트 경계를 넘어 연결되면 [0..6s+] 하나로 합쳐진다 — 금지되어야 한다
        Assert.Equal(2, v.CandidateIntervals.Count);
    }

    [Fact]
    public void GA006_B_시간축_음수와_범위_초과_히트는_거부된다()
    {
        var verifier = new CoverageVerifier();
        var segments = new[] { Seg(0, 10 * Us, 0) };
        var hits = new List<TemporalHit>
        {
            new(1 * Us, -1, 0),                 // B 음수
            new(2 * Us, 10 * Us, 0),            // B 범위 초과(== duration)
            new(3 * Us, 3 * Us, 0),             // 유효
            new(4 * Us, 4 * Us, 0),             // 유효
        };

        var v = verifier.Verify(segments, hits, totalLengthUs: 10 * Us, durationBUs: 10 * Us);

        // 유효 히트만 반영
        var iv = Assert.Single(v.CandidateIntervals);
        Assert.Equal((3 * Us, 4 * Us), (iv.StartUs, iv.EndUs));
    }

    [Fact]
    public void GA006_영상_길이와_증거_길이가_불일치하면_거부된다()
    {
        var verifier = new CoverageVerifier();
        var segments = new[] { Seg(0, 12 * Us, 0) }; // A 구간이 실제 길이(10s) 초과

        Assert.Throws<InvalidOperationException>(() =>
            verifier.Verify(segments, [], totalLengthUs: 10 * Us, durationBUs: 12 * Us));
    }

    [Fact]
    public void GA006_세그먼트의_AB_대응_관계가_오프셋과_불일치하면_거부된다()
    {
        var verifier = new CoverageVerifier();
        // BStart != AStart + Offset 인 세그먼트
        var bad = new AlignedSegment(0, 4 * Us, 1 * Us, 4 * Us + 1 * Us, 0);

        Assert.Throws<InvalidOperationException>(() =>
            verifier.Verify([bad], [], totalLengthUs: 10 * Us, durationBUs: 10 * Us));
    }
}

using Archive.Application;
using Archive.Domain;

namespace Unit;

/// <summary>
/// RGA-008 재현·검증 — 콘텐츠 판정 안전성.
/// 전달받은 VerifiedCoverageRatio 숫자를 신뢰하지 않고 VerifiedIntervals 합집합을 직접 검증하며,
/// Upscale 미평가(null)를 안전하게 처리하고, 상충하는 관계 결과를 유리한 하나로 덮지 않는다.
/// </summary>
public class Rga008PlannerTests
{
    private const long Us = 1_000_000;
    private const long Total = 10 * Us;

    private static TrackComparison SameTracks() =>
        new(TrackPresence.Same, TrackPresence.Same, TrackPresence.Same,
            HasUniqueTrack: false, HasUncertainTrack: false, AudioContentVerified: true);

    private static RelationshipEvidence Evidence(CoverageVerification coverage, UpscaleVerdict? upscale = null, QualityComparison? quality = null) =>
        new("B", "A", Total, coverage, SameTracks(),
            quality ?? new QualityComparison(QualityVerdict.SuperiorB, 1, 0, 0), upscale);

    [Fact]
    public void RGA008_비율이_1이어도_합집합이_부족하면_격리_후보가_아니다()
    {
        // VerifiedIntervals는 [0,6s) — 합집합 6s < 10s. VerifiedCoverageRatio는 1.0으로 허위 표기
        var coverage = new CoverageVerification(
            CandidateIntervals: [new Interval(0, Total)],
            VerifiedIntervals: [new Interval(0, 6 * Us)],
            UniqueObservedIntervals: [],
            UnknownIntervals: [],
            TotalLengthUs: Total,
            CoverageRatio: 1.0,
            VerifiedCoverageRatio: 1.0); // 신뢰 금지 — 직접 합집합 계산으로 검출

        var plan = new MultiFilePlanner().BuildPlan([Evidence(coverage)], ["A"]);
        Assert.NotEqual(PlanDecision.QuarantineCandidate, plan.Items.Single(i => i.VersionId == "B").Decision);
    }

    [Fact]
    public void RGA008_업스케일_미평가는_안전하게_Hold된다()
    {
        var coverage = new CoverageVerification(
            CandidateIntervals: [new Interval(0, Total)],
            VerifiedIntervals: [new Interval(0, Total)],
            UniqueObservedIntervals: [],
            UnknownIntervals: [],
            TotalLengthUs: Total,
            CoverageRatio: 1.0,
            VerifiedCoverageRatio: 1.0);

        // Upscale = null (미평가) — 격리 후보 승격 금지
        var plan = new MultiFilePlanner().BuildPlan(
            [new RelationshipEvidence("B", "A", Total, coverage, SameTracks(),
                new QualityComparison(QualityVerdict.SuperiorB, 1, 0, 0), null)],
            ["A"]);

        Assert.Equal(PlanDecision.Hold, plan.Items.Single(i => i.VersionId == "B").Decision);
    }

    [Fact]
    public void RGA008_상충하는_관계를_유리한_결과로_덮지_않는다()
    {
        var good = new CoverageVerification(
            CandidateIntervals: [new Interval(0, Total)],
            VerifiedIntervals: [new Interval(0, Total)],
            UniqueObservedIntervals: [],
            UnknownIntervals: [],
            TotalLengthUs: Total, CoverageRatio: 1.0, VerifiedCoverageRatio: 1.0);

        // 관계1(B-A): 모두 통과. 관계2(B-C): 품질 트레이드오프(Conflict)
        var relationships = new[]
        {
            Evidence(good, UpscaleVerdict.PlausibleNative),
            new RelationshipEvidence("B", "C", Total, good, SameTracks(),
                new QualityComparison(QualityVerdict.ParetoEqual, 1, 1, 0), UpscaleVerdict.PlausibleNative),
        };

        var plan = new MultiFilePlanner().BuildPlan(relationships, ["A", "C"]);

        // 유리한 관계 하나로 Conflict를 덮어 격리 후보로 만들지 않는다
        Assert.NotEqual(PlanDecision.QuarantineCandidate, plan.Items.Single(i => i.VersionId == "B").Decision);
    }
}

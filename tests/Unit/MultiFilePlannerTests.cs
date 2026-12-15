using Archive.Application;
using Archive.Domain;

namespace Unit;

public class MultiFilePlannerTests
{
    private const long Us = 1_000_000;

    private static CoverageVerification FullCoverage(long totalUs) =>
        new(CandidateIntervals: [new Interval(0, totalUs)],
            VerifiedIntervals: [new Interval(0, totalUs)], // AUD-006 — 정밀 검증 완료 가정(플래너 관점)
            UniqueObservedIntervals: [],
            UnknownIntervals: [],
            totalUs, 1.0, VerifiedCoverageRatio: 1.0);

    private static CoverageVerification PartialCoverage(long totalUs, double ratio) =>
        new(CandidateIntervals: [new Interval(0, (long)(totalUs * ratio))],
            VerifiedIntervals: [],
            UniqueObservedIntervals: [],
            UnknownIntervals: [],
            totalUs, ratio, VerifiedCoverageRatio: 0.0);

    private static CoverageVerification CoverageWithUnknown(long totalUs, double ratio) =>
        new(CandidateIntervals: [new Interval(0, (long)(totalUs * ratio))],
            VerifiedIntervals: [],
            UniqueObservedIntervals: [],
            UnknownIntervals: [new Interval((long)(totalUs * ratio), totalUs)],
            totalUs, ratio, VerifiedCoverageRatio: 0.0);

    private static TrackComparison SameTracks(bool unique = false) =>
        new(Video: TrackPresence.Same, Audio: unique ? TrackPresence.OnlyInB : TrackPresence.Same,
            Subtitle: TrackPresence.Same, HasUniqueTrack: unique,
            HasUncertainTrack: false, AudioContentVerified: true); // AUD-007 — 오디오 내용 검증됨 시나리오(fpcalc 지문 비교 후)

    private static RelationshipEvidence Evidence(string candidate, string keeper, long totalUs,
        CoverageVerification? coverage = null, TrackComparison? tracks = null, QualityComparison? quality = null) =>
        new(candidate, keeper, totalUs,
            coverage ?? FullCoverage(totalUs),
            tracks ?? SameTracks(),
            quality ?? new QualityComparison(QualityVerdict.SuperiorB, 0, 2, 0), UpscaleVerdict.PlausibleNative); // keeper 우위 기본

    [Fact]
    public void full_coverage_동일트랙_keeper_우위면_후보는_격리_가능이다()
    {
        // PRD §8.4: "A 4h 1080p, B 4h 720p, 영상/오디오 동일 → A 권장, B 격리 가능 후보"
        var relationships = new[]
        {
            Evidence("B", "A", 4 * 3600 * Us, quality: new QualityComparison(QualityVerdict.SuperiorB, 0, 2, 0)),
        };
        var plan = new MultiFilePlanner().BuildPlan(relationships, ["A"]);

        var b = plan.Items.Single(i => i.VersionId == "B");
        Assert.Equal(PlanDecision.QuarantineCandidate, b.Decision);
        Assert.Equal("CONTENT_MATCH", b.ReasonCode);
        Assert.Contains(plan.Items, i => i.VersionId == "A" && i.Decision == PlanDecision.Keep);
    }

    [Fact]
    public void partial_coverage는_고유_구간으로_Conflict다()
    {
        // PRD §8.4: "A 4h 720p, B 3h 1080p → 고유 1h 충돌 → 둘 다 유지·검토"
        var relationships = new[]
        {
            Evidence("B", "A", 4 * 3600 * Us, coverage: PartialCoverage(4 * 3600 * Us, 0.85)),
        };
        var plan = new MultiFilePlanner().BuildPlan(relationships, ["A"]);

        var b = plan.Items.Single(i => i.VersionId == "B");
        // GA-006 — 후보 일치 구간은 정밀 검증이 아니므로 안전한 상태는 Hold(검증 대기)다
        Assert.Equal(PlanDecision.Hold, b.Decision);
        Assert.Equal("VERIFICATION_PENDING", b.ReasonCode);
    }

    [Fact]
    public void Unknown_구간이_있으면_Hold다()
    {
        var relationships = new[]
        {
            Evidence("B", "A", 4 * 3600 * Us, coverage: CoverageWithUnknown(4 * 3600 * Us, 0.95)),
        };
        var plan = new MultiFilePlanner().BuildPlan(relationships, ["A"]);

        var b = plan.Items.Single(i => i.VersionId == "B");
        Assert.Equal(PlanDecision.Hold, b.Decision);
        Assert.Equal("UNKNOWN_GAP", b.ReasonCode);
    }

    [Fact]
    public void 고유_트랙은_Conflict로_두_파일을_보존한다_INV02()
    {
        // PRD §8.4: "A와 B 영상 일치, B에 별도 해설/오디오 → 두 파일 보존"
        var relationships = new[]
        {
            Evidence("B", "A", 4 * 3600 * Us, tracks: SameTracks(unique: true)),
        };
        var plan = new MultiFilePlanner().BuildPlan(relationships, ["A"]);

        var b = plan.Items.Single(i => i.VersionId == "B");
        Assert.Equal(PlanDecision.Conflict, b.Decision);
        Assert.Equal("TRACK_MISMATCH", b.ReasonCode);
    }

    [Fact]
    public void 품질_트레이드오프는_Quality_Conflict다()
    {
        var relationships = new[]
        {
            Evidence("B", "A", 4 * 3600 * Us, quality: new QualityComparison(QualityVerdict.ParetoEqual, 1, 1, 0)),
        };
        var plan = new MultiFilePlanner().BuildPlan(relationships, ["A"]);

        Assert.Equal(PlanDecision.Conflict, plan.Items.Single(i => i.VersionId == "B").Decision);
    }

    [Fact]
    public void 품질_증거가_없으면_Hold다()
    {
        // Evidence 헬퍼는 기본 품질을 채우므로, 품질 증거 없음 케이스는 직접 생성
        var relationships = new[]
        {
            new RelationshipEvidence("B", "A", 4 * 3600 * Us, FullCoverage(4 * 3600 * Us), SameTracks(), null, UpscaleVerdict.PlausibleNative),
        };
        var plan = new MultiFilePlanner().BuildPlan(relationships, ["A"]);
        Assert.Equal((PlanDecision.Hold, "INSUFFICIENT_EVIDENCE"),
            (plan.Items.Single(i => i.VersionId == "B").Decision, plan.Items.Single(i => i.VersionId == "B").ReasonCode));
    }

    [Fact]
    public void keeper가_격리_예정이면_그_keeper에_의존한_후보는_Hold다_INV03_연쇄_금지()
    {
        // A keeper, B→A 격리 후보, C→B 관계 — B는 keeper가 아니고(격리 예정),
        // C는 A에 대한 직접 coverage 증거가 없으므로 격리 불가(세그먼트 체인 추이 금지)
        var relationships = new[]
        {
            Evidence("B", "A", 4 * 3600 * Us),
            new RelationshipEvidence("C", "B", 4 * 3600 * Us, FullCoverage(4 * 3600 * Us), SameTracks(),
                new QualityComparison(QualityVerdict.SuperiorB, 0, 2, 0)),
        };
        var plan = new MultiFilePlanner().BuildPlan(relationships, ["A"]);

        var b = plan.Items.Single(i => i.VersionId == "B");
        var c = plan.Items.Single(i => i.VersionId == "C");
        Assert.Equal(PlanDecision.QuarantineCandidate, b.Decision);
        Assert.Equal(PlanDecision.Hold, c.Decision); // 연쇄 격리 금지 — A에 대한 직접 증거 필요
        Assert.Equal("KEEPER_CHANGED", c.ReasonCode);
    }

    [Fact]
    public void 다중_관계에서_하나라도_통과하면_격리_후보다()
    {
        // B→A는 partial이지만 B→C(keeper)는 full coverage
        var relationships = new[]
        {
            Evidence("B", "A", 4 * 3600 * Us, coverage: PartialCoverage(4 * 3600 * Us, 0.85)),
            Evidence("B", "C", 4 * 3600 * Us, quality: new QualityComparison(QualityVerdict.SuperiorB, 0, 2, 0)),
        };
        var plan = new MultiFilePlanner().BuildPlan(relationships, ["A", "C"]);

        // RGA-008 — 상충하는 관계(Hold)를 유리한 관계(통과)로 덮지 않는다 → Hold
        Assert.Equal(PlanDecision.Hold, plan.Items.Single(i => i.VersionId == "B").Decision);
    }

    [Fact]
    public void keeper가_선언되지_않은_관계는_Hold다()
    {
        var relationships = new[] { Evidence("B", "X", 4 * 3600 * Us) };
        var plan = new MultiFilePlanner().BuildPlan(relationships, ["A"]);
        Assert.Equal((PlanDecision.Hold, "KEEPER_CHANGED"),
            (plan.Items.Single(i => i.VersionId == "B").Decision, plan.Items.Single(i => i.VersionId == "B").ReasonCode));
    }
}

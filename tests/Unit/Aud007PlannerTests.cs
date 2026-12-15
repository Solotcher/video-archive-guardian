using Archive.Application;
using Archive.Domain;
using Archive.Storage;

namespace Unit;

/// <summary>
/// AUD-007 — MultiFilePlanner가 트랙 불확실성(Unknown·메타데이터만 일치)을 격이 후보로
/// 흘려보내지 않는지 검증한다(감사 결함 재현).
/// </summary>
public class Aud007PlannerTests
{
    private const long Us = 1_000_000;

    private static RelationshipEvidence Evidence(TrackComparison tracks, QualityComparison? quality = null) =>
        new("B", "A", 4 * 3600 * Us,
            Coverage: new CoverageVerification(
                CandidateIntervals: [new Interval(0, 4 * 3600 * Us)],
                VerifiedIntervals: [new Interval(0, 4 * 3600 * Us)],
                UniqueObservedIntervals: [],
                UnknownIntervals: [],
                4 * 3600 * Us, 1.0, VerifiedCoverageRatio: 1.0),
            tracks, quality ?? new QualityComparison(QualityVerdict.SuperiorB, 0, 2, 0), UpscaleVerdict.PlausibleNative);

    [Fact]
    public void AUD007_트랙_Unknown은_격이_후보가_될_수_없다()
    {
        var tracks = new TrackComparison(Video: TrackPresence.Unknown, Audio: TrackPresence.Same,
            Subtitle: TrackPresence.Same, HasUniqueTrack: false, HasUncertainTrack: true);

        var plan = new MultiFilePlanner().BuildPlan([Evidence(tracks)], ["A"]);

        var b = plan.Items.Single(i => i.VersionId == "B");
        Assert.NotEqual(PlanDecision.QuarantineCandidate, b.Decision); // 격이 후보 금지
    }

    [Fact]
    public void AUD007_메타데이터만_일치한_오디오는_격이가_금지되고_Hold다()
    {
        // 오디오 내용 검증 결과 없음 — 메타데이터만 일치 → 자동 격이 근거 불충분(감사 요구)
        var tracks = new TrackComparison(Video: TrackPresence.Same, Audio: TrackPresence.Same,
            Subtitle: TrackPresence.Same, HasUniqueTrack: false, HasUncertainTrack: false,
            AudioContentVerified: false);

        var plan = new MultiFilePlanner().BuildPlan([Evidence(tracks)], ["A"]);

        var b = plan.Items.Single(i => i.VersionId == "B");
        Assert.Equal(PlanDecision.Hold, b.Decision);
        Assert.Equal("TRACK_CONTENT_UNVERIFIED", b.ReasonCode);
    }

    [Fact]
    public void AUD007_오디오_내용_검증_다름은_Conflict다()
    {
        var tracks = new TrackComparison(Video: TrackPresence.Same, Audio: TrackPresence.Different,
            Subtitle: TrackPresence.Same, HasUniqueTrack: false, HasUncertainTrack: false,
            AudioContentVerified: false);

        var plan = new MultiFilePlanner().BuildPlan([Evidence(tracks)], ["A"]);

        var b = plan.Items.Single(i => i.VersionId == "B");
        Assert.Equal(PlanDecision.Conflict, b.Decision);
        Assert.Equal("TRACK_MISMATCH", b.ReasonCode);
    }

    [Fact]
    public void AUD007_오디오_내용_검증_일치는_격이_후보를_유지한다()
    {
        var tracks = new TrackComparison(Video: TrackPresence.Same, Audio: TrackPresence.Same,
            Subtitle: TrackPresence.Same, HasUniqueTrack: false, HasUncertainTrack: false,
            AudioContentVerified: true);

        var plan = new MultiFilePlanner().BuildPlan([Evidence(tracks)], ["A"]);

        Assert.Equal(PlanDecision.QuarantineCandidate, plan.Items.Single(i => i.VersionId == "B").Decision);
    }
}

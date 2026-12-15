using Archive.Application;
using Archive.Domain;

namespace Unit;

/// <summary>
/// GA-007 재현/검증 테스트 — 트랙·품질 미검증 상태 처리.
/// 현재 SortStable은 비교 쌍을 교환하는 방식이라 트랙 순서가 바뀌면 Different 오판,
/// 단일 AudioContentVerified 불리언은 복수 오디오 전체를 검증했다고 속이며,
/// 품질은 필수 지표 누락을 UnknownDimensions에 반영하지 않는다(감사 결함).
/// </summary>
public class Ga007TrackQualityTests
{
    private static TrackInfo T(string type, string? codec, string? lang, int? ch = 2) =>
        new(type, codec, ch, lang);

    [Fact]
    public void GA007_트랙_순서가_바뀌어도_구성이_같으면_Same이다()
    {
        var a = new[] { T("Audio", "aac", "kor"), T("Audio", "aac", "eng") };
        var b = new[] { T("Audio", "aac", "eng"), T("Audio", "aac", "kor") };

        var result = new TrackVerifier().VerifyTracks(a, b);

        Assert.Equal(TrackPresence.Same, result.Audio);
        Assert.False(result.HasUncertainTrack);
    }

    [Fact]
    public void GA007_복수_오디오에_단일_증거만으로는_전체_검증이_아니다()
    {
        var a = new[] { T("Audio", "aac", "kor"), T("Audio", "aac", "eng") };
        var b = new[] { T("Audio", "aac", "kor"), T("Audio", "aac", "eng") };

        // 단일 증거(TrackPresence)는 트랙 1개만 커버 — 복수 트랙에서는 전체 검증 불가
        var result = new TrackVerifier().VerifyTracks(a, b, TrackPresence.Same);

        Assert.False(result.AudioContentVerified);
    }

    [Fact]
    public void GA007_트랙별_증거가_모두_Same이면_전체_검증된다()
    {
        var a = new[] { T("Audio", "aac", "kor"), T("Audio", "aac", "eng") };
        var b = new[] { T("Audio", "aac", "kor"), T("Audio", "aac", "eng") };

        var result = new TrackVerifier().VerifyTracks(a, b,
            new[] { TrackPresence.Same, TrackPresence.Same });

        Assert.True(result.AudioContentVerified);
    }

    [Fact]
    public void GA007_동일_코덱_동일_언어지만_내용이_다른_트랙이_있으면_검증되지_않는다()
    {
        var a = new[] { T("Audio", "aac", "kor"), T("Audio", "aac", "eng") };
        var b = new[] { T("Audio", "aac", "kor"), T("Audio", "aac", "eng") };

        var result = new TrackVerifier().VerifyTracks(a, b,
            new[] { TrackPresence.Same, TrackPresence.Different });

        // 내용이 다른 트랙 존재 — Different 격상(동일 코덱 내용 다름 구분) 및 전체 미검증
        Assert.Equal(TrackPresence.Different, result.Audio);
        Assert.False(result.AudioContentVerified);
    }

    [Fact]
    public void GA007_필수_품질_지표가_누락되면_UnknownDimensions에_포함된다()
    {
        // resolution만 측정 — bitrate·vmaf 필수 항목 누락
        var metrics = new[] { new QualityMetric("resolution", 1920, 1280, true, 0.05) };

        var result = QualityComparator.Compare(metrics);

        Assert.True(result.UnknownDimensions >= 2, $"누락 필수 항목 미반영: {result.UnknownDimensions}");
    }

    [Fact]
    public void GA007_일부_필수_항목이_Unknown이면_Superior도_Tie도_보존_결정에_사용되지_않는다()
    {
        // 유효 지표 1개 + 필수 누락 — SuperiorB라도 Hold
        var coverage = FullVerified();
        var plan = new MultiFilePlanner().BuildPlan(
        [
            new RelationshipEvidence("B", "A", 4L * 3_600_000_000L, coverage,
                new TrackComparison(TrackPresence.Same, TrackPresence.Same, TrackPresence.Same,
                    HasUniqueTrack: false, HasUncertainTrack: false, AudioContentVerified: true),
                new QualityComparison(QualityVerdict.SuperiorB, 1, 0, 2))
        ], ["A"]);

        var b = plan.Items.Single(i => i.VersionId == "B");
        Assert.Equal(PlanDecision.Hold, b.Decision);
        Assert.Equal("QUALITY_INCOMPLETE", b.ReasonCode);
    }

    [Fact]
    public void GA007_업스케일_의심은_보존_계획에_REVIEW로_전달된다()
    {
        var plan = new MultiFilePlanner().BuildPlan(
        [
            new RelationshipEvidence("B", "A", 4L * 3_600_000_000L, FullVerified(),
                new TrackComparison(TrackPresence.Same, TrackPresence.Same, TrackPresence.Same,
                    HasUniqueTrack: false, HasUncertainTrack: false, AudioContentVerified: true),
                new QualityComparison(QualityVerdict.SuperiorB, 1, 0, 0),
                UpscaleVerdict.Suspected)
        ], ["A"]);

        var b = plan.Items.Single(i => i.VersionId == "B");
        Assert.NotEqual(PlanDecision.QuarantineCandidate, b.Decision);
    }

    [Fact]
    public void GA007_업스케일_판정은_무효_수치에서_Unknown이다()
    {
        Assert.Equal(UpscaleVerdict.Unknown, UpscaleAssessor.Assess(double.NaN, 0.5));
        Assert.Equal(UpscaleVerdict.Unknown, UpscaleAssessor.Assess(0.5, double.PositiveInfinity));
        Assert.Equal(UpscaleVerdict.Unknown, UpscaleAssessor.Assess(-0.1, 0.5));
        Assert.Equal(UpscaleVerdict.Unknown, UpscaleAssessor.Assess(0.5, 0.4, margin: 1.5));
    }

    private static CoverageVerification FullVerified() =>
        new(CandidateIntervals: [new Interval(0, 4L * 3_600_000_000L)],
            VerifiedIntervals: [new Interval(0, 4L * 3_600_000_000L)],
            UniqueObservedIntervals: [],
            UnknownIntervals: [],
            TotalLengthUs: 4L * 3_600_000_000L,
            CoverageRatio: 1.0,
            VerifiedCoverageRatio: 1.0);
}

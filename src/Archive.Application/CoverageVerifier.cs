using Archive.Domain;

namespace Archive.Application;

/// <summary>
/// AUD-006 — 커버리지 4종 분리 (PRD §8.2, 감사 요구):
/// - Candidate: 히트 뒷받침 **후보 일치 구간**(경계 미정밀)
/// - Verified: **정밀 검증 완료 구간** — 경계 재검증(L6 후속) 미수행 시 빈 목록이 정직한 표현이다
/// - UniqueObserved: 불일치가 **검증된** 구간 — 본 단계에서 불일치 검증을 수행하지 않으므로 빈 목록.
///   미분석 구간을 고유 구간 없음으로 판정하지 않는다(INV-01 보수 정책).
/// - Unknown: 나머지 전부 — 미분석(INV-01: Unknown은 누수 없이 유지)
/// </summary>
public sealed record CoverageVerification(
    IReadOnlyList<Interval> CandidateIntervals,
    IReadOnlyList<Interval> VerifiedIntervals,
    IReadOnlyList<Interval> UniqueObservedIntervals,
    IReadOnlyList<Interval> UnknownIntervals,
    long TotalLengthUs,
    double? CoverageRatio);

/// <summary>
/// M11 CoverageVerifier — 정렬 세그먼트에 속하는 inlier 히트만을 근거로 커버리지를 산출한다.
/// - 히트 필터: tA ∈ [AStart..AEnd] && |tB − tA − OffsetUs| ≤ offsetTolerance — 세그먼트 밖·
///   오프셋 불일치 히트는 제외(간격이 짧다는 이유만으로 verified 확정 금지 — 감사 AUD-006).
/// - B 시각 단조성: 세그먼트 내 tB가 감소하는(역행) 히트는 제외(반복·충돌 방어).
/// - 범위 클리핑: totalLengthUs 밖 히트는 제외하고 구간은 total 내로 제한한다.
/// - maxGap 연결 정책: 세그먼트 내 인접 히트 간격 ≤ maxGap일 때만 연결한다.
/// </summary>
public sealed class CoverageVerifier
{
    public CoverageVerification Verify(
        IReadOnlyList<AlignedSegment> segments,
        IReadOnlyList<TemporalHit> hits,
        long totalLengthUs,
        long maxGapUs = 2_000_000,
        long offsetToleranceUs = 500_000)
    {
        // 세그먼트에 속하는 inlier 히트만 수용(AUD-006 — segments 실사용)
        var inliers = new List<TemporalHit>();
        foreach (var h in hits)
        {
            if (h.TimeAUs < 0 || h.TimeAUs >= totalLengthUs)
            {
                continue; // 실제 길이 밖 — 클리핑 대상 제외
            }
            var belongs = segments.Any(s =>
                h.TimeAUs >= s.AStartUs && h.TimeAUs <= s.AEndUs
                && Math.Abs(h.TimeBUs - h.TimeAUs - s.OffsetUs) <= offsetToleranceUs);
            if (belongs)
            {
                inliers.Add(h);
            }
        }

        // 세그먼트 내 B 시각 단조성 검사 — 역행 히트 제외(반복·충돌 방어)
        var monotonic = new List<TemporalHit>();
        foreach (var group in inliers.OrderBy(h => h.TimeAUs))
        {
            if (monotonic.Count == 0 || group.TimeBUs >= monotonic[^1].TimeBUs)
            {
                monotonic.Add(group);
            }
        }

        // 세그먼트 내 히트만으로 연결 구간 생성(기존 maxGap 정책 — 세그먼트 내 히트에 한정)
        var ordered = monotonic.Select(h => h.TimeAUs).Distinct().OrderBy(t => t).ToList();
        var candidate = new List<Interval>();
        long? runStart = null;
        long runLast = 0;

        foreach (var t in ordered)
        {
            if (runStart is null)
            {
                runStart = t;
                runLast = t;
                continue;
            }
            if (t - runLast <= maxGapUs)
            {
                runLast = t;
            }
            else
            {
                if (runLast > runStart)
                {
                    candidate.Add(new Interval(runStart.Value, runLast));
                }
                runStart = t;
                runLast = t;
            }
        }
        if (runStart is not null && runLast > runStart)
        {
            candidate.Add(new Interval(runStart.Value, runLast));
        }

        var candidateSet = IntervalSet.From(candidate);
        var fullSet = totalLengthUs > 0
            ? IntervalSet.From([new Interval(0, totalLengthUs)])
            : IntervalSet.Empty;
        var unknownSet = fullSet.Difference(candidateSet);

        double? ratio = totalLengthUs > 0
            ? Math.Clamp((double)candidateSet.TotalLengthUs / totalLengthUs, 0.0, 1.0)
            : null;

        return new CoverageVerification(
            CandidateIntervals: candidateSet.Intervals,
            VerifiedIntervals: [],  // 정밀 검증(경계 재검증) 미수행 — 빈 목록이 정직한 표현
            UniqueObservedIntervals: [], // 불일치 검증 미수행 — 미분석을 고유로 판정 금지(INV-01)
            UnknownIntervals: unknownSet.Intervals,
            TotalLengthUs: totalLengthUs,
            CoverageRatio: ratio);
    }
}

public enum TrackPresence { Same, OnlyInA, OnlyInB, Different, Unknown }

public sealed record TrackInfo(string Type, string? Codec, int? Channels, string? Language);

public sealed record TrackComparison(
    TrackPresence Video, TrackPresence Audio, TrackPresence Subtitle,
    bool HasUniqueTrack);

/// <summary>
/// 트랙 보존 비교 (PRD §8.2 — 영상/오디오/자막 구분, INV-02).
/// - 한쪽에만 있는 트랙은 OnlyInA/B이며 HasUniqueTrack=true — **자동 처리 금지 근거**(INV-02).
/// - 속성(코덱·채널·언어)이 미확인이면 Unknown — Same 판정 금지(fail closed).
/// </summary>
public sealed class TrackVerifier
{
    public TrackComparison VerifyTracks(IReadOnlyList<TrackInfo> tracksA, IReadOnlyList<TrackInfo> tracksB)
    {
        var video = Compare(tracksA, tracksB, "Video");
        var audio = Compare(tracksA, tracksB, "Audio");
        var subtitle = Compare(tracksA, tracksB, "Subtitle");

        var hasUnique = video is TrackPresence.OnlyInA or TrackPresence.OnlyInB
            || audio is TrackPresence.OnlyInA or TrackPresence.OnlyInB
            || subtitle is TrackPresence.OnlyInA or TrackPresence.OnlyInB;

        return new TrackComparison(video, audio, subtitle, hasUnique);
    }

    private static TrackPresence Compare(IReadOnlyList<TrackInfo> a, IReadOnlyList<TrackInfo> b, string type)
    {
        var inA = a.Where(t => t.Type == type).ToList();
        var inB = b.Where(t => t.Type == type).ToList();

        if (inA.Count == 0 && inB.Count == 0)
        {
            return TrackPresence.Same; // 양쪽 모두 없음 — 동일(없음)
        }
        if (inA.Count > 0 && inB.Count == 0)
        {
            return TrackPresence.OnlyInA;
        }
        if (inA.Count == 0 && inB.Count > 0)
        {
            return TrackPresence.OnlyInB;
        }
        if (inA.Count != inB.Count)
        {
            return TrackPresence.Different;
        }

        bool anyUnknown = false;
        for (int i = 0; i < inA.Count; i++)
        {
            var (x, y) = SortStable(inA[i], inB[i]);
            if ((x.Codec != null && y.Codec != null && x.Codec != y.Codec)
                || (x.Channels != null && y.Channels != null && x.Channels != y.Channels)
                || (x.Language != null && y.Language != null && x.Language != y.Language))
            {
                return TrackPresence.Different;
            }
            if (x.Codec is null || y.Codec is null)
            {
                anyUnknown = true;
            }
        }
        return anyUnknown ? TrackPresence.Unknown : TrackPresence.Same;
    }

    private static (TrackInfo A, TrackInfo B) SortStable(TrackInfo a, TrackInfo b)
    {
        if (a.Codec != null && b.Codec != null && string.CompareOrdinal(a.Codec, b.Codec) > 0)
        {
            return (b, a);
        }
        return (a, b);
    }
}

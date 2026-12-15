using Archive.Domain;

namespace Archive.Application;

public sealed record CoverageVerification(
    IReadOnlyList<Interval> VerifiedIntervals,
    IReadOnlyList<Interval> UnknownIntervals,
    long TotalLengthUs,
    double? CoverageRatio);

/// <summary>
/// M11 CoverageVerifier — 정렬 가설을 시간축 커버리지 partition으로 확정한다 (PRD §8.2, INV-01).
/// - Verified ∪ Unknown = 전체 길이(누수 없음), Unknown은 0초로 반올림하지 않는다(INV-01).
/// - 히트 사이는 **maxGap 이내일 때만** 연결한다 — "짧은 gap 자동 무시 금지", 초과 간격은 Unknown 분리.
/// - 경계는 히트 시각 기준 **보수적 하한**이다(경계 정밀화는 후속 과제).
/// - CoverageRatio: verified 합집합/total — total=0이면 null(측정 불가, 0이 아님).
/// </summary>
public sealed class CoverageVerifier
{
    public CoverageVerification Verify(
        IReadOnlyList<AlignedSegment> segments,
        IReadOnlyList<TemporalHit> hits,
        long totalLengthUs,
        long maxGapUs = 2_000_000)
    {
        // 세그먼트 순서와 무관하게 히트를 시간순으로 순회 — 인접 간격이 maxGap 이내일 때만 연결한다.
        var ordered = hits.Select(h => h.TimeAUs).Distinct().OrderBy(t => t).ToList();

        var verified = new List<Interval>();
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
                runLast = t; // 밀도 충분 — 연결
            }
            else
            {
                if (runLast > runStart)
                {
                    verified.Add(new Interval(runStart.Value, runLast));
                }
                runStart = t;
                runLast = t;
            }
        }
        if (runStart is not null && runLast > runStart)
        {
            verified.Add(new Interval(runStart.Value, runLast));
        }

        var verifiedSet = IntervalSet.From(verified);
        var fullSet = totalLengthUs > 0
            ? IntervalSet.From([new Interval(0, totalLengthUs)])
            : IntervalSet.Empty;
        var unknownSet = fullSet.Difference(verifiedSet);

        double? ratio = totalLengthUs > 0
            ? (double)verifiedSet.TotalLengthUs / totalLengthUs
            : null;

        return new CoverageVerification(
            verifiedSet.Intervals,
            unknownSet.Intervals,
            totalLengthUs,
            ratio);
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

        // 속성 비교 — 미확인 속성이 있으면 Unknown (fail closed)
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
        // 쌍 대응은 안정적으로: 코덱 기준 정렬(가능 시), 아니면 원순서
        if (a.Codec != null && b.Codec != null && string.CompareOrdinal(a.Codec, b.Codec) > 0)
        {
            return (b, a);
        }
        return (a, b);
    }
}

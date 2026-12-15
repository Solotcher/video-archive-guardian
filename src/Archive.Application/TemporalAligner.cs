namespace Archive.Application;

public sealed record TemporalHit(long TimeAUs, long TimeBUs, int Hamming);

public sealed record AlignedSegment(
    long AStartUs, long AEndUs, long BStartUs, long BEndUs, long OffsetUs);

public sealed record AlignmentResult(
    IReadOnlyList<AlignedSegment> Segments,
    int InlierCount,
    int OutlierCount,
    double Scale);

/// <summary>
/// M10 TemporalMatcher — 프레임 매칭 히트에서 정렬 가설을 형성한다 (PRD §8.1).
/// - 오프셋 히스토그램 투표: 각 hit의 오프셋(tB−tA)이 가설 후보 → inlier(±tolerance) 수 기준 내림차순
/// - **다중 가설 유지**(PRD §6 L5): 큰 가설부터 탐욕 채택, minSegmentHits 미달 가설은 폐기(outlier)
///   → 편집·광고 삭제(split), 반복 모티프(repeat)가 별도 piecewise 세그먼트로 표현된다
/// - scale: 본 TASK는 a=1 고정(PRD 기본 a≈1). 속도 변형은 후보로만 취급하며 자동 보존 처리 대상이 아니다.
/// - 세그먼트는 **정렬 가설**이며 verified 판정은 T051(M11) 범위다. 전쌍 시간축 DP는 수행하지 않는다(§8.1).
/// </summary>
public sealed class TemporalAligner
{
    private readonly int _minSegmentHits;

    public TemporalAligner(int minSegmentHits = 5)
    {
        _minSegmentHits = minSegmentHits;
    }

    public AlignmentResult Align(IReadOnlyList<TemporalHit> hits, long toleranceUs = 500_000)
    {
        if (hits.Count == 0)
        {
            return new AlignmentResult([], 0, 0, 1.0);
        }

        // 오프셋 가설 → inlier 수 내림차순 (히스토그램 투표와 동치)
        var hypotheses = hits
            .Select(h => h.TimeBUs - h.TimeAUs)
            .Distinct()
            .Select(offset => (Offset: offset, Inliers: hits
                .Where(h => Math.Abs(h.TimeBUs - h.TimeAUs - offset) <= toleranceUs)
                .OrderBy(h => h.TimeAUs).ThenBy(h => h.TimeBUs)
                .ToList()))
            .OrderByDescending(x => x.Inliers.Count)
            .ToList();

        var segments = new List<AlignedSegment>();
        var used = new HashSet<TemporalHit>();
        int inliers = 0;

        foreach (var (offset, inlierList) in hypotheses)
        {
            var fresh = inlierList.Where(h => !used.Contains(h)).ToList();
            if (fresh.Count < _minSegmentHits)
            {
                continue; // 미달 가설 폐기 — 해당 히트는 outlier로 남는다 (PRD §10.1 히트 규칙)
            }
            foreach (var h in fresh)
            {
                used.Add(h);
            }
            inliers += fresh.Count;
            segments.AddRange(SplitPiecewise(fresh, toleranceUs));
        }

        segments = segments.OrderBy(s => s.AStartUs).ToList();
        return new AlignmentResult(segments, inliers, hits.Count - inliers, 1.0);
    }

    /// <summary>inlier 히트를 tA 순회하며 오프셋 변화(>tolerance) 지점에서 세그먼트 분리.</summary>
    private static List<AlignedSegment> SplitPiecewise(List<TemporalHit> ordered, long toleranceUs)
    {
        var segments = new List<AlignedSegment>();
        var current = new List<TemporalHit>();
        long currentOffset = 0;

        foreach (var hit in ordered)
        {
            var offset = hit.TimeBUs - hit.TimeAUs;
            if (current.Count > 0 && Math.Abs(offset - currentOffset) > toleranceUs)
            {
                segments.Add(MakeSegment(current));
                current = [];
            }
            if (current.Count == 0)
            {
                currentOffset = offset;
            }
            current.Add(hit);
        }
        if (current.Count > 0)
        {
            segments.Add(MakeSegment(current));
        }
        return segments;
    }

    private static AlignedSegment MakeSegment(List<TemporalHit> hits)
    {
        var first = hits[0];
        var last = hits[^1];
        var offset = last.TimeBUs - last.TimeAUs; // 세그먼트 내 히트는 tolerance 이내로 일관
        return new AlignedSegment(
            AStartUs: first.TimeAUs,
            AEndUs: last.TimeAUs,
            BStartUs: first.TimeBUs,
            BEndUs: last.TimeBUs,
            OffsetUs: offset);
    }
}

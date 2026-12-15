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

    /// <summary>
    /// P1-011 — 양자화 오프셋 히스토그램 정렬.
    /// 복잡도: 히스토그램 O(N), 가설별 inlier 재계산 O(K·N) (K = 평가 가설 수, 상한 maxHypotheses),
    /// 메모리 O(N). 이전 구조(O(D×N), D=서로 다른 오프셋 전체, 전체 inlier 목록 동시 생성)를 대체한다.
    /// 가설 랭킹은 히트 수 상위 bin만 평가하며, bin 대표 오프셋(중앙값) 주변 ±tolerance로 정확한
    /// inlier를 재계산한다 — bin은 랭킹 힌트일 뿐 최종 판정은 정확한 tolerance 비교다.
    /// </summary>
    public AlignmentResult Align(
        IReadOnlyList<TemporalHit> hits,
        long toleranceUs = 500_000,
        long maxHitGapUs = 60_000_000,
        int maxHypotheses = 64)
    {
        if (hits.Count == 0)
        {
            return new AlignmentResult([], 0, 0, 1.0);
        }

        // 양자화 오프셋 히스토그램 — O(N). bin 폭 = tolerance(같은 진짜 오프셋의 inlier는 인접 bin에 분포).
        var binWidth = Math.Max(1, toleranceUs);
        var histogram = new Dictionary<long, List<TemporalHit>>();
        foreach (var h in hits)
        {
            var bin = (long)Math.Floor((double)(h.TimeBUs - h.TimeAUs) / binWidth);
            if (!histogram.TryGetValue(bin, out var list))
            {
                histogram[bin] = list = [];
            }
            list.Add(h);
        }

        var segments = new List<AlignedSegment>();
        var used = new HashSet<TemporalHit>();
        int inliers = 0;

        // 히트 수 상위 bin만 가설로 평가한다(전체 목록 동시 생성 금지 — 감사 요구).
        var candidates = histogram.Values
            .Where(l => l.Count >= _minSegmentHits)
            .OrderByDescending(l => l.Count)
            .Take(maxHypotheses)
            .Select(l => l[l.Count / 2].TimeBUs - l[l.Count / 2].TimeAUs) // bin 대표 오프셋(중앙 히트)
            .ToList();

        foreach (var offset in candidates)
        {
            // 정확한 inlier 재계산 — 아직 미사용 히트만
            var inlierList = new List<TemporalHit>();
            foreach (var h in hits)
            {
                if (!used.Contains(h) && Math.Abs(h.TimeBUs - h.TimeAUs - offset) <= toleranceUs)
                {
                    inlierList.Add(h);
                }
            }

            // A/B 단조성 사전 필터: tB 역행 히트는 제외(outlier 유지 — 반복·충돌 방어)
            var filtered = new List<TemporalHit>();
            long lastB = long.MinValue;
            foreach (var h in inlierList.OrderBy(h => h.TimeAUs).ThenBy(h => h.TimeBUs))
            {
                if (h.TimeBUs < lastB)
                {
                    continue;
                }
                filtered.Add(h);
                lastB = h.TimeBUs;
            }
            if (filtered.Count < _minSegmentHits)
            {
                continue; // 필터 후 미달 — 히트를 소비하지 않는다(다른 가설 후보로 남는다)
            }

            foreach (var h in filtered)
            {
                used.Add(h);
            }
            inliers += filtered.Count;
            segments.AddRange(SplitPiecewise(filtered, toleranceUs, maxHitGapUs));
        }

        segments = segments.OrderBy(s => s.AStartUs).ToList();
        return new AlignmentResult(segments, inliers, hits.Count - inliers, 1.0);
    }

    /// <summary>
    /// inlier 히트를 tA 순회하며 (a) 오프셋 변화(&gt;tolerance), (b) tA 간격 &gt; maxHitGapUs 지점에서
    /// 세그먼트를 분리한다 — 멀리 떨어진 히트를 하나의 연속 구간으로 연결하는 오판을 방지한다(P1-011).
    /// </summary>
    private static List<AlignedSegment> SplitPiecewise(List<TemporalHit> ordered, long toleranceUs, long maxHitGapUs)
    {
        var segments = new List<AlignedSegment>();
        var current = new List<TemporalHit>();
        long currentOffset = 0;

        foreach (var hit in ordered)
        {
            var offset = hit.TimeBUs - hit.TimeAUs;
            var gapTooLarge = current.Count > 0
                && hit.TimeAUs - current[^1].TimeAUs > maxHitGapUs;
            if (current.Count > 0 && (Math.Abs(offset - currentOffset) > toleranceUs || gapTooLarge))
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

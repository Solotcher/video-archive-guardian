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

    /// <summary>
    /// P1-011 — 정렬 결과의 움직임 분류: 드리프트(재생속도 변형)·편집(piecewise)·상수.
    /// 드리프트 의심은 재생속도 변경 **후보**이며 자동 보존 판정 근거가 아니다(PRD §6 — 속도 변형 후보 취급).
    /// </summary>
    public static string ClassifyMotion(IReadOnlyList<AlignedSegment> segments, long toleranceUs)
    {
        if (segments.Count == 0)
        {
            return "none";
        }
        if (segments.Count == 1)
        {
            var s = segments[0];
            var startOff = s.BStartUs - s.AStartUs;
            var endOff = s.BEndUs - s.AEndUs;
            var span = Math.Max(1, s.AEndUs - s.AStartUs);
            // 세그먼트 내부에서 오프셋이 허용 이상 선형 변화 → 드리프트 신호(분할 전 원본 관측 기준이므로 보수 판정)
            return Math.Abs(endOff - startOff) > toleranceUs
                && Math.Abs(endOff - startOff) / (double)span > 0.01
                ? "drift-suspected" : "constant";
        }

        // 다중 세그먼트: 세그먼트 간 간격이 작고 오프셋이 단조 변화하면 드리프트,
        // 큰 간격(편집 지점)이 있으면 piecewise(편집·삭제).
        var ordered = segments.OrderBy(s => s.AStartUs).ToList();
        var offsets = ordered.Select(s => s.BStartUs - s.AStartUs).ToList();
        var hasLargeGap = false;
        var monotonic = true;
        for (int i = 1; i < ordered.Count; i++)
        {
            var gap = ordered[i].AStartUs - ordered[i - 1].AEndUs;
            if (gap > toleranceUs * 4)
            {
                hasLargeGap = true;
            }
            var delta = offsets[i] - offsets[i - 1];
            if (Math.Abs(delta) > toleranceUs && Math.Sign(delta) != Math.Sign(offsets[1] - offsets[0]))
            {
                monotonic = false;
            }
        }
        var allSameDirection = offsets.Zip(offsets.Skip(1), (a, b) => Math.Sign(b - a)).Distinct().Count() <= 1
            && offsets.Select(Math.Abs).Distinct().Count() > 1;
        if (!hasLargeGap && allSameDirection && monotonic)
        {
            return "drift-suspected"; // 재생속도 변형 후보 — 검증 필요, 자동 보존 근거 아님
        }
        return "piecewise";
    }
}

namespace Archive.Domain;

/// <summary>
/// 정렬·병합된 구간 집합. 검증된(known) 구간만 담으며, "전체 범위 - 이 집합"으로
/// 미확인(Unknown) 구간을 계산한다. Unknown을 0초로 반올림하지 않는 INV-01의 데이터 기반이다.
/// </summary>
public sealed class IntervalSet
{
    private readonly List<Interval> _intervals;

    private IntervalSet(List<Interval> merged)
    {
        _intervals = merged;
    }

    public static IntervalSet Empty { get; } = new([]);

    public IReadOnlyList<Interval> Intervals => _intervals;

    public long TotalLengthUs => _intervals.Sum(i => i.LengthUs);

    /// <summary>겹치거나 맞닿는 구간을 병합해 정렬된 집합을 만든다.</summary>
    public static IntervalSet From(IEnumerable<Interval> intervals)
    {
        var merged = new List<Interval>();
        foreach (var current in intervals.OrderBy(i => i.StartUs).ThenBy(i => i.EndUs))
        {
            if (merged.Count > 0 && merged[^1].MergedWith(current) is { } last)
            {
                merged[^1] = last;
            }
            else
            {
                merged.Add(current);
            }
        }
        return new IntervalSet(merged);
    }

    public IntervalSet Union(IntervalSet other) => From(_intervals.Concat(other._intervals));

    /// <summary>이 집합에서 other가 덮는 부분을 제거한다 (차집합).</summary>
    public IntervalSet Difference(IntervalSet other)
    {
        var result = new List<Interval>();
        foreach (var a in _intervals)
        {
            var remaining = new List<Interval> { a };
            foreach (var b in other._intervals)
            {
                var next = new List<Interval>();
                foreach (var piece in remaining)
                {
                    if (!piece.Overlaps(b) && !(b.StartUs <= piece.StartUs && piece.EndUs <= b.EndUs))
                    {
                        next.Add(piece);
                        continue;
                    }
                    if (piece.StartUs < b.StartUs)
                    {
                        next.Add(new Interval(piece.StartUs, Math.Min(piece.EndUs, b.StartUs)));
                    }
                    if (b.EndUs < piece.EndUs)
                    {
                        next.Add(new Interval(Math.Max(piece.StartUs, b.EndUs), piece.EndUs));
                    }
                }
                remaining = next;
            }
            result.AddRange(remaining);
        }
        return From(result);
    }

    /// <summary>
    /// 이 집합이 total 범위에서 차지하는 비율 (0.0~1.0). total이 빈 범위면 null —
    /// 0이 아니라 "측정 불가"를 표현해 INV-01의 unknown-as-zero를 방지한다.
    /// </summary>
    public double? CoverageRatioWithin(Interval total)
    {
        if (total.IsEmpty)
        {
            return null;
        }
        long clipped = 0;
        foreach (var i in _intervals)
        {
            var start = Math.Max(i.StartUs, total.StartUs);
            var end = Math.Min(i.EndUs, total.EndUs);
            if (start < end)
            {
                clipped += end - start;
            }
        }
        return (double)clipped / total.LengthUs;
    }
}

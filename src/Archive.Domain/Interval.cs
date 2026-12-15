namespace Archive.Domain;

/// <summary>
/// 반열림 시간 구간 [StartUs, EndUs). 모든 경계는 정수 microseconds (PRD §12.1).
/// 빈 구간(StartUs == EndUs)은 허용하되, 역전(StartUs &gt; EndUs)은 금지한다.
/// </summary>
public readonly record struct Interval
{
    /// <summary>시작 경계 (microseconds, 포함).</summary>
    public long StartUs { get; }

    /// <summary>끝 경계 (microseconds, 제외).</summary>
    public long EndUs { get; }

    public Interval(long StartUs, long EndUs)
    {
        if (StartUs > EndUs)
        {
            throw new ArgumentException($"구간 역전 금지: start({StartUs}) > end({EndUs}).");
        }
        this.StartUs = StartUs;
        this.EndUs = EndUs;
    }

    /// <summary>구간 길이 (microseconds). 빈 구간은 0.</summary>
    public long LengthUs => EndUs - StartUs;

    public bool IsEmpty => StartUs == EndUs;

    /// <summary>두 구간이 양의 길이로 겹치는지 (경계만 맞닿는 것은 겹침 아님).</summary>
    public bool Overlaps(Interval other) => StartUs < other.EndUs && other.StartUs < EndUs;

    /// <summary>다른 구간을 완전히 포함하는지 (빈 구간 포함 시 start &lt;= 조건으로 처리).</summary>
    public bool Contains(Interval other) => StartUs <= other.StartUs && other.EndUs <= EndUs;

    /// <summary>겹치거나 맞닿으면 병합된 구간을, 아니면 null을 반환.</summary>
    public Interval? MergedWith(Interval other)
    {
        if (!Overlaps(other) && !Touches(other))
        {
            return null;
        }
        return new Interval(Math.Min(StartUs, other.StartUs), Math.Max(EndUs, other.EndUs));
    }

    private bool Touches(Interval other) => StartUs == other.EndUs || EndUs == other.StartUs;
}

using Archive.Storage;

namespace Archive.Application;

/// <summary>
/// 정렬 세그먼트 공용 조회기 — Stage 11(경계 검증)·P1-015(품질 측정 구간)가 동일 근거를 사용한다.
/// 구간과 겹치는 match_spans 세그먼트의 X축 교집합 범위와 오프셋(Y시각 − X시각)을 제공한다.
/// </summary>
internal static class SpanSegments
{
    /// <summary>구간 [startUs, endUs](X축)와 겹치는 세그먼트 교집합 목록 — 겹침 내림차순(결정적).</summary>
    public static List<(long CsX, long CeX, long Off)> Overlapping(Database db, string x, string y, long startUs, long endUs)
    {
        var segments = new List<(long CsX, long CeX, long Off, long Overlap)>();
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT version_a, version_b, a_start_us, a_end_us, b_start_us, b_end_us
            FROM match_spans
            WHERE (version_a = $x AND version_b = $y) OR (version_a = $y AND version_b = $x);
            """;
        cmd.Parameters.AddWithValue("$x", x);
        cmd.Parameters.AddWithValue("$y", y);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var a = r.GetString(0);
            var aStart = r.GetInt64(2);
            var aEnd = r.GetInt64(3);
            var bStart = r.GetInt64(4);
            var bEnd = r.GetInt64(5);
            var off = a == x ? bStart - aStart : aStart - bStart;
            var (sx0, sx1) = a == x ? (aStart, aEnd) : (bStart, bEnd);
            var cs = Math.Max(startUs, sx0);
            var ce = Math.Min(endUs, sx1);
            if (ce > cs)
            {
                segments.Add((cs, ce, off, ce - cs));
            }
        }
        return segments
            .OrderByDescending(s => s.Overlap).ThenBy(s => s.CsX).ThenBy(s => s.Off)
            .Select(s => (s.CsX, s.CeX, s.Off))
            .ToList();
    }
}

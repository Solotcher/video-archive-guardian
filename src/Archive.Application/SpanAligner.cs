using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

/// <summary>
/// P1-013 Stage 9 — 합치(CROSS_VERIFIED) 후보 쌍의 시간축 정렬(next3.md §7).
/// 프레임 해시 근사 매칭으로 TemporalHit을 만들고 TemporalAligner(P1-011 히스토그램 투표)로
/// 오프셋 가설을 형성해 match_spans에 기록한다. 세그먼트는 **정렬 가설**이며 verified 구간
/// 승격은 Stage 10~11 범위다. 상충(CROSS_CONFLICT — REVIEW/HOLD)·불명 쌍은 정렬하지 않는다.
/// next4 N4-03 — CROSS_INCONCLUSIVE 확장을 실측 시도했으나 **되돌림**: 무관 정적 화면 쌍의
/// VERIFIED 오염(해소)과 별개로 기존 정답 쌍의 경계 오차 악화 2건(5.9s·5.0s)이 재현되어
/// Stage 8/9 설계 변경(piecewise 정렬·partial match 상태)이 선행되어야 한다(CP-060·CP-061).
/// shortcut: 프레임 근사 매칭이 O(N·M) — 10만+ 프레임 실측은 상위 스캐널 확장 시 보강(AUDIT-003).
/// </summary>
public sealed class SpanAligner
{
    private readonly Database _db;
    private readonly int _threshold;
    private readonly double _framesPerSecond;

    public SpanAligner(Database db, int threshold = 24, double framesPerSecond = 1.0)
    {
        _db = db;
        _threshold = threshold;
        _framesPerSecond = framesPerSecond;
    }

    /// <summary>합치 쌍을 정렬해 match_spans에 기록한다(쌍당 교체 — 멱등). 기록한 세그먼트 수 반환.</summary>
    public int Align(CancellationToken ct = default)
    {
        var framesByVersion = FrameHashStore.LoadCurrent(_db, _framesPerSecond);
        var aligner = new TemporalAligner();
        var recorded = 0;

        foreach (var (a, b, flags) in AlignedPairs())
        {
            ct.ThrowIfCancellationRequested();
            if (!framesByVersion.TryGetValue(a, out var fa) || !framesByVersion.TryGetValue(b, out var fb))
            {
                continue; // 프레임 지문 없음 — 정렬 불가(후보 상태 유지)
            }
            var hits = VisualHitMatcher.BuildHits(fa, fb, _threshold, _framesPerSecond);
            var result = aligner.Align(hits);
            recorded += ReplaceSpans(a, b, result.Segments, flags);
        }
        return recorded;
    }

    /// <summary>현재 버전 간 정렬 대상 쌍 — CROSS_VERIFIED와 오디오 Uncertain(CROSS_INCONCLUSIVE,
    /// 오디오 Unknown 표기) 쌍. CROSS_CONFLICT(상충)는 제외한다(next3 §342 — INV-05 과거 버전 제외).</summary>
    private List<(string A, string B, string Flags)> AlignedPairs()
    {
        var pairs = new List<(string, string, string)>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT e.version_a, e.version_b
            FROM candidate_edges e
            JOIN files fa ON fa.current_version = e.version_a
            JOIN files fb ON fb.current_version = e.version_b
            WHERE e.state = 'CROSS_VERIFIED'
            ORDER BY e.edge_id;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            pairs.Add((r.GetString(0), r.GetString(1), "visual-lsh"));
        }
        return pairs;
    }

    /// <summary>쌍의 기존 세그먼트를 교체한다 — 재실행 멱등. 트랜잭션으로 원자화.</summary>
    private int ReplaceSpans(string a, string b, IReadOnlyList<AlignedSegment> segments, string flags)
    {
        using var tx = _db.Connection.BeginTransaction();
        using (var del = _db.Connection.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM match_spans WHERE version_a = $a AND version_b = $b;";
            del.Parameters.AddWithValue("$a", a);
            del.Parameters.AddWithValue("$b", b);
            del.ExecuteNonQuery();
        }
        foreach (var s in segments)
        {
            using var ins = _db.Connection.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO match_spans(version_a, version_b, a_start_us, a_end_us, b_start_us, b_end_us, offset_us, scale, confidence_flags, evidence_ref, verify_version)
                VALUES ($a, $b, $as, $ae, $bs, $be, $off, 1.0, $flags, 'pHash@1fps', 'stage9-v1');
                """;
            ins.Parameters.AddWithValue("$a", a);
            ins.Parameters.AddWithValue("$b", b);
            ins.Parameters.AddWithValue("$as", s.AStartUs);
            ins.Parameters.AddWithValue("$ae", s.AEndUs);
            ins.Parameters.AddWithValue("$bs", s.BStartUs);
            ins.Parameters.AddWithValue("$be", s.BEndUs);
            ins.Parameters.AddWithValue("$off", s.OffsetUs);
            ins.Parameters.AddWithValue("$flags", flags);
            ins.ExecuteNonQuery();
        }
        tx.Commit();
        return segments.Count;
    }
}

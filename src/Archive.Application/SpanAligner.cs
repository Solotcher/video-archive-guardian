using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

/// <summary>
/// P1-013 Stage 9 — 합치(CROSS_VERIFIED) 후보 쌍의 시간축 정렬(next3.md §7).
/// 프레임 해시 근사 매칭으로 TemporalHit을 만들고 TemporalAligner(P1-011 히스토그램 투표)로
/// 오프셋 가설을 형성해 match_spans에 기록한다. 세그먼트는 **정렬 가설**이며 verified 구간
/// 승격은 Stage 10~11 범위다. 상충(CROSS_CONFLICT — REVIEW/HOLD)·불명 쌍은 정렬하지 않는다.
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

        foreach (var (a, b) in VerifiedPairs())
        {
            ct.ThrowIfCancellationRequested();
            if (!framesByVersion.TryGetValue(a, out var fa) || !framesByVersion.TryGetValue(b, out var fb))
            {
                continue; // 프레임 지문 없음 — 정렬 불가(후보 상태 유지)
            }
            var hits = BuildHits(fa, fb);
            var result = aligner.Align(hits);
            recorded += ReplaceSpans(a, b, result.Segments);
        }
        return recorded;
    }

    /// <summary>프레임 근사 매칭 — 해밍 ≤ threshold 쌍을 히트로 변환(프레임 index × 1/fps → µs).</summary>
    private List<TemporalHit> BuildHits(List<(int FrameIndex, ulong Hash)> fa, List<(int FrameIndex, ulong Hash)> fb)
    {
        var hits = new List<TemporalHit>();
        foreach (var (indexA, hashA) in fa)
        {
            foreach (var (indexB, hashB) in fb)
            {
                var hamming = VisualFingerprinter.Hamming(hashA, hashB);
                if (hamming <= _threshold)
                {
                    hits.Add(new TemporalHit(ToUs(indexA), ToUs(indexB), hamming));
                }
            }
        }
        return hits;
    }

    private long ToUs(int frameIndex) => (long)Math.Round(frameIndex * 1_000_000 / _framesPerSecond);

    /// <summary>현재 버전 간 CROSS_VERIFIED 쌍만 대상(INV-05 — 과거 버전 제외).</summary>
    private List<(string A, string B)> VerifiedPairs()
    {
        var pairs = new List<(string, string)>();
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
            pairs.Add((r.GetString(0), r.GetString(1)));
        }
        return pairs;
    }

    /// <summary>쌍의 기존 세그먼트를 교체한다 — 재실행 멱등. 트랜잭션으로 원자화.</summary>
    private int ReplaceSpans(string a, string b, IReadOnlyList<AlignedSegment> segments)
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
                VALUES ($a, $b, $as, $ae, $bs, $be, $off, 1.0, 'visual-lsh', 'pHash@1fps', 'stage9-v1');
                """;
            ins.Parameters.AddWithValue("$a", a);
            ins.Parameters.AddWithValue("$b", b);
            ins.Parameters.AddWithValue("$as", s.AStartUs);
            ins.Parameters.AddWithValue("$ae", s.AEndUs);
            ins.Parameters.AddWithValue("$bs", s.BStartUs);
            ins.Parameters.AddWithValue("$be", s.BEndUs);
            ins.Parameters.AddWithValue("$off", s.OffsetUs);
            ins.ExecuteNonQuery();
        }
        tx.Commit();
        return segments.Count;
    }
}

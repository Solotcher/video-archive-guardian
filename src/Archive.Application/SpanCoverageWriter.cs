using Archive.Domain;
using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

/// <summary>
/// P1-013 Stage 10 — 부분 중복 구간 산출(next3.md §7).
/// match_spans(Stage 9 정렬 가설)에 실제 길이 근거(media_streams.end_us)와 프레임 히트를 결합해
/// CoverageVerifier(AUD-006)로 후보 구간을 산출하고 coverage에 기록한다(version A·B 양쪽).
/// - GA-006 fail closed: 길이 근거 없는 쌍·실제 길이를 벗어나는 세그먼트는 기록하지 않고 건너뛴다.
/// - 후보 구간은 경계 미정밀(CANDIDATE)이며 Verified 승격은 Stage 11(경계 정밀 분석)이다.
/// - 쌍 단위 교체(멱등) — evidence_set_id로 쌍의 기록만 교체하고 다른 쌍의 기록은 보존한다.
/// </summary>
public sealed class SpanCoverageWriter
{
    public const string Scope = "partial-duplicate";
    public const string CandidateStatus = "CANDIDATE";

    private readonly Database _db;
    private readonly int _threshold;
    private readonly double _framesPerSecond;

    public SpanCoverageWriter(Database db, int threshold = 24, double framesPerSecond = 1.0)
    {
        _db = db;
        _threshold = threshold;
        _framesPerSecond = framesPerSecond;
    }

    /// <summary>합치 쌍의 후보 구간을 기록한다(쌍당 교체 — 멱등). 기록한 coverage 행 수 반환.</summary>
    public int Write(CancellationToken ct = default)
    {
        var framesByVersion = FrameHashStore.LoadCurrent(_db, _framesPerSecond);
        var verifier = new CoverageVerifier();
        var written = 0;

        foreach (var (a, b, segments) in AlignedPairs())
        {
            ct.ThrowIfCancellationRequested();
            if (!framesByVersion.TryGetValue(a, out var fa) || !framesByVersion.TryGetValue(b, out var fb))
            {
                continue; // 프레임 지문 없음 — 커버리지 산출 불가
            }
            var durationA = MediaMetadataStore.EndUs(_db, a, "video");
            var durationB = MediaMetadataStore.EndUs(_db, b, "video");
            if (durationA is null || durationB is null)
            {
                continue; // GA-006 — 실제 길이 근거 없이 기록 금지
            }

            var hits = VisualHitMatcher.BuildHits(fa, fb, _threshold, _framesPerSecond);
            written += TryWriteSide(a, b, segments, hits, durationA.Value, durationB.Value, verifier);
            written += TryWriteSide(b, a, Mirror(segments), MirrorHits(hits), durationB.Value, durationA.Value, verifier);
        }
        return written;
    }

    /// <summary>한쪽 버전 기준 산출 — 검증 실패(GA-006)는 해당 쌍 건너뜀(예외 전파 금지, fail closed).</summary>
    private int TryWriteSide(
        string versionId, string otherId,
        IReadOnlyList<AlignedSegment> segments, List<TemporalHit> hits,
        long totalLengthUs, long durationOtherUs, CoverageVerifier verifier)
    {
        CoverageVerification verification;
        try
        {
            verification = verifier.Verify(segments, hits, totalLengthUs, durationOtherUs);
        }
        catch (InvalidOperationException)
        {
            return 0; // 세그먼트가 실제 길이·대응 검증을 벗어남 — 무효 증거, 기록 금지
        }

        var pairKey = string.CompareOrdinal(versionId, otherId) <= 0 ? $"{versionId}|{otherId}" : $"{otherId}|{versionId}";
        using (var tx = _db.Connection.BeginTransaction())
        {
            using (var del = _db.Connection.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = """
                    DELETE FROM coverage
                    WHERE version_id = $v AND comparison_scope = $s AND evidence_set_id = $e;
                    """;
                del.Parameters.AddWithValue("$v", versionId);
                del.Parameters.AddWithValue("$s", Scope);
                del.Parameters.AddWithValue("$e", pairKey);
                del.ExecuteNonQuery();
            }
            var rows = 0;
            foreach (var interval in verification.CandidateIntervals)
            {
                using var ins = _db.Connection.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO coverage(version_id, comparison_scope, start_us, end_us, status, evidence_set_id, policy_version)
                    VALUES ($v, $s, $st, $en, $status, $e, 'stage10-v1');
                    """;
                ins.Parameters.AddWithValue("$v", versionId);
                ins.Parameters.AddWithValue("$s", Scope);
                ins.Parameters.AddWithValue("$st", interval.StartUs);
                ins.Parameters.AddWithValue("$en", interval.EndUs);
                ins.Parameters.AddWithValue("$status", CandidateStatus);
                ins.Parameters.AddWithValue("$e", pairKey);
                rows += ins.ExecuteNonQuery();
            }
            tx.Commit();
            return rows;
        }
    }

    private static List<AlignedSegment> Mirror(IReadOnlyList<AlignedSegment> segments) =>
        segments.Select(s => new AlignedSegment(s.BStartUs, s.BEndUs, s.AStartUs, s.AEndUs, -s.OffsetUs)).ToList();

    private static List<TemporalHit> MirrorHits(List<TemporalHit> hits) =>
        hits.Select(h => new TemporalHit(h.TimeBUs, h.TimeAUs, h.Hamming)).ToList();

    /// <summary>현재 버전 간 match_spans 그룹(INV-05 — 과거 버전 제외).</summary>
    private List<(string A, string B, List<AlignedSegment> Segments)> AlignedPairs()
    {
        var byPair = new Dictionary<(string, string), List<AlignedSegment>>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT ms.version_a, ms.version_b, ms.a_start_us, ms.a_end_us, ms.b_start_us, ms.b_end_us, ms.offset_us
            FROM match_spans ms
            JOIN files fa ON fa.current_version = ms.version_a
            JOIN files fb ON fb.current_version = ms.version_b
            ORDER BY ms.version_a, ms.version_b, ms.a_start_us;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var key = (r.GetString(0), r.GetString(1));
            if (!byPair.TryGetValue(key, out var list))
            {
                byPair[key] = list = [];
            }
            list.Add(new AlignedSegment(r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6)));
        }
        return byPair.Select(kv => (kv.Key.Item1, kv.Key.Item2, kv.Value)).ToList();
    }
}

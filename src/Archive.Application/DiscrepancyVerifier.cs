using System.Globalization;
using System.Text.Json;
using Archive.Domain;
using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

/// <summary>N4-03 실행 결과 — 조사한 쌍 수·고유로 관측된 창 수·Unknown 유지 창 수.</summary>
public sealed record DiscrepancyReport(int PairsExamined, int UniqueWindows, int KeptUnknown);

/// <summary>
/// next4 N4-03 — UniqueObserved 정밀 불일치 검증(Stage 11 이후 bounded 검증 단계).
/// match_spans 공백(선행·중간·후행 구간)을 1초 창 단위로 dense(10fps) 관측해 **실제 불일치가
/// 관측된 창만** coverage(status=UNIQUE_OBSERVED)로 기록한다.
/// - UniqueObserved는 비교 대상(버전·방향)·조사 구간 한정 증거다 — 전체 아카이브 유일성이 아니다.
///   검색 미발견은 증거가 아니다.
/// - 대응 시각이 상대 버전 범위 밖이면 COUNTERPART_OUT_OF_RANGE 사유로 인정한다(상대 길이·오프셋
///   가설은 VERIFIED 구간으로 검증된 값).
/// - 창별 혼합 결과(일부 매칭)는 Unknown 유지 — 관측 범위를 넘어 채우지 않는다.
/// - 근거(알고리즘·조사 구간·상대 버전·모달리티·사유)는 quality 테이블에 기록한다.
/// - 쌍당 교체(멱등) — 재실행 시 기존 n403-v1 증거를 교체한다.
/// </summary>
public sealed class DiscrepancyVerifier
{
    public const string Status = "UNIQUE_OBSERVED";
    public const string MetricVersion = "n403-v1";
    private const double ProbeFps = 10.0;
    private const long ProbeWindowUs = 1_000_000;
    private const long MaxProbedGapUs = 60_000_000; // bounded — 초과분은 Unknown 유지
    private const long MinGapUs = 1_000_000;        // 프루브 창 미달 공백은 Unknown 유지
    private const double UniqueMismatchRatio = 0.2; // 창 내 매칭 ≤20% → 불일치 확정

    private readonly Database _db;
    private readonly MediaWorker _worker;
    private readonly int _threshold;

    public DiscrepancyVerifier(Database db, MediaWorker? worker = null, int threshold = 24)
    {
        _db = db;
        _worker = worker ?? new MediaWorker();
        _threshold = threshold;
    }

    public DiscrepancyReport Run(CancellationToken ct = default)
    {
        int pairs = 0, uniqueWindows = 0, keptUnknown = 0;
        foreach (var (a, b) in CrossVerifiedPairs())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var (windows, unknown) = VerifyPair(a, b, ct);
                pairs++;
                uniqueWindows += windows;
                keptUnknown += unknown;
            }
            catch (Exception ex) when (ex is MediaToolException or IOException or InvalidOperationException
                or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                keptUnknown++; // 검증 실패 — Unknown 유지(fail closed)
            }
        }
        return new DiscrepancyReport(pairs, uniqueWindows, keptUnknown);
    }

    private (int UniqueWindows, int KeptUnknown) VerifyPair(string a, string b, CancellationToken ct)
    {
        var durA = MediaMetadataStore.EndUs(_db, a, "video");
        var durB = MediaMetadataStore.EndUs(_db, b, "video");
        var pathA = PathOf(a);
        var pathB = PathOf(b);
        if (durA is null || durB is null || pathA is null || pathB is null)
        {
            return (0, 1); // 근거 없음 — Unknown 유지
        }

        var spans = LoadSpans(a, b); // A축 [(A시작, A끝, B시작, B끝, off=bTime-aTime)]
        if (spans.Count == 0)
        {
            return (0, 1); // 정렬 가설 없음 — 불일치 관측 불가(Unknown)
        }

        var uniqueRegions = new List<(long Start, long End, string Reason)>();
        int kept = 0;
        var spanLookup = spans.Select(s => (s.AStart, s.AEnd, s.Off)).ToList();

        // A축 공백 검증 — 공백은 **검증된 커버리지(VERIFIED+CANDIDATE) 기준**(Stage 11이 spans보다
        // 넓게 승격할 수 있으므로 spans 기준 계산은 VERIFIED와 겹친다 — AUDIT 실측).
        var verifiedA = LoadIntervals(a, "VERIFIED");
        var candidateA = LoadIntervals(a, "CANDIDATE");
        foreach (var gap in GapsOf(coveredIntervals(verifiedA, candidateA), durA.Value))
        {
            var off = OffsetForGap(spanLookup, gap);
            var (regions, unknown) = ProbeGap(pathA, pathB, gap, off, durA.Value, durB.Value, ct);
            uniqueRegions.AddRange(regions);
            kept += unknown;
        }

        // B축 공백 검증 — 오프셋 반전(off' = -off), X=B 축, 공백은 커버리지 기준
        var verifiedB = LoadIntervals(b, "VERIFIED");
        var candidateB = LoadIntervals(b, "CANDIDATE");
        var spanLookupB = spans.Select(s => (s.BStart, s.BEnd, -s.Off)).ToList();
        var bRegions = new List<(long Start, long End, string Reason)>();
        foreach (var gap in GapsOf(coveredIntervals(verifiedB, candidateB), durB.Value))
        {
            var off = OffsetForGap(spanLookupB, gap);
            var (regions, unknown) = ProbeGap(pathB, pathA, gap, off, durB.Value, durA.Value, ct);
            bRegions.AddRange(regions);
            kept += unknown;
        }

        ReplaceEvidence(a, b, "A", uniqueRegions);
        ReplaceEvidence(b, a, "B", bRegions);
        return (uniqueRegions.Count + bRegions.Count, kept);
    }

    /// <summary>검증된 커버리지(VERIFIED+CANDIDATE) 합집합 구간 — 공백 계산 기준.</summary>
    private List<(long Start, long End)> coveredIntervals(List<Interval> verified, List<Interval> candidate) =>
        IntervalSet.From(verified.Concat(candidate)).Intervals.Select(i => (i.StartUs, i.EndUs)).ToList();

    private List<Interval> LoadIntervals(string versionId, string status)
    {
        var intervals = new List<Interval>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT c.start_us, c.end_us FROM coverage c
            JOIN files f ON f.current_version = c.version_id
            WHERE c.version_id = $v AND c.comparison_scope = $s AND c.status = $st;
            """;
        cmd.Parameters.AddWithValue("$v", versionId);
        cmd.Parameters.AddWithValue("$s", SpanCoverageWriter.Scope);
        cmd.Parameters.AddWithValue("$st", status);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var s = Math.Max(0, r.GetInt64(0));
            var e = Math.Min(r.GetInt64(1), r.GetInt64(1));
            if (e > s)
            {
                intervals.Add(new Interval(s, e));
            }
        }
        return intervals;
    }

    /// <summary>공백 구간을 1초 창으로 관측한다 — 불일치 확정 창을 병합해 (구간, 사유) 목록과 Unknown 유지 창 수를 반환.</summary>
    private (List<(long Start, long End, string Reason)> Regions, int KeptUnknown) ProbeGap(
        string pathX, string pathY, (long Start, long End) gap, long off, long durX, long durY, CancellationToken ct)
    {
        var regions = new List<(long, long, string)>();
        var gapLen = gap.End - gap.Start;
        if (gapLen < MinGapUs)
        {
            return (regions, 1); // 프루브 창 미달 — Unknown 유지
        }
        var probed = Math.Min(gapLen, MaxProbedGapUs);
        var windowCount = (int)(probed / ProbeWindowUs);
        if (windowCount == 0)
        {
            return (regions, 1);
        }
        int keptUnknown = 0;

        // X 전체 구간 1회 dense 추출 — 창별 매칭 수는 히트 시각으로 집계
        var (hits, decodeError) = BoundaryProber.MatchedTimesUs(_worker, pathX, pathY,
            xStartUs: gap.Start, yStartUs: gap.Start + off, durationUs: probed,
            framesPerSecond: ProbeFps, threshold: _threshold, ct);
        if (decodeError)
        {
            return (regions, windowCount); // 디코딩 오류 — Unknown 유지
        }

        var uniqueWindows = new List<(long Start, long End)>();
        for (int w = 0; w < windowCount; w++)
        {
            var ws = gap.Start + w * ProbeWindowUs;
            var we = Math.Min(ws + ProbeWindowUs, gap.Start + probed);
            var matched = hits.Count(h => h >= ws && h < we);
            var expected = Math.Max(1, (int)Math.Round((we - ws) / 1_000_000.0 * ProbeFps));
            if (matched <= expected * UniqueMismatchRatio)
            {
                uniqueWindows.Add((ws, we));
            }
            else
            {
                keptUnknown++; // 일부 매칭 — Unknown 유지(창을 넘어 판정하지 않는다)
            }
        }
        if (probed < gapLen)
        {
            keptUnknown += (int)((gapLen - probed) / 1_000_000.0); // 상한 초과분 — Unknown 유지
        }

        // 연속 불일치 창 병합 → 구간(사유: B 대응이 전체 범위 밖이면 OUT_OF_RANGE, 아니면 PROBE_MISMATCH)
        foreach (var run in MergeRuns(uniqueWindows))
        {
            var reason = Categorize(run, off, durX, durY);
            regions.Add((run.Start, run.End, reason));
        }
        return (regions, keptUnknown);
    }

    private static string Categorize((long Start, long End) run, long off, long durX, long durY)
    {
        // B 대응 구간이 상대 버전 범위와 전혀 겹치지 않으면 범위 밖 사유
        var bStart = run.Start + off;
        var bEnd = run.End + off;
        return (bEnd <= 0 || bStart >= durY) ? "COUNTERPART_OUT_OF_RANGE" : "PROBE_MISMATCH";
    }

    private static List<(long Start, long End)> MergeRuns(List<(long Start, long End)> windows)
    {
        var merged = new List<(long Start, long End)>();
        foreach (var w in windows.OrderBy(x => x.Start))
        {
            if (merged.Count > 0 && w.Start <= merged[^1].End)
            {
                merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, w.End));
            }
            else
            {
                merged.Add(w);
            }
        }
        return merged;
    }

    private static List<(long Start, long End)> GapsOf(List<(long Start, long End)> intervals, long duration)
    {
        var ordered = intervals.OrderBy(s => s.Start).ToList();
        var gaps = new List<(long, long)>();
        long cursor = 0;
        foreach (var s in ordered)
        {
            if (s.Start > cursor)
            {
                gaps.Add((cursor, s.Start));
            }
            cursor = Math.Max(cursor, s.End);
        }
        if (cursor < duration)
        {
            gaps.Add((cursor, duration));
        }
        return gaps.Where(g => g.Item2 > g.Item1).Select(g => (g.Item1, g.Item2)).ToList();
    }

    /// <summary>공백의 오프셋 — 인접 선행 세그먼트의 오프셋(자연 연속 가설).</summary>
    private static long OffsetForGap(List<(long Start, long End, long Off)> spans, (long Start, long End) gap)
    {
        var previous = spans.Where(s => s.End <= gap.Start).OrderByDescending(s => s.End).FirstOrDefault();
        var next = spans.Where(s => s.Start >= gap.End).OrderBy(s => s.Start).FirstOrDefault();
        if (previous != default)
        {
            return previous.Off;
        }
        if (next != default)
        {
            return next.Off;
        }
        return spans[0].Off;
    }

    private List<(long AStart, long AEnd, long BStart, long BEnd, long Off)> LoadSpans(string a, string b)
    {
        var spans = new List<(long, long, long, long, long)>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT version_a, a_start_us, a_end_us, b_start_us, b_end_us
            FROM match_spans
            WHERE (version_a = $a AND version_b = $b) OR (version_a = $b AND version_b = $a);
            """;
        cmd.Parameters.AddWithValue("$a", a);
        cmd.Parameters.AddWithValue("$b", b);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var isA = r.GetString(0) == a;
            var aStart = isA ? r.GetInt64(1) : r.GetInt64(3);
            var aEnd = isA ? r.GetInt64(2) : r.GetInt64(4);
            var bStart = isA ? r.GetInt64(3) : r.GetInt64(1);
            var bEnd = isA ? r.GetInt64(4) : r.GetInt64(2);
            spans.Add((aStart, aEnd, bStart, bEnd, bStart - aStart));
        }
        return spans;
    }

    /// <summary>고유 증거를 소유 버전에만 기록한다(A축 관측 → A 버전, B축 관측 → B 버전) — 방향별 증거(next4 §87).</summary>
    private void ReplaceEvidence(string owner, string relative, string side,
        List<(long Start, long End, string Reason)> regions)
    {
        var pairKey = string.CompareOrdinal(owner, relative) <= 0 ? $"{owner}|{relative}" : $"{relative}|{owner}";
        using var tx = _db.Connection.BeginTransaction();
        using (var del = _db.Connection.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = """
                DELETE FROM coverage WHERE version_id = $v AND comparison_scope = $s
                  AND status = 'UNIQUE_OBSERVED' AND evidence_set_id = $e;
                """;
            del.Parameters.AddWithValue("$v", owner);
            del.Parameters.AddWithValue("$s", SpanCoverageWriter.Scope);
            del.Parameters.AddWithValue("$e", pairKey);
            del.ExecuteNonQuery();
        }
        foreach (var (start, end, reason) in regions)
        {
            InsertCoverage(owner, pairKey, start, end, tx);
            InsertEvidenceQuality(owner, relative, start, end, $"{side}:{reason}", pairKey, tx);
        }
        tx.Commit();
    }

    private void InsertCoverage(string versionId, string pairKey, long start, long end, SqliteTransaction tx)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO coverage(version_id, comparison_scope, start_us, end_us, status, evidence_set_id, policy_version)
            VALUES ($v, $s, $st, $en, $status, $e, $p);
            """;
        cmd.Parameters.AddWithValue("$v", versionId);
        cmd.Parameters.AddWithValue("$s", SpanCoverageWriter.Scope);
        cmd.Parameters.AddWithValue("$st", start);
        cmd.Parameters.AddWithValue("$en", end);
        cmd.Parameters.AddWithValue("$status", Status);
        cmd.Parameters.AddWithValue("$e", pairKey);
        cmd.Parameters.AddWithValue("$p", MetricVersion);
        cmd.ExecuteNonQuery();
    }

    private void InsertEvidenceQuality(string a, string b, long start, long end, string reason, string pairKey, SqliteTransaction tx)
    {
        var evidence = JsonSerializer.Serialize(new
        {
            algorithm = $"pHash-dct16-v1@10fps",
            relativeVersion = b,
            modality = "visual",
            reason,
            sampledRangeUs = new[] { start, end },
        });
        using var cmd = _db.Connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO quality(version_id, paired_version, range_start_us, range_end_us, metric_version, values_json, uncertainty, evidence_ref)
            VALUES ($a, $b, $st, $en, $m, $json, NULL, 'discrepancy-probe');
            """;
        cmd.Parameters.AddWithValue("$a", a);
        cmd.Parameters.AddWithValue("$b", b);
        cmd.Parameters.AddWithValue("$st", start);
        cmd.Parameters.AddWithValue("$en", end);
        cmd.Parameters.AddWithValue("$m", MetricVersion);
        cmd.Parameters.AddWithValue("$json", evidence);
        cmd.ExecuteNonQuery();
    }

    /// <summary>정렬 가설(match_spans)이 존재하는 현재 버전 쌍 — 오디오 판정과 무관하게
    /// 비주얼 정렬이 진행된 쌍을 대상으로 한다(N4-03: 오디오 Unknown 쌍도 비주얼로 불일치 관측).</summary>
    private List<(string A, string B)> CrossVerifiedPairs()
    {
        var pairs = new List<(string, string)>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT DISTINCT ms.version_a, ms.version_b
            FROM match_spans ms
            JOIN files fa ON fa.current_version = ms.version_a
            JOIN files fb ON fb.current_version = ms.version_b
            ORDER BY ms.version_a, ms.version_b;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            pairs.Add((r.GetString(0), r.GetString(1)));
        }
        return pairs;
    }

    private string? PathOf(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT p.original_path FROM paths p
            JOIN files f ON f.file_id = p.file_id
            WHERE f.current_version = $id AND p.online = 1
            ORDER BY p.original_path LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        return cmd.ExecuteScalar() as string;
    }
}

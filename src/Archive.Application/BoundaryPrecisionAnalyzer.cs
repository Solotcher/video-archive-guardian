using Archive.Storage;

namespace Archive.Application;

/// <summary>한 윈도우의 dense 매칭 관측 결과 — 매칭 시각은 해당 버전(사이드) 자기 시간축 µs.</summary>
public sealed record BoundaryRun(
    long? FirstHitUs,
    long? LastHitUs,
    long WindowStartUs,
    long WindowEndUs,
    long FileStartUs,
    long FileEndUs);

/// <summary>경계 정밀 판정 결과 — 승격 시 구간은 dense 관측 하한으로 보수 축소된다(PRD §8.2).</summary>
public sealed record BoundaryDecision(bool Promoted, long StartUs, long EndUs, string Reason);

/// <summary>
/// P1-013 Stage 11 — 승격 최소 조건 판정(순수 함수). 다음을 모두 충족해야 VERIFIED 승격한다:
/// ① decode 오류 없음 ② 내부 probe 전부 일치 ③ 시작·종료 dense 히트 존재
/// ④ 히트 런이 윈도우 경계에 도달하지 않음(단, 파일 양끝 클립 구간은 예외 — PRD §8.2 첫/마지막 프레임 고려)
/// ⑤ 보수 축소 후 구간 길이 ≥ MinSpanUs.
/// </summary>
public static class BoundaryDecider
{
    /// <summary>dense 스텝(10fps=100ms) 대비 seek 지터 여유 — 이 내부 도달은 "윈도우 경계에 붙음"으로 본다.</summary>
    public const long MarginUs = 250_000;
    /// <summary>승격 최소 구간 — 그 이하는 노이즈성 잔구간으로 승격하지 않는다.</summary>
    public const long MinSpanUs = 500_000;

    public static BoundaryDecision Decide(
        long candidateStartUs, long candidateEndUs,
        BoundaryRun startRun, BoundaryRun endRun,
        IReadOnlyList<bool> interiorProbes, bool decodeError)
    {
        if (decodeError)
        {
            return new BoundaryDecision(false, candidateStartUs, candidateEndUs, "decode 오류 — 승격 보류");
        }
        if (interiorProbes.Any(p => !p))
        {
            return new BoundaryDecision(false, candidateStartUs, candidateEndUs, "내부 probe 불일치 — 승격 보류");
        }
        if (startRun.FirstHitUs is not long firstHit)
        {
            return new BoundaryDecision(false, candidateStartUs, candidateEndUs, "시작 경계 dense 근거 없음 — 승격 보류");
        }
        var effStart = Math.Max(startRun.WindowStartUs, startRun.FileStartUs);
        // 윈도우 시작이 파일 시작에 margin 이내로 근접하면 첫 프레임 경계로 간주한다(PRD §8.2).
        if (firstHit - effStart <= MarginUs && effStart > startRun.FileStartUs + MarginUs)
        {
            return new BoundaryDecision(false, candidateStartUs, candidateEndUs, "시작 경계 미확정(윈도우 경계 도달) — 승격 보류");
        }
        if (endRun.LastHitUs is not long lastHit)
        {
            return new BoundaryDecision(false, candidateStartUs, candidateEndUs, "종료 경계 dense 근거 없음 — 승격 보류");
        }
        var effEnd = Math.Min(endRun.WindowEndUs, endRun.FileEndUs);
        // 윈도우 끝이 파일 끝에 margin 이내로 근접하면 마지막 프레임 경계로 간주한다(PRD §8.2) —
        // sparse 후보 끝이 실제 이어짐보다 짧아도 보수 축소(newEnd)가 안전 하한을 유지한다.
        if (effEnd - lastHit <= MarginUs && effEnd < endRun.FileEndUs - MarginUs)
        {
            return new BoundaryDecision(false, candidateStartUs, candidateEndUs, "종료 경계 미확정(윈도우 경계 도달) — 승격 보류");
        }
        // dense 관측 [firstHit, lastHit]이 정밀 검증 결과다 — 후보 경계가 관측보다 좁으면 관측이 우선한다
        // (sparse 근거를 dense보다 우대하지 않는다). 축소는 firstHit > 후보 시작일 때만 자연히 일어난다.
        var newStart = firstHit;
        var newEnd = lastHit;
        if (newEnd - newStart < MinSpanUs)
        {
            return new BoundaryDecision(false, candidateStartUs, candidateEndUs, "보수 축소 구간 과소 — 승격 보류");
        }
        return new BoundaryDecision(true, newStart, newEnd, "경계·내부 dense 재검증 통과");
    }
}

/// <summary>
/// P1-013 Stage 11 — 구간 dense 재추출·대응 매칭 공용기(next3 §7: sparse 탐색과 dense 정밀 확인 분리).
/// X·Y 윈도우를 각각 10fps로 재추출해 프레임 해시를 비교한다. decode 오류(-v error stderr 존재)는
/// 승격 금지 근거로 함께 반환한다(PRD §8.2 "decode error 검사 필수").
/// </summary>
internal static class BoundaryProber
{
    /// <summary>
    /// X 윈도우 [xStartUs, +durationUs] ↔ Y 윈도우 [yStartUs, +durationUs] dense 매칭 —
    /// 매칭된 X축 시각(µs) 목록과 decode 오류 여부. seek 지터(첫 디코드 프레임 위치 오차)를
    /// 흡수하기 위해 인접 ±1 프레임 중 최선 해밍을 사용한다.
    /// </summary>
    public static (List<long> Hits, bool DecodeError) MatchedTimesUs(
        MediaWorker worker, string pathX, string pathY,
        long xStartUs, long yStartUs, long durationUs,
        double framesPerSecond, int threshold, CancellationToken ct = default)
    {
        var durSec = durationUs / 1_000_000.0;
        var (fx, stderrX) = worker.ExtractGrayFramesDense(pathX, xStartUs / 1_000_000.0, durSec, framesPerSecond, ct);
        var (fy, stderrY) = worker.ExtractGrayFramesDense(pathY, yStartUs / 1_000_000.0, durSec, framesPerSecond, ct);
        var hx = Hashes(fx);
        var hy = Hashes(fy);
        var stepUs = 1_000_000.0 / framesPerSecond;

        var hits = new List<long>();
        for (int i = 0; i < hx.Count; i++)
        {
            var best = int.MaxValue;
            for (int j = Math.Max(0, i - 1); j <= Math.Min(hy.Count - 1, i + 1); j++)
            {
                best = Math.Min(best, VisualFingerprinter.Hamming(hx[i], hy[j]));
            }
            if (best <= threshold)
            {
                hits.Add((long)Math.Round(xStartUs + i * stepUs));
            }
        }
        return (hits, stderrX.Length > 0 || stderrY.Length > 0);
    }

    /// <summary>
    /// 정렬된 히트 시각을 maxGap 이내 인접으로 연결한 런들 중 최장 [시작, 끝].
    /// 갭을 무조건 연결하지 않는다(PRD §8.2) — 검증되지 않은 중간 구간을 표현에 포함하지 않는다.
    /// </summary>
    public static (long StartUs, long EndUs)? LongestRunUs(List<long> hits, long maxGapUs)
    {
        if (hits.Count == 0)
        {
            return null;
        }
        long bestStart = hits[0], bestEnd = hits[0], bestLen = 0;
        long runStart = hits[0], runLast = hits[0];
        for (int i = 1; i < hits.Count; i++)
        {
            if (hits[i] - runLast <= maxGapUs)
            {
                runLast = hits[i];
            }
            else
            {
                if (runLast - runStart >= bestLen)
                {
                    bestLen = runLast - runStart;
                    (bestStart, bestEnd) = (runStart, runLast);
                }
                runStart = runLast = hits[i];
            }
        }
        if (runLast - runStart >= bestLen)
        {
            (bestStart, bestEnd) = (runStart, runLast);
        }
        return (bestStart, bestEnd);
    }

    private static List<ulong> Hashes(byte[] raw)
    {
        var hashes = new List<ulong>();
        for (int offset = 0; offset + VisualFingerprinter.BytesPerFrame <= raw.Length; offset += VisualFingerprinter.BytesPerFrame)
        {
            hashes.Add(VisualFingerprinter.HashGrayFrame(raw.AsSpan(offset, VisualFingerprinter.BytesPerFrame)));
        }
        return hashes;
    }
}

/// <summary>Stage 11 실행 결과 — 승격·보류한 CANDIDATE 구간 수.</summary>
public sealed record BoundaryReport(int Promoted, int Held);

/// <summary>
/// P1-013 Stage 11 — 후보 경계 정밀 분석(next3 §7, PRD §8.2).
/// coverage(status=CANDIDATE, scope=partial-duplicate) 구간을 겹치는 정렬 세그먼트 교집합 단위로 분해해
/// 시작·종료 경계 인접 윈도우와 내부 probe를 dense(10fps) 재추출로 재검증하고, BoundaryDecider의
/// 승격 최소 조건을 충족한 세그먼트만 VERIFIED 행으로 추가한다.
/// - 승격 범위는 dense 관측 하한으로 보수 축소되어 기록된다(policy_version='stage11-v1').
/// - 원 CANDIDATE 행은 유지된다 — 검증되지 않은 부분은 후보로 남는다(fail closed, AUD-006 정직 표현).
/// - 도구 부재·파일 접근 실패·근거 부족은 승격하지 않는다(fail closed — HOLD). 동일 VERIFIED 행 중복 없음(멱등).
/// </summary>
public sealed class BoundaryPrecisionAnalyzer
{
    public const string VerifiedStatus = "VERIFIED";
    public const string PolicyVersion = "stage11-v1";
    public const double DenseFramesPerSecond = 10.0;
    public const long BoundaryWindowUs = 2_000_000;
    public const long InteriorWindowUs = 1_000_000;
    /// <summary>내부 probe 일치 최소 비율 — 합성 실측(동일 콘텐츠 ≥8/10, 이종 ≤2/10) 기반 실험 기본값.</summary>
    public const double InteriorMatchRatio = 0.8;

    private readonly Database _db;
    private readonly MediaWorker _worker;
    private readonly int _threshold;
    private readonly double _framesPerSecond;

    public BoundaryPrecisionAnalyzer(Database db, MediaWorker? worker = null, int threshold = 24, double framesPerSecond = 1.0)
    {
        _db = db;
        _worker = worker ?? new MediaWorker();
        _threshold = threshold;
        _framesPerSecond = framesPerSecond;
    }

    public BoundaryReport Analyze(CancellationToken ct = default)
    {
        int promoted = 0, held = 0;
        foreach (var row in CandidateRows())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var count = PromoteRow(row, ct);
                promoted += count;
                if (count == 0)
                {
                    held++;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
                or System.ComponentModel.Win32Exception or MediaToolException)
            {
                held++; // 도구 부재·접근 실패 — CANDIDATE 유지(fail closed)
            }
        }
        return new BoundaryReport(promoted, held);
    }

    /// <summary>
    /// 병합된 CANDIDATE 구간을 겹치는 정렬 세그먼트 교집합 단위로 분해해 경계를 재검증한다
    /// (PRD §8.2 "샘플 사이를 무조건 연결하지 않는다" — 서로 다른 오프셋은 단일 구간으로 검증 불가).
    /// 통과한 세그먼트만 VERIFIED 행을 추가하고 원 CANDIDATE 행은 유지한다(미검증 부분 보존).
    /// </summary>
    private int PromoteRow(CandidateRow row, CancellationToken ct)
    {
        var other = OtherOf(row);
        if (other is null)
        {
            return 0;
        }
        var pathX = PathOf(row.VersionId);
        var pathY = PathOf(other);
        if (pathX is null || pathY is null)
        {
            return 0; // 경로 근거 없음 — dense 재추출 불가
        }
        var xStart = MediaMetadataStore.StartUs(_db, row.VersionId, "video") ?? 0;
        var xEnd = MediaMetadataStore.EndUs(_db, row.VersionId, "video");
        var yStart = MediaMetadataStore.StartUs(_db, other, "video") ?? 0;
        var yEnd = MediaMetadataStore.EndUs(_db, other, "video");
        if (xEnd is null || yEnd is null)
        {
            return 0; // GA-006 — 길이 근거 없이 승격 금지
        }

        var promoted = 0;
        var covered = new List<(long S, long E)>(); // 이번 실행에서 검증 완료(또는 기존 VERIFIED) 범위
        foreach (var (cs, ce, off) in OverlappingSegments(row.VersionId, other, row.StartUs, row.EndUs))
        {
            ct.ThrowIfCancellationRequested();
            if (ce - cs < BoundaryDecider.MinSpanUs
                || covered.Any(c => c.S <= cs && ce <= c.E))
            {
                continue; // 과소 교집합·이미 검증된 범위(자기유사성 중복 세그먼트) — 재검증 스킵
            }
            try
            {
                if (PromoteSegment(row, pathX, pathY, cs, ce, off, xStart, xEnd.Value, yStart, yEnd.Value, covered, ct))
                {
                    promoted++;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
                or System.ComponentModel.Win32Exception or MediaToolException)
            {
                // 도구 부재 등 — 해당 세그먼트만 보류하고 나머지는 계속(fail closed)
            }
        }
        return promoted;
    }

    /// <summary>세그먼트 교집합 하나를 경계·내부 재검증해 통과 시 VERIFIED로 기록한다.</summary>
    private bool PromoteSegment(
        CandidateRow row, string pathX, string pathY,
        long cs, long ce, long off,
        long xStart, long xEnd, long yStart, long yEnd,
        List<(long S, long E)> covered, CancellationToken ct)
    {
        var merged = ce - cs < 2 * BoundaryWindowUs;
        var (startRun, startErr) = ProbeRun(pathX, pathY, cs, merged ? ce : cs, xStart, xEnd, yStart, yEnd, off, ct);
        var (endRun, endErr) = merged
            ? (startRun, startErr)
            : ProbeRun(pathX, pathY, ce, ce, xStart, xEnd, yStart, yEnd, off, ct);
        var interior = merged
            ? InteriorProbe.Empty
            : ProbeInterior(pathX, pathY, cs, ce, xStart, xEnd, yStart, yEnd, off, ct);

        var decision = BoundaryDecider.Decide(cs, ce, startRun, endRun, interior.Probes,
            decodeError: startErr || endErr || interior.DecodeError);
        if (!decision.Promoted)
        {
            return false;
        }
        covered.Add((decision.StartUs, decision.EndUs));
        return InsertVerifiedIfAbsent(row, decision.StartUs, decision.EndUs);
    }

    /// <summary>한쪽 경계 윈도우를 dense 재검증한다 — BoundaryRun(윈도우는 실제 길이로 클립).</summary>
    private (BoundaryRun Run, bool DecodeError) ProbeRun(
        string pathX, string pathY, long anchorUs, long anchorEndUs,
        long xStart, long xEnd, long yStart, long yEnd, long off, CancellationToken ct)
    {
        var ws = Math.Max(xStart, anchorUs - BoundaryWindowUs);
        var we = Math.Min(xEnd, anchorEndUs + BoundaryWindowUs);
        var ys = Math.Max(yStart, ws + off);
        var ye = Math.Min(yEnd, we + off);
        if (we - ws <= 0 || ye - ys <= 0)
        {
            return (new BoundaryRun(null, null, ws, we, xStart, xEnd), false); // 윈도우 무효 — 근거 없음
        }
        var (hits, decodeError) = BoundaryProber.MatchedTimesUs(_worker, pathX, pathY, ws, ys, we - ws,
            DenseFramesPerSecond, _threshold, ct);
        // 최장 연속 런만 근거로 — 큰 갭을 연결해 검증 안 된 중간을 구간에 포함하지 않는다(PRD §8.2).
        var run = BoundaryProber.LongestRunUs(hits, maxGapUs: (long)(1_500_000 / DenseFramesPerSecond));
        return (new BoundaryRun(
            run is null ? null : run.Value.StartUs,
            run is null ? null : run.Value.EndUs,
            ws, we, xStart, xEnd), decodeError);
    }

    /// <summary>경계 윈도우 사이 내부 probe 결과 — 관측 없이 경계 윈도우가 구간 전체를 덮으면 Empty.</summary>
    private sealed record InteriorProbe(IReadOnlyList<bool> Probes, bool DecodeError)
    {
        public static readonly InteriorProbe Empty = new([], false);
    }

    /// <summary>경계 윈도우 사이 내부를 균등 probe한다(최대 4개 — "구간 내부 추가 검증 필수").</summary>
    private InteriorProbe ProbeInterior(
        string pathX, string pathY, long segStart, long segEnd,
        long xStart, long xEnd, long yStart, long yEnd, long off, CancellationToken ct)
    {
        var interiorStart = segStart + BoundaryWindowUs;
        var interiorEnd = segEnd - BoundaryWindowUs;
        var len = interiorEnd - interiorStart;
        if (len <= 0)
        {
            return InteriorProbe.Empty; // 경계 윈도우가 구간 전체를 덮음
        }
        var count = Math.Clamp((int)(len / (4 * 1_000_000)), 1, 4);
        var probes = new List<bool>();
        var decodeError = false;
        for (int k = 1; k <= count; k++)
        {
            var pos = interiorStart + len * k / (count + 1);
            var we = Math.Min(pos + InteriorWindowUs, xEnd);
            var ys = Math.Max(yStart, pos + off);
            var ye = Math.Min(yEnd, we + off);
            if (we - pos <= 0 || ye - ys <= 0)
            {
                probes.Add(false);
                continue;
            }
            var (hits, err) = BoundaryProber.MatchedTimesUs(_worker, pathX, pathY, pos, ys, we - pos,
                DenseFramesPerSecond, _threshold, ct);
            decodeError |= err;
            // 관측 프레임 수 대비 매치율 — 추출 프레임 수 변동을 흡수
            var expected = Math.Max(1, (int)Math.Round((we - pos) / 1_000_000.0 * DenseFramesPerSecond));
            probes.Add(hits.Count >= Math.Ceiling(expected * InteriorMatchRatio));
        }
        return new InteriorProbe(probes, decodeError);
    }

    /// <summary>구간과 겹치는 정렬 세그먼트의 X축 교집합 범위와 오프셋(Y시각 − X시각) 목록 — 겹침 내림차순(결정적).</summary>
    private List<(long CsX, long CeX, long Off)> OverlappingSegments(string x, string y, long startUs, long endUs)
    {
        var segments = new List<(long CsX, long CeX, long Off, long Overlap)>();
        using var cmd = _db.Connection.CreateCommand();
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

    /// <summary>VERIFIED 행 추가(중복 스킵 — 재검증 멱등). 실제 삽입 시 true.</summary>
    private bool InsertVerifiedIfAbsent(CandidateRow row, long newStartUs, long newEndUs)
    {
        using var tx = _db.Connection.BeginTransaction();
        using (var dup = _db.Connection.CreateCommand())
        {
            dup.Transaction = tx;
            dup.CommandText = """
                SELECT COUNT(*) FROM coverage
                WHERE version_id = $v AND comparison_scope = $s AND evidence_set_id = $e
                  AND start_us = $st AND end_us = $en AND status = $status;
                """;
            dup.Parameters.AddWithValue("$v", row.VersionId);
            dup.Parameters.AddWithValue("$s", SpanCoverageWriter.Scope);
            dup.Parameters.AddWithValue("$e", row.EvidenceSetId);
            dup.Parameters.AddWithValue("$st", newStartUs);
            dup.Parameters.AddWithValue("$en", newEndUs);
            dup.Parameters.AddWithValue("$status", VerifiedStatus);
            if (Convert.ToInt64(dup.ExecuteScalar()) > 0)
            {
                tx.Rollback();
                return false;
            }
        }
        using (var ins = _db.Connection.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO coverage(version_id, comparison_scope, start_us, end_us, status, evidence_set_id, policy_version)
                VALUES ($v, $s, $st, $en, $status, $e, $policy);
                """;
            ins.Parameters.AddWithValue("$v", row.VersionId);
            ins.Parameters.AddWithValue("$s", SpanCoverageWriter.Scope);
            ins.Parameters.AddWithValue("$st", newStartUs);
            ins.Parameters.AddWithValue("$en", newEndUs);
            ins.Parameters.AddWithValue("$status", VerifiedStatus);
            ins.Parameters.AddWithValue("$e", row.EvidenceSetId);
            ins.Parameters.AddWithValue("$policy", PolicyVersion);
            ins.ExecuteNonQuery();
        }
        tx.Commit();
        return true;
    }

    /// <summary>현재 버전의 CANDIDATE 구간(조사 대상 — INV-05 과거 버전 제외).</summary>
    private List<CandidateRow> CandidateRows()
    {
        var rows = new List<CandidateRow>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT c.coverage_id, c.version_id, c.start_us, c.end_us, c.evidence_set_id
            FROM coverage c
            JOIN files f ON f.current_version = c.version_id
            WHERE c.comparison_scope = $s AND c.status = 'CANDIDATE' AND c.evidence_set_id IS NOT NULL
            ORDER BY c.coverage_id;
            """;
        cmd.Parameters.AddWithValue("$s", SpanCoverageWriter.Scope);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            rows.Add(new CandidateRow(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetString(4)));
        }
        return rows;
    }

    private string? OtherOf(CandidateRow row)
    {
        var parts = row.EvidenceSetId.Split('|');
        if (parts.Length != 2)
        {
            return null;
        }
        return parts[0] == row.VersionId ? parts[1] : parts[0] == parts[1] ? null : parts[0];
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

    private sealed record CandidateRow(long CoverageId, string VersionId, long StartUs, long EndUs, string EvidenceSetId);
}

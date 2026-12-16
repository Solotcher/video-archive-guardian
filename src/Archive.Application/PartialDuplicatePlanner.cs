using System.Text.Json;
using Archive.Domain;
using Archive.Storage;

namespace Archive.Application;

/// <summary>
/// P1-013 Stage 13 — 부분 중복 보존 권장 및 검토 상태 생성(next3 §7, PRD §8.3·§8.4). 읽기 전용 dry-run이다.
/// Stage 12 기록(quality.values_json: 트랙 비교·오디오 내용 검증·길이)과 Stage 11 VERIFIED 커버리지로
/// 쌍 단위 검토 상태를 산정한다:
/// - 트랙 충돌(고유·불명·상이) → REVIEW(TRACK_MISMATCH) — AUD-007(INV-02 고유 트랙 자동 처리 금지).
/// - 오디오 내용 미검증 → HOLD(TRACK_CONTENT_UNVERIFIED) — 지문 근거 없는 쌍은 HOLD 유지(next3 §353).
/// - 한쪽이 완전 커버(VERIFIED 합집합 ≥ 임계)·트랙 Same·내용 검증 → 그쪽 격리 후보, 반대쪽 KEEP.
///   단 실행은 아니며 수동 검토 전제다(자동 보존 결정 금지 — PRD §9.3).
/// - 서로 완전 커버(양방향)는 결정 불가 → REVIEW(PRD §8.3 "불확실하면 여러 파일 유지").
/// - 품질 우위는 근거로 쓰지 않는다 — 대리 지표에 Unknown 차원이 남아 있어 GA-007 게이트 대상이다.
/// - 쌍 단위 판정만 하며 A-B-C 연쇄를 직접 일치로 간주하지 않는다(PRD §8.3).
/// </summary>
public sealed class PartialDuplicatePlanner
{
    public const string MetricVersion = TrackQualityComparer.MetricVersion;
    /// <summary>완전 커버 임계 — 경계 오차(sparse+dense) 감안 실험 기본값(shortcut: 실측 캘리브레이션 필요).</summary>
    public const double FullyCoveredRatio = 0.95;
    /// <summary>완전 커버 허용 잔여 — VERIFIED 하한 밖 미커버 길이가 이 이내면 경계 오차로 본다
    /// (sparse 마지막 히트 프레임 시각≈내용 끝 −1s + duration 오차). shortcut: 경계 오차 모델 실측 캘리브레이션 필요.</summary>
    public const long CoveredResidualToleranceUs = 1_500_000;

    private readonly Database _db;

    public PartialDuplicatePlanner(Database db)
    {
        _db = db;
    }

    public List<RetentionRecommendation> CreatePartialDryRunPlan(CancellationToken ct = default)
    {
        var results = new List<RetentionRecommendation>();
        foreach (var (a, b, valuesJson) in QualityRows())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                PlanPair(a, b, valuesJson, results);
            }
            catch (Exception ex) when (ex is InvalidOperationException or JsonException or KeyNotFoundException)
            {
                // 근거 파싱 실패 — 권장 없음(기록 없음 = 근거 없음, fail closed)
            }
        }
        return results;
    }

    private void PlanPair(string a, string b, string valuesJson, List<RetentionRecommendation> results)
    {
        using var doc = JsonDocument.Parse(valuesJson);
        var tracks = doc.RootElement.GetProperty("tracks");
        var hasUnique = tracks.GetProperty("hasUniqueTrack").GetBoolean();
        var hasUncertain = tracks.GetProperty("hasUncertainTrack").GetBoolean();
        var audioVerified = tracks.GetProperty("audioContentVerified").GetBoolean();
        var sameTracks = tracks.GetProperty("video").GetString() == "Same"
            && tracks.GetProperty("audio").GetString() == "Same"
            && tracks.GetProperty("subtitle").GetString() == "Same";

        var pathA = PathOf(a);
        var pathB = PathOf(b);
        if (pathA is null || pathB is null)
        {
            return; // 경로 근거 없음 — 권장 불가
        }

        if (hasUnique || hasUncertain || !sameTracks)
        {
            results.Add(new RetentionRecommendation(pathA, "REVIEW", "TRACK_MISMATCH"));
            results.Add(new RetentionRecommendation(pathB, "REVIEW", "TRACK_MISMATCH"));
            return;
        }
        if (!audioVerified)
        {
            // 실제 정밀 오디오 검증이 수행되지 않은 쌍 — HOLD 유지(next3 §7 "검증되지 않으면 HOLD")
            results.Add(new RetentionRecommendation(pathA, "HOLD", "TRACK_CONTENT_UNVERIFIED"));
            results.Add(new RetentionRecommendation(pathB, "HOLD", "TRACK_CONTENT_UNVERIFIED"));
            return;
        }

        var duration = doc.RootElement.GetProperty("duration_us");
        var durationA = duration.GetProperty("a").GetInt64();
        var durationB = duration.GetProperty("b").GetInt64();
        if (durationA <= 0 || durationB <= 0)
        {
            return; // 길이 근거 없음 — 권장 금지(GA-006)
        }
        var pairKey = PairKey(a, b);
        var coveredA = VerifiedCoverageUs(a, pairKey, durationA);
        var coveredB = VerifiedCoverageUs(b, pairKey, durationB);
        var ratioA = (double)coveredA / durationA;
        var ratioB = (double)coveredB / durationB;
        // 완전 커버 = 높은 비율 + VERIFIED 하한 밖 잔여가 경계 오차 이내(VERIFIED만 근거 — PRD §8.2 보수 하한)
        var fullyCoveredA = ratioA >= FullyCoveredRatio && durationA - coveredA <= CoveredResidualToleranceUs;
        var fullyCoveredB = ratioB >= FullyCoveredRatio && durationB - coveredB <= CoveredResidualToleranceUs;

        if (fullyCoveredB && !fullyCoveredA)
        {
            results.Add(new RetentionRecommendation(pathB, "QUARANTINE_CANDIDATE", "PARTIAL_FULLY_COVERED"));
            results.Add(new RetentionRecommendation(pathA, "KEEP", "PARTIAL_KEEPER"));
            return;
        }
        if (fullyCoveredA && !fullyCoveredB)
        {
            results.Add(new RetentionRecommendation(pathA, "QUARANTINE_CANDIDATE", "PARTIAL_FULLY_COVERED"));
            results.Add(new RetentionRecommendation(pathB, "KEEP", "PARTIAL_KEEPER"));
            return;
        }
        // 양방향 완전 커버(서로 대체) 또는 커버 부족 — 삭제 후보로 서로 대체 불가(PRD §8.3)
        results.Add(new RetentionRecommendation(pathA, "REVIEW", "PARTIAL_COVERAGE_INCOMPLETE"));
        results.Add(new RetentionRecommendation(pathB, "REVIEW", "PARTIAL_COVERAGE_INCOMPLETE"));
    }

    /// <summary>버전의 VERIFIED 커버리지 합집합 길이(쌍 근거 한정) — 파일 길이로 클립.</summary>
    private long VerifiedCoverageUs(string versionId, string pairKey, long durationUs)
    {
        var intervals = new List<Interval>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT start_us, end_us FROM coverage
            WHERE version_id = $v AND comparison_scope = $s AND status = 'VERIFIED' AND evidence_set_id = $e;
            """;
        cmd.Parameters.AddWithValue("$v", versionId);
        cmd.Parameters.AddWithValue("$s", SpanCoverageWriter.Scope);
        cmd.Parameters.AddWithValue("$e", pairKey);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            intervals.Add(new Interval(Math.Max(0, r.GetInt64(0)), Math.Min(durationUs, r.GetInt64(1))));
        }
        return durationUs > 0 ? IntervalSet.From(intervals).TotalLengthUs : 0;
    }

    private static string PairKey(string a, string b) =>
        string.CompareOrdinal(a, b) <= 0 ? $"{a}|{b}" : $"{b}|{a}";

    /// <summary>Stage 12 기록이 있는 쌍(근거 존재 쌍만 권장 대상).</summary>
    private List<(string A, string B, string ValuesJson)> QualityRows()
    {
        var rows = new List<(string, string, string)>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT q.version_id, q.paired_version, q.values_json
            FROM quality q
            JOIN files fa ON fa.current_version = q.version_id
            JOIN files fb ON fb.current_version = q.paired_version
            WHERE q.metric_version = $m
            ORDER BY q.version_id, q.paired_version;
            """;
        cmd.Parameters.AddWithValue("$m", MetricVersion);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            rows.Add((r.GetString(0), r.GetString(1), r.GetString(2)));
        }
        return rows;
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

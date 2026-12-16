using Archive.Storage;

namespace Archive.Application;

/// <summary>P1-013 — 분석 모드(§5 작업 관리): Quick=인벤토리·정확 중복만, Balanced/Deep=지문 생성 단계 추가.</summary>
public enum AnalysisMode { Quick, Balanced, Deep }

/// <summary>P1-013 — 읽기 전용 보존 권장 항목.</summary>
public sealed record RetentionRecommendation(string Path, string Decision, string Reason);

/// <summary>
/// P1-013 — 통합 분석 파이프라인 1차 증분(읽기 전용).
/// Stage 1(인벤토리 수집) → Stage 3(정확 중복 탐지) → Stage 13(보존 권장) → Stage 14(DB 저장·보고서).
/// **파일 변경 없음**: 격리·이동·복구 실행은 FileMutationGate로 잠긴 별도 경로이며, 본 파이프라인은
/// Scanner·ExactCandidateFinder·RetentionPlanner(dry-run)만 사용한다 — 원본은 읽기 전용으로 유지된다.
/// Stage 4~12(작업 예약·지문·교차 검증·정렬·정밀 분석)는 후속 증분으로 연결한다.
/// </summary>
public sealed class AnalysisPipeline
{
    private readonly Database _db;
    private readonly string? _fpcalcPath;

    public AnalysisPipeline(Database db, string? fpcalcPath = null)
    {
        _db = db;
        _fpcalcPath = fpcalcPath;
    }

    public AnalysisReport Analyze(IReadOnlyList<string> roots, AnalysisMode mode = AnalysisMode.Quick, CancellationToken cancellation = default)
    {
        var scanner = new Scanner(_db);
        int files = 0, failed = 0, fingerprintCandidates = 0, crossConflicts = 0, verifiedPromotions = 0, trackConflicts = 0, measuredPairs = 0;
        var partialRecommendations = new List<RetentionRecommendation>();
        foreach (var root in roots)
        {
            var rootId = scanner.RegisterRoot(root);
            var result = scanner.Scan(rootId, cancellation);
            files += result.ScannedFiles;
        }

        // Stage 3 — 정확 중복 탐지(읽기 전용 해시·그룹)
        ct(cancellation);
        new ExactCandidateFinder(_db).FindCandidates(cancellation);

        // P1-013 — Stage 2(메타데이터·트랙 추출): Balanced/Deep에서 시도. 파일 단위 실패는 집계하고 지속한다.
        var worker = new MediaWorker();
        if (mode != AnalysisMode.Quick)
        {
            foreach (var (vid, vpath) in CurrentTargets())
            {
                ct(cancellation);
                try
                {
                    var probeJson = worker.ProbeMedia(vpath, cancellation);
                    MediaMetadataStore.Persist(_db, vid, probeJson); // Stage 2 완성 — 트랙·길이 근거 기록(GA-006 재료)
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or MediaToolException)
                {
                    failed++;
                }
            }
        }

        // P1-013 — Stage 5(영상 지문 생성): Balanced/Deep에서 시도. 파일 단위 실패는 집계하고 지속한다.
        if (mode != AnalysisMode.Quick)
        {
            var fingerprinter = new VisualFingerprinter(_db, worker);
            foreach (var (vid, vpath) in CurrentTargets())
            {
                ct(cancellation);
                try
                {
                    fingerprinter.Compute(vid, vpath, framesPerSecond: 1.0, cancellation);
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException
                    or UnauthorizedAccessException or System.ComponentModel.Win32Exception or MediaToolException)
                {
                    failed++; // ffmpeg 부재(Win32Exception)·무효 영상 등 — 작업은 지속
                }
            }

            // P1-013 — Stage 6(오디오 지문 생성): Balanced/Deep에서 시도. 파일 단위 실패는 집계하고 지속한다.
            var audioFingerprinter = new AudioFingerprinter(_db, worker, _fpcalcPath ?? FindFpcalc());
            foreach (var (vid, vpath) in CurrentTargets())
            {
                ct(cancellation);
                try
                {
                    audioFingerprinter.Compute(vid, vpath, lengthSeconds: 0, cancellation);
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException
                    or UnauthorizedAccessException or System.ComponentModel.Win32Exception or MediaToolException)
                {
                    failed++; // fpcalc 부재(Win32Exception)·최소 분석 창 미달 등 — 작업은 지속
                }
            }

            // P1-013 — Stage 7(후보 검색): 영상 지문 LSH 후보 쌍 산출(조사 대상 — 판정은 Stage 8+).
            fingerprintCandidates = new FingerprintCandidateSearcher(_db).Search(cancellation);

            // P1-013 — Stage 8(영상·오디오 교차 검증): 후보 쌍 실제 오디오 비교 — 상충은 REVIEW/HOLD 대상.
            crossConflicts = new CrossValidationRunner(_db,
                new AudioFingerprinter(_db, worker, _fpcalcPath ?? FindFpcalc())).Validate(cancellation).Conflicts;

            // P1-013 — Stage 9(시간축 정렬): 합치 쌍의 오프셋 가설을 match_spans에 기록(승격은 Stage 10~11).
            new SpanAligner(_db).Align(cancellation);

            // P1-013 — Stage 10(부분 중복 구간 산출): 실제 길이 근거와 결합해 후보 구간 기록(Verified 승격은 Stage 11).
            new SpanCoverageWriter(_db).Write(cancellation);

            // P1-013 — Stage 11(후보 경계 정밀 분석): 경계·내부 dense 재검증 통과분만 VERIFIED 승격(fail closed).
            verifiedPromotions = new BoundaryPrecisionAnalyzer(_db, worker).Analyze(cancellation).Promoted;

            // P1-013 — Stage 12(트랙·품질 비교): 트랙 구성 비교+Stage 8 오디오 근거 격상, 대리 품질 기록(판정은 Stage 13).
            trackConflicts = new TrackQualityComparer(_db).Compare(cancellation).Conflicts;

            // P1-013 — Stage 13(보존 권장·검토 상태 생성): 부분 중복 쌍의 VERIFIED 커버리지·트랙·내용 근거로
            // REVIEW/HOLD/격리 후보를 산정한다(읽기 전용 dry-run — 실행 아님).
            partialRecommendations = new PartialDuplicatePlanner(_db).CreatePartialDryRunPlan(cancellation);

            // P1-015(실제 품질 평가): VERIFIED 쌍의 동일 시간축 구간을 FFmpeg 실측(VMAF·block/blur·오디오 레벨) —
            // 측정 실패는 Stage 12 대리 근거 유지. 판정 근거일 뿐 자동 보존 결정에 쓰이지 않는다(PRD §9.3).
            measuredPairs = new QualityMeasurer(_db, worker).Measure(cancellation).MeasuredPairs;
        }
        var groups = new List<ExactGroupReport>();
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT e.version_a, e.version_b, pa.original_path, pb.original_path
                FROM candidate_edges e
                JOIN file_versions va ON va.version_id = e.version_a
                JOIN file_versions vb ON vb.version_id = e.version_b
                JOIN paths pa ON pa.file_id = va.file_id AND pa.online = 1
                JOIN paths pb ON pb.file_id = vb.file_id AND pb.online = 1
                WHERE e.state = 'EXACT_BYTES'
                ORDER BY pa.original_path;
                """;
            using var r = cmd.ExecuteReader();
            var byPair = new Dictionary<(string A, string B), List<string>>();
            while (r.Read())
            {
                var a = r.GetString(2);
                var b = r.GetString(3);
                var key = string.CompareOrdinal(a, b) <= 0 ? (A: a, B: b) : (A: b, B: a);
                if (!byPair.TryGetValue(key, out var members))
                {
                    byPair[key] = members = [a, b];
                }
            }
            foreach (var kv in byPair)
            {
                groups.Add(new ExactGroupReport($"{kv.Key.A} <-> {kv.Key.B}", kv.Value.Distinct().ToList()));
            }
        }

        // Stage 13 — 보존 권장(읽기 전용 dry-run 판정): keeper=유지, 후보=격리 권장(실행 아님)
        ct(cancellation);
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan(cancellation);
        var retentions = plan.Items
            .Select(i => new RetentionRecommendation(
                PathOf(i.VersionId) ?? "(경로 없음)",
                i.Action == PlanItemAction.Keep ? "KEEP" : "QUARANTINE_CANDIDATE",
                i.ReasonCode))
            .Concat(partialRecommendations)
            .OrderBy(x => x.Path, StringComparer.Ordinal)
            .ToList();

        return new AnalysisReport(files, groups, retentions, Unresolved: 0, Failed: failed,
            FingerprintCandidates: fingerprintCandidates, CrossConflicts: crossConflicts,
            VerifiedPromotions: verifiedPromotions, TrackConflicts: trackConflicts,
            MeasuredPairs: measuredPairs, Coverage: CoverageSummaryOf());
    }

    /// <summary>
    /// 저장소에 동봉된 fpcalc(Chromaprint) 경로 탐색(상위 디렉터리 순회).
    /// 없으면 null — AudioFingerprinter가 PATH의 fpcalc로 폴백한다.
    /// shortcut: fpcalc 버전 디렉터리 고정(1.6.2), 도구 갱신 시 경로 수정 필요.
    /// </summary>
    private static string? FindFpcalc()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "third_party", "tools", "fpcalc-1.6.2",
                "chromaprint-fpcalc-1.6.2-windows-x86_64", "fpcalc.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    /// <summary>P1-013 Stage 14 — 부분 중복 커버리지 요약 집계(현재 버전, partial-duplicate 스코프).</summary>
    private CoverageSummary CoverageSummaryOf()
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT status, COUNT(*), COALESCE(SUM(end_us - start_us), 0)
            FROM coverage c
            JOIN files f ON f.current_version = c.version_id
            WHERE c.comparison_scope = 'partial-duplicate'
            GROUP BY status;
            """;
        int verifiedIntervals = 0, candidateIntervals = 0;
        long verifiedTotal = 0;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.GetString(0) == "VERIFIED")
            {
                verifiedIntervals = Convert.ToInt32(r.GetInt64(1));
                verifiedTotal = r.GetInt64(2);
            }
            else if (r.GetString(0) == "CANDIDATE")
            {
                candidateIntervals = Convert.ToInt32(r.GetInt64(1));
            }
        }
        return new CoverageSummary(verifiedIntervals, verifiedTotal, candidateIntervals);
    }

    /// <summary>P1-013 — 현재 버전과 online 경로 목록(Stage 2·5·6 대상).</summary>
    private List<(string VersionId, string Path)> CurrentTargets()
    {
        var targets = new List<(string VersionId, string Path)>();
        using var vcmd = _db.Connection.CreateCommand();
        vcmd.CommandText = """
            SELECT f.current_version, p.original_path FROM files f
            JOIN paths p ON p.file_id = f.file_id AND p.online = 1;
            """;
        using var vr = vcmd.ExecuteReader();
        while (vr.Read())
        {
            targets.Add((vr.GetString(0), vr.GetString(1)));
        }
        return targets;
    }

    private static void ct(CancellationToken token) => token.ThrowIfCancellationRequested();

    private string? PathOf(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT p.original_path FROM paths p
            JOIN files f ON f.file_id = p.file_id
            WHERE p.file_id = (SELECT file_id FROM file_versions WHERE version_id = $id) AND p.online = 1
            ORDER BY p.original_path LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        return cmd.ExecuteScalar() as string;
    }
}

/// <summary>P1-013 — 정확 중복 그룹(파일 경로 목록).</summary>
public sealed record ExactGroupReport(string Key, IReadOnlyList<string> Members);

/// <summary>P1-013 Stage 14 — 부분 중복 커버리지 요약(AUD-006 4종 중 기록된 2종 — UniqueObserved는 미검증 미산출).</summary>
public sealed record CoverageSummary(int VerifiedIntervals, long VerifiedTotalUs, int CandidateIntervals);

/// <summary>P1-013 — 읽기 전용 분석 보고서. 파일 변경 명령은 포함하지 않는다.</summary>
public sealed record AnalysisReport(
    int Files,
    IReadOnlyList<ExactGroupReport> ExactGroups,
    IReadOnlyList<RetentionRecommendation> Retentions,
    int Unresolved,
    int Failed,
    int FingerprintCandidates,
    int CrossConflicts,
    int VerifiedPromotions,
    int TrackConflicts,
    int MeasuredPairs,
    CoverageSummary Coverage);

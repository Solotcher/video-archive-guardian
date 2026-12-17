using Archive.Application;
using Archive.Domain;
using Archive.Storage;
using System.IO;

namespace Archive.Desktop.ViewModels;

public enum ScanMode { Quick, Balanced, Deep }

public sealed record RootItem(string Path);

public sealed record CandidateRow(string VersionId, string Path, string Decision, string ReasonCode, double? CoverageRatio);

/// <summary>P1-014 — 타임라인 구간(유형·범위). UNKNOWN은 미분석을 뜻한다(불일치 검증 미수행 — INV-01).
/// 사람이 읽는 시각(0:08.0)과 유형 색은 UI 표시용이다.</summary>
public sealed record TimelineSegment(string Kind, long StartUs, long EndUs)
{
    public string KindColor => Kind switch
    {
        "VERIFIED" => "#3FB27F",
        "CANDIDATE" => "#D9A441",
        "UNIQUE_OBSERVED" => "#5B8DEF",
        _ => "#8A8F98",
    };

    public string KindText => Kind switch
    {
        "VERIFIED" => "정밀 검증",
        "CANDIDATE" => "후보",
        "UNIQUE_OBSERVED" => "고유 확인(비교 대상 기준)",
        _ => "미분석",
    };

    public string RangeText => $"{Format(StartUs)} – {Format(EndUs)}";

    private static string Format(long us)
    {
        var ts = TimeSpan.FromMicroseconds(us);
        return $"{(int)ts.TotalMinutes}:{ts.Seconds:D2}.{ts.Milliseconds / 100:D1}";
    }
}

/// <summary>
/// P1-014 — 타임라인 비교 ViewModel(next3 §460 "타임라인 비교 화면").
/// - 버전의 전체 길이, VERIFIED(정밀 검증)·CANDIDATE(후보)·UNKNOWN(미분석) 구간을 표시한다.
///   "고유 구간"은 검증된 불일치가 필요하나 불일치 검증은 미수행이므로 Unknown에 포함된다(INV-01 정직 표현).
/// - 구간은 실제 길이(GA-006)로 클립되어 전체 길이를 벗어나지 않는다.
/// - 동일 시간축 탐색 — match_spans 오프셋으로 A↔B 시각 매핑(ComparePreviewViewModel 재사용).
/// </summary>
public sealed class TimelineViewModel
{
    private readonly Database _db;
    private readonly ComparePreviewViewModel _preview = new();
    private IReadOnlyList<string> _versions = [];
    private IReadOnlyList<TimelineSegment> _timeline = [];
    private long _durationUs;

    public TimelineViewModel(Database db)
    {
        _db = db;
        _versions = LoadVersions();
    }

    /// <summary>부분 중복 커버리지가 존재하는 현재 버전 — 비교 가능한 후보 목록.</summary>
    public IReadOnlyList<string> Versions => _versions;

    public long DurationUs => _durationUs;

    public IReadOnlyList<TimelineSegment> Segments => _timeline;

    public void Select(string versionId)
    {
        _durationUs = MediaMetadataStore.EndUs(_db, versionId, "video") ?? 0;
        var verified = LoadIntervals(versionId, "VERIFIED");
        var candidate = LoadIntervals(versionId, "CANDIDATE");
        var union = IntervalSet.From(verified.Concat(candidate));
        var full = _durationUs > 0
            ? IntervalSet.From([new Interval(0, _durationUs)])
            : IntervalSet.Empty;
        var unknownSet = full.Difference(union);

        var timeline = new List<TimelineSegment>();
        timeline.AddRange(verified.Select(i => new TimelineSegment("VERIFIED", i.StartUs, i.EndUs)));
        timeline.AddRange(candidate.Select(i => new TimelineSegment("CANDIDATE", i.StartUs, i.EndUs)));
        timeline.AddRange(unknownSet.Intervals.Select(i => new TimelineSegment("UNKNOWN", i.StartUs, i.EndUs)));
        _timeline = timeline;

        _preview.SetSegments(LoadSpans(versionId));
    }

    /// <summary>동일 시간축 탐색 — A 시각의 B 대응 시각. 세그먼트 밖은 null(매핑 불가).</summary>
    public long? MapAToB(long aTimeUs) => _preview.MapAToB(aTimeUs);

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
            var e = Math.Min(_durationUs, r.GetInt64(1));
            if (e > s)
            {
                intervals.Add(new Interval(s, e));
            }
        }
        return intervals;
    }

    private List<AlignedSegment> LoadSpans(string versionId)
    {
        var spans = new List<AlignedSegment>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT version_a, a_start_us, a_end_us, b_start_us, b_end_us
            FROM match_spans WHERE version_a = $v OR version_b = $v;
            """;
        cmd.Parameters.AddWithValue("$v", versionId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var isA = r.GetString(0) == versionId;
            var first = isA ? r.GetInt64(1) : r.GetInt64(3);
            var firstEnd = isA ? r.GetInt64(2) : r.GetInt64(4);
            var second = isA ? r.GetInt64(3) : r.GetInt64(1);
            var secondEnd = isA ? r.GetInt64(4) : r.GetInt64(2);
            spans.Add(new AlignedSegment(first, firstEnd, second, secondEnd, second - first));
        }
        return spans;
    }

    private IReadOnlyList<string> LoadVersions()
    {
        var versions = new List<string>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT DISTINCT c.version_id FROM coverage c
            JOIN files f ON f.current_version = c.version_id
            WHERE c.comparison_scope = $s
            ORDER BY c.version_id;
            """;
        cmd.Parameters.AddWithValue("$s", SpanCoverageWriter.Scope);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            versions.Add(r.GetString(0));
        }
        return versions;
    }
}

/// <summary>P1-014 — 보존 권장 표시 행 — 결정·근거를 사람이 읹는 말로 변환한다(§487 한글 UI).</summary>
public sealed record RecommendDisplayRow(string Decision, string DecisionText, string Reason, string ReasonText, string Path, string DotColor);

/// <summary>P1-014 — 분석 요약 행(지표명·값). 한글 UI(next3 §487).</summary>
public sealed record AnalysisSummaryRow(string Metric, string Value);

/// <summary>
/// P1-014 v1 — 실제 분석 결과와 UI를 연결하는 ViewModel(next3 §9).
/// - AnalysisPipeline(읽기 전용)을 UI 스레드 밖(Task.Run)에서 실행한다 — 장시간 동기 I/O 차단 금지(§483).
/// - 진행률·ETA는 측정되지 않았으므로 미산출을 그대로 표시한다(허위 표시 금지 — §485·486).
/// - 오류는 ErrorMessage로 표시(예외 전파 금지 — §13 안정성 우선).
/// - 파일 변경 명령은 포함하지 않는다 — 격리·삭제·복구는 승인 경로(QuarantineViewModel)로 분리(§490).
/// </summary>
public sealed class AnalysisViewModel
{
    private readonly Func<AnalysisMode, CancellationToken, Task<AnalysisReport>> _runAnalysis;
    private readonly List<RootItem> _roots = [];
    private IReadOnlyList<RetentionRecommendation> _recommendations = [];

    /// <summary>실제 파이프라인으로 생성한다(폴더당 등록 루트 집합으로 단일 실행).</summary>
    public AnalysisViewModel(Database db)
        : this((mode, ct) => Task.Run(() => new AnalysisPipeline(db).Analyze([.. CurrentRoots(db)], mode, ct), ct))
    {
    }

    /// <summary>테스트·대체 실행기 주입용.</summary>
    public AnalysisViewModel(Func<AnalysisMode, CancellationToken, Task<AnalysisReport>> runAnalysis)
    {
        _runAnalysis = runAnalysis;
    }

    private static List<string> CurrentRoots(Database db)
    {
        var roots = new List<string>();
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT path FROM roots ORDER BY root_id;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            roots.Add(r.GetString(0));
        }
        return roots;
    }

    public IReadOnlyList<RootItem> Roots => _roots;

    public bool IsRunning { get; private set; }

    public string StatusText { get; private set; } = "대기";

    /// <summary>측정된 진행률이 없으므로 항상 null — UI는 Unknown 표시(§486).</summary>
    public double? ProgressPercent => null;

    public string ErrorMessage { get; private set; } = string.Empty;

    public IReadOnlyList<AnalysisSummaryRow> Summary { get; private set; } = [];

    public IReadOnlyList<RetentionRecommendation> Recommendations => _recommendations;

    /// <summary>권장 목록의 표시 행 — 결정·근거를 사람이 읹는 말과 상태 점 색으로 변환한다.</summary>
    public IReadOnlyList<RecommendDisplayRow> DisplayRecommendations { get; private set; } = [];

    public string ReadOnlyNotice { get; } =
        "읽기 전용 분석 모드 — 파일 작업 없음. 격리는 별도 사용자 승인 후에만 수행됩니다(INV-04).";

    public void AddRoot(string path)
    {
        var full = Path.GetFullPath(path);
        if (_roots.Any(r => string.Equals(r.Path, full, StringComparison.OrdinalIgnoreCase)))
        {
            ErrorMessage = "이미 등록된 경로입니다.";
            return;
        }
        _roots.Add(new RootItem(full));
        ErrorMessage = string.Empty;
    }

    public async Task RunAsync(AnalysisMode mode, CancellationToken ct = default)
    {
        if (IsRunning)
        {
            ErrorMessage = "분석이 이미 실행 중입니다.";
            return;
        }
        if (_roots.Count == 0)
        {
            ErrorMessage = "등록된 분석 폴더가 없습니다.";
            return;
        }
        var missing = _roots.FirstOrDefault(r => !Directory.Exists(r.Path));
        if (missing is not null)
        {
            ErrorMessage = $"경로가 존재하지 않습니다: {missing.Path}";
            return;
        }

        ErrorMessage = string.Empty;
        IsRunning = true;
        StatusText = "분석 실행 중 — 진행률·ETA 미산출";
        Summary = [];
        _recommendations = [];
        try
        {
            var report = await _runAnalysis(mode, ct).ConfigureAwait(false);
            Summary = BuildSummary(report);
            _recommendations = report.Retentions;
            DisplayRecommendations = report.Retentions.Select(ToDisplayRow).ToList();
            StatusText = $"완료 — 검증 구간 {report.Coverage.VerifiedIntervals}개 / {report.Coverage.VerifiedTotalUs / 1_000_000.0:F1}s (진행률·ETA 미산출)";
        }
        catch (OperationCanceledException)
        {
            StatusText = "취소됨";
        }
        catch (Exception e)
        {
            ErrorMessage = $"분석 실패: {e.Message}";
            StatusText = "실패";
        }
        finally
        {
            IsRunning = false;
        }
    }

    /// <summary>권장 행 → 표시 행(결정·근거를 사람이 읹는 말로 — PRD §15 reason 코드의 UI 표현).</summary>
    internal static RecommendDisplayRow ToDisplayRow(RetentionRecommendation r) => new(
        r.Decision,
        DecisionText(r.Decision),
        r.Reason,
        ReasonText(r.Reason),
        r.Path,
        DotColor(r.Decision));

    private static string DecisionText(string decision) => decision switch
    {
        "KEEP" => "유지",
        "QUARANTINE_CANDIDATE" => "격리 후보",
        "REVIEW" => "검토 필요",
        "HOLD" => "보류",
        _ => decision,
    };

    private static string ReasonText(string reason) => reason switch
    {
        "PARTIAL_FULLY_COVERED" => "다른 영상이 이 영상 전체를 포괄합니다",
        "PARTIAL_KEEPER" => "이 영상이 격리 후보의 내용을 포괄합니다",
        "PARTIAL_COVERAGE_INCOMPLETE" => "일치 구간 검증이 부족합니다 — 재분석하거나 검토하세요",
        "TRACK_MISMATCH" => "트랙 구성이 서로 다릅니다 — 수동 확인이 필요합니다",
        "TRACK_CONTENT_UNVERIFIED" => "오디오 일치 여부가 검증되지 않았습니다 — HOLD 유지",
        "EXACT_MATCH" => "바이트가 완전히 동일한 복제본입니다",
        "BACKUP_POLICY" => "백업 정책에 따라 유지됩니다",
        "PROTECTED" => "보호 대상 파일입니다",
        "KEEPER" => "동일 그룹의 보존 기준 파일입니다",
        _ => reason,
    };

    private static string DotColor(string decision) => decision switch
    {
        "KEEP" => "#3FB27F",
        "QUARANTINE_CANDIDATE" => "#D96C5F",
        "REVIEW" => "#D9A441",
        _ => "#8A8F98",
    };

    /// <summary>보고서 → 한글 요약 행(순수 — 단위 테스트 대상).</summary>
    public static IReadOnlyList<AnalysisSummaryRow> BuildSummary(AnalysisReport report)
    {
        var rows = new List<AnalysisSummaryRow>
        {
            new("분석 파일 수", report.Files.ToString()),
            new("정확 중복 그룹", report.ExactGroups.Count.ToString()),
            new("지문 후보 쌍", report.FingerprintCandidates.ToString()),
            new("교차 상충 쌍", report.CrossConflicts.ToString()),
            new("검증 승격 구간", report.VerifiedPromotions.ToString()),
            new("트랙 충돌 쌍", report.TrackConflicts.ToString()),
            new("품질 실측 쌍", report.MeasuredPairs.ToString()),
            new("검증 구간", $"{report.Coverage.VerifiedIntervals}개 / {report.Coverage.VerifiedTotalUs / 1_000_000.0:F1}s (후보 {report.Coverage.CandidateIntervals}개)"),
            new("미분석·실패 파일", (report.Unresolved + report.Failed).ToString()),
        };
        return rows;
    }
}

/// <summary>
/// §13 Scan control ViewModel — 읽기 전용 스캔 제어 (INV-04: 파일 작업 명령 없음).
/// - 오류는 ErrorMessage로 표시(예외 전파 금지 — §13 안정성 우선)
/// - 격리 실행은 QuarantineViewModel(승인 경로)로 분리되어 있다.
/// </summary>
public sealed class ScanControlViewModel
{
    private readonly Database _db;
    private readonly Scanner _scanner;
    private readonly ExactCandidateFinder _finder;
    private readonly List<RootItem> _roots = [];

    public ScanControlViewModel(Database db, Scanner scanner, ExactCandidateFinder finder)
    {
        _db = db;
        _scanner = scanner;
        _finder = finder;
    }

    public IReadOnlyList<RootItem> Roots => _roots;

    public string ErrorMessage { get; private set; } = string.Empty;

    public double ProgressPercent { get; private set; }

    public string ReadOnlyNotice { get; } =
        "읽기 전용 분석 모드 — 파일 작업 없음. 격리는 별도 사용자 승인 후에만 수행됩니다(INV-04).";

    public ScanMode Mode { get; set; } = ScanMode.Balanced;

    public void AddRoot(string path)
    {
        var full = Path.GetFullPath(path);
        if (!Directory.Exists(full))
        {
            ErrorMessage = "경로가 존재하지 않습니다.";
            return;
        }
        if (_roots.Any(r => string.Equals(r.Path, full, StringComparison.OrdinalIgnoreCase)))
        {
            ErrorMessage = "이미 등록된 경로입니다.";
            return;
        }
        _roots.Add(new RootItem(full));
        ErrorMessage = string.Empty;
    }

    public async Task StartScanAsync(CancellationToken ct = default)
    {
        if (_roots.Count == 0)
        {
            ErrorMessage = "등록된 스캔 루트가 없습니다.";
            return;
        }

        ErrorMessage = string.Empty;
        ProgressPercent = 0;
        try
        {
            // §13 스캔 제어 — 모드는 PRD §6 Quick/Balanced/Deep이며 본 MVP는 읽기 전용 스캔만 수행한다.
            foreach (var root in _roots)
            {
                ct.ThrowIfCancellationRequested();
                var rootId = _scanner.RegisterRoot(root.Path);
                _scanner.Scan(rootId);
            }
            _finder.FindCandidates(ct);
            ProgressPercent = 100;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ErrorMessage = $"스캔 실패: {e.Message}";
        }
        await Task.CompletedTask;
    }
}

/// <summary>
/// §13 Results ViewModel — 후보 목록 표시 + reason_code 필터.
/// XAML ListBox 가상화로 긴 목록을 처리한다(M16 virtualized list).
/// </summary>
public sealed class ResultsViewModel
{
    private IReadOnlyList<CandidateRow> _rows = [];

    public ResultsViewModel()
    {
    }

    public IReadOnlyList<CandidateRow> Rows => _rows;

    public string FilterReasonCode { get; set; } = string.Empty;

    public IReadOnlyList<CandidateRow> FilteredRows =>
        string.IsNullOrWhiteSpace(FilterReasonCode)
            ? _rows
            : _rows.Where(r => r.ReasonCode.Contains(FilterReasonCode, StringComparison.OrdinalIgnoreCase)).ToList();

    public void SetRows(IEnumerable<CandidateRow> rows) => _rows = rows.ToList();

    /// <summary>판정 코드 → 사용자 설명 매핑 (PRD §13 — 사람이 이해할 수 있는 설명, §22 한글).</summary>
    public static string DecisionLabel(string decision) => decision switch
    {
        "QuarantineCandidate" => "격리 후보",
        "Keep" => "유지",
        "Conflict" => "검토 필요",
        "Hold" => "보류",
        _ => decision,
    };
}

/// <summary>
/// §13 Quarantine ViewModel — 승인 경로 (INV-04·INV-05·AUD-003).
/// - Approve: DB 기록 plans.status='APPROVED' — **canonical digest 재계산 대조 후** 승인(불일치 거부).
///   승인 상태는 메모리가 아니라 DB에 기록되어 UI 우회 실행에도 동일하게 적용된다.
/// - 격리 실행은 SafeExecutor(스)가 수행하며 본 ViewModel은 planId·versionId 식별자만 전달한다 —
///   외부에서 조작된 PlanItem 객체를 통한 실행은 원천적으로 불가능하다(AUD-003).
/// - Restore: 격리 복구(안전 방향 작업).
/// </summary>
public sealed class QuarantineViewModel
{
    private readonly Database _db;

    public QuarantineViewModel(Database db) => _db = db;

    public bool IsApproved(string planId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT status FROM plans WHERE plan_id = $id;";
        cmd.Parameters.AddWithValue("$id", planId);
        return (cmd.ExecuteScalar() as string) == "APPROVED";
    }

    /// <summary>
    /// RGA-003 - 사용자에게 표시할 **최종 실행 스냅샷 digest**를 승인 전에 완성한다.
    /// 표시 digest와 실행 digest가 동일 체계(RecomputeApprovalSnapshot)이며 별도 생성·대체가 없다.
    /// </summary>
    public string GetApprovalDigest(string planId, string destinationRoot)
    {
        return PlanGate.RecomputeApprovalSnapshot(_db, planId, destinationRoot);
    }

    public bool Approve(string planId, string confirmedDigest, string destinationRoot)
    {
        // RGA-003 - 승인 digest 일원화: 사용자가 확인한 digest == 실행 스냅샷 digest여야 한다.
        // 승인 시점에 새로운 digest를 별도로 생성하여 대체하지 않는다.
        var recomputed = PlanGate.RecomputeApprovalSnapshot(_db, planId, destinationRoot);
        if (recomputed != confirmedDigest)
        {
            return false; // 표시된 실행 스냅샷과 불일치 - 거부(INV-05)
        }

        // RGA-003 - 승인 상태 변경과 KEEP 항목 갱신을 단일 트랜잭션으로 처리하고,
        // 조건부 UPDATE(DRY_RUN -> APPROVED)가 정확히 1행 갱신되는지 확인한다(재승인·경쟁 방지).
        using var tx = _db.Connection.BeginTransaction();
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE plans SET status = 'APPROVED', approved_at_utc = $t,
                    expires_at_utc = $exp, destination_root = $dest,
                    snapshot_digest = $digest
                WHERE plan_id = $id AND status = 'DRY_RUN';
                """;
            cmd.Parameters.AddWithValue("$id", planId);
            cmd.Parameters.AddWithValue("$digest", recomputed);
            cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("o"));
            cmd.Parameters.AddWithValue("$exp", DateTimeOffset.UtcNow.AddHours(24).ToString("o")); // 승인 만료 - 24시간(PRD §10.3.6)
            cmd.Parameters.AddWithValue("$dest", Path.GetFullPath(destinationRoot).ToLowerInvariant());
            // RGA-003 - 1행 조건부 갱신 확인: 이미 실행·폐기·불일치 계획은 승인되지 않는다.
            if (cmd.ExecuteNonQuery() != 1)
            {
                tx.Rollback();
                return false;
            }
        }
        using (var keep = _db.Connection.CreateCommand())
        {
            keep.Transaction = tx;
            // GA-003 - KEEP 항목은 유지 결정이 즉시 확정이므로 승인 시 EXECUTED로 마킹한다
            keep.CommandText = "UPDATE plan_items SET state = 'EXECUTED' WHERE plan_id = $p AND action = 'KEEP';";
            keep.Parameters.AddWithValue("$p", planId);
            keep.ExecuteNonQuery();
        }
        tx.Commit();
        return true;
    }

    public void RevokeApproval(string planId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE plans SET status = 'REVOKED' WHERE plan_id = $id AND status = 'APPROVED';";
        cmd.Parameters.AddWithValue("$id", planId);
        cmd.ExecuteNonQuery();
    }

    public Task<QuarantineOutcome> ExecuteAsync(string planId, string versionId, string quarantineRoot, SafeExecutor executor, CancellationToken ct = default)
    {
        // 승인 검증은 SafeExecutor 내부(DB 기반)에서도 수행된다 — UI 우회 실행에도 동일 적용(AUD-003).
        return Task.FromResult(executor.ExecuteQuarantine(planId, versionId, quarantineRoot, ct));
    }

    public Task<string> RestoreAsync(string quarantineId, Recovery recovery)
        => Task.FromResult(recovery.Restore(quarantineId));
}

/// <summary>
/// §13 Compare preview — 세그먼트 기반 A↔B 시간 매핑. 범위 밖은 null(미리보기 불가)로 표시한다.
/// </summary>
public sealed class ComparePreviewViewModel
{
    private IReadOnlyList<AlignedSegment> _segments = [];

    public void SetSegments(IReadOnlyList<AlignedSegment> segments) => _segments = segments;

    public long? MapAToB(long aTimeUs)
    {
        var segment = _segments.FirstOrDefault(s => aTimeUs >= s.AStartUs && aTimeUs <= s.AEndUs);
        return segment is null ? null : aTimeUs + segment.OffsetUs; // tB = tA + offset (T050 정의)
    }
}

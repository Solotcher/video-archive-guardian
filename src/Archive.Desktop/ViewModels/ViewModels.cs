using Archive.Application;
using Archive.Storage;
using System.IO;

namespace Archive.Desktop.ViewModels;

public enum ScanMode { Quick, Balanced, Deep }

public sealed record RootItem(string Path);

public sealed record CandidateRow(string VersionId, string Path, string Decision, string ReasonCode, double? CoverageRatio);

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

    public bool Approve(string planId, string confirmedDigest, string destinationRoot)
    {
        // AUD-003/GA-003 — canonical digest 재계산 후 대조(불일치 시 거부), 승인을 DB에 기록한다.
        var items = new RetentionPlanner(_db).LoadPlanItemsForDigest(planId);
        if (items is null)
        {
            return false; // 계획 없음
        }
        var recomputed = RetentionPlanner.RecomputeDigest(items);
        if (recomputed != confirmedDigest)
        {
            return false; // 표시된 계획 ≠ 실제 계획 — 승인 거부(INV-05)
        }

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            UPDATE plans SET status = 'APPROVED', approved_at_utc = $t,
                expires_at_utc = $exp, destination_root = $dest,
                snapshot_digest = $approval
            WHERE plan_id = $id AND snapshot_digest = $d;
            """;
        cmd.Parameters.AddWithValue("$id", planId);
        cmd.Parameters.AddWithValue("$d", confirmedDigest);
        cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("o"));
        cmd.Parameters.AddWithValue("$exp", DateTimeOffset.UtcNow.AddHours(24).ToString("o")); // 승인 만료 — 24시간(PRD §10.3.6 승인 digest 정책)
        cmd.Parameters.AddWithValue("$dest", Path.GetFullPath(destinationRoot).ToLowerInvariant());
        cmd.Parameters.AddWithValue("$approval", PlanGate.RecomputeApprovalSnapshot(_db, planId, destinationRoot));
        cmd.ExecuteNonQuery();

        // GA-003 — KEEP 항목은 유지 결정이 즉시 확정이므로 승인 시 EXECUTED로 마킹한다
        // (PROPOSED 잔존으로 계획이 영구 APPROVED에 남는 것을 방지).
        using var keep = _db.Connection.CreateCommand();
        keep.CommandText = "UPDATE plan_items SET state = 'EXECUTED' WHERE plan_id = $p AND action = 'KEEP';";
        keep.Parameters.AddWithValue("$p", planId);
        keep.ExecuteNonQuery();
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

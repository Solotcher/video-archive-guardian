using Archive.Application;
using Archive.Storage;

namespace Archive.Desktop.ViewModels;

public enum ScanMode { Quick, Balanced, Deep }

public sealed record RootItem(string Path);

public sealed record CandidateRow(string VersionId, string Path, string Decision, string ReasonCode, double? CoverageRatio);

/// <summary>
/// §13 Scan control ViewModel — 읽기 전용 스캔 제어 (INV-04: 파일 작업 명령 없음).
/// - 오류는 ErrorMessage로 표시(예외 전파 금지 — §13 안정성 우선)
/// - 진행률은 스캔 완료 기준 단일 표시(단계별 ETA는 후속)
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
/// §13 Quarantine ViewModel — 승인 경로를 가진 격리 제어 (INV-04·INV-05).
/// - **승인 없이는 격리가 실행되지 않는다** — 3중 guard: 미승인 거부 / 승인 계획에 없는 항목 거부 / 대상 아닌 항목 거부
/// - Approve: 사용자가 확인한 digest와 계획 digest가 일치할 때만 승인 — 불일치면 거부(INV-05, 표시 계획≠실제 계획)
/// - RevokeApproval: 계획 변경 시 승인 철회
/// - Restore: 격리 복구(안전 방향 작업 — 격리 승인과 별개, PRD §14.4)
/// </summary>
public sealed class QuarantineViewModel
{
    private PlanDraft? _approvedPlan;

    public bool IsApproved => _approvedPlan is not null;

    public string? ApprovedDigest => _approvedPlan?.SnapshotDigest;

    public bool Approve(PlanDraft plan, string confirmedDigest)
    {
        if (plan.SnapshotDigest != confirmedDigest)
        {
            return false; // 계획 digest 불일치 — 승인 거부(INV-05: 표시 계획 ≠ 실제 계획)
        }
        _approvedPlan = plan;
        return true;
    }

    public void RevokeApproval() => _approvedPlan = null;

    public Task<QuarantineOutcome> ExecuteAsync(PlanItem item, string quarantineRoot, SafeExecutor executor, CancellationToken ct = default)
    {
        // guard 1 — 승인 없이 실행 불가 (INV-04)
        if (_approvedPlan is null)
        {
            throw new InvalidOperationException("사용자 승인 없이는 격리를 실행할 수 없습니다(INV-04).");
        }
        // guard 2 — 승인된 계획에 포함된 항목인지
        if (_approvedPlan.Items.All(i => i.VersionId != item.VersionId))
        {
            throw new InvalidOperationException("승인된 계획에 없는 항목입니다.");
        }
        // guard 3 — 격리 대상 항목인지
        if (item.Action != PlanItemAction.QuarantineCandidate)
        {
            throw new InvalidOperationException($"격리 대상 항목이 아닙니다: {item.Action}");
        }

        return Task.FromResult(executor.ExecuteQuarantine(_approvedPlan, item, quarantineRoot, ct));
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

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
/// - 파일 작업 UI(격리·삭제)는 T061 범위이며 본 ViewModel에는 존재하지 않는다.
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

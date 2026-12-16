using Archive.Application;
using Archive.Storage;

// P1-013 — 읽기 전용 분석 CLI (next3.md §5 "CLI 우선 구현").
// 파일 이동·격리·복구 명령은意도적으로 노출하지 않는다(FileMutationGate 잠금 유지).
if (args.Length == 0 || args[0] != "analyze")
{
    Console.WriteLine("""
        Video Archive Guardian — 읽기 전용 분석 CLI (P1-013 증분)

        사용법:
          analyze <폴더1> [폴더2 ...]   인벤토리 수집 → 정확 중복 탐지 → 보존 권장 보고서 출력

        참고: 파일 이동·격리·복구 기능은 안전 잠금(P1-000)으로 비활성화되어 있으며 이 CLI에 노출되지 않습니다.
        """);
    return 1;
}

var folders = args.Skip(1).Where(a => Directory.Exists(a)).ToList();
if (folders.Count == 0)
{
    Console.WriteLine("오류: 존재하는 폴더를 지정하십시오.");
    return 2;
}

var dbPath = Path.Combine(Path.GetTempPath(), "vag-cli", $"analysis-{DateTime.UtcNow:yyyyMMdd-HHmmss}.db");
Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
using var db = Database.Open(dbPath);

var pipeline = new AnalysisPipeline(db);
var report = pipeline.Analyze(folders);

Console.WriteLine($"== 보존 권장 보고서 (읽기 전용) ==");
Console.WriteLine($"분석 파일 수      : {report.Files}");
Console.WriteLine($"정확 중복 그룹    : {report.ExactGroups.Count}");
Console.WriteLine($"지문 후보 쌍      : {report.FingerprintCandidates}");
Console.WriteLine($"정밀 검증 승격    : {report.VerifiedPromotions}");
Console.WriteLine($"트랙 충돌 쌍      : {report.TrackConflicts}");
Console.WriteLine($"검증 구간         : {report.Coverage.VerifiedIntervals}개 / {report.Coverage.VerifiedTotalUs / 1_000_000.0:F1}s (후보 {report.Coverage.CandidateIntervals}개)");
Console.WriteLine($"품질 실측 쌍      : {report.MeasuredPairs}");
foreach (var g in report.ExactGroups)
{
    Console.WriteLine($"  [{g.Key}]");
    foreach (var m in g.Members)
    {
        Console.WriteLine($"    - {m}");
    }
}
Console.WriteLine($"-- 보존 권장 --");
foreach (var r in report.Retentions)
{
    Console.WriteLine($"{r.Decision,20}  {r.Path}  ({r.Reason})");
}
Console.WriteLine($"미분석·실패 파일  : {report.Unresolved + report.Failed}");
Console.WriteLine($"파일 변경          : 없음(읽기 전용 모드 — P1-000 잠금 유지)");
return 0;

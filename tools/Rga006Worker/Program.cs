using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

// N4-08 후속(사용자 지시 §5) — RGA-006 장애 주입 격리 worker.
// 인자: --db <path> --root <dir> --quarantine <dir> --exit-phase <PHASE>
// 동작: 전용 scratch에서 스캔→정확 중복 dry-run 플랜→승인→ExecuteQuarantine 격리 실행.
//       operations.phase가 exit-phase에 도달하면 즉시 Environment.Exit(42) — 프로세스 사망 시
//       열린 핸들 소멸·미커밋 트랜잭션 폐기를 재현한다. exit-phase가 PREPARED면 승인 직후 종료.

var dbPath = GetArg("--db") ?? throw new ArgumentException("--db 누락");
var root = GetArg("--root") ?? throw new ArgumentException("--root 누락");
var quarantine = GetArg("--quarantine") ?? throw new ArgumentException("--quarantine 누락");
var exitPhase = GetArg("--exit-phase") ?? throw new ArgumentException("--exit-phase 누락");

using var db = Database.Open(dbPath);

// RGA-006 전용 — 장애 주입 하네스(tools/ 테스트 worker)이므로 FileMutationGate 해제 허용
// (InternalsVisibleTo Rga006Worker — Unit 테스트와 동일 목적, Desktop/CLI 해제 불가 원칙 유지)
FileMutationGate.SetUnlocked(true);

// 격리 대상 준비 — 정확 동일 복제본 2개(자체 생성 scratch만)
var sourceDir = Path.Combine(root, "src");
Directory.CreateDirectory(sourceDir);
var keeper = Path.Combine(sourceDir, "keeper.mkv");
var dup = Path.Combine(sourceDir, "dup.mkv");
File.WriteAllBytes(keeper, new byte[] { 1, 2, 3 });
File.WriteAllBytes(dup, new byte[] { 1, 2, 3 });

var scanner = new Scanner(db);
var rootId = scanner.RegisterRoot(sourceDir);
scanner.Scan(rootId);
new ExactCandidateFinder(db).FindCandidates();
var plan = new RetentionPlanner(db).CreateExactDryRunPlan();

// 승인 — 부모와 동일 흐름(스냅샷 재계산 후 일치 시 승인)
var digest = PlanGate.RecomputeApprovalSnapshot(db, plan.PlanId, quarantine);
if (!new QuarantineViewModel(db).Approve(plan.PlanId, digest, quarantine))
{
    var recomputed = PlanGate.RecomputeApprovalSnapshot(db, plan.PlanId, quarantine);
    Console.Error.WriteLine($"승인 실패 — 계산={digest.Substring(0, Math.Min(16, digest.Length))} 재계산={recomputed.Substring(0, Math.Min(16, recomputed.Length))}");
    return 1;
}
var candidate = plan.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate);

if (exitPhase == "PREPARED")
{
    // 승인 직후 — 격리 실행 전 프로세스 사망
    Console.Error.WriteLine("phase=PREPARED 도달 — 종료");
    return 42;
}

// phase 감지 — DB 폴링은 phase 전이가 너무 빨라 놓침(1차 실측) — SafeExecutor의
// 테스트 훅(OnPhaseReachedForTest — 동작 불변)으로 경계 도달을 확정 감지한다.
var executor = new SafeExecutor(db);
executor.OnPhaseReachedForTest = (opId, phase) =>
{
    if (phase == exitPhase)
    {
        Console.Error.WriteLine($"phase={exitPhase} 도달 — 종료");
        Environment.Exit(42);
    }
};

var outcome = executor.ExecuteQuarantine(plan.PlanId, candidate.VersionId, quarantine);

if (exitPhase == "COMMITTED")
{
    // 정상 완료 후 종료 — ReconcileAll이 Committed로 확인해야 한다
    Console.Error.WriteLine($"phase=COMMITTED 완료 — 종료 success={outcome.Success}");
    return 42;
}

Console.Error.WriteLine($"목표 phase 미도달 — 실행 결과 success={outcome.Success}");
return outcome.Success ? 0 : 3;

static string? GetArg(string name)
{
    var args = Environment.GetCommandLineArgs();
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

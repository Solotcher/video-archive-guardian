using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

/// <summary>
/// RGA-002 재현/검증 테스트 — 핸들 기반 파일 신원 검증.
/// 현재 SafeExecutor는 경로를 다시 열어 신원을 조회한다(경로 교체 시 다른 객체를 본다) —
/// 실제로 읽은 **열린 핸들**의 FILE_ID_INFO로 검증해야 하고, 조회 실패는 통과가 아니다(감사 결함).
/// </summary>
public class Rga002HandleIdentityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-rga002", Guid.NewGuid().ToString("N"), "src");
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-rga002", Guid.NewGuid().ToString("N"), "quarantine");
    private readonly Database _db;

    public Rga002HandleIdentityTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-rga002", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    private (string PlanId, string VersionId, string SourcePath, string KeeperPath) PrepareAndApprove()
    {
        File.WriteAllBytes(Path.Combine(_root, "keeper.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "dup.mkv"), new byte[] { 1, 2, 3 });
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        Assert.True(new QuarantineViewModel(_db).Approve(plan.PlanId, PlanGate.RecomputeApprovalSnapshot(_db, plan.PlanId, _quarantine), _quarantine));
        var candidate = plan.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate);
        return (plan.PlanId, candidate.VersionId, Path.Combine(_root, "keeper.mkv"), Path.Combine(_root, "dup.mkv"));
    }

    [Fact]
    public void RGA002_열린_핸들에서_FILE_ID_INFO를_조회한다()
    {
        var path = Path.Combine(_root, "h.mkv");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        using var handle = ExactHasher.OpenLockedRead(path);

        var fromHandle = NativeFileId.GetIdFromHandle(handle.SafeFileHandle);
        var fromPath = NativeFileId.GetId(path);

        Assert.NotNull(fromHandle);
        Assert.NotNull(fromPath);
        Assert.Equal(fromPath, fromHandle); // 동일 파일 객체 — 핸들과 경로의 신원 일치
    }

    [Fact]
    public void RGA002_닫힌_핸들의_신원_조회는_null이고_통과로_처리되지_않는다()
    {
        var path = Path.Combine(_root, "closed.mkv");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        var handle = ExactHasher.OpenLockedRead(path);
        var safe = handle.SafeFileHandle;
        handle.Dispose(); // 핸들 닫힘 — 조회 불가 상태

        Assert.Null(NativeFileId.GetIdFromHandle(safe));
        // 실행기 계약: 신원을 확인할 수 없으면 fail closed(예외) — 통과 처리 금지
    }

    [Fact]
    public void RGA002_핸들_rename_PoC가_파일_객체를_보존하며_이동한다()
    {
        var path = Path.Combine(_root, "poc.mkv");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        var fsIdBefore = ExactHasher.GetFsFileId(path);
        var target = Path.Combine(_root, "poc-renamed.mkv");

        // 일시적 공유 위반(백신 등 신규 파일 실시간 검사) 백오프 재시도 — PoC 동작 실측 목적
        var renamed = false;
        for (int attempt = 0; attempt < 5 && !renamed; attempt++)
        {
            using var handle = NativeFileId.OpenWithDeleteAccess(path);
            try
            {
                renamed = NativeFileId.RenameByHandle(handle, target);
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(400);
            }
        }

        Assert.True(renamed, "핸들 기반 rename 실패");
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(target));
        Assert.Equal(fsIdBefore, ExactHasher.GetFsFileId(target)); // 동일 파일 객체
    }

    [Fact]
    public void RGA002_소스_오픈_후_경로가_교체되면_이동_전에_거부된다()
    {
        var (planId, versionId, sourcePath, keeperPath) = PrepareAndApprove();
        var executor = new SafeExecutor(_db);

        // 소스 잠금 핸들 오픈 직후(읽기 검증 직후) 경로를 다른 내용의 파일로 교체
        executor.OnSourceOpenedForTest = () =>
        {
            File.WriteAllBytes(sourcePath, new byte[] { 9, 9, 9, 9 });
        };

        try
        {
            var outcome = executor.ExecuteQuarantine(planId, versionId, _quarantine);

            // 교체된 파일이 격이 대상이 아니므로 실행은 실패하고, 교체 파일은 원래 경로에 그대로 있어야 한다
            // (핸들 신원 기반: 읽은 객체 ≠ 경로 객체 → 이동 전 거부)
            Assert.False(outcome.Success, "경로 교체 파일이 격이 실행됨 — 감사 결함");
            Assert.True(File.Exists(sourcePath), "교체 파일이 이동되어버림 — 핸들 신원 검증 부재");
        }
        finally
        {
            executor.OnSourceOpenedForTest = null;
        }
    }
}

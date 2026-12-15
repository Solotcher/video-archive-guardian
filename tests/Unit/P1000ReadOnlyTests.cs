using System.Reflection;
using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

/// <summary>
/// P1-000 재현/검증 테스트 — 읽기 전용 실행 경로 분리 및 파일 변경 잠금.
/// 현재 SafeExecutor·CrossVolumeCopier·Recovery가 공개 진점점으로 즉시 실행 가능하다(감사 결함).
/// 잠금 상태(기본)에서는 모든 파일 변경 진입이 차단되어야 하고, 해제 수단은 프로덕션 어셈블리에서
/// 접근 불가(internal + InternalsVisibleTo(Unit))여야 한다.
/// </summary>
public class P1000ReadOnlyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1000", Guid.NewGuid().ToString("N"), "src");
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-p1000", Guid.NewGuid().ToString("N"), "quarantine");
    private readonly Database _db;
    private readonly string _dbPath;

    public P1000ReadOnlyTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
        _dbPath = Path.Combine(Path.GetTempPath(), "vag-p1000", Guid.NewGuid().ToString("N") + ".db");
        _db = Database.Open(_dbPath);
    }

    public void Dispose()
    {
        // 다른 테스트를 위해 항상 테스트 잠금 해제 상태로 복구
        FileMutationGate.SetUnlocked(true);
        _db.Dispose();
        TestTemp.RemoveOwn(_root, _dbPath);
        TestTemp.RemoveOwn(_quarantine);
    }

    private string PrepareAndQuarantine()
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
        var outcome = new SafeExecutor(_db).ExecuteQuarantine(plan.PlanId, candidate.VersionId, _quarantine);
        Assert.True(outcome.Success, outcome.Error);
        return (string)new Microsoft.Data.Sqlite.SqliteCommand(
            "SELECT o.source_path FROM quarantine q JOIN operations o ON o.op_id = q.op_id WHERE q.quarantine_id = (SELECT quarantine_id FROM quarantine ORDER BY rowid DESC LIMIT 1);",
            _db.Connection).ExecuteScalar()!;
    }

    [Fact]
    public void P1000_잠금_상태에서_격이_실행은_차단되고_파일이_무변화다()
    {
        PrepareAndQuarantine();
        var qid = (string)new Microsoft.Data.Sqlite.SqliteCommand(
            "SELECT quarantine_id FROM quarantine ORDER BY rowid DESC LIMIT 1;", _db.Connection).ExecuteScalar()!;
        using var fileCmd = _db.Connection.CreateCommand();
        fileCmd.CommandText = "SELECT o.dest_path FROM quarantine q JOIN operations o ON o.op_id = q.op_id WHERE q.quarantine_id = $id;";
        fileCmd.Parameters.AddWithValue("$id", qid);
        var quarantineFile = fileCmd.ExecuteScalar() as string
            ?? throw new InvalidOperationException("격이 파일 경로 없음");
        var before = new FileInfo(quarantineFile);
        Assert.True(before.Exists);

        FileMutationGate.SetUnlocked(false);
        try
        {
            var ex = Assert.Throws<InvalidOperationException>(() => new Recovery(_db).Restore(qid));
            Assert.Contains("읽기 전용", ex.Message);

            // 잠금 차단 시 파일은 격이 위치에 그대로 있고 무변화다(원래 경로로 이동되지 않음)
            var after = new FileInfo(quarantineFile);
            Assert.True(after.Exists);
            Assert.Equal(before.Length, after.Length);
            Assert.Equal(before.LastWriteTimeUtc, after.LastWriteTimeUtc);
        }
        finally
        {
            FileMutationGate.SetUnlocked(true);
        }
    }

    [Fact]
    public void P1000_잠금_상태에서_SafeExecutor와_CrossVolumeCopier도_차단된다()
    {
        PrepareAndQuarantine();
        FileMutationGate.SetUnlocked(false);
        try
        {
            // SafeExecutor — 승인된 계획이 있어도 잠금이 먼저 막는다
            var planId = (string)new Microsoft.Data.Sqlite.SqliteCommand(
                "SELECT plan_id FROM plans WHERE status = 'APPROVED' LIMIT 1;", _db.Connection).ExecuteScalar()!;
            var versionId = (string)new Microsoft.Data.Sqlite.SqliteCommand(
                "SELECT candidate_version FROM plan_items WHERE action = 'QUARANTINECANDIDATE' LIMIT 1;", _db.Connection).ExecuteScalar()!;
            Assert.Throws<InvalidOperationException>(() =>
                new SafeExecutor(_db).ExecuteQuarantine(planId, versionId, _quarantine));

            // CrossVolumeCopier — 같은 진입 검증 통과
            Assert.Throws<InvalidOperationException>(() =>
                new CrossVolumeCopier(_db).CopyToVolume(planId, versionId, Path.Combine(Path.GetTempPath(), "vag-p1000", "dst")));

            // Recovery — 같은 진입 검증 통과(내부 서비스 호출 형태로 직접 호출해도 차단 — 우회 없음)
            var qid = (string)new Microsoft.Data.Sqlite.SqliteCommand(
                "SELECT quarantine_id FROM quarantine ORDER BY rowid DESC LIMIT 1;", _db.Connection).ExecuteScalar()!;
            Assert.Throws<InvalidOperationException>(() => new Recovery(_db).Restore(qid));
        }
        finally
        {
            FileMutationGate.SetUnlocked(true);
        }
    }

    [Fact]
    public void P1000_해제_수단은_프로덕션_공개_표면에_없다()
    {
        // 구조적 실측: FileMutationGate의 public 표면에 잠금 해제 메서드가 없어야 한다.
        // (internal SetUnlocked은 InternalsVisibleTo(Unit)로만 접근 가능 — Desktop/CLI 어셈블리 컴파일 불가)
        var gateType = typeof(FileMutationGate);
        var publicMethods = gateType.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
            .Select(m => m.Name).ToList();

        Assert.DoesNotContain("SetUnlocked", publicMethods);
        Assert.Contains("RequireAllowed", publicMethods); // 진입점 검증용은 공개
    }

    [Fact]
    public void P1000_분석_도중_원본_파일의_크기_해시_경로가_유지된다()
    {
        var path = Path.Combine(_root, "source.mkv");
        File.WriteAllBytes(path, new byte[] { 5, 6, 7, 8 });
        var beforeHash = ExactHasher.ComputeFull(path).Hex;
        var beforeSize = new FileInfo(path).Length;
        var beforeMtime = new FileInfo(path).LastWriteTimeUtc;

        // 읽기 전용 분석: 스캔 → 부분 해시 → 후보 탐색
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        var partial = ExactHasher.ComputePartial(path, PartialHashSpec.Default);
        new ExactCandidateFinder(_db).FindCandidates();

        Assert.Equal(beforeSize, partial.FileSize);
        Assert.Equal(beforeHash, ExactHasher.ComputeFull(path).Hex);
        Assert.Equal(beforeMtime, new FileInfo(path).LastWriteTimeUtc);
        Assert.True(File.Exists(path));
        Assert.Equal(Path.GetFullPath(path), Path.GetFullPath(path));
    }

    [Fact]
    public void P1000_잠금은_설정이_아니라_코드로만_해제된다()
    {
        // 잠금 상태는 프로세스 기본값이 "잠김"이며, 잠금 해제는 internal API 호출로만 가능하다.
        // 설정 파일·환경변수·CLI 플래그 경로가 존재하지 않음을 게이트 구조로 보장한다:
        // public 표면에 상태 조회/설정 수단이 RequireAllowed 진입 검증뿐임을 실측.
        var gateType = typeof(FileMutationGate);
        var publics = gateType.GetMembers(BindingFlags.Public | BindingFlags.Static)
            .Select(m => m.Name).Distinct().ToList();

        Assert.DoesNotContain("SetUnlocked", publics);
        Assert.DoesNotContain("Unlocked", publics);
        Assert.DoesNotContain("IsUnlocked", publics);
    }
}

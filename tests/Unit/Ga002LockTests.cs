using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

/// <summary>
/// GA-002 재현/검증 테스트 — keeper 잠금 수명(작업 완료까지)과 파일 신원 기반 TOCTOU 방어.
/// </summary>
public class Ga002LockTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-ga002", Guid.NewGuid().ToString("N"), "src");
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-ga002", Guid.NewGuid().ToString("N"), "quarantine");
    private readonly Database _db;

    public Ga002LockTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-ga002", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-ga002"), recursive: true); } catch { }
    }

    private (string PlanId, string KeeperPath, string CandidatePath) Prepare(byte[] payload)
    {
        File.WriteAllBytes(Path.Combine(_root, "keeper.mkv"), payload);
        File.WriteAllBytes(Path.Combine(_root, "src.mkv"), payload);
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        var vm = new QuarantineViewModel(_db);
        Assert.True(vm.Approve(plan.PlanId, plan.SnapshotDigest, _quarantine));
        return (plan.PlanId, Path.Combine(_root, "keeper.mkv"), Path.Combine(_root, "src.mkv"));
    }

    private static string VersionIdOf(Database db, string path)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT v.version_id FROM file_versions v
            JOIN files f ON f.file_id = v.file_id
            JOIN paths p ON p.file_id = f.file_id
            WHERE p.original_path = $p;
            """;
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(path));
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("version 없음"));
    }

    [Fact]
    public void GA002_keeper_잠금은_쓰기와_삭제를_모두_차단한다()
    {
        var keeperPath = Path.Combine(_root, "keeper.mkv");
        File.WriteAllBytes(keeperPath, new byte[] { 1, 2, 3 });

        using var lockHandle = ExactHasher.OpenKeeperLockedRead(keeperPath);

        // 쓰기 시도 — 공유 위반으로 실패해야 한다(내용 변경 차단)
        Assert.ThrowsAny<IOException>(() =>
            File.WriteAllBytes(keeperPath, new byte[] { 9, 9, 9 }));
        // 삭제 시도 — 공유 위반으로 실패해야 한다(삭제 차단)
        Assert.ThrowsAny<IOException>(() => File.Delete(keeperPath));

        Assert.True(File.Exists(keeperPath));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(keeperPath)); // 무손상
    }

    [Fact]
    public void GA002_keeper_잠금은_rename도_차단한다()
    {
        var keeperPath = Path.Combine(_root, "keeper.mkv");
        File.WriteAllBytes(keeperPath, new byte[] { 1, 2, 3 });
        var target = Path.Combine(_root, "renamed.mkv");

        using var lockHandle = ExactHasher.OpenKeeperLockedRead(keeperPath);

        // rename 시도 — 삭제 공유가 없어 차단된다(경로 교체 방어)
        Assert.ThrowsAny<IOException>(() => File.Move(keeperPath, target));

        Assert.True(File.Exists(keeperPath));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void GA002_후보_신원_불일치시_거부된다()
    {
        var (planId, keeperPath, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        // DB의 files.fs_file_id를 조작 — 실행 시 실제 핸들 신원과 불일치해야 거부
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE files SET fs_file_id = 'vol0000-FAKE' WHERE fs_file_id LIKE 'vol%';";
            cmd.ExecuteNonQuery();
        }

        var vm = new QuarantineViewModel(_db);
        vm.Approve(planId, GetStoredDigest(planId), _quarantine);
        // GA-003부터 fs_file_id가 승인 스냅샷에 포함 — DB 조작은 digest 대조에서 먼저 차단된다.
        // 실행기의 핸들↔DB 신원 대조(GA-002)는 스냅샷 재계산 이후의 TOCTOU 구간 방어선으로 유지된다.
        Assert.Throws<InvalidOperationException>(() =>
            new SafeExecutor(_db).ExecuteQuarantine(planId, VersionIdOf(_db, candidatePath), _quarantine));

        Assert.True(File.Exists(candidatePath)); // 원본 유지
    }

    [Fact]
    public void GA002_keeper_신원_불일치시_거부된다()
    {
        var (planId, keeperPath, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        // keeper의 fs_file_id만 조작
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = """
                UPDATE files SET fs_file_id = 'vol0000-FAKE'
                WHERE file_id = (SELECT file_id FROM file_versions WHERE version_id =
                    (SELECT keeper_version FROM plan_dependencies LIMIT 1));
                """;
            cmd.ExecuteNonQuery();
        }

        var vm = new QuarantineViewModel(_db);
        vm.Approve(planId, GetStoredDigest(planId), _quarantine);
        // GA-003 — keeper fs_file_id도 스냅샷에 포함되어 digest 대조에서 먼저 차단된다.
        Assert.Throws<InvalidOperationException>(() =>
            new SafeExecutor(_db).ExecuteQuarantine(planId, VersionIdOf(_db, candidatePath), _quarantine));

        Assert.True(File.Exists(candidatePath));
        Assert.True(File.Exists(keeperPath)); // keeper 유지
    }

    [Fact]
    public void GA002_rename후_dest가_검증한_파일_객체를_가리킨다()
    {
        var (planId, keeperPath, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        // 원본 파일 객체 신원(파일 자체에서 FILE_ID_INFO 조회 — 경로 기반 조회와 무관)
        var candidateFsId = ExactHasher.GetFsFileId(candidatePath)
            ?? throw new InvalidOperationException("원본 신원 조회 실패");
        var candidateVersion = VersionIdOf(_db, candidatePath);

        var vm = new QuarantineViewModel(_db);
        vm.Approve(planId, GetStoredDigest(planId), _quarantine);
        var outcome = new SafeExecutor(_db).ExecuteQuarantine(planId, candidateVersion, _quarantine);
        Assert.True(outcome.Success, $"phase={outcome.Phase}, error={outcome.Error}");

        // 격이된 파일의 파일 객체 신원이 원본과 동일한지(파일 객체 추적 실측)
        var destFile = Directory.GetFiles(_quarantine).Single();
        var destFsId = ExactHasher.GetFsFileId(destFile);
        Assert.Equal(candidateFsId, destFsId);
    }

    [Fact]
    public void AUD001_회귀_정상_경로는_keeper_잠금_하에서도_격이가_완료된다()
    {
        var (planId, keeperPath, candidatePath) = Prepare(new byte[] { 1, 2, 3 });

        var vm = new QuarantineViewModel(_db);
        vm.Approve(planId, GetStoredDigest(planId), _quarantine);
        var outcome = new SafeExecutor(_db).ExecuteQuarantine(planId, VersionIdOf(_db, candidatePath), _quarantine);

        Assert.True(outcome.Success, $"phase={outcome.Phase}, error={outcome.Error}");
        Assert.False(File.Exists(candidatePath));
        Assert.True(File.Exists(keeperPath));
    }

    // ---- 헬퍼 ----

    private string GetStoredDigest(string planId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT snapshot_digest FROM plans WHERE plan_id = $id;";
        cmd.Parameters.AddWithValue("$id", planId);
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("plan 없음"));
    }

    private string GetFsFileIdOf(string path)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT f.fs_file_id FROM files f
            JOIN paths p ON p.file_id = f.file_id
            WHERE p.original_path = $p;
            """;
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(path));
        var current = cmd.ExecuteScalar() as string;
        // 격이 이동 후에는 paths가 옛 경로를 가리키므로 — 파일명 기반 조회 헬퍼 사용
        if (current is null)
        {
            return "(이동됨)";
        }
        return current;
    }
}

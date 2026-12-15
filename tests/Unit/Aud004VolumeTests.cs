using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

/// <summary>
/// AUD-004 재현/검증 테스트 — 볼륨 일련번호 기반 same-volume/교차 볼륨 분리.
/// resolver 주입으로 물리적 다른 볼륨 없이도 교차 시나리오를 검증한다.
/// resolver 규약: 경로에 "dst"가 포함되면 볼륨 B, 아니면 볼륨 A.
/// </summary>
public class Aud004VolumeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-aud004", Guid.NewGuid().ToString("N"), "src");
    private readonly string _destRoot = Path.Combine(Path.GetTempPath(), "vag-aud004", Guid.NewGuid().ToString("N"), "dst");

    public Aud004VolumeTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_destRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-aud004"), recursive: true); } catch { }
    }

    private static Database NewDb() =>
        Database.Open(Path.Combine(Path.GetTempPath(), "vag-aud004", Guid.NewGuid().ToString("N") + ".db"));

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

    /// <summary>동일 내용 2파일 → 스캔 → 후보 → 계획 → 승인(DB APPROVED) — planId·후보 경로 반환</summary>
    private (Database Db, string PlanId, string CandidatePath) Prepare(string? destinationRoot = null)
    {
        var db = NewDb();
        File.WriteAllBytes(Path.Combine(_root, "file_a.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "file_b.mkv"), new byte[] { 1, 2, 3 });
        var scanner = new Scanner(db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(db).FindCandidates();
        var plan = new RetentionPlanner(db).CreateExactDryRunPlan();
        var vm = new QuarantineViewModel(db);
        Assert.True(vm.Approve(plan.PlanId, plan.SnapshotDigest, destinationRoot ?? _destRoot));
        return (db, plan.PlanId, Path.Combine(_root, "file_b.mkv"));
    }

    // resolver 규약: 경로에 "dst" → 볼륨 B, 그 외(검증 실행 시 "src"의 볼륨) → 볼륨 A
    private static readonly Func<string, ulong?> CrossResolver =
        p => p.Contains("dst", StringComparison.OrdinalIgnoreCase) ? VolB : VolA;

    private const ulong VolA = 0xAAAA_1111_2222_3333;
    private const ulong VolB = 0xBBBB_4444_5555_6666;

    [Fact]
    public void AUD004_교차_볼륨을_same_volume_rename_경로로_전달하면_거부된다()
    {
        var (db, planId, candidatePath) = Prepare();
        var executor = new SafeExecutor(db, volumeResolver: CrossResolver); // src=A, dst=B

        var e = Assert.Throws<InvalidOperationException>(() =>
            executor.ExecuteQuarantine(planId, VersionIdOf(db, candidatePath), _destRoot));
        Assert.Contains("볼륨", e.Message);
        Assert.True(File.Exists(candidatePath)); // 원본 유지
    }

    [Fact]
    public void AUD004_동일_볼륨을_cross_volume_복사로_전달하면_거부된다()
    {
        var (db, planId, candidatePath) = Prepare();
        var copier = new CrossVolumeCopier(db, volumeResolver: _ => VolA); // src도 dst도 볼륨 A

        var e = Assert.Throws<InvalidOperationException>(() =>
            copier.CopyToVolume(planId, VersionIdOf(db, candidatePath), _destRoot));
        Assert.Contains("볼륨", e.Message);
    }

    [Fact]
    public void AUD004_cross_volume_정상_경로는_resolver_다른_serial에서_통과한다()
    {
        var (db, planId, candidatePath) = Prepare();
        var copier = new CrossVolumeCopier(db, volumeResolver: CrossResolver);

        var outcome = copier.CopyToVolume(planId, VersionIdOf(db, candidatePath), _destRoot);

        Assert.True(outcome.Success, $"phase={outcome.Phase}, error={outcome.Error}");
        Assert.True(File.Exists(candidatePath)); // 원본 유지(MVP)
    }

    [Fact]
    public void AUD004_볼륨_판별_실패시_fail_closed_한다()
    {
        var (db, planId, candidatePath) = Prepare();
        var executor = new SafeExecutor(db, volumeResolver: _ => null);

        var e = Assert.Throws<InvalidOperationException>(() =>
            executor.ExecuteQuarantine(planId, VersionIdOf(db, candidatePath), _destRoot));
        Assert.Contains("볼륨", e.Message);
        Assert.True(File.Exists(candidatePath));
    }

    [Fact]
    public void AUD004_격이_루트가_스캔_루트_하위면_거부된다()
    {
        var (db, planId, candidatePath) = Prepare(Path.Combine(_root, "quarantine-inside"));
        var executor = new SafeExecutor(db, volumeResolver: CrossResolver, freeSpaceResolver: _ => long.MaxValue);
        var insideQuarantine = Path.Combine(_root, "quarantine-inside");

        var e = Assert.Throws<InvalidOperationException>(() =>
            executor.ExecuteQuarantine(planId, VersionIdOf(db, candidatePath), insideQuarantine));
        Assert.Contains("스캔", e.Message);
        Assert.True(File.Exists(candidatePath));
    }

    [Fact]
    public void AUD004_dest_여유_공간_부족시_거부된다()
    {
        var (db, planId, candidatePath) = Prepare();
        var copier = new CrossVolumeCopier(db,
            volumeResolver: CrossResolver,
            freeSpaceResolver: p => p.Contains("dst", StringComparison.OrdinalIgnoreCase) ? 0 : long.MaxValue);

        var e = Assert.Throws<InvalidOperationException>(() =>
            copier.CopyToVolume(planId, VersionIdOf(db, candidatePath), _destRoot));
        Assert.Contains("공간", e.Message);
    }

    [Fact]
    public void AUD004_junction_하위_경로의_볼륨은_대상_볼륨으로_판별된다_우회_방어()
    {
        var targetDir = Directory.CreateDirectory(Path.Combine(_root, "real-target"));
        var targetFile = Path.Combine(targetDir.FullName, "inner.mkv");
        File.WriteAllBytes(targetFile, new byte[] { 1 });
        var link = Path.Combine(_root, "link");
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "cmd.exe", $"/c mklink /J \"{link}\" \"{targetDir.FullName}\"")
        { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true }))
        {
            p!.WaitForExit();
            Assert.Equal(0, p.ExitCode);
        }

        var direct = ExactHasher.GetVolumeSerial(targetFile)
            ?? throw new InvalidOperationException("판별 실패");
        var viaJunction = ExactHasher.GetVolumeSerial(Path.Combine(link, "inner.mkv"))
            ?? throw new InvalidOperationException("판별 실패");

        Assert.Equal(direct, viaJunction); // junction 우회에도 실제 볼륨이 반환됨
    }

    [Fact]
    public void AUD004_기본_resolver로_정상_same_volume_실행은_회귀가_없다()
    {
        var db = NewDb();
        File.WriteAllBytes(Path.Combine(_root, "file_a.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "file_b.mkv"), new byte[] { 1, 2, 3 });
        var scanner = new Scanner(db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(db).FindCandidates();
        var plan = new RetentionPlanner(db).CreateExactDryRunPlan();
        var vm = new QuarantineViewModel(db);
        Assert.True(vm.Approve(plan.PlanId, plan.SnapshotDigest, _destRoot));

        var executor = new SafeExecutor(db); // 기본 resolver(NativeFileId)
        var outcome = executor.ExecuteQuarantine(plan.PlanId,
            VersionIdOf(db, Path.Combine(_root, "file_b.mkv")), _destRoot);

        Assert.True(outcome.Success, $"phase={outcome.Phase}, error={outcome.Error}");
    }
}

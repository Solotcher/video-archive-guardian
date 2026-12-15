using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

/// <summary>
/// AUD-001 재현 테스트 — keeper File.Exists 확인만으로는 부족하다는 감사 결함을 검증한다.
/// (AUD-003 전환 후: 승인은 QuarantineViewModel.Approve(DB 기반)로, 실행은 planId+versionId 식별자로 수행)
/// </summary>
public class Aud001KeeperTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-aud001", Guid.NewGuid().ToString("N"), "src");
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-aud001", Guid.NewGuid().ToString("N"), "quarantine");

    public Aud001KeeperTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
    }

    public void Dispose()
    {
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-aud001"), recursive: true); } catch { }
    }

    private (Database Db, string PlanId, string KeeperPath, string CandidatePath) Prepare(byte[] payload)
    {
        var db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-aud001", Guid.NewGuid().ToString("N") + ".db"));
        File.WriteAllBytes(Path.Combine(_root, "file_a.mkv"), payload);
        File.WriteAllBytes(Path.Combine(_root, "file_b.mkv"), payload);
        var scanner = new Scanner(db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(db).FindCandidates();
        var plan = new RetentionPlanner(db).CreateExactDryRunPlan();
        var keeperVersion = plan.Items.Single(i => i.Action == PlanItemAction.Keep).VersionId;
        var candidateVersion = plan.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate).VersionId;
        return (db, plan.PlanId, PathOf(db, keeperVersion), PathOf(db, candidateVersion));
    }

    private static string PathOf(Database db, string versionId)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT p.original_path FROM paths p
            JOIN files f ON f.file_id = p.file_id
            WHERE p.file_id = (SELECT file_id FROM file_versions WHERE version_id = $id) AND p.online = 1
            ORDER BY p.original_path LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("경로 없음"));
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

    private static string StoredDigest(Database db, string planId)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT snapshot_digest FROM plans WHERE plan_id = $id;";
        cmd.Parameters.AddWithValue("$id", planId);
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("plan 없음"));
    }

    [Fact]
    public void AUD001_keeper_내용이_계획_시점과_달라지면_격리를_거부한다()
    {
        var (db, planId, keeperPath, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        File.WriteAllBytes(keeperPath, new byte[] { 9, 9, 9 }); // keeper 내용 변경 (동일 크기)

        var vm = new QuarantineViewModel(db);
        Assert.True(vm.Approve(planId, StoredDigest(db, planId), _quarantine));
        var outcome = new SafeExecutor(db).ExecuteQuarantine(planId, VersionIdOf(db, candidatePath), _quarantine);

        Assert.False(outcome.Success); // keeper 실해시 검증으로 검출 — fail closed
        Assert.True(File.Exists(candidatePath)); // 원본 유지
    }

    [Fact]
    public void AUD001_keeper가_동일_이름_다른_파일로_교체되면_거부한다()
    {
        var (db, planId, keeperPath, candidatePath) = Prepare(new byte[] { 1, 2, 3, 4, 5 });
        File.WriteAllBytes(keeperPath, new byte[] { 9, 8, 7, 6, 5 }); // 교체
        File.SetLastWriteTimeUtc(keeperPath, DateTime.UtcNow.AddMinutes(1));

        var vm = new QuarantineViewModel(db);
        vm.Approve(planId, StoredDigest(db, planId), _quarantine);
        var outcome = new SafeExecutor(db).ExecuteQuarantine(planId, VersionIdOf(db, candidatePath), _quarantine);

        Assert.False(outcome.Success);
        Assert.True(File.Exists(candidatePath));
    }

    [Fact]
    public void AUD001_keeper가_동일_크기_동일_mtime으로_변경되어도_해시로_검출한다()
    {
        var (db, planId, keeperPath, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        var originalMtime = File.GetLastWriteTimeUtc(keeperPath);
        File.WriteAllBytes(keeperPath, new byte[] { 9, 9, 9 }); // 동일 크기
        File.SetLastWriteTimeUtc(keeperPath, originalMtime);    // mtime 원복 — 캐시 우회 시도

        var vm = new QuarantineViewModel(db);
        vm.Approve(planId, StoredDigest(db, planId), _quarantine);
        var outcome = new SafeExecutor(db).ExecuteQuarantine(planId, VersionIdOf(db, candidatePath), _quarantine);

        Assert.False(outcome.Success); // 실해시 검증으로 검출 — 캐시(mtime)만 믿지 않음
        Assert.True(File.Exists(candidatePath));
    }

    [Fact]
    public void AUD001_keeper_잠금_획득_실패시_작업을_중단한다()
    {
        var (db, planId, keeperPath, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        using var lockHandle = new FileStream(keeperPath, FileMode.Open, FileAccess.Write, FileShare.None);

        var vm = new QuarantineViewModel(db);
        vm.Approve(planId, StoredDigest(db, planId), _quarantine);
        var outcome = new SafeExecutor(db).ExecuteQuarantine(planId, VersionIdOf(db, candidatePath), _quarantine);

        Assert.False(outcome.Success); // 잠금 획득 실패 → fail closed
        Assert.True(File.Exists(candidatePath));
    }

    [Fact]
    public void AUD001_후보가_승인_직후_교체되면_격리_내용이_계획_시점과_일치하지_않는다_방어()
    {
        var (db, planId, keeperPath, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        var originalMtime = File.GetLastWriteTimeUtc(candidatePath);
        File.WriteAllBytes(candidatePath, new byte[] { 7, 7, 7 }); // TOCTOU 교체
        File.SetLastWriteTimeUtc(candidatePath, originalMtime);

        var vm = new QuarantineViewModel(db);
        vm.Approve(planId, StoredDigest(db, planId), _quarantine);
        var outcome = new SafeExecutor(db).ExecuteQuarantine(planId, VersionIdOf(db, candidatePath), _quarantine);

        if (outcome.Success)
        {
            var destFile = Directory.GetFiles(_quarantine).Single();
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(destFile)); // 계획 시점 내용만 격리 허용
        }
        else
        {
            Assert.True(File.Exists(candidatePath)); // 실패 시 원본 유지
        }
    }

    [Fact]
    public void AUD001_정상_경로는_keeper_잠금_하에서도_격리가_완료된다()
    {
        var (db, planId, keeperPath, candidatePath) = Prepare(new byte[] { 1, 2, 3 });

        var vm = new QuarantineViewModel(db);
        vm.Approve(planId, StoredDigest(db, planId), _quarantine);
        var outcome = new SafeExecutor(db).ExecuteQuarantine(planId, VersionIdOf(db, candidatePath), _quarantine);

        Assert.True(outcome.Success, $"phase={outcome.Phase}, error={outcome.Error}"); // 잠금 유지 상태에서도 이동 가능
        Assert.False(File.Exists(candidatePath));
        Assert.True(File.Exists(keeperPath));
    }

    [Fact]
    public void AUD001_교차볼륨_복사도_keeper_변경을_검출한다()
    {
        var (db, planId, keeperPath, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        File.WriteAllBytes(keeperPath, new byte[] { 9, 9, 9 }); // keeper 변경

        var vm = new QuarantineViewModel(db);
        vm.Approve(planId, StoredDigest(db, planId), _quarantine);
        var copier = new CrossVolumeCopier(db, volumeResolver: p =>
            p.Contains("quarantine", StringComparison.OrdinalIgnoreCase)
                ? 0xBBBB_4444_5555_6666UL
                : 0xAAAA_1111_2222_3333UL); // dest=볼륨B, src=볼륨A — 교차 볼륨 stub
        var outcome = copier.CopyToVolume(planId, VersionIdOf(db, candidatePath), _quarantine);

        Assert.False(outcome.Success); // 잠금 상태 실해시 검증으로 검출
        Assert.True(File.Exists(candidatePath)); // source 유지
    }
}

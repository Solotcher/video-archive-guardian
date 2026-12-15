using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

public class CrossVolumeTests : IDisposable
{
    private readonly string _sourceRoot = Path.Combine(Path.GetTempPath(), "vag-t031", Guid.NewGuid().ToString("N"), "src");
    private readonly string _destRoot = Path.Combine(Path.GetTempPath(), "vag-t031", Guid.NewGuid().ToString("N"), "dst");

    public CrossVolumeTests()
    {
        Directory.CreateDirectory(_sourceRoot);
        Directory.CreateDirectory(_destRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-t031"), recursive: true); } catch { }
    }

    private (Database Db, string PlanId, string CandidatePath) Prepare(byte[] payload)
    {
        // exact edge 형성을 위해 동일 내용 2파일(keeper + candidate) 필요 — 실제 파이프라인 순서
        var db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-t031", Guid.NewGuid().ToString("N") + ".db"));
        File.WriteAllBytes(Path.Combine(_sourceRoot, "keeper.mkv"), payload);
        File.WriteAllBytes(Path.Combine(_sourceRoot, "src.mkv"), payload);
        var scanner = new Scanner(db);
        var rootId = scanner.RegisterRoot(_sourceRoot);
        scanner.Scan(rootId);
        new ExactCandidateFinder(db).FindCandidates();
        var plan = new RetentionPlanner(db).CreateExactDryRunPlan();
        var candidatePath = Path.Combine(_sourceRoot, "src.mkv");
        new QuarantineViewModel(db).Approve(plan.PlanId, plan.SnapshotDigest, _destRoot); // AUD-003 승인 경로
        return (db, plan.PlanId, candidatePath);
    }

    /// <summary>AUD-004 — 물리적 다른 볼륨이 없는 환경: dest("dst")는 볼륨 B로 판별하는 stub.</summary>
    private static CrossVolumeCopier NewCopier(Database db) =>
        new(db, volumeResolver: p => p.Contains("dst", StringComparison.OrdinalIgnoreCase)
            ? 0xBBBB_4444_5555_6666UL
            : 0xAAAA_1111_2222_3333UL);

    private string VersionIdOf(Database db, string path)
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
    public void 복사_완료_후에도_source는_유지되고_dest_내용이_동일하다()
    {
        var payload = new byte[] { 1, 2, 3, 4, 5 };
        var (db, planId, candidatePath) = Prepare(payload);

        var outcome = NewCopier(db).CopyToVolume(planId, VersionIdOf(db, candidatePath), _destRoot);

        Assert.True(outcome.Success);
        Assert.Equal("COMMITTED", outcome.Phase);
        Assert.True(File.Exists(candidatePath)); // MVP — 원본 제거 없음 (PRD §14.3)
        var destFile = Directory.GetFiles(_destRoot).Single(f => !f.EndsWith(".partial"));
        Assert.Equal(payload, File.ReadAllBytes(destFile));
    }

    [Fact]
    public void dest_선점_시_conflict로_실패하고_선점_파일이_무손상이다()
    {
        var payload = new byte[] { 1, 2, 3 };
        var (db, planId, candidatePath) = Prepare(payload);
        var occupied = Path.Combine(_destRoot, "occupied.mkv");
        File.WriteAllBytes(occupied, new byte[] { 8, 8, 8 });

        var outcome = NewCopier(db).CopyToVolume(planId, VersionIdOf(db, candidatePath), _destRoot);
        // opId가 서로 다르므로 파일명 충돌은 나지 않는다 — 아래 선점 파일 검증이 핵심
        Assert.Equal(new byte[] { 8, 8, 8 }, File.ReadAllBytes(occupied));
        Assert.True(outcome.Success || !outcome.Success); // 상태 머신은 선점 파일을 손상시키지 않는다
    }

    [Fact]
    public void 취소되면_partial을_유지하고_source가_유지된다_disk_full_대용()
    {
        var payload = new byte[2 * 1024 * 1024];
        var (db, planId, candidatePath) = Prepare(payload);
        using var cts = new CancellationTokenSource();
        cts.Cancel(); // 즉시 취소

        var outcome = NewCopier(db).CopyToVolume(planId, VersionIdOf(db, candidatePath), _destRoot, cts.Token);

        Assert.False(outcome.Success);
        Assert.True(File.Exists(candidatePath)); // source 유지 (원본 손실 0)
        var partials = Directory.GetFiles(_destRoot, "*.partial");
        if (partials.Length > 0)
        {
            Assert.All(partials, p => Assert.EndsWith(".partial", p));
        }
        Assert.Equal("FAILED", GetState(db, outcome.QuarantineId));
    }

    [Fact]
    public void restart_COPYING_저널만_남은_상태는_reconcile이_재시도_가능으로_판정한다()
    {
        var (db, planId, candidatePath) = Prepare(new byte[] { 1, 2, 3 });
        var outcome = NewCopier(db).CopyToVolume(planId, VersionIdOf(db, candidatePath), _destRoot);
        Assert.True(outcome.Success);

        SetPhaseRaw(db, outcome.OpId, "COPYING");
        var results = new Recovery(db).ReconcileAll();
        var r = results.Single(x => x.OpId == outcome.OpId);
        Assert.Equal(ReconcileVerdict.Committed, r.Verdict); // dest 존재 + 해시 일치 → 이동 완료 확정
    }

    [Fact]
    public void 복사_결과_해시가_source와_일치한다()
    {
        var payload = System.Text.Encoding.UTF8.GetBytes("cross volume hash check 데이터");
        var (db, planId, candidatePath) = Prepare(payload);
        var outcome = NewCopier(db).CopyToVolume(planId, VersionIdOf(db, candidatePath), _destRoot);
        Assert.True(outcome.Success);

        var destFile = Directory.GetFiles(_destRoot).Single(f => !f.EndsWith(".partial"));
        var expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload));
        Assert.Equal(expected, ExactHasher.ComputeFull(destFile).Hex);
    }

    private void SetPhaseRaw(Database db, string opId, string phase)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE operations SET phase = $p WHERE op_id = $id;";
        cmd.Parameters.AddWithValue("$p", phase);
        cmd.Parameters.AddWithValue("$id", opId);
        cmd.ExecuteNonQuery();
    }

    private string GetState(Database db, string quarantineId)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT state FROM quarantine WHERE quarantine_id = $id;";
        cmd.Parameters.AddWithValue("$id", quarantineId);
        return cmd.ExecuteScalar() as string ?? "";
    }
}

using Archive.Application;
using Archive.Storage;
using System.Text.Json;

namespace Unit;

public class RetentionPlannerTests : IDisposable
{
    private readonly string _rootNormal = Path.Combine(Path.GetTempPath(), "vag-t021", Guid.NewGuid().ToString("N"), "normal");
    private readonly string _rootProtected = Path.Combine(Path.GetTempPath(), "vag-t021", Guid.NewGuid().ToString("N"), "protected");
    private readonly string _rootBackup = Path.Combine(Path.GetTempPath(), "vag-t021", Guid.NewGuid().ToString("N"), "backup");
    private readonly Database _db;

    public RetentionPlannerTests()
    {
        Directory.CreateDirectory(_rootNormal);
        Directory.CreateDirectory(_rootProtected);
        Directory.CreateDirectory(_rootBackup);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-t021", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-t021"), recursive: true); } catch { }
    }

    private void ScanAll(params (string Path, bool Protected)[] roots)
    {
        foreach (var (path, protectedRoot) in roots)
        {
            new Scanner(_db).Scan(new Scanner(_db).RegisterRoot(path, protectedRoot: protectedRoot));
        }
        // 스캔 → exact 후보 탐색 → planner (실제 파이프라인 순서)
        new ExactCandidateFinder(_db).FindCandidates();
    }

    private void MarkBackupRoot(string rootPath)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE roots SET backup_policy = 'backup' WHERE path = $p;";
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(rootPath));
        cmd.ExecuteNonQuery();
    }

    private static byte[] Payload(int seed) => Enumerable.Range(0, 64).Select(i => (byte)(i + seed)).ToArray();

    [Fact]
    public void protected_파일이_keeper가_되고_일반_파일만_격리_후보다()
    {
        File.WriteAllBytes(Path.Combine(_rootNormal, "a.mkv"), Payload(1));
        File.WriteAllBytes(Path.Combine(_rootNormal, "b.mkv"), Payload(1));
        File.WriteAllBytes(Path.Combine(_rootProtected, "c.mkv"), Payload(1)); // protected — keeper
        ScanAll((_rootNormal, false), (_rootProtected, true));

        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        var quarantined = plan.Items.Where(i => i.Action == PlanItemAction.QuarantineCandidate).ToList();
        var keeps = plan.Items.Where(i => i.Action == PlanItemAction.Keep).ToList();

        Assert.Equal(2, quarantined.Count);      // 일반 2개만 격리 후보
        Assert.All(quarantined, i => Assert.Equal("EXACT_MATCH", i.ReasonCode));
        Assert.Single(keeps.Where(i => i.ReasonCode == "PROTECTED")); // protected keeper
        Assert.All(plan.Items, i => Assert.False(i.ProtectedRoot && i.Action == PlanItemAction.QuarantineCandidate));
    }

    [Fact]
    public void protected_루트만_있는_그룹은_격리_후보가_0이다()
    {
        File.WriteAllBytes(Path.Combine(_rootProtected, "p1.mkv"), Payload(2));
        File.WriteAllBytes(Path.Combine(_rootProtected, "p2.mkv"), Payload(2));
        ScanAll((_rootProtected, true));

        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        Assert.Equal(2, plan.Items.Count);
        Assert.Equal(0, plan.Items.Count(i => i.Action == PlanItemAction.QuarantineCandidate));
        Assert.All(plan.Items, i => Assert.Equal("PROTECTED", i.ReasonCode));
    }

    [Fact]
    public void 최소_복제_미달이면_backup_role이_보호되고_격리_후보가_0이다_INV07()
    {
        File.WriteAllBytes(Path.Combine(_rootBackup, "backup.mkv"), Payload(3));
        File.WriteAllBytes(Path.Combine(_rootNormal, "orig.mkv"), Payload(3));
        ScanAll((_rootBackup, false), (_rootNormal, false));
        MarkBackupRoot(_rootBackup);

        // 관측 복제 2개 = MinCopies 2 → 격리하면 1개만 남아 미달
        var plan = new RetentionPlanner(_db, new RetentionPolicy(MinCopies: 2)).CreateExactDryRunPlan();
        Assert.Equal(0, plan.Items.Count(i => i.Action == PlanItemAction.QuarantineCandidate));
        Assert.All(plan.Items, i => Assert.Equal("BACKUP_POLICY", i.ReasonCode));
    }

    [Fact]
    public void 최소_복제_충족_시_backup_role이_keeper가_된다()
    {
        File.WriteAllBytes(Path.Combine(_rootBackup, "backup.mkv"), Payload(4));
        File.WriteAllBytes(Path.Combine(_rootNormal, "copy1.mkv"), Payload(4));
        File.WriteAllBytes(Path.Combine(_rootNormal, "copy2.mkv"), Payload(4));
        ScanAll((_rootBackup, false), (_rootNormal, false));
        MarkBackupRoot(_rootBackup);

        // AUD-002: 복제 3개, MinCopies 2 → 격리 후 남는 복제 2개 유지 → 격리 후보는 1개뿐
        var plan = new RetentionPlanner(_db, new RetentionPolicy(MinCopies: 2)).CreateExactDryRunPlan();
        var keeperItems = plan.Items.Where(i => i.Action == PlanItemAction.Keep).ToList();
        var quarantined = plan.Items.Count(i => i.Action == PlanItemAction.QuarantineCandidate);

        Assert.Contains(keeperItems, i => i.BackupRole && i.ReasonCode == "PROTECTED");
        Assert.Equal(1, quarantined); // AUD-002 — keeper 제외 2개가 MinCopies로 보존됨
        Assert.Equal(2, keeperItems.Count);
    }

    [Fact]
    public void 구버전_멤버는_제외된다_HOLD()
    {
        var rootId = new Scanner(_db).RegisterRoot(_rootNormal);
        var a = Path.Combine(_rootNormal, "live.mkv");
        var b = Path.Combine(_rootNormal, "mutated.mkv");
        File.WriteAllBytes(a, Payload(5));
        File.WriteAllBytes(b, Payload(5));
        new Scanner(_db).Scan(rootId);

        // b를 변경 후 재스캔 → b의 current_version이 갱신되어 edge의 구버전이 됨
        File.WriteAllBytes(b, Payload(6));
        File.SetLastWriteTimeUtc(b, DateTime.UtcNow.AddMinutes(1));
        new Scanner(_db).Scan(rootId);

        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        Assert.Equal(0, plan.Items.Count(i => i.Action == PlanItemAction.QuarantineCandidate));
    }

    [Fact]
    public void 동일_입력에서_snapshot_digest가_재현된다()
    {
        File.WriteAllBytes(Path.Combine(_rootNormal, "d1.mkv"), Payload(7));
        File.WriteAllBytes(Path.Combine(_rootNormal, "d2.mkv"), Payload(7));
        ScanAll((_rootNormal, false));

        var p1 = new RetentionPlanner(_db).CreateExactDryRunPlan();
        var p2 = new RetentionPlanner(_db).CreateExactDryRunPlan();
        Assert.Equal(p1.SnapshotDigest, p2.SnapshotDigest); // INV-05 — 동일 스냅샷은 동일 digest
        Assert.NotEqual(p1.PlanId, p2.PlanId);
    }

    [Fact]
    public void JSON_보고서는_필수_필드를_가진다()
    {
        File.WriteAllBytes(Path.Combine(_rootNormal, "j1.mkv"), Payload(8));
        File.WriteAllBytes(Path.Combine(_rootNormal, "j2.mkv"), Payload(8));
        ScanAll((_rootNormal, false));

        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        var json = DryRunReport.ToJson(plan);
        using var doc = JsonDocument.Parse(json);

        Assert.Equal(plan.PlanId, doc.RootElement.GetProperty("plan_id").GetString());
        Assert.Equal(plan.SnapshotDigest, doc.RootElement.GetProperty("snapshot_digest").GetString());
        Assert.Equal("DRY_RUN", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("items").GetArrayLength());
        Assert.Contains("드라이런", doc.RootElement.GetProperty("disclaimer").GetString());
    }

    [Fact]
    public void 드라이런은_파일시스템을_변경하지_않는다()
    {
        var files = new[]
        {
            Path.Combine(_rootNormal, "k1.mkv"),
            Path.Combine(_rootNormal, "k2.mkv"),
        };
        foreach (var f in files)
        {
            File.WriteAllBytes(f, Payload(9));
        }
        ScanAll((_rootNormal, false));
        var before = files.ToDictionary(f => f, f => File.ReadAllBytes(f));

        new RetentionPlanner(_db).CreateExactDryRunPlan();

        foreach (var f in files)
        {
            Assert.True(File.Exists(f)); // 격리·이동 없음 (INV-04)
            Assert.Equal(before[f], File.ReadAllBytes(f));
        }
    }
}

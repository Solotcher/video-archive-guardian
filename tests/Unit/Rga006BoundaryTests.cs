using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

/// <summary>
/// RGA-006 — 실행 경계별 장애 시뮬레이션(RENAMED 직후·VERIFIED_DEST 직후).
/// 실제 프로세스 강제 종료 대신 저널 phase와 파일 상태를 경계 직후와 동일하게 조작해 재개 판정을 실측한다.
/// </summary>
public class Rga006BoundaryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-rga006", Guid.NewGuid().ToString("N"), "src");
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-rga006", Guid.NewGuid().ToString("N"), "quarantine");
    private readonly Database _db;

    public Rga006BoundaryTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-rga006", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    private (string OpId, string SourcePath, string DestPath, string Hash) QuarantineTo(string phase)
    {
        File.WriteAllBytes(Path.Combine(_root, "keeper.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "dup.mkv"), new byte[] { 1, 2, 3 });
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        Assert.True(new QuarantineViewModel(_db).Approve(plan.PlanId,
            new QuarantineViewModel(_db).GetApprovalDigest(plan.PlanId, _quarantine), _quarantine));
        var candidate = plan.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate);
        var outcome = new SafeExecutor(_db).ExecuteQuarantine(plan.PlanId, candidate.VersionId, _quarantine);
        Assert.True(outcome.Success, outcome.Error);

        // 실행 완료 상태에서 경계 직후로 되돌린다: phase 조작(파일 위치는 저널 기록 유지)
        var opId = outcome.OpId;
        var destPath = Directory.GetFiles(_quarantine).Single();
        var sourcePath = (string)new Microsoft.Data.Sqlite.SqliteCommand(
            "SELECT source_path FROM operations WHERE op_id = '" + opId + "';", _db.Connection).ExecuteScalar()!;
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE operations SET phase = $p WHERE op_id = $id;";
            cmd.Parameters.AddWithValue("$p", phase);
            cmd.Parameters.AddWithValue("$id", opId);
            cmd.ExecuteNonQuery();
        }
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE quarantine SET state = 'PENDING' WHERE op_id = $id;";
            cmd.Parameters.AddWithValue("$id", opId);
            cmd.ExecuteNonQuery();
        }
        return (opId, sourcePath, destPath, "039058C6F2C0CB492C533B0A4D14EF77CC0F78ABCCCED5287D84A1A2011CFB81");
    }

    [Fact]
    public void RGA006_RENAMED_직후_크래시는_dest만_존재해_재시작_시_Committed로_확정된다()
    {
        var (opId, sourcePath, destPath, _) = QuarantineTo("RENAMED");

        var results = new Recovery(_db).ReconcileAll();
        var mine = Assert.Single(results, r => r.OpId == opId);
        Assert.Equal(ReconcileVerdict.Committed, mine.Verdict);
        Assert.False(File.Exists(sourcePath));
        Assert.True(File.Exists(destPath));
    }

    [Fact]
    public void RGA006_VERIFIED_DEST_직후_양쪽_존재는_복구_요구로_보존된다()
    {
        var (opId, sourcePath, destPath, _) = QuarantineTo("VERIFIED_DEST");

        // 크래시 재현: rename 후 원본이 재출현(둘 다 존재) — 자동 삭제 금지(INV-06)
        File.WriteAllBytes(sourcePath, new byte[] { 1, 2, 3 });
        File.WriteAllBytes(destPath, new byte[] { 1, 2, 3 });

        var results = new Recovery(_db).ReconcileAll();
        var mine = Assert.Single(results, r => r.OpId == opId);
        Assert.Equal(ReconcileVerdict.RecoveryRequired, mine.Verdict);
        Assert.True(File.Exists(sourcePath)); // 둘 다 보존
        Assert.True(File.Exists(destPath));
    }
}

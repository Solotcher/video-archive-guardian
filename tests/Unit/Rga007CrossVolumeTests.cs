using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

/// <summary>
/// RGA-007 검증 — 교차 볼륨 복구 코드 경로(검증 복사) 실측.
/// 실제 타 물리 볼륨이 없는 환경이므로 volumeResolver 주입으로 교차 판정을 만들어
/// .partial 복사 → 해시 검증 → rename → 원본 삭제 경로를 실행·실측한다.
/// 실제 물리 타 볼륨에서의 실측은 별도 환경 과제로 남는다(문서화).
/// </summary>
public class Rga007CrossVolumeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-rga007", Guid.NewGuid().ToString("N"), "src");
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-rga007", Guid.NewGuid().ToString("N"), "quarantine");
    private readonly Database _db;

    public Rga007CrossVolumeTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-rga007", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    [Fact]
    public void RGA007_교차볼륨_복구는_검증_복사_경로로_완료된다()
    {
        File.WriteAllBytes(Path.Combine(_root, "keeper.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "dup.mkv"), new byte[] { 1, 2, 3 });
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        var vm = new QuarantineViewModel(_db);
        Assert.True(vm.Approve(plan.PlanId, vm.GetApprovalDigest(plan.PlanId, _quarantine), _quarantine));
        var candidate = plan.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate);
        var outcome = new SafeExecutor(_db).ExecuteQuarantine(plan.PlanId, candidate.VersionId, _quarantine);
        Assert.True(outcome.Success, outcome.Error);

        // resolver: 격이 위치와 원래 경로가 서로 다른 볼륨인 것으로 판정 → 검증 복사 경로 강제
        var qid = (string)new Microsoft.Data.Sqlite.SqliteCommand(
            "SELECT quarantine_id FROM quarantine ORDER BY rowid DESC LIMIT 1;", _db.Connection).ExecuteScalar()!;
        ulong volA = 0xA, volB = 0xB;
        var recovery = new Recovery(_db, volumeResolver: p =>
            p.Contains("quarantine", StringComparison.OrdinalIgnoreCase) ? volA : volB);

        var restored = recovery.Restore(qid);

        // 복구 완료: 원래 경로에 내용 보존, 격이 위치는 비움, .partial 잔여 없음
        Assert.True(File.Exists(restored));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(restored));
        Assert.False(File.Exists(restored + ".partial"));
        Assert.Empty(Directory.GetFiles(_quarantine));
        Assert.Equal("039058C6F2C0CB492C533B0A4D14EF77CC0F78ABCCCED5287D84A1A2011CFB81",
            ExactHasher.ComputeFull(restored).Hex);
    }
}

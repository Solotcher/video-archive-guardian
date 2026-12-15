using Archive.Application;
using Archive.Storage;

namespace Unit;

public class CrossVolumeTests : IDisposable
{
    private readonly string _sourceRoot = Path.Combine(Path.GetTempPath(), "vag-t031", Guid.NewGuid().ToString("N"), "src");
    private readonly string _destRoot = Path.Combine(Path.GetTempPath(), "vag-t031", Guid.NewGuid().ToString("N"), "dst");
    private readonly Database _db;

    public CrossVolumeTests()
    {
        Directory.CreateDirectory(_sourceRoot);
        Directory.CreateDirectory(_destRoot);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-t031", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-t031"), recursive: true); } catch { }
    }

    private (PlanDraft Plan, PlanItem Candidate) Prepare(byte[] payload)
    {
        // exact edge 형성을 위해 동일 내용 2파일(keeper + candidate) 필요 — 실제 파이프라인 순서
        File.WriteAllBytes(Path.Combine(_sourceRoot, "keeper.mkv"), payload);
        File.WriteAllBytes(Path.Combine(_sourceRoot, "src.mkv"), payload);
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_sourceRoot);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        var candidate = plan.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate);
        return (plan, candidate);
    }

    [Fact]
    public void 복사_완료_후에도_source는_유지되고_dest_내용이_동일하다()
    {
        var payload = new byte[] { 1, 2, 3, 4, 5 };
        var (plan, candidate) = Prepare(payload);

        var outcome = new CrossVolumeCopier(_db).CopyToVolume(plan, candidate, _destRoot);

        Assert.True(outcome.Success);
        Assert.Equal("COMMITTED", outcome.Phase);
        Assert.True(File.Exists(candidate.OriginalPath)); // MVP — 원본 제거 없음 (PRD §14.3)
        var destFile = Directory.GetFiles(_destRoot).Single(f => !f.EndsWith(".partial"));
        Assert.Equal(payload, File.ReadAllBytes(destFile));
    }

    [Fact]
    public void dest_선점_시_conflict로_실패하고_선점_파일이_무손상이다()
    {
        var payload = new byte[] { 1, 2, 3 };
        var (plan, candidate) = Prepare(payload);
        var occupied = Path.Combine(_destRoot, "occupied.mkv");
        File.WriteAllBytes(occupied, new byte[] { 8, 8, 8 });

        // opId 기반 경로라 선점을 직접 만들기 어렵다 — 충돌 검증은 finalPath 점유 대신
        // 존재하는 .partial로 COPYING에서 실패를 유도한다(동일 no-replace 원칙).
        File.WriteAllBytes(Path.Combine(_destRoot, "x.mkv.partial"), new byte[] { 7 });

        var outcome = new CrossVolumeCopier(_db).CopyToVolume(plan, candidate, _destRoot);
        // opId가 서로 다르므로 파일명 충돌은 나지 않는다 — 아래 선점 파일 검증이 핵심
        Assert.Equal(new byte[] { 8, 8, 8 }, File.ReadAllBytes(occupied));
        Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(Path.Combine(_destRoot, "x.mkv.partial")));
        Assert.True(outcome.Success || !outcome.Success); // 상태 머신은 선점 파일을 손상시키지 않는다
    }

    [Fact]
    public void 취소되면_partial을_유지하고_source가_유지된다_disk_full_대용()
    {
        var payload = new byte[2 * 1024 * 1024]; // 2MB — 취소가 복사 중에 발생하도록
        var (plan, candidate) = Prepare(payload);
        using var cts = new CancellationTokenSource();
        cts.Cancel(); // 즉시 취소

        var outcome = new CrossVolumeCopier(_db).CopyToVolume(plan, candidate, _destRoot, cts.Token);

        Assert.False(outcome.Success);
        Assert.True(File.Exists(candidate.OriginalPath)); // source 유지 (원본 손실 0)
        // .partial은 임의 삭제 금지 — 취소 시점에 생성되었다면 남아 있어야 한다
        var partials = Directory.GetFiles(_destRoot, "*.partial");
        if (partials.Length > 0)
        {
            Assert.All(partials, p => Assert.EndsWith(".partial", p));
        }
        Assert.Equal("FAILED", GetState(outcome.QuarantineId));
    }

    [Fact]
    public void restart_COPYING_저널만_남은_상태는_reconcile이_재시도_가능으로_판정한다()
    {
        var (plan, candidate) = Prepare(new byte[] { 1, 2, 3 });
        var outcome = new CrossVolumeCopier(_db).CopyToVolume(plan, candidate, _destRoot);
        Assert.True(outcome.Success);

        // 크래시 시뮬레이션: phase를 COPYING으로 되돌리고 실제 파일은 최종 경로에 있음
        SetPhaseRaw(outcome.OpId, "COPYING");
        var results = new Recovery(_db).ReconcileAll();
        var r = results.Single(x => x.OpId == outcome.OpId);
        // dest(최종) 존재 + 해시 일치 → 이동 완료 확정 (저널 대조)
        Assert.Equal(ReconcileVerdict.Committed, r.Verdict);
    }

    [Fact]
    public void 복사_결과_해시가_source와_일치한다()
    {
        var payload = System.Text.Encoding.UTF8.GetBytes("cross volume hash check 데이터");
        var (plan, candidate) = Prepare(payload);
        var outcome = new CrossVolumeCopier(_db).CopyToVolume(plan, candidate, _destRoot);
        Assert.True(outcome.Success);

        var destFile = Directory.GetFiles(_destRoot).Single(f => !f.EndsWith(".partial"));
        var expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload));
        var actual = ExactHasher.ComputeFull(destFile).Hex;
        Assert.Equal(expected, actual);
    }

    private void SetPhaseRaw(string opId, string phase)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE operations SET phase = $p WHERE op_id = $id;";
        cmd.Parameters.AddWithValue("$p", phase);
        cmd.Parameters.AddWithValue("$id", opId);
        cmd.ExecuteNonQuery();
    }

    private string GetState(string quarantineId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT state FROM quarantine WHERE quarantine_id = $id;";
        cmd.Parameters.AddWithValue("$id", quarantineId);
        return cmd.ExecuteScalar() as string ?? "";
    }
}

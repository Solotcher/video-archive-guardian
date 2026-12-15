using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

public class QuarantineViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-t061", Guid.NewGuid().ToString("N"), "src");
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-t061", Guid.NewGuid().ToString("N"), "quarantine");
    private readonly Database _db;
    private readonly QuarantineViewModel _vm;
    private readonly SafeExecutor _executor;

    public QuarantineViewModelTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-t061", Guid.NewGuid().ToString("N") + ".db"));
        _vm = new QuarantineViewModel(_db);
        _executor = new SafeExecutor(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-t061"), recursive: true); } catch { }
    }

    private (string PlanId, string KeeperPath, string CandidatePath) PreparePipeline()
    {
        File.WriteAllBytes(Path.Combine(_root, "file_a.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "file_b.mkv"), new byte[] { 1, 2, 3 });
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        var keeperVersion = plan.Items.Single(i => i.Action == PlanItemAction.Keep).VersionId;
        var candidateVersion = plan.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate).VersionId;
        return (plan.PlanId, PathOf(keeperVersion), PathOf(candidateVersion));
    }

    private string PathOf(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT p.original_path FROM paths p
            JOIN files f ON f.file_id = p.file_id
            WHERE p.file_id = (SELECT file_id FROM file_versions WHERE version_id = $id) AND p.online = 1
            ORDER BY p.original_path LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("경로 없음"));
    }

    private string VersionIdOf(string path)
    {
        using var cmd = _db.Connection.CreateCommand();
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
    public async Task AUD003_미승인_상태에서_실행하면_거부된다_INV04()
    {
        var (planId, keeperPath, candidatePath) = PreparePipeline();

        var e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _vm.ExecuteAsync(planId, VersionIdOf(candidatePath), _quarantine, _executor));
        Assert.Contains("승인", e.Message);
        Assert.True(File.Exists(candidatePath)); // 원본 유지
    }

    [Fact]
    public void AUD003_digest가_일치하면_승인되고_DB에_기록된다()
    {
        var (planId, _, _) = PreparePipeline();

        Assert.True(_vm.Approve(planId, GetStoredDigest(planId), _quarantine));
        Assert.True(_vm.IsApproved(planId));

        using var cmd = _db.Connection.CreateCommand(); // 승인이 DB에 기록됨(AUD-003 — UI 우회 방어)
        cmd.CommandText = "SELECT status FROM plans WHERE plan_id = $id;";
        cmd.Parameters.AddWithValue("$id", planId);
        Assert.Equal("APPROVED", cmd.ExecuteScalar() as string);
    }

    [Fact]
    public void AUD003_digest가_불일치하면_승인이_거부된다_INV05()
    {
        var (planId, _, _) = PreparePipeline();

        Assert.False(_vm.Approve(planId, "다른-digest", _quarantine));
        Assert.False(_vm.IsApproved(planId));
    }

    [Fact]
    public async Task 승인_후_end_to_end_격리가_완료된다()
    {
        var (planId, keeperPath, candidatePath) = PreparePipeline();
        Assert.True(_vm.Approve(planId, GetStoredDigest(planId), _quarantine));

        var outcome = await _vm.ExecuteAsync(planId, VersionIdOf(candidatePath), _quarantine, _executor);

        Assert.True(outcome.Success);
        Assert.Equal("COMMITTED", outcome.Phase);
        Assert.False(File.Exists(candidatePath)); // 격리됨
        Assert.True(File.Exists(keeperPath));     // keeper 유지
    }

    [Fact]
    public async Task AUD003_승인을_철회하면_실행이_거부된다()
    {
        var (planId, _, candidatePath) = PreparePipeline();
        Assert.True(_vm.Approve(planId, GetStoredDigest(planId), _quarantine));
        _vm.RevokeApproval(planId);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _vm.ExecuteAsync(planId, VersionIdOf(candidatePath), _quarantine, _executor));
        Assert.True(File.Exists(candidatePath));
    }

    [Fact]
    public async Task AUD003_격리_대상이_아닌_항목은_거부된다()
    {
        var (planId, keeperPath, _) = PreparePipeline();
        Assert.True(_vm.Approve(planId, GetStoredDigest(planId), _quarantine));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _vm.ExecuteAsync(planId, VersionIdOf(keeperPath), _quarantine, _executor)); // KEEP 항목 격리 시도
    }

    [Fact]
    public async Task AUD003_콘텐츠_유사성_후보는_자동_격리_경로와_분리되어_있다()
    {
        // reason_code가 EXACT_MATCH가 아닌 항목은 SafeExecutor가 거부한다 — 현재 파이프라인은
        // exact만 생성하므로, 방어 로직을 조작된 항목 삽입으로 검증한다.
        var (planId, _, candidatePath) = PreparePipeline();
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE plan_items SET reason_code = 'CONTENT_MATCH' WHERE plan_id = $p AND action = 'QUARANTINECANDIDATE';";
            cmd.Parameters.AddWithValue("$p", planId);
            cmd.ExecuteNonQuery();
        }
        // reason 변경은 digest 불일치를 유발 — 승인 거부로 연결되어야 한다(INV-05 연동)
        Assert.False(_vm.Approve(planId, GetStoredDigest(planId), _quarantine));
    }

    [Fact]
    public async Task restore는_원래_경로로_복구한다_end_to_end()
    {
        var (planId, keeperPath, candidatePath) = PreparePipeline();
        Assert.True(_vm.Approve(planId, GetStoredDigest(planId), _quarantine));
        var outcome = await _vm.ExecuteAsync(planId, VersionIdOf(candidatePath), _quarantine, _executor);
        Assert.True(outcome.Success);

        var restoredPath = await _vm.RestoreAsync(outcome.QuarantineId, new Recovery(_db));

        Assert.Equal(Path.GetFullPath(candidatePath), Path.GetFullPath(restoredPath));
        Assert.True(File.Exists(restoredPath));
        Assert.False(Directory.GetFiles(_quarantine).Any()); // dest 소멸
    }

    private string GetStoredDigest(string planId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT snapshot_digest FROM plans WHERE plan_id = $id;";
        cmd.Parameters.AddWithValue("$id", planId);
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("plan 없음"));
    }
}

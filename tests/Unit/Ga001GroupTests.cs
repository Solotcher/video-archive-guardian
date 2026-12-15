using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

/// <summary>
/// GA-001 재현 테스트 — PlanGate.KeeperVersions(planId)가 전체 KEEP을 반환해
/// 서로 다른 내용의 중복 그룹 2개가 하나의 계획에 포함되면 정상 실행이 실패하는 감사 결함.
/// </summary>
public class Ga001GroupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-ga001", Guid.NewGuid().ToString("N"));
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-ga001", Guid.NewGuid().ToString("N"), "quarantine");
    private readonly Database _db;

    public Ga001GroupTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-ga001", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    private string VersionIdToPath(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT p.original_path FROM paths p
            JOIN files f ON f.file_id = p.file_id
            WHERE p.file_id = (SELECT file_id FROM file_versions WHERE version_id = $id) AND p.online = 1
            ORDER BY p.original_path LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("온라인 경로 없음"));
    }

    private void WriteAll(params (string Name, byte[] Data)[] files)
    {
        foreach (var (name, data) in files)
        {
            File.WriteAllBytes(Path.Combine(_root, name), data);
        }
    }

    [Fact]
    public void GA001_서로_다른_해시_그룹_2개가_있어도_그룹별_격이가_가능하다()
    {
        // 그룹1(내용 X): a1=keeper, a2=후보 / 그룹2(내용 Y): b1=keeper, b2=후보 — 하나의 계획
        WriteAll(
            ("a1.mkv", new byte[] { 1, 1 }),
            ("a2.mkv", new byte[] { 1, 1 }),
            ("b1.mkv", new byte[] { 2, 2 }),
            ("b2.mkv", new byte[] { 2, 2 }));
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        Assert.True(new QuarantineViewModel(_db).Approve(plan.PlanId, PlanGate.RecomputeApprovalSnapshot(_db, plan.PlanId, _quarantine), _quarantine));

        var executor = new SafeExecutor(_db);
        // 간헐 실패 진단 — 중복 후보가 나타나면 항목·DB 상태를 실패 메시지로 덤프한다
        // 파일명 정확 비교 — 전체 경로 Contains는 임시 GUID에 "a2"가 포함될 때 오탐(간헐 실패 원인)
        var matchesA2 = plan.Items.Where(i => i.Action == PlanItemAction.QuarantineCandidate
            && Path.GetFileName(i.OriginalPath) == "a2.mkv").ToArray();
        Assert.True(matchesA2.Length == 1, Diagnose("a2", matchesA2, plan));
        var candidateA2 = matchesA2[0];
        var outcome1 = executor.ExecuteQuarantine(plan.PlanId, candidateA2.VersionId, _quarantine);
        Assert.True(outcome1.Success, $"그룹1 격이 실패(감사 결함): {outcome1.Error}");

        var matchesB2 = plan.Items.Where(i => i.Action == PlanItemAction.QuarantineCandidate
            && Path.GetFileName(i.OriginalPath) == "b2.mkv").ToArray();
        Assert.True(matchesB2.Length == 1, Diagnose("b2", matchesB2, plan));
        var candidateB2 = matchesB2[0];
        var outcome2 = executor.ExecuteQuarantine(plan.PlanId, candidateB2.VersionId, _quarantine);
        Assert.True(outcome2.Success, $"그룹2 격이 실패(감사 결함 — 다른 그룹 keeper와 대조): {outcome2.Error}");

        Assert.Equal(2, Directory.GetFiles(_quarantine).Length);
    }

    /// <summary>간헐 실패 진단 — 계획 항목·candidate_edges·버전 수를 문자열로 덤프한다.</summary>
    private string Diagnose(string tag, PlanItem[] matches, PlanDraft plan)
    {
        using var edges = _db.Connection.CreateCommand();
        edges.CommandText = "SELECT version_a, version_b FROM candidate_edges ORDER BY version_a;";
        var edgeDump = new List<string>();
        using (var r = edges.ExecuteReader())
        {
            while (r.Read())
            {
                edgeDump.Add($"{r.GetString(0)[..8]}~{r.GetString(1)[..8]}");
            }
        }
        using var vers = _db.Connection.CreateCommand();
        vers.CommandText = "SELECT p.original_path, COUNT(v.version_id) FROM paths p JOIN file_versions v ON v.file_id = p.file_id GROUP BY p.file_id ORDER BY p.original_path;";
        var verDump = new List<string>();
        using (var r = vers.ExecuteReader())
        {
            while (r.Read())
            {
                verDump.Add($"{Path.GetFileName(r.GetString(0))}={r.GetInt64(1)}");
            }
        }
        return $"{tag} 후보 {matches.Length}개(전체 {plan.Items.Count}항목) — items: {string.Join(" | ", plan.Items.Select(i => $"{i.Action}:{Path.GetFileName(i.OriginalPath)}:{i.VersionId[..8]}"))} — edges: {string.Join(",", edgeDump)} — 버전수: {string.Join(",", verDump)}";
    }

    [Fact]
    public void GA001_후보에_keeper_의존_관계가_없으면_실행을_거부한다()
    {
        WriteAll(("x1.mkv", new byte[] { 1, 1 }), ("x2.mkv", new byte[] { 1, 1 }));
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        Assert.True(new QuarantineViewModel(_db).Approve(plan.PlanId, PlanGate.RecomputeApprovalSnapshot(_db, plan.PlanId, _quarantine), _quarantine));

        // plan_dependencies를 임의 삭제 — keeper 의존 관계 상실(조작 시나리오)
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM plan_dependencies;";
            cmd.ExecuteNonQuery();
        }


        var candidate = plan.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate);
        var e = Assert.Throws<InvalidOperationException>(() =>
            new SafeExecutor(_db).ExecuteQuarantine(plan.PlanId, candidate.VersionId, _quarantine));
        // GA-003부터는 keeper 의존 관계가 승인 스냅샷에 포함되므로, 조작은 digest 대조에서 먼저,
        // 스냅샷이 일치하는 경우(예: 계획 생성 결함)에만 "keeper 의존 관계" fail closed에 도달한다.
        Assert.True(e.Message.Contains("keeper") || e.Message.Contains("변경"),
            $"keeper 의존 없음이 거부되지 않음: {e.Message}");
    }

    [Fact]
    public void GA001_오프라인_keeper는_조회_제외로_검증을_통과하지_못한다()
    {
        WriteAll(("k.mkv", new byte[] { 1, 1 }), ("d.mkv", new byte[] { 1, 1 }));
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        Assert.True(new QuarantineViewModel(_db).Approve(plan.PlanId, PlanGate.RecomputeApprovalSnapshot(_db, plan.PlanId, _quarantine), _quarantine));

        // AUD-002/GA-001 — 실제 keeper(plan 판정 기준) 경로를 오프라인 표기 + 파일 삭제
        var keeperVersion = plan.Items.Single(i => i.Action == PlanItemAction.Keep).VersionId;
        var keeperPath = VersionIdToPath(keeperVersion); // 오프라인 표기 전에 경로 확보
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = """
                UPDATE paths SET online = 0
                WHERE file_id = (SELECT file_id FROM file_versions WHERE version_id = $v);
                """;
            cmd.Parameters.AddWithValue("$v", keeperVersion);
            cmd.ExecuteNonQuery();
        }
        File.Delete(keeperPath);

        var candidate = plan.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate);
        var outcome = new SafeExecutor(_db).ExecuteQuarantine(plan.PlanId, candidate.VersionId, _quarantine);
        Assert.False(outcome.Success); // 오프라인 keeper 소실 — 실패해야 한다
    }

    [Fact]
    public void GA001_계획에_MinCopies가_기록된다()
    {
        WriteAll(("m1.mkv", new byte[] { 1, 1 }), ("m2.mkv", new byte[] { 1, 1 }), ("m3.mkv", new byte[] { 1, 1 })); // 3개 — 격이 후보 존재 시나리오
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db, new RetentionPolicy(MinCopies: 2)).CreateExactDryRunPlan();

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT reserve_state FROM plan_dependencies LIMIT 1;";
        var reserve = cmd.ExecuteScalar() as string;
        Assert.True(reserve is not null && reserve.Contains("MINCOPIES=2"), $"reserve_state={reserve} — MinCopies 미기록(감사 결함)");

    }

    [Fact]
    public void GA001_동일_후보를_포함한_두_승인_계획의_중복_실행은_거부된다()
    {
        WriteAll(("d1.mkv", new byte[] { 1, 1 }), ("d2.mkv", new byte[] { 1, 1 }));
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan1 = new RetentionPlanner(_db).CreateExactDryRunPlan();
        var plan2 = new RetentionPlanner(_db).CreateExactDryRunPlan(); // 동일 후보를 포함한 두 번째 계획
        var vm = new QuarantineViewModel(_db);
        Assert.True(vm.Approve(plan1.PlanId, vm.GetApprovalDigest(plan1.PlanId, _quarantine), _quarantine));
        Assert.True(vm.Approve(plan2.PlanId, vm.GetApprovalDigest(plan2.PlanId, _quarantine), _quarantine));

        var candidate1 = plan1.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate);
        var executor = new SafeExecutor(_db);
        Assert.True(executor.ExecuteQuarantine(plan1.PlanId, candidate1.VersionId, _quarantine).Success);

        // plan2의 동일 후보 격이 시도 — keeper(다른 파일)가 이미 격이됨/중복 실행
        var candidate2 = plan2.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate
            && Path.GetFileName(i.OriginalPath) == "d2.mkv");
        Assert.ThrowsAny<Exception>(() =>
            executor.ExecuteQuarantine(plan2.PlanId, candidate2.VersionId, _quarantine));
    }
}

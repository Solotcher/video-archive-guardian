using Archive.Application;
using Archive.Storage;

namespace Unit;

/// <summary>
/// AUD-002 재현 테스트 — 최소 복제 수 정책: 격리 계획 전체 적용 후 남는 독립 복제가
/// MinCopies 이상이어야 한다(감사 결함: keeper 1개만 남기고 나머지 전부 격리하는 현재 동작).
/// </summary>
public class Aud002MinCopiesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-aud002", Guid.NewGuid().ToString("N"));
    private readonly Database _db;

    public Aud002MinCopiesTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-aud002", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-aud002"), recursive: true); } catch { }
    }

    private PlanDraft PlanOf(int copies, int minCopies)
    {
        var payload = new byte[] { 1, 2, 3 };
        for (int i = 0; i < copies; i++)
        {
            File.WriteAllBytes(Path.Combine(_root, $"copy{i}.mkv"), payload);
        }
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        return new RetentionPlanner(_db, new RetentionPolicy(MinCopies: minCopies)).CreateExactDryRunPlan();
    }

    [Fact]
    public void AUD002_3개중_MinCopies2이면_격리는_1개뿐이고_2개가_보존된다()
    {
        var plan = PlanOf(copies: 3, minCopies: 2);

        var quarantined = plan.Items.Count(i => i.Action == PlanItemAction.QuarantineCandidate);
        var kept = plan.Items.Count(i => i.Action == PlanItemAction.Keep);

        Assert.Equal(1, quarantined);  // 수정 전: 2개 격리(위반) — 남는 복제 1 < MinCopies 2
        Assert.Equal(2, kept);         // keeper + 남는 복제 1 = MinCopies 충족
    }

    [Fact]
    public void AUD002_5개중_MinCopies2이면_격리는_3개이고_2개가_보존된다()
    {
        var plan = PlanOf(copies: 5, minCopies: 2);

        Assert.Equal(3, plan.Items.Count(i => i.Action == PlanItemAction.QuarantineCandidate));
        Assert.Equal(2, plan.Items.Count(i => i.Action == PlanItemAction.Keep));
    }

    [Fact]
    public void AUD002_3개중_MinCopies3이면_전부_보존된다()
    {
        var plan = PlanOf(copies: 3, minCopies: 3);
        Assert.Equal(0, plan.Items.Count(i => i.Action == PlanItemAction.QuarantineCandidate));
    }

    [Fact]
    public void AUD002_하드링크_5개는_독립_복제_1개로만_계산된다()
    {
        var payload = new byte[] { 1, 2, 3 };
        var paths = new List<string>();
        for (int i = 0; i < 5; i++)
        {
            var link = Path.Combine(_root, $"hard{i}.mkv");
            paths.Add(link);
            if (i == 0)
            {
                File.WriteAllBytes(link, payload);
            }
            else
            {
                using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "cmd.exe", $"/c mklink /H \"{link}\" \"{paths[0]}\"")
                { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true });
                p!.WaitForExit();
                Assert.Equal(0, p.ExitCode);
            }
        }

        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        var result = scanner.Scan(rootId);

        // 스캔 자체가 동일 fs_file_id로 1개 파일로 수렴하는지 확인 — 격리 대상 edge가 생기지 않음
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db, new RetentionPolicy(MinCopies: 2)).CreateExactDryRunPlan();
        Assert.Equal(0, plan.Items.Count(i => i.Action == PlanItemAction.QuarantineCandidate));
    }
}

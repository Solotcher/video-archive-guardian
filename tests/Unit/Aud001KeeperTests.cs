using Archive.Application;
using Archive.Storage;

namespace Unit;

/// <summary>
/// AUD-001 재현 테스트 — keeper File.Exists 확인만으로는 부족하다는 감사 결함을 재현한다.
/// 수정 전 기존 코드에서 이 테스트들이 실패(버그 재현)해야 하고, 수정 후 통과해야 한다.
/// </summary>
public class Aud001KeeperTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-aud001", Guid.NewGuid().ToString("N"), "src");
    private readonly string _quarantine = Path.Combine(Path.GetTempPath(), "vag-aud001", Guid.NewGuid().ToString("N"), "quarantine");
    private readonly Database _db;

    public Aud001KeeperTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_quarantine);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-aud001", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-aud001"), recursive: true); } catch { }
    }

    private (PlanDraft Plan, PlanItem Keeper, PlanItem Candidate) Prepare(byte[] payload)
    {
        File.WriteAllBytes(Path.Combine(_root, "keeper.mkv"), payload);
        File.WriteAllBytes(Path.Combine(_root, "dup.mkv"), payload);
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        return (plan,
            plan.Items.Single(i => i.Action == PlanItemAction.Keep),
            plan.Items.Single(i => i.Action == PlanItemAction.QuarantineCandidate));
    }

    [Fact]
    public void AUD001_keeper_내용이_계획_시점과_달라지면_격리를_거부한다()
    {
        var (plan, keeper, candidate) = Prepare(new byte[] { 1, 2, 3 });
        File.WriteAllBytes(keeper.OriginalPath, new byte[] { 9, 9, 9 }); // keeper 내용 변경 (동일 크기)

        var outcome = new SafeExecutor(_db).ExecuteQuarantine(plan, candidate, _quarantine);

        Assert.False(outcome.Success); // 수정 전: File.Exists만 확인하므로 성공해버림(버그)
        Assert.True(File.Exists(candidate.OriginalPath)); // 원본 유지 — fail closed
    }

    [Fact]
    public void AUD001_keeper가_동일_이름_다른_파일로_교체되면_거부한다()
    {
        var (plan, keeper, candidate) = Prepare(new byte[] { 1, 2, 3, 4, 5 });
        File.WriteAllBytes(keeper.OriginalPath, new byte[] { 9, 8, 7, 6, 5 }); // 교체
        File.SetLastWriteTimeUtc(keeper.OriginalPath, DateTime.UtcNow.AddMinutes(1)); // mtime도 변경

        var outcome = new SafeExecutor(_db).ExecuteQuarantine(plan, candidate, _quarantine);

        Assert.False(outcome.Success);
        Assert.True(File.Exists(candidate.OriginalPath));
    }

    [Fact]
    public void AUD001_keeper가_동일_크기_동일_mtime으로_변경되어도_해시로_검출한다()
    {
        var (plan, keeper, candidate) = Prepare(new byte[] { 1, 2, 3 });
        var originalMtime = File.GetLastWriteTimeUtc(keeper.OriginalPath);
        File.WriteAllBytes(keeper.OriginalPath, new byte[] { 9, 9, 9 }); // 동일 크기
        File.SetLastWriteTimeUtc(keeper.OriginalPath, originalMtime);    // mtime 원복 — 캐시 우회 시도

        var outcome = new SafeExecutor(_db).ExecuteQuarantine(plan, candidate, _quarantine);

        Assert.False(outcome.Success); // 캐시(mtime)만 믿으면 놓치는 케이스 — 실해시 검증 필요
        Assert.True(File.Exists(candidate.OriginalPath));
    }

    [Fact]
    public void AUD001_keeper_잠금_획득_실패시_작업을_중단한다()
    {
        var (plan, keeper, candidate) = Prepare(new byte[] { 1, 2, 3 });
        // 다른 프로세스가 keeper를 쓰기 잠금 — 공유 모드 None
        using var lockHandle = new FileStream(keeper.OriginalPath, FileMode.Open, FileAccess.Write, FileShare.None);

        var outcome = new SafeExecutor(_db).ExecuteQuarantine(plan, candidate, _quarantine);

        Assert.False(outcome.Success); // 잠금 획득 실패 → fail closed
        Assert.True(File.Exists(candidate.OriginalPath));
    }

    [Fact]
    public void AUD001_후보가_승인_직후_교체되면_격리_내용이_계획_시점과_일치하지_않는다_방어()
    {
        var (plan, _, candidate) = Prepare(new byte[] { 1, 2, 3 });
        // 후보를 동일 크기·동일 mtime으로 교체(TOCTOU) — 이동 후 내용이 달라지면 안 됨
        var originalMtime = File.GetLastWriteTimeUtc(candidate.OriginalPath);
        File.WriteAllBytes(candidate.OriginalPath, new byte[] { 7, 7, 7 });
        File.SetLastWriteTimeUtc(candidate.OriginalPath, originalMtime);

        var outcome = new SafeExecutor(_db).ExecuteQuarantine(plan, candidate, _quarantine);

        // 격리 파일 내용이 계획 시점(1,2,3)과 달라졌다면 실패해야 한다
        if (outcome.Success)
        {
            var destFile = Directory.GetFiles(_quarantine).Single();
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(destFile)); // 계획 시점 내용만 격리 허용
        }
        else
        {
            Assert.True(File.Exists(candidate.OriginalPath)); // 실패 시 원본 유지
        }
    }

    [Fact]
    public void AUD001_정상_경로는_keeper_잠금_하에서도_격리가_완료된다()
    {
        var (plan, keeper, candidate) = Prepare(new byte[] { 1, 2, 3 });

        var outcome = new SafeExecutor(_db).ExecuteQuarantine(plan, candidate, _quarantine);

        Assert.True(outcome.Success, $"phase={outcome.Phase}, error={outcome.Error}"); // keeper 잠금 유지 상태에서도 이동 가능
        Assert.False(File.Exists(candidate.OriginalPath));
        Assert.True(File.Exists(keeper.OriginalPath));
    }

    [Fact]
    public void AUD001_교차볼륨_복사도_keeper_변경을_검출한다()
    {
        var (plan, keeper, candidate) = Prepare(new byte[] { 1, 2, 3 });
        File.WriteAllBytes(keeper.OriginalPath, new byte[] { 9, 9, 9 }); // keeper 변경

        var outcome = new CrossVolumeCopier(_db).CopyToVolume(plan, candidate, _quarantine);

        Assert.False(outcome.Success); // 잠금 상태 실해시 검증으로 검출
        Assert.True(File.Exists(candidate.OriginalPath)); // source 유지
    }
}

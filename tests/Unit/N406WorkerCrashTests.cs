using Archive.Application;
using Archive.Storage;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Unit;

/// <summary>
/// N4-08 후속(사용자 지시 §5) — RGA-006 전용 scratch 장애 주입 검증(next4 §126).
/// - 격리 worker(tools/Rga006Worker)를 별도 프로세스로 실행하고 목표 phase 도달 시 즉시 사망
///   (Environment.Exit(42) — 열린 핸들 소멸·미커밋 트랜잭션 폐기 재현). 강제 종료는 worker 프로세스만 대상.
/// - 부모는 종료 코드 확인 → DB 재오픈 → ReconcileAll → 원본/목적지 SHA-256·상태 정합성을 검증한다.
/// - worker 빌드가 선행되어야 한다: dotnet build tools/Rga006Worker/Rga006Worker.csproj
/// - worker는 --root <dir>를 받아 <dir>/src에 격리 대상 파일을 자체 생성하고(사전순 첫 파일을 keeper로 선정),
///   격이 대상 경로는 DB(plan_items QUARANTINECANDIDATE)에서 특정한다 — 파일명 가정 금지.
/// - phase 경계가 ExecuteQuarantine에서 빠르게 통과하면 폴링이 놓칠 수 있다 — 최대 3회 독립 재시도
///   (각 회차 새 scratch, 재시도는 장애 은폐가 아니라 경계 도달 확보 수단 — 도달 회차만 검증).
/// </summary>
public class N406WorkerCrashTests
{
    private static readonly string WorkerDll = Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..", "tools", "Rga006Worker",
        "bin", "Debug", "net10.0", "Rga006Worker.dll"); // repo 루트 기준 — bin/Debug/net10.0에서 5단계 상승

    private static string Prepare()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vag-n406", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "quarantine")); // 사용자 지정 격이 루트처럼 존재 상태로 전달(게이트 볼륨 판별 요구)
        return dir; // 격이 대상 파일은 worker가 dir/src에 자체 생성
    }

    /// <summary>worker 실행 — exit 42(도달)면 도달, 0/3이면 미도달, 그 외는 오류.</summary>
    private static (int ExitCode, string StdErr) RunWorker(string dir, string exitPhase)
    {
        var si = new ProcessStartInfo
        {
            FileName = "dotnet",
            ArgumentList =
            {
                WorkerDll, "--db", Path.Combine(dir, "analysis.db"), "--root", dir,
                "--quarantine", Path.Combine(dir, "quarantine"), "--exit-phase", exitPhase,
            },
            UseShellExecute = false,
            RedirectStandardError = true,
        };
        using var p = Process.Start(si)!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit(120_000);
        return (p.ExitCode, err);
    }

    /// <summary>격이 대상 파일 경로 — DB(plan_items QUARANTINECANDIDATE)에서 특정(파일명 가정 금지).</summary>
    private static string QuarantinedSource(string dir)
    {
        using var db = Database.Open(Path.Combine(dir, "analysis.db"));
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT p.original_path FROM plan_items pi
            JOIN file_versions v ON v.version_id = pi.candidate_version
            JOIN files f ON f.file_id = v.file_id
            JOIN paths p ON p.file_id = f.file_id AND p.online = 1
            WHERE pi.action = 'QUARANTINECANDIDATE' LIMIT 1;
            """;
        return (string)cmd.ExecuteScalar()!;
    }

    /// <summary>경계 도달 시도 — 최대 3회 독립 scratch, 도달(42)한 첫 회차의 디렉터리 반환.</summary>
    private static (string Dir, string StdErr) ReachPhase(string exitPhase, string tag)
    {
        var lastErr = "";
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var dir = Prepare();
            var (code, err) = RunWorker(dir, exitPhase);
            if (code == 42)
            {
                return (dir, err);
            }
            lastErr = $"시도{attempt}: exit={code} {err.Trim()}";
            TryRemove(dir);
        }
        Assert.True(false, $"[{tag}] worker가 {exitPhase}에 도달하지 못함 — {lastErr}");
        return ("", lastErr);
    }

    private static void TryRemove(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // 잔존 파일 잠금 무시 — scratch는 세션 종료 시 정리 대상
        }
    }

    private static string Sha256Hex(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    [Fact]
    public void RGA006_PREPARED_경계_사망은_원본을_보존하고_상태를_유지한다()
    {
        var (dir, err) = ReachPhase("PREPARED", "prep");
        var source = Path.Combine(dir, "src", "dup.mkv");
        Assert.True(File.Exists(source), $"원본 소실 — {err}");
        Assert.Equal(Sha256Hex(Path.Combine(dir, "src", "keeper.mkv")), Sha256Hex(source)); // 무손상 — 아무 이동 없음
        TryRemove(dir);
    }

    [Fact]
    public void RGA006_RENAME_INTENT_경계_사망은_ReconcileAll에서_재시도_판정을_받는다()
    {
        var (dir, _) = ReachPhase("RENAME_INTENT", "intent");
        var source = QuarantinedSource(dir);
        Assert.True(File.Exists(source), "RENAME_INTENT 사망인데 원본 소실 — 이동 선결제 결함");

        using var db = Database.Open(Path.Combine(dir, "analysis.db"));
        var results = new Recovery(db).ReconcileAll();
        // source 존재 + dest 부재 = rename 미시행 — 재시도 가능 판정(자동 격이 금지 INV-06)
        Assert.True(results.All(r => r.Verdict == ReconcileVerdict.RetryableRename),
            $"RENAME_INTENT 사망 후 판정: {string.Join(",", results.Select(r => r.Verdict))} — 자동 격이 금지(INV-06)");
        Assert.True(File.Exists(source), "ReconcileAll 후 원본 소실");
        TryRemove(dir);
    }

    [Fact]
    public void RGA006_RENAMED_경계_사망은_dest_해시_일치시_자동_복구된다()
    {
        var (dir, _) = ReachPhase("RENAMED", "renamed");
        var source = QuarantinedSource(dir);
        var dest = Directory.GetFiles(Path.Combine(dir, "quarantine")).Single();
        Assert.False(File.Exists(source)); // 격이 대상 이동 완료

        var destSha = Sha256Hex(dest);
        using var db = Database.Open(Path.Combine(dir, "analysis.db"));
        var results = new Recovery(db).ReconcileAll();
        var result = Assert.Single(results); // scratch — 격이 op 1개
        Assert.Equal(ReconcileVerdict.Committed, result.Verdict); // dest 존재 + 해시 일치 → 자동 복구(AUD-009)
        Assert.True(File.Exists(dest), "Committed 판정인데 dest 소실");
        Assert.Equal(destSha, Sha256Hex(dest)); // 내용 무손상
        TryRemove(dir);
    }

    [Fact]
    public void RGA006_VERIFIED_DEST_경계_사망은_Committed로_복구된다()
    {
        var (dir, _) = ReachPhase("VERIFIED_DEST", "verified");
        var dest = Directory.GetFiles(Path.Combine(dir, "quarantine")).Single();
        var destSha = Sha256Hex(dest);
        using var db = Database.Open(Path.Combine(dir, "analysis.db"));
        var results = new Recovery(db).ReconcileAll();
        var result = Assert.Single(results);
        Assert.Equal(ReconcileVerdict.Committed, result.Verdict);
        Assert.Equal(destSha, Sha256Hex(dest));
        TryRemove(dir);
    }

    [Fact]
    public void RGA006_COMMITTED_완료는_ReconcileAll에서_변화가_없다()
    {
        var (dir, _) = ReachPhase("COMMITTED", "committed");
        var source = QuarantinedSource(dir);
        var dest = Directory.GetFiles(Path.Combine(dir, "quarantine")).Single();
        var destSha = Sha256Hex(dest);
        using var db = Database.Open(Path.Combine(dir, "analysis.db"));
        var results = new Recovery(db).ReconcileAll();
        Assert.Empty(results); // COMMITTED는 pending 아님 — 무관측(변화 없음)
        Assert.True(File.Exists(dest), "ReconcileAll 후 dest 소실");
        Assert.Equal(destSha, Sha256Hex(dest)); // 내용 무손상
        Assert.False(File.Exists(source)); // 이동 완료 유지 — 원본 재생성 없음
        TryRemove(dir);
    }
}

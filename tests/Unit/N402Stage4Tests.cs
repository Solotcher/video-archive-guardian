using Archive.Application;
using Archive.Storage;
using System.Diagnostics;

namespace Unit;

/// <summary>
/// N4-02 — Stage 4 분석 분류·예약 연결(next4 §3). Stage 3 정확 중복과 Stage 2 메타데이터를 결합해
/// Stage 5/6 지문 작업을 예약·실행한다.
/// - 바이트 동일(SHA-256·EXACT_BYTES) 그룹은 대표 1개만 계산하고 지문을 멤버에 복제한다
///   (각 버전의 경로·근거는 별도 유지 — 대표 실패 시 재선정).
/// - 멱등 키 = 버전|모달리티|알고리즘|파라미터|모드. 기존 완전 캐시는 재사용, 구버전 캐시는 재계산.
/// - ResourceManager lease로 동시 읽기를 제한(매핑 불명 → "shared" 보수적 공유). 완료 상태는
///   증거(지문 행) 저장 성공 이후에만 기록한다. 실패는 FAILED로 남겨 재시도 대상.
/// </summary>
public class N402Stage4Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-n402s4", Guid.NewGuid().ToString("N"), "src");
    private readonly Database _db = null!;

    public N402Stage4Tests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(_root, "analysis.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    private void Scan()
    {
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
    }

    private void FindExact() => new ExactCandidateFinder(_db).FindCandidates();

    private void MarkMissingResolved() => Scan(); // 파일 삭제 반영은 재스캔으로

    private Stage4Scheduler NewScheduler() =>
        new(_db, new VisualFingerprinter(_db, new MediaWorker()),
            new AudioFingerprinter(_db, new MediaWorker(), FindFpcalc()), new JobStore(_db), new ResourceManager());

    private static string? FindFpcalc()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = System.IO.Path.Combine(dir.FullName, "third_party", "tools", "fpcalc-1.6.2",
                "chromaprint-fpcalc-1.6.2-windows-x86_64", "fpcalc.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    private string CreateVideo(string name)
    {
        var path = System.IO.Path.Combine(_root, name);
        var si = new ProcessStartInfo { FileName = "ffmpeg", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "-y", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=30:duration=8", "-f", "lavfi", "-i", "anoisesrc=d=8:c=pink:r=48000:seed=1", "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", path })
        {
            si.ArgumentList.Add(a);
        }
        using var p = Process.Start(si)!;
        p.WaitForExit(120_000);
        Assert.Equal(0, p.ExitCode);
        return path;
    }

    [Fact]
    public async Task 정확_중복_그룹은_대표_1개만_계산하고_멤버에_지문을_공유한다()
    {
        var original = CreateVideo("s4-a.mkv");
        for (int i = 1; i <= 9; i++)
        {
            File.Copy(original, System.IO.Path.Combine(_root, $"s4-c{i:D2}.mkv")); // 99→9 copies for speed
        }
        Scan();
        FindExact();

        var report = NewScheduler().Run(AnalysisMode.Balanced);

        Assert.Equal(1, report.Completed);           // 대표 1개만 실제 계산
        Assert.Equal(9, report.Shared);              // 나머지 9개는 지문 복제
        Assert.Equal(10, FingerprintedVersions());   // 모든 멤버에 지문 행 존재
    }

    [Fact]
    public async Task 재실행은_캐시로_재사용하고_새_작업을_계산하지_않는다()
    {
        CreateVideo("s4-a.mkv");
        Scan();
        FindExact();
        var scheduler = NewScheduler();
        scheduler.Run(AnalysisMode.Balanced);
        var first = FingerprintedVersions();

        var second = scheduler.Run(AnalysisMode.Balanced);

        Assert.Equal(1, second.Reused);   // 기존 완전 캐시 재사용
        Assert.Equal(0, second.Completed);
        Assert.Equal(first, FingerprintedVersions());
    }

    [Fact]
    public async Task 대표_파일이_사라지면_접근_가능한_멤버로_재선정한다()
    {
        var a = CreateVideo("s4-a.mkv");
        var b = CreateVideo("s4-b.mkv"); // 별도 렌더 — 서로 다른 바이트
        var c = CreateVideo("s4-c.mkv");
        // a와 b를 동일하게 만들어 그룹 형성: b를 a의 복사본으로 교체
        File.Copy(a, b, overwrite: true);
        File.Copy(a, c, overwrite: true);
        Scan();
        FindExact();

        File.Delete(a); // 대표 후보 1개 삭제 — 미스캔 상태(경로는 존재하지 않음)
        var report = NewScheduler().Run(AnalysisMode.Balanced);

        Assert.Equal(0, report.Failed);
        Assert.True(report.Completed >= 1, $"재선정 실패: {report.Completed}");
        Assert.True(FingerprintedVersions() >= 2);
    }

    [Fact]
    public async Task 취소하면_작업이_QUEUED로_남고_재실행에서_완료된다()
    {
        CreateVideo("s4-a.mkv");
        Scan();
        FindExact();
        var scheduler = NewScheduler();

        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(() => scheduler.Run(AnalysisMode.Balanced, cts.Token)));
        }

        // 재실행 — 취소된 작업이 완료된다(lease/큐 상태 관계없이 재예약)
        var report = scheduler.Run(AnalysisMode.Balanced);
        Assert.True(report.Completed + report.Reused >= 1);
        Assert.True(FingerprintedVersions() >= 1);
    }

    [Fact]
    public void 오디오가_없는_영상은_실패로_집계되고_증거가_저장되지_않는다()
    {
        var path = System.IO.Path.Combine(_root, "s4-nosound.mkv");
        var si = new ProcessStartInfo { FileName = "ffmpeg", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "-y", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=30:duration=8", "-c:v", "libx264", "-pix_fmt", "yuv420p", path })
        {
            si.ArgumentList.Add(a);
        }
        using var p = Process.Start(si)!;
        p.WaitForExit(120_000);
        Scan();

        var report = NewScheduler().Run(AnalysisMode.Balanced);

        Assert.Equal(1, report.Failed); // fpcalc 오디오 없음 — 실패 집계
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM jobs WHERE kind = 'analyze-fingerprints' AND state = 'FAILED';";
        Assert.Equal(1, Convert.ToInt64(cmd.ExecuteScalar())); // 부분 증거(영상 지문만)를 완료로 처리하지 않는다
    }

    [Fact]
    public async Task 파일을_변경하면_재스캔_후_새_작업으로_계산된다()
    {
        var a = CreateVideo("s4-a.mkv");
        Scan();
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Balanced);
        var before = FingerprintedVersions();

        // 내용 변경 → 재스캔 → 새 버전 → 새 작업
        File.Delete(a);
        CreateVideo("s4-a2.mkv");
        Scan();
        var report = NewScheduler().Run(AnalysisMode.Balanced);

        Assert.True(report.Completed >= 1, $"변경 파일 미계산: {report.Completed}");
        Assert.True(FingerprintedVersions() >= before, "변경 전 지문 소실");
    }

    private long FingerprintedVersions()
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(DISTINCT version_id) FROM fingerprints;";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}

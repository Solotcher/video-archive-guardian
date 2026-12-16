using Archive.Application;
using Archive.Storage;
using System.Diagnostics;

namespace Unit;

/// <summary>
/// P1-016/GATE B — 중단 후 재개 검증(next3 §11 "중단 후 재개 검증", §369 "중단 후 완료된 작업 재사용").
/// - 취소로 중단된 실행 후 재실행하면 무취소 실행과 최종 상태가 동일하다(Stage 멱등 — 부분 기록은 다음
///   실행이 완성한다).
/// - 앱 재시작(DB 재연결) 후 재실행하면 완료된 지문은 캐시로 재사용된다(재계산 없음).
/// </summary>
public class P1016bGateBTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1016gb", Guid.NewGuid().ToString("N"), "src");
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), "vag-p1016gb", Guid.NewGuid().ToString("N") + ".db");
    private Database _db = null!;

    public P1016bGateBTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        _db?.Dispose();
        TestTemp.RemoveOwn(_root);
        TestTemp.RemoveOwn(Path.GetDirectoryName(_dbPath)!);
    }

    private string CreateVideo(string name, int width = 160, int height = 90, double duration = 12, string audio = "anoisesrc=d=12:c=pink:r=48000:seed=1")
    {
        var path = Path.Combine(_root, name);
        var si = new ProcessStartInfo { FileName = "ffmpeg", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        var args = new List<string> { "-y", "-v", "error", "-f", "lavfi", "-i", $"testsrc2=size={width}x{height}:rate=30:duration={duration.ToString(System.Globalization.CultureInfo.InvariantCulture)}", "-f", "lavfi", "-i", audio, "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", path };
        foreach (var a in args)
        {
            si.ArgumentList.Add(a);
        }
        using var p = Process.Start(si)!;
        p.WaitForExit(120_000);
        Assert.Equal(0, p.ExitCode);
        return path;
    }

    [Fact]
    public async Task 취소_중단_후_재실행은_무취소_실행과_동일한_최종_상태를_만든다()
    {
        CreateVideo("gb-a.mkv");
        CreateVideo("gb-b.mkv", width: 320, height: 180);

        // 취소 실행 — Stage 2~5 도중 중단(지문 생성 시점 취소)
        _db = Database.Open(_dbPath);
        using (var cts = new CancellationTokenSource())
        {
            var run = Task.Run(() => new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Balanced, cts.Token));
            await Task.Delay(150); // 스캔·정확 중복 이후 지문 생성 구간에서 취소
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        }
        var interruptedState = AllState();
        _db.Dispose();
        _db = null!;

        // 재실행 — 새 연결(앱 재시작 시나리오), 취소 없음
        _db = Database.Open(_dbPath);
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Balanced);
        var resumedState = AllState();

        // 기준 — 취소 없이 처음부터 실행한 상태
        var freshRoot = Path.Combine(Path.GetDirectoryName(_root)!, "fresh");
        Directory.CreateDirectory(freshRoot);
        File.Copy(Path.Combine(_root, "gb-a.mkv"), Path.Combine(freshRoot, "gb-a.mkv"));
        File.Copy(Path.Combine(_root, "gb-b.mkv"), Path.Combine(freshRoot, "gb-b.mkv"));
        using var freshDb = Database.Open(Path.Combine(Path.GetDirectoryName(_root)!, "fresh.db"));
        new AnalysisPipeline(freshDb).Analyze([freshRoot], AnalysisMode.Balanced);
        var freshState = AllState(freshDb);

        Assert.NotEqual(interruptedState, resumedState); // 중단 상태는 불완전(부분 기록 존재)
        Assert.Equal(freshState, resumedState);           // 재개 결과가 무취소 실행과 동일
    }

    [Fact]
    public async Task 재시작_후_재실행은_완료된_지문을_캐시로_재사용한다()
    {
        CreateVideo("gb-c.mkv");
        _db = Database.Open(_dbPath);
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Balanced);
        var fingerprintsAfterFirst = FingerprintsCount();
        _db.Dispose();
        _db = null!;

        // 앱 재시작 — 재연결 후 재실행(같은 루트 재스캔·지문 재계산 아님)
        _db = Database.Open(_dbPath);
        var sw = Stopwatch.StartNew();
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Balanced);
        sw.Stop();
        var fingerprintsAfterResume = FingerprintsCount();

        Assert.Equal(fingerprintsAfterFirst, fingerprintsAfterResume); // 재계산 없음 — 캐시 재사용
        Assert.True(sw.ElapsedMilliseconds < 30_000, $"재개 실행 과다: {sw.ElapsedMilliseconds}ms");
    }

    private string AllState(Database? db = null)
    {
        var d = (db ?? _db).Connection;
        var state = new List<string>();
        foreach (var table in new[] { "fingerprints", "candidate_edges", "media_streams", "coverage", "quality" })
        {
            using var cmd = d.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM {table};";
            state.Add($"{table}={Convert.ToInt64(cmd.ExecuteScalar())}");
        }
        return string.Join("|", state);
    }

    private long FingerprintsCount()
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM fingerprints;";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}

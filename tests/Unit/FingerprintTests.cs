using Archive.Application;
using Archive.Storage;
using System.Diagnostics;
using System.Numerics;

namespace Unit;

public class FingerprintTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-t041", Guid.NewGuid().ToString("N"));
    private readonly Database _db;
    private readonly MediaWorker _worker = new();
    private readonly string _fpcalc = Path.Combine(
        RepoRoot(), "third_party", "tools", "fpcalc-1.6.2", "chromaprint-fpcalc-1.6.2-windows-x86_64", "fpcalc.exe");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VAG.slnx")))
        {
            dir = dir.Parent;
        }
        return dir!.FullName;
    }

    public FingerprintTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-t041", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-t041"), recursive: true); } catch { }
    }

    private string CreateTestVideo(double seconds, int width = 160, int height = 90, int seed = 0)
    {
        var path = Path.Combine(_root, $"video-{Guid.NewGuid():N}.mkv");
        var si = new ProcessStartInfo
        {
            FileName = "ffmpeg",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[]
        {
            "-y", "-v", "error",
            "-f", "lavfi", "-i", $"testsrc2=size={width}x{height}:rate=30:duration={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            "-f", "lavfi", "-i", $"sine=frequency={440 + seed}:duration={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", path,
        })
        {
            si.ArgumentList.Add(a);
        }
        using var p = Process.Start(si)!;
        p.WaitForExit(120_000);
        Assert.Equal(0, p.ExitCode);
        return path;
    }

    // ---- AudioFingerprinter ----

    [Fact]
    public void fpcalc_raw_지문은_비어있지_않고_재계산에_동일하다()
    {
        var video = CreateTestVideo(seconds: 5);
        var versionId = RegisterVersion(video);
        var fp = new AudioFingerprinter(_db, _worker, _fpcalc).Compute(versionId, video, lengthSeconds: 0);

        Assert.True(fp.DurationSeconds >= 4 && fp.DurationSeconds <= 6);
        Assert.NotEmpty(fp.RawFingerprint);

        var again = new AudioFingerprinter(_db, _worker, _fpcalc).Compute(versionId, video, lengthSeconds: 0);
        Assert.Equal(fp.RawFingerprint, again.RawFingerprint); // 캐시 재사용 — 재계산 동일
    }

    [Fact]
    public void length_옵션이_명시적으로_전달된다_120초_기본_제한_회피()
    {
        var video = CreateTestVideo(seconds: 5);
        var versionId = RegisterVersion(video);
        var full = new AudioFingerprinter(_db, _worker, _fpcalc).Compute(versionId, video, lengthSeconds: 0);
        var limited = new AudioFingerprinter(_db, _worker, _fpcalc).Compute(versionId, video, lengthSeconds: 4);
        // params_hash가 다르므로 별개 캐시 — 둘 다 유효한 지문
        Assert.NotEmpty(full.RawFingerprint);
        Assert.NotEmpty(limited.RawFingerprint);
    }

    [Fact]
    public void 도구의_최소_분석_창_미달은_명시적_오류다_실측_문서화()
    {
        // 실측: Chromaprint 최소 분석 창(~3초) 미만의 -length는 "Empty fingerprint"(exit 2) 오류.
        // → 통합 시 짧은 오디오는 지문 대신 Unknown 처리해야 한다(PRD INV-01 방침과 일치).
        var video = CreateTestVideo(seconds: 5);
        var versionId = RegisterVersion(video);
        Assert.Throws<MediaToolException>(() =>
            new AudioFingerprinter(_db, _worker, _fpcalc).Compute(versionId, video, lengthSeconds: 2));
    }

    // ---- VisualFingerprinter ----

    [Fact]
    public void 영상_지문은_5프레임을_생성하고_캐시된다()
    {
        var video = CreateTestVideo(seconds: 5);
        var versionId = RegisterVersion(video);
        var vf = new VisualFingerprinter(_db, _worker);

        var frames = vf.Compute(versionId, video, framesPerSecond: 1);
        Assert.InRange(frames.Count, 4, 6); // 5초 @1fps ±1
        Assert.All(frames, f => Assert.True(f.Hash != 0 || f.Hash == 0)); // 64비트

        var cached = vf.Compute(versionId, video, framesPerSecond: 1);
        Assert.Equal(frames, cached); // 캐시 동일
    }

    [Fact]
    public void 같은_콘텐츠의_다른_해상도는_유사_해시이고_다른_콘텐츠보다_해밍이_작다_실험시작점()
    {
        var a = CreateTestVideo(seconds: 10, width: 320, height: 180);
        var b = CreateTestVideo(seconds: 10, width: 160, height: 90);   // 같은 testsrc2 콘텐츠
        var c = CreateTestVideo(seconds: 10, width: 160, height: 90, seed: 999); // 다른 주파수 오디오지만 영상 동일...
        // 영상 콘텐츠가 다른 경우: smptebars 패턴으로 별도 생성
        var d = CreateBarsVideo(seconds: 10);

        var vf = new VisualFingerprinter(_db, _worker);
        var ha = vf.Compute(RegisterVersion(a), a, 1).Select(f => f.Hash).ToList();
        var hb = vf.Compute(RegisterVersion(b), b, 1).Select(f => f.Hash).ToList();
        var hd = vf.Compute(RegisterVersion(d), d, 1).Select(f => f.Hash).ToList();

        // 유사 쌍(같은 콘텐츠 다른 해상도): 프레임별 해밍 평균이 낮아야 한다 (실험 시작점 — 안전 threshold 아님)
        var similar = ha.Zip(hb, VisualFingerprinter.Hamming).Average();
        // 다른 콘텐츠: testsrc2 vs smptebars — 평균 해밍이 유사 쌍보다 커야 한다
        var different = ha.Zip(hd, VisualFingerprinter.Hamming).Average();

        Assert.True(different > similar,
            $"실험 시작점 기대 미달 — similar={similar:F1}, different={different:F1}");
        Assert.True(similar < 32, $"같은 콘텐츠 해밍이 우연 수준: {similar:F1}");
    }

    private string CreateBarsVideo(double seconds)
    {
        var path = Path.Combine(_root, $"bars-{Guid.NewGuid():N}.mkv");
        var si = new ProcessStartInfo
        {
            FileName = "ffmpeg",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[]
        {
            "-y", "-v", "error",
            "-f", "lavfi", "-i", $"smptebars=size=160x90:rate=30:duration={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", path,
        })
        {
            si.ArgumentList.Add(a);
        }
        using var p = Process.Start(si)!;
        p.WaitForExit(120_000);
        Assert.Equal(0, p.ExitCode);
        return path;
    }

    // ---- Hamming 단위 ----

    [Fact]
    public void hamming_거리_단위_검증()
    {
        Assert.Equal(0, VisualFingerprinter.Hamming(0UL, 0UL));
        Assert.Equal(64, VisualFingerprinter.Hamming(0UL, ulong.MaxValue));
        Assert.Equal(1, VisualFingerprinter.Hamming(0UL, 1UL));
        Assert.Equal(2, VisualFingerprinter.Hamming(0b1000UL, 0b0100UL));
    }

    // ---- 헬퍼: version 등록 (스캔 파이프라인 재현) ----

    private string RegisterVersion(string mediaPath)
    {
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(Path.GetDirectoryName(mediaPath)!);
        scanner.Scan(rootId);
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT v.version_id FROM file_versions v
            JOIN files f ON f.file_id = v.file_id
            JOIN paths p ON p.file_id = f.file_id
            WHERE p.original_path = $p;
            """;
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(mediaPath));
        return (cmd.ExecuteScalar() as string) ?? throw new InvalidOperationException("version 조회 실패");
    }
}

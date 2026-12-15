using Archive.Application;
using System.Diagnostics;

namespace Unit;

public class MediaWorkerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-t040", Guid.NewGuid().ToString("N"));
    private readonly MediaWorker _worker = new();

    public MediaWorkerTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-t040"), recursive: true); } catch { }
    }

    private string CreateTestVideo(double seconds, int width = 160, int height = 90)
    {
        var path = Path.Combine(_root, $"test-{Guid.NewGuid():N}.mkv");
        var startInfo = new ProcessStartInfo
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
            "-f", "lavfi", "-i", $"sine=frequency=440:duration={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", path,
        })
        {
            startInfo.ArgumentList.Add(a);
        }
        using var p = Process.Start(startInfo)!;
        p.WaitForExit(120_000);
        Assert.Equal(0, p.ExitCode);
        return path;
    }

    [Fact]
    public void ProbeFfmpeg는_버전_문자열을_반환한다()
    {
        var version = _worker.ProbeFfmpeg();
        Assert.False(string.IsNullOrWhiteSpace(version));
        Assert.Contains("full_build", version); // 로컬 gyan.dev 9.0.1 고정 환경
    }

    [Fact]
    public void ExtractPcm은_합성_오디오에서_PCM을_반환한다()
    {
        var video = CreateTestVideo(seconds: 2);
        var pcm = _worker.ExtractPcm(video);

        Assert.NotEmpty(pcm);
        // s16le mono 11025Hz × 2초 ≈ 44,100바이트 (오디오 인코더 딜레이 감안 ±20%)
        var expected = 11025 * 2 * 2;
        Assert.InRange(pcm.Length, expected * 0.8, expected * 1.2);
    }

    [Fact]
    public void ExtractGrayFrames는_프레임_수와_256바이트_프레임을_반환한다()
    {
        var video = CreateTestVideo(seconds: 5);
        var frames = _worker.ExtractGrayFrames(video, framesPerSecond: 1);

        Assert.NotEmpty(frames);
        Assert.Equal(0, frames.Length % 256); // 16×16 gray = 256B 프레임 단위
        Assert.InRange(frames.Length / 256, 4, 6); // 5초 @1fps → 5프레임 ±1
    }

    [Fact]
    public void 출력_상한_초과는_오류를_던진다_bounded_pipe()
    {
        var video = CreateTestVideo(seconds: 5);
        // 상한 1KB — 160×90 영상의 PCM(수만 바이트)은 반드시 초과
        var tiny = new MediaWorker(maxOutputBytes: 1024);
        Assert.ThrowsAny<Exception>(() => tiny.ExtractPcm(video));
    }

    [Fact]
    public void 시간_초과는_오류를_던진다_timeout()
    {
        var video = CreateTestVideo(seconds: 2);
        var impatient = new MediaWorker(timeout: TimeSpan.FromMilliseconds(1));
        Assert.ThrowsAny<Exception>(() => impatient.ExtractPcm(video));
    }

    [Fact]
    public void 즉시_취소는_OperationCanceledException을_던진다_cancellation()
    {
        var video = CreateTestVideo(seconds: 2);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => _worker.ExtractPcm(video, cts.Token));
    }

    [Fact]
    public void 존재하지_않는_파일은_stderr를_포함한_오류를_던진다()
    {
        var e = Assert.Throws<MediaToolException>(() => _worker.ExtractPcm(Path.Combine(_root, "없는-파일.mkv")));
        Assert.NotNull(e.ExitCode);
    }

    [Fact]
    public void 한글_공백_특수문자_파일명도_정상_처리된다_path_injection_방지()
    {
        var tricky = Path.Combine(_root, "방송 녹화 (2026) - 부제 [HD] 파일.mkv");
        File.WriteAllBytes(tricky, new byte[] { 1, 2, 3 });

        // 미디어가 아니므로 도구 실패가 되어야 하지만, "파일명 파싱 오류"가 아니라
        // 정상적으로 파일을 열어 invalid data 오류가 나야 한다(인수 배열이 파일명을 온전히 전달함).
        var e = Assert.Throws<MediaToolException>(() => _worker.ExtractPcm(tricky));
        Assert.Contains("Invalid data", e.Message);
    }
}

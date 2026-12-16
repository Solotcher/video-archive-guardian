using System.Diagnostics;
using System.Text;

namespace Archive.Application;

/// <summary>미디어 도구 실행 실패 — stderr 일부를 포함한다(오류 전파 차단: 상세는 로그용).</summary>
public sealed class MediaToolException : Exception
{
    public int? ExitCode { get; }
    public MediaToolException(string message, int? exitCode = null) : base(message) => ExitCode = exitCode;
}

/// <summary>출력 크기 상한 초과 — 메모리 폭발 방지(bounded pipe).</summary>
public sealed class OutputTooLargeException : Exception
{
    public long LimitBytes { get; }
    public OutputTooLargeException(long limitBytes)
        : base($"프로세스 출력이 상한({limitBytes}B)을 초과했습니다.") => LimitBytes = limitBytes;
}

/// <summary>
/// M06 MediaWorker — FFmpeg/ffprobe를 격리된 외부 프로세스로 호출한다 (PRD §5).
/// - 인수는 ArgumentList로만 전달(path injection 방지), 쉘 조합 금지
/// - stdout은 bounded 수집(상한 초과 시 프로세스 트리 Kill), timeout·cancellation 지원
/// - 워커는 읽기 전용이며, 도구 오류가 호출자를 종료시키지 않도록 예외로만 전파한다.
/// </summary>
public sealed class MediaWorker
{
    private readonly string _ffmpegPath;
    private readonly long _maxOutputBytes;
    private readonly TimeSpan _timeout;

    public MediaWorker(string? ffmpegPath = null, long maxOutputBytes = 512 * 1024 * 1024, TimeSpan? timeout = null)
    {
        _ffmpegPath = ffmpegPath ?? "ffmpeg";
        _maxOutputBytes = maxOutputBytes;
        _timeout = timeout ?? TimeSpan.FromMinutes(10);
    }

    /// <summary>ffmpeg -version 파싱 (PRD M06: 버전·build probe). 예: "9.0.1-full_build-www.gyan.dev".</summary>
    /// <summary>P1-013 Stage 2 — ffprobe로 파일 메타데이터(format+streams JSON)를 조회한다. 실패는 MediaToolException.</summary>
    public string ProbeMedia(string mediaPath, CancellationToken ct = default)
    {
        var probePath = _ffmpegPath.Replace("ffmpeg", "ffprobe", StringComparison.OrdinalIgnoreCase);
        var (stdout, stderr) = Run(probePath,
            ["-v", "error", "-show_format", "-show_streams", "-of", "json", mediaPath],
            maxOutputBytes: 512 * 1024, ct);
        var json = System.Text.Encoding.UTF8.GetString(stdout);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new MediaToolException($"ffprobe 결과가 비어 있습니다: {mediaPath}\n{stderr}");
        }
        return json;
    }

    public string ProbeFfmpeg(CancellationToken ct = default)
    {
        var (raw, _) = Run(_ffmpegPath, ["-version"], maxOutputBytes: 64 * 1024, ct);
        var stdout = Encoding.UTF8.GetString(raw);
        var firstLine = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(firstLine))
        {
            throw new MediaToolException("ffmpeg -version 출력이 비어 있습니다.");
        }
        // "ffmpeg version 9.0.1-full_build-www.gyan.dev Copyright ..." → 버전 부분 추출
        var parts = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var versionIdx = Array.IndexOf(parts, "version");
        if (versionIdx < 0 || versionIdx + 1 >= parts.Length)
        {
            throw new MediaToolException($"ffmpeg 버전 문자열 파싱 실패: {firstLine}");
        }
        return parts[versionIdx + 1];
    }

    /// <summary>
    /// PCM s16le mono 11.025kHz raw 추출 (PRD §7.2 baseline). 샘플 인덱스×(1/11025s)가 시간축이다.
    /// </summary>
    public byte[] ExtractPcm(string mediaPath, CancellationToken ct = default)
    {
        var (stdout, _) = Run(_ffmpegPath,
        [
            "-v", "error",
            "-i", mediaPath,
            "-vn", "-map", "0:a:0",
            "-ac", "1", "-ar", "11025",
            "-f", "s16le",
            "-",
        ], _maxOutputBytes, ct);
        return stdout;
    }

    /// <summary>
    /// 16×16 gray 프레임 연속 추출 (fps=framesPerSecond). frame index×(1/fps)s가 시간 기준 — PTS 정밀 정렬은 T041에서 확장.
    /// </summary>
    public byte[] ExtractGrayFrames(string mediaPath, double framesPerSecond, CancellationToken ct = default)
    {
        var (stdout, _) = Run(_ffmpegPath,
        [
            "-v", "error",
            "-i", mediaPath,
            "-vf", $"fps={framesPerSecond.ToString(System.Globalization.CultureInfo.InvariantCulture)},scale=16:16",
            "-f", "rawvideo",
            "-pix_fmt", "gray",
            "-",
        ], _maxOutputBytes, ct);
        return stdout;
    }

    /// <summary>
    /// P1-013 Stage 11 — 구간 dense gray 프레임 추출(seek+제한 구간). 경계 정밀 재검증용이며
    /// stderr를 함께 반환한다(-v error이므로 출력이 비어있지 않으면 decode 오류 근거).
    /// </summary>
    public (byte[] Frames, string Stderr) ExtractGrayFramesDense(
        string mediaPath, double startSeconds, double durationSeconds, double framesPerSecond, CancellationToken ct = default)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var (stdout, stderr) = Run(_ffmpegPath,
        [
            "-v", "error",
            "-ss", startSeconds.ToString(inv),
            "-i", mediaPath,
            "-t", durationSeconds.ToString(inv),
            "-vf", $"fps={framesPerSecond.ToString(inv)},scale=16:16",
            "-f", "rawvideo",
            "-pix_fmt", "gray",
            "-",
        ], _maxOutputBytes, ct);
        return (stdout, stderr);
    }

    /// <summary>
    /// P1-015 — 구간 제한 단일 입력 필터 실행(blockdetect·blurdetect·volumedetect 등). 측정 로그는
    /// info/stats 레벨이므로 -v info로 실행해 stderr를 반환한다. 도구 실패는 MediaToolException.
    /// </summary>
    public string RunSegmentFilter(
        string mediaPath, string filterArgument, double startSeconds, double durationSeconds,
        bool audio, CancellationToken ct = default)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var (_, stderr) = Run(_ffmpegPath,
        [
            "-hide_banner", "-v", "info",
            "-ss", startSeconds.ToString(inv),
            "-i", mediaPath,
            "-t", durationSeconds.ToString(inv),
            audio ? "-af" : "-vf", filterArgument,
            "-f", "null", "-",
        ], _maxOutputBytes, ct);
        return stderr;
    }

    /// <summary>
    /// P1-015 — 두 입력의 정렬 구간 VMAF 실측(libvmaf). 프레임 정렬을 위해 양쪽을 동일 해상도·fps로
    /// 통일한 뒤 비교한다. 측정 로그(stderr)를 반환한다.
    /// </summary>
    public string RunVmaf(
        string pathA, string pathB, int width, int height,
        double startA, double startB, double durationSeconds, CancellationToken ct = default)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var (_, stderr) = Run(_ffmpegPath,
        [
            "-hide_banner", "-v", "info",
            "-ss", startA.ToString(inv), "-i", pathA,
            "-ss", startB.ToString(inv), "-i", pathB,
            "-lavfi", $"[0:v]scale={width}:{height},setpts=PTS-STARTPTS,fps=30[a];[1:v]scale={width}:{height},setpts=PTS-STARTPTS,fps=30[b];[a][b]libvmaf",
            "-f", "null", "-",
        ], _maxOutputBytes, ct);
        return stderr;
    }

    /// <summary>공통 격리 실행기 — bounded stdout, timeout, cancellation, exit code 검증.</summary>
    internal (byte[] Stdout, string Stderr) Run(
        string exe, IReadOnlyList<string> args, long maxOutputBytes, CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args)
        {
            startInfo.ArgumentList.Add(a); // 쉘 조합 없이 인수 배열 전달 — path injection 방지
        }

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new MediaToolException($"프로세스 시작 실패: {exe}");
        }

        var stdout = new MemoryStream();
        var killed = false;

        void KillTree()
        {
            if (killed)
            {
                return;
            }
            killed = true;
            try { process.Kill(entireProcessTree: true); } catch { }
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_timeout);
        var registration = ct.Register(KillTree);
        var timeoutRegistration = timeoutCts.Token.Register(KillTree);

        try
        {
            var stdoutTask = process.StandardOutput.BaseStream.CopyToAsync(stdout, timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            // WaitForExit(CancellationToken) 오버로드가 없으므로 폴링+Kill 방식:
            // timeout·취소는 KillTree(전체 프로세스 트리 종료)로 프로세스를 끝내고 루프가 반환된다.
            while (!process.WaitForExit(200))
            {
                ct.ThrowIfCancellationRequested();
                if (timeoutCts.IsCancellationRequested)
                {
                    KillTree();
                }
            }
            Task.WaitAll([stdoutTask, stderrTask], TimeSpan.FromSeconds(5));

            ct.ThrowIfCancellationRequested();
            if (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                throw new MediaToolException($"미디어 도구 시간 초과({_timeout.TotalSeconds:F0}s): {exe}");
            }
            if (stdout.Length > maxOutputBytes)
            {
                throw new OutputTooLargeException(maxOutputBytes);
            }

            var stderr = stderrTask.Result;
            if (process.ExitCode != 0)
            {
                var tail = stderr.Length > 400 ? stderr[^400..] : stderr;
                throw new MediaToolException($"미디어 도구 실패(exit {process.ExitCode}): {tail}", process.ExitCode);
            }
            return (stdout.ToArray(), stderr);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            KillTree();
            throw;
        }
        catch (MediaToolException)
        {
            KillTree();
            throw;
        }
        catch (Exception e) when (killed)
        {
            // Kill로 프로세스를 끝낸 경우 — 사용자 취소와 도구 timeout을 구분한다.
            if (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException("미디어 도구 호출이 취소되었습니다.", e);
            }
            throw new MediaToolException($"미디어 도구 시간 초과({_timeout.TotalSeconds:F0}s): {e.Message}");
        }
        finally
        {
            registration.Dispose();
            timeoutRegistration.Dispose();
            KillTree();
        }
    }
}

using Archive.Application;
using Archive.Storage;
using System.Diagnostics;
using System.Text.Json;

namespace Unit;

/// <summary>
/// N4-07 — 실해상도 품질 측정 보강(next4 §3 N4-07). 10초 상한 샘플의 다구간 평가.
/// - 긴 VERIFIED 런을 최대 3창으로 균등 분할해 창별 VMAF를 측정한다 — 일부 구간 손상이
///   중앙 10초 샘플에 걸리지 않아 놓치는 사례(next4 §120 "10초 상한 샘플을 다구간/대표 샘플로
///   평가하되 분석 범위 표시")를 방어한다.
/// - measured.vmaf는 창별 최소값(가장 나쁜 구간 — 보수적), params.windows에 창별 값과
///   구간(분석 범위)을 기록한다. blockdetect·blurdetect·volumedetect는 파일 특성 근사로
///   첫 창 측정을 유지한다(비용 상한).
/// </summary>
public class N407QualityWindowsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-n407qw", Guid.NewGuid().ToString("N"), "src");
    private readonly Database _db;

    public N407QualityWindowsTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-n407qw", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    [Fact]
    public void 긴_VERIFIED_런은_다구간으로_분할_측정하고_분석_범위를_기록한다()
    {
        var a = CreateVideo("qw-a.mkv", duration: 30);
        CreateClip("qw-b.mkv", a, 0, 30); // B = A 전체 — 30s VERIFIED 런
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        new QualityMeasurer(_db).Measure();

        using var doc = JsonDocument.Parse(MeasuredRowOf("qw-a.mkv", "qw-b.mkv")!);
        var windows = doc.RootElement.GetProperty("params").GetProperty("windows");
        Assert.True(windows.GetArrayLength() >= 2,
            $"30s 런이 다구간으로 분할되지 않음: {windows.GetArrayLength()}창");
        foreach (var w in windows.EnumerateArray())
        {
            Assert.True(w.GetProperty("startUs").GetInt64() >= 0, "창 시작 기록");
            Assert.True(w.GetProperty("endUs").GetInt64() > w.GetProperty("startUs").GetInt64(), "창 끝 기록");
            Assert.True(w.GetProperty("vmaf").GetDouble() >= 0, "창별 VMAF 기록");
        }
        // 창들이 겹치지 않고 런을 균등 커버 — 분석 범위 표시
        var starts = windows.EnumerateArray().Select(w => w.GetProperty("startUs").GetInt64()).ToList();
        Assert.Equal(starts, starts.Distinct().ToList());
    }

    [Fact]
    public void measured_vmaf는_창별_최소값이다()
    {
        var a = CreateVideo("qw-min.mkv", duration: 30);
        CreateClip("qw-min-b.mkv", a, 0, 30);
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        new QualityMeasurer(_db).Measure();

        using var doc = JsonDocument.Parse(MeasuredRowOf("qw-min.mkv", "qw-min-b.mkv")!);
        var windows = doc.RootElement.GetProperty("params").GetProperty("windows")
            .EnumerateArray().Select(w => w.GetProperty("vmaf").GetDouble()).ToList();
        var measured = doc.RootElement.GetProperty("measured").GetProperty("vmaf").GetDouble();
        Assert.Equal(windows.Min(), measured); // 가장 나쁜 구간 — 보수적 요약
    }

    [Fact]
    public void 짧은_런은_단일_창을_유지한다()
    {
        var a = CreateVideo("qw-short.mkv", duration: 8);
        CreateClip("qw-short-b.mkv", a, 0, 8); // 8s — MaxSegmentUs 이하
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        new QualityMeasurer(_db).Measure();

        using var doc = JsonDocument.Parse(MeasuredRowOf("qw-short.mkv", "qw-short-b.mkv")!);
        var windows = doc.RootElement.GetProperty("params").GetProperty("windows");
        Assert.Equal(1, windows.GetArrayLength());
    }

    [Theory]
    [InlineData(100.0, true)]   // libvmaf 결함 지문 — 100.000000 고정(자기비교조차 99.79)
    [InlineData(99.99, true)]   // 임계 이상 — 결함 의심
    [InlineData(99.79, false)]  // 자기비교 실측 수준 — 정상 범위
    [InlineData(97.23, false)]  // 재인코딩 실측 수준
    [InlineData(40.86, false)]  // 낮은 점수 — 정상 기록
    public void VMAF_100_고정은_결함으로_감지한다(double vmaf, bool expectedDefect)
    {
        // next4 §119 "각 지표의 한계 명시" — libvmaf(ffmpeg 9.0.1)에서 참조-변형 쌍이
        // 명백히 다름(내부 PSNR 34dB)에도 VMAF 100.000000을 반환하는 결함 실측(N4-07).
        // 완전 동일 쌍은 Stage 12 CROSS 경로에 없으므로 임계 이상은 측정 실패(fail closed).
        Assert.Equal(expectedDefect, QualityMeasurer.VmafIsDefect(vmaf));
    }

    private string? MeasuredRowOf(string fileA, string fileB)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT q.values_json FROM quality q
            JOIN file_versions va ON va.version_id = q.version_id
            JOIN file_versions vb ON vb.version_id = q.paired_version
            JOIN paths pa ON pa.file_id = va.file_id AND pa.online = 1
            JOIN paths pb ON pb.file_id = vb.file_id AND pb.online = 1
            WHERE ((pa.original_path = $a AND pb.original_path = $b)
                OR (pa.original_path = $b AND pb.original_path = $a))
              AND q.metric_version = 'p1015-v1';
            """;
        cmd.Parameters.AddWithValue("$a", Path.Combine(_root, fileA));
        cmd.Parameters.AddWithValue("$b", Path.Combine(_root, fileB));
        return cmd.ExecuteScalar() as string;
    }

    private string CreateClip(string name, string source, double startSeconds, double durationSeconds)
    {
        var path = Path.Combine(_root, name);
        var si = new ProcessStartInfo { FileName = "ffmpeg", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[]
        {
            "-y", "-v", "error",
            "-ss", startSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-t", durationSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-i", source,
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", path,
        })
        {
            si.ArgumentList.Add(a);
        }
        using var p = Process.Start(si)!;
        p.WaitForExit(120_000);
        Assert.Equal(0, p.ExitCode);
        return path;
    }

    private string CreateVideo(string name, double duration = 20)
    {
        var path = Path.Combine(_root, name);
        var si = new ProcessStartInfo { FileName = "ffmpeg", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        var args = new List<string>
        {
            "-y", "-v", "error", "-f", "lavfi",
            "-i", $"testsrc2=size=160x90:rate=30:duration={duration.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            "-f", "lavfi", "-i", "anoisesrc=d=30:c=pink:r=48000:seed=1",
            "-map", "0:v", "-map", "1:a",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", path,
        };
        foreach (var a in args)
        {
            si.ArgumentList.Add(a);
        }
        using var p = Process.Start(si)!;
        p.WaitForExit(120_000);
        Assert.Equal(0, p.ExitCode);
        return path;
    }
}

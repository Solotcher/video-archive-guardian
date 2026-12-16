using Archive.Application;
using Archive.Storage;
using System.Diagnostics;
using System.Text.Json;

namespace Unit;

/// <summary>
/// P1-015 — 실제 품질 평가(next3 §8, AUD-015). Stage 12 대리 지표를 FFmpeg 실측으로 보강한다.
/// - VMAF는 참조 관계가 적절한 쌍(VERIFIED 커버리지 존재 — 동일 시간축 대응 검증됨)만 측정(PRD §8).
/// - blockdetect·blurdetect·volumedetect는 파일별 독립 측정 — 실효 품질·블록 노이즈·클리핑·무음 근거.
/// - 측정 범위·알고리즘·파라미터를 기록한다(PRD §8 "품질 평가 범위, 측정 알고리즘 및 신뢰도 기록").
/// - 측정 실패·도구 부재는 건너뛴다(기존 Stage 12 근거 유지 — fail closed). 판정은 근거 표시일 뿐
///   자동 보존 결정에 쓰이지 않는다(PRD §9.3).
/// </summary>
public class P1015QualityMeasureTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1015qm", Guid.NewGuid().ToString("N"), "src");
    private readonly Database _db;

    public P1015QualityMeasureTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-p1015qm", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    [Fact]
    public void Stage15는_VERIFIED_쌍의_VMAF와_파일별_실측을_기록한다()
    {
        var a = CreateVideo("qm-a.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateClip("qm-b.mkv", a, 0, 10); // B = A[0..10] — VERIFIED 커버리지 존재

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        new QualityMeasurer(_db).Measure();

        using var doc = JsonDocument.Parse(MeasuredRowOf("qm-a.mkv", "qm-b.mkv")!);
        var measured = doc.RootElement.GetProperty("measured");
        // shortcut: 160×90 합성은 VMAF 모델 스케일 밖 — 동일 콘텐츠 재인코딩 실측 52~55
        // (CRF18>CRF23 반영 확인). 절대 임계는 실물 해상도(P1-016 코퍼스)에서 캘리브레이션.
        Assert.True(measured.GetProperty("vmaf").GetDouble() >= 40.0,
            $"동일 콘텐츠 재인코딩 VMAF 미달: {measured.GetProperty("vmaf").GetDouble():F1}");
        Assert.True(measured.GetProperty("blockA").GetDouble() > 0);
        Assert.True(measured.GetProperty("blurA").GetDouble() > 0);
        Assert.True(measured.GetProperty("audioA").GetProperty("peakDb").GetDouble() <= 0);
        Assert.True(measured.GetProperty("audioA").GetProperty("meanDb").GetDouble() > -60);

        var paramsJson = doc.RootElement.GetProperty("params");
        Assert.True(paramsJson.GetProperty("segmentStartUs").GetInt64() >= 0, "측정 구간 기록");
        Assert.True(paramsJson.GetProperty("segmentEndUs").GetInt64() > 0, "측정 구간 기록");
        Assert.False(string.IsNullOrWhiteSpace(paramsJson.GetProperty("ffmpegVersion").GetString()), "측정 알고리즘·도구 기록");
    }

    [Fact]
    public void Stage15는_참조_관계가_없는_쌍을_측정하지_않는다()
    {
        var a = CreateVideo("qm-a.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateClip("qm-b.mkv", a, 0, 10);
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM coverage WHERE status = 'VERIFIED';"; // 대응 검증 제거
            cmd.ExecuteNonQuery();
        }

        new QualityMeasurer(_db).Measure();

        Assert.Null(MeasuredRowOf("qm-a.mkv", "qm-b.mkv")); // 참조 관계 미확정 — 측정 금지(PRD §8)
    }

    [Fact]
    public void Stage15는_재실행에서_멱등이다()
    {
        var a = CreateVideo("qm-a.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateClip("qm-b.mkv", a, 0, 10);
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        new QualityMeasurer(_db).Measure();
        var first = AllMeasuredRows();

        new QualityMeasurer(_db).Measure();

        Assert.Equal(first, AllMeasuredRows());
    }

    [Fact]
    public void Stage15는_도구_부재시_건너뛰고_기존_근거를_유지한다()
    {
        var a = CreateVideo("qm-a.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateClip("qm-b.mkv", a, 0, 10);
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        new QualityMeasurer(_db).Measure();
        var before = AllMeasuredRows();

        new QualityMeasurer(_db, new MediaWorker("missing-ffmpeg")).Measure(); // 예외 전파 없음

        Assert.Equal(before, AllMeasuredRows()); // 측정 실패 — 기존 근거 유지
    }

    [Fact]
    public void 파이프라인은_품질_실측을_보고서로_노출한다()
    {
        var a = CreateVideo("qm-a.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateClip("qm-b.mkv", a, 0, 10);

        var report = new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        Assert.True(report.MeasuredPairs >= 1, $"실측 쌍 미집계: {report.MeasuredPairs}");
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

    private List<string> AllMeasuredRows()
    {
        var rows = new List<string>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT version_id, paired_version, values_json FROM quality WHERE metric_version = 'p1015-v1' ORDER BY version_id, paired_version;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            rows.Add($"{r.GetString(0)}|{r.GetString(1)}|{r.GetString(2)}");
        }
        return rows;
    }

    private string CreateClip(string name, string source, double startSeconds, double durationSeconds, int width = 320, int height = 180)
    {
        var path = Path.Combine(_root, name);
        var si = new ProcessStartInfo { FileName = "ffmpeg", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[]
        {
            "-y", "-v", "error",
            "-ss", startSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-t", durationSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-i", source,
            "-vf", $"scale={width}:{height}",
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

    private string CreateVideo(string name, string? audio = "anoisesrc=d=20:c=pink:r=48000:seed=1", int width = 160, int height = 90, double duration = 20)
    {
        var path = Path.Combine(_root, name);
        var si = new ProcessStartInfo { FileName = "ffmpeg", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        var args = new List<string> { "-y", "-v", "error", "-f", "lavfi", "-i", $"testsrc2=size={width}x{height}:rate=30:duration={duration.ToString(System.Globalization.CultureInfo.InvariantCulture)}" };
        if (audio is not null)
        {
            args.AddRange(new[] { "-f", "lavfi", "-i", audio, "-map", "0:v", "-map", "1:a" });
        }
        args.AddRange(new[] { "-c:v", "libx264", "-pix_fmt", "yuv420p" });
        if (audio is not null)
        {
            args.AddRange(new[] { "-c:a", "aac" });
        }
        args.Add("-shortest");
        args.Add(path);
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

using Archive.Application;
using Archive.Storage;
using System.Diagnostics;
using System.Text.Json;

namespace Unit;

/// <summary>
/// P1-013 Stage 12 — 트랙 및 품질 비교(next3 §7). CROSS 판정이 있는 쌍의 media_streams 트랙 구성을
/// TrackVerifier(AUD-007)로 비교하고, Stage 8 오디오 판정을 내용 증거로 격상한다(GA-007 — 오디오 트랙이
/// 1개일 때만 전체 검증 인정). 품질은 대리 지표(resolution·bitrate)만 기록하며 vmaf 미측정은
/// Unknown 차원으로 남긴다(P1-015 실측 전 — T052 "실측 기입 금지"). 결과는 quality 테이블 기록이며
/// REVIEW/HOLD 상태 생성은 Stage 13 범위다.
/// </summary>
public class P1013TrackQualityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1013tq", Guid.NewGuid().ToString("N"), "src");
    private readonly Database _db;

    public P1013TrackQualityTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-p1013tq", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    [Fact]
    public void Stage12는_합치_쌍의_트랙과_대리_품질을_기록한다()
    {
        CreateVideo("tq-same1.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateVideo("tq-same2.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1", width: 320, height: 180);

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        var row = QualityRowOf("tq-same1.mkv", "tq-same2.mkv");
        Assert.NotNull(row);
        using var doc = JsonDocument.Parse(row!);
        var tracks = doc.RootElement.GetProperty("tracks");
        Assert.Equal("Same", tracks.GetProperty("video").GetString());
        Assert.Equal("Same", tracks.GetProperty("audio").GetString());
        Assert.True(tracks.GetProperty("audioContentVerified").GetBoolean(), "오디오 1개+지문 Same — 내용 검증됨");

        var quality = doc.RootElement.GetProperty("quality");
        Assert.False(string.IsNullOrWhiteSpace(quality.GetProperty("verdict").GetString()));
        Assert.True(quality.GetProperty("unknownDimensions").GetInt32() >= 1, "vmaf 미측정 — Unknown 차원");

        var metrics = doc.RootElement.GetProperty("metrics");
        var resolution = metrics.EnumerateArray().Single(m => m.GetProperty("name").GetString() == "resolution");
        var pixels = new[] { resolution.GetProperty("valueA").GetInt64(), resolution.GetProperty("valueB").GetInt64() };
        Assert.Contains(14400L, pixels);   // 160×90
        Assert.Contains(57600L, pixels);   // 320×180

        var duration = doc.RootElement.GetProperty("duration_us");
        Assert.True(duration.GetProperty("a").GetInt64() > 0);
        Assert.True(duration.GetProperty("b").GetInt64() > 0);
    }

    [Fact]
    public void Stage12는_오디오_상충을_내용_증거로_격상한다()
    {
        CreateVideo("tq-a.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateVideo("tq-conflict.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=2"); // 영상 동일·오디오 다름
        CreateVideo("tq-silent.mkv", audio: null);                                     // 오디오 없음 — 고유 트랙

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        var conflict = JsonDocument.Parse(QualityRowOf("tq-a.mkv", "tq-conflict.mkv")!);
        Assert.Equal("Different", conflict.RootElement.GetProperty("tracks").GetProperty("audio").GetString());

        var silent = JsonDocument.Parse(QualityRowOf("tq-a.mkv", "tq-silent.mkv")!);
        var tracks = silent.RootElement.GetProperty("tracks");
        Assert.True(tracks.GetProperty("hasUniqueTrack").GetBoolean(), "오디오 OnlyIn — 고유 트랙 충돌");
    }

    [Fact]
    public void Stage12는_재실행에서_멱등이다()
    {
        CreateVideo("tq-same1.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateVideo("tq-same2.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1", width: 320, height: 180);

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        var first = AllQualityRows();

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        Assert.Equal(first, AllQualityRows());
    }

    [Fact]
    public void 파이프라인은_트랙_충돌을_보고서로_노출한다()
    {
        CreateVideo("tq-a.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateVideo("tq-silent.mkv", audio: null);

        var report = new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        Assert.True(report.TrackConflicts >= 1, $"트랙 충돌 미집계: {report.TrackConflicts}");
    }

    private string? QualityRowOf(string fileA, string fileB)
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
              AND q.metric_version = 'stage12-v1';
            """;
        cmd.Parameters.AddWithValue("$a", Path.Combine(_root, fileA));
        cmd.Parameters.AddWithValue("$b", Path.Combine(_root, fileB));
        return cmd.ExecuteScalar() as string;
    }

    private List<string> AllQualityRows()
    {
        var rows = new List<string>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT version_id, paired_version, values_json FROM quality WHERE metric_version = 'stage12-v1' ORDER BY version_id, paired_version;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            rows.Add($"{r.GetString(0)}|{r.GetString(1)}|{r.GetString(2)}");
        }
        return rows;
    }

    private void CreateVideo(string name, string? audio = "anoisesrc=d=20:c=pink:r=48000:seed=1", int width = 160, int height = 90, double duration = 20)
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
    }
}

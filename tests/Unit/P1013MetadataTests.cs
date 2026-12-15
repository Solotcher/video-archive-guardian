using Archive.Application;
using Archive.Storage;
using System.Diagnostics;

namespace Unit;

/// <summary>
/// P1-013 Stage 2 완성 — ffprobe 메타데이터·실제 트랙 추출을 media_streams에 기록한다.
/// 현재 버전만 대상이며 재실행 시 교체(멱등)한다. Stage 10(커버리지)의 실제 길이 근거가 된다(GA-006).
/// </summary>
public class P1013MetadataTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1013m2", Guid.NewGuid().ToString("N"), "src");
    private readonly Database _db;

    public P1013MetadataTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-p1013m2", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    [Fact]
    public void Stage2는_메타데이터와_실제_트랙을_기록한다()
    {
        CreateVideo("av.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        var video = StreamsOf("av.mkv", "video");
        var audio = StreamsOf("av.mkv", "audio");
        Assert.Single(video);
        Assert.Single(audio);
        Assert.Equal("h264", video[0].codec);
        Assert.Equal("aac", audio[0].codec);
        Assert.InRange(video[0].end_us, 18_000_000, 21_500_000); // 20s 합성 — 실제 길이 근거
        Assert.InRange(audio[0].end_us, 18_000_000, 21_500_000);
    }

    [Fact]
    public void Stage2는_재실행시_중복_기록하지_않는다()
    {
        CreateVideo("av.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        var first = AllStreams();
        Assert.True(first >= 2, $"트랙 미기록: {first}");

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        Assert.Equal(first, AllStreams()); // 교체 — 중복 없음
    }

    [Fact]
    public void Stage2는_Quick에서_트랙을_기록하지_않는다()
    {
        CreateVideo("av.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Quick);

        Assert.Equal(0, AllStreams());
    }

    private record StreamRow(string type, string? codec, long end_us);

    private string VersionIdOf(string fileName)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT v.version_id FROM file_versions v
            JOIN files f ON f.file_id = v.file_id
            JOIN paths p ON p.file_id = f.file_id
            WHERE p.original_path = $p AND f.current_version = v.version_id;
            """;
        cmd.Parameters.AddWithValue("$p", Path.Combine(_root, fileName));
        return (cmd.ExecuteScalar() as string) ?? throw new InvalidOperationException($"버전 미발견: {fileName}");
    }

    private List<StreamRow> StreamsOf(string fileName, string type)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT ms.type, ms.codec, ms.end_us FROM media_streams ms
            WHERE ms.version_id = $v AND ms.type = $t ORDER BY ms.stream_id;
            """;
        cmd.Parameters.AddWithValue("$v", VersionIdOf(fileName));
        cmd.Parameters.AddWithValue("$t", type);
        using var r = cmd.ExecuteReader();
        var rows = new List<StreamRow>();
        while (r.Read())
        {
            rows.Add(new StreamRow(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? 0 : r.GetInt64(2)));
        }
        return rows;
    }

    private int AllStreams()
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM media_streams;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private void CreateVideo(string name, string? audio, int width = 160, int height = 90)
    {
        var path = Path.Combine(_root, name);
        var si = new ProcessStartInfo { FileName = "ffmpeg", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        var args = new List<string> { "-y", "-v", "error", "-f", "lavfi", "-i", $"testsrc2=size={width}x{height}:rate=30:duration=20" };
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

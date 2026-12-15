using Archive.Application;
using Archive.Storage;
using System.Diagnostics;

namespace Unit;

/// <summary>
/// P1-013 Stage 9 — 합치(CROSS_VERIFIED) 후보 쌍의 시간축 정렬. TemporalAligner(P1-011)로
/// 오프셋 가설을 형성해 match_spans에 기록한다. 세그먼트는 정렬 가설이며 verified 승격은 Stage 10~11.
/// 상충(REVIEW/HOLD 대상)·불명 쌍은 정렬하지 않는다.
/// </summary>
public class P1013SpanAlignTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1013s", Guid.NewGuid().ToString("N"), "src");
    private readonly Database _db;

    public P1013SpanAlignTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-p1013s", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    [Fact]
    public void Stage9는_합치_쌍의_정렬_세그먼트를_기록한다()
    {
        CreateVideo("av-same1.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateVideo("av-same2.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1", width: 320, height: 180);

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        var spans = SpansOf("av-same1.mkv", "av-same2.mkv");
        Assert.True(spans.Count >= 1, $"정렬 세그먼트 미기록(진단: spans={spans.Count}, 전체={AllSpans()})");
        // 다중 가설 설계(반복 모티프 별도 세그먼트) — 지배 세그먼트(최장)가 주 오프셋(≈0)이어야 한다
        var dominant = spans.OrderByDescending(s => s.a_end_us - s.a_start_us).First();
        Assert.True(Math.Abs(dominant.offset_us) <= 1_000_000,
            $"지배 세그먼트 오프셋 이상: {dominant.offset_us}µs — {Describe(spans)}");
        var total = spans.Sum(s => s.a_end_us - s.a_start_us);
        Assert.True(total >= 14_000_000, $"커버리지 부족: {total / 1_000_000.0:F1}s / 20s — {Describe(spans)}");
    }

    [Fact]
    public void Stage9는_상충_쌍을_정렬하지_않는다()
    {
        CreateVideo("av-same1.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateVideo("av-conflict.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=2"); // 영상 동일·오디오 다름

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        Assert.Equal(0, SpansOf("av-same1.mkv", "av-conflict.mkv").Count); // REVIEW/HOLD 유지 — 정렬 안 함
    }

    [Fact]
    public void Stage9는_재실행시_멱등이다()
    {
        CreateVideo("av-same1.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateVideo("av-same2.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1", width: 320, height: 180);

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        var first = AllSpans();
        Assert.True(first >= 1, $"1차 세그먼트 미기록: {first}");

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        Assert.Equal(first, AllSpans()); // 중복 기록 없음
    }

    private record SpanRow(long a_start_us, long a_end_us, long b_start_us, long b_end_us, long offset_us);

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

    private List<SpanRow> SpansOf(string fileA, string fileB)
    {
        var ids = new[] { VersionIdOf(fileA), VersionIdOf(fileB) };
        var (a, b) = string.CompareOrdinal(ids[0], ids[1]) <= 0 ? (ids[0], ids[1]) : (ids[1], ids[0]);
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT a_start_us, a_end_us, b_start_us, b_end_us, offset_us FROM match_spans
            WHERE version_a = $a AND version_b = $b ORDER BY a_start_us;
            """;
        cmd.Parameters.AddWithValue("$a", a);
        cmd.Parameters.AddWithValue("$b", b);
        using var r = cmd.ExecuteReader();
        var rows = new List<SpanRow>();
        while (r.Read())
        {
            rows.Add(new SpanRow(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4)));
        }
        return rows;
    }

    private int AllSpans()
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM match_spans;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static string Describe(List<SpanRow> spans) =>
        string.Join(", ", spans.Select(s => $"[{s.a_start_us / 1_000_000.0:F1}~{s.a_end_us / 1_000_000.0:F1}s off={s.offset_us / 1_000_000.0:F1}s]"));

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

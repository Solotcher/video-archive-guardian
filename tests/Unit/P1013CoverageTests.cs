using Archive.Application;
using Archive.Storage;
using System.Diagnostics;

namespace Unit;

/// <summary>
/// P1-013 Stage 10 — 부분 중복 구간 산출. match_spans(정렬 가설)에 실제 길이 근거(media_streams)와
/// 프레임 히트를 결합해 CoverageVerifier로 후보 구간을 산출하고 coverage에 기록한다.
/// 후보 구간은 경계 미정밀이며 Verified 승격은 Stage 11(경계 정밀 분석)이다(AUD-006 정직 표현).
/// </summary>
public class P1013CoverageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1013cv", Guid.NewGuid().ToString("N"), "src");
    private readonly Database _db;

    public P1013CoverageTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-p1013cv", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    [Fact]
    public void Stage10은_합치_쌍의_후보_구간을_양쪽_버전에_기록한다()
    {
        CreateVideo("av-same1.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateVideo("av-same2.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1", width: 320, height: 180);

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        var a = CoverageOf("av-same1.mkv");
        var b = CoverageOf("av-same2.mkv");
        Assert.True(a.total_us >= 14_000_000, $"A 후보 커버리지 부족: {a.total_us / 1_000_000.0:F1}s — status={a.status}");
        Assert.True(b.total_us >= 14_000_000, $"B 후보 커버리지 부족: {b.total_us / 1_000_000.0:F1}s");
        Assert.Equal("CANDIDATE", a.status);
    }

    [Fact]
    public void Stage10은_실제_길이를_벗어난_세그먼트를_기록하지_않는다_GA006()
    {
        // 합성 쌍으로 파이프라인 실행 후, 실제 길이(20s)를 크게 벗어나는 세그먼트를 직접 삽입해 재기록
        CreateVideo("av-same1.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateVideo("av-same2.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1", width: 320, height: 180);
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        var before = AllCoverage();

        InsertBogusSpan("av-same1.mkv", "av-same2.mkv", aStartUs: 0, aEndUs: 9_999_000_000);

        new SpanCoverageWriter(_db).Write(); // GA-006 fail closed — 예외 전파 대신 해당 쌍 건너뜀

        Assert.Equal(before, AllCoverage()); // 무효 증거로 새 기록 없음(기존 유효 기록 유지)
    }

    [Fact]
    public void Stage10은_재실행시_멱등이다()
    {
        CreateVideo("av-same1.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateVideo("av-same2.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1", width: 320, height: 180);

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        var first = AllCoverage();
        Assert.True(first >= 2, $"커버리지 미기록: {first}");

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        Assert.Equal(first, AllCoverage()); // 중복 기록 없음
    }

    private record CoverageInfo(int rows, long total_us, string? status);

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

    private CoverageInfo CoverageOf(string fileName)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*), COALESCE(SUM(end_us - start_us), 0), MIN(status) FROM coverage
            WHERE version_id = $v AND comparison_scope = 'partial-duplicate';
            """;
        cmd.Parameters.AddWithValue("$v", VersionIdOf(fileName));
        using var r = cmd.ExecuteReader();
        r.Read();
        return new CoverageInfo(r.GetInt32(0), r.GetInt64(1), r.IsDBNull(2) ? null : r.GetString(2));
    }

    private int AllCoverage()
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM coverage WHERE comparison_scope = 'partial-duplicate';";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private void InsertBogusSpan(string fileA, string fileB, long aStartUs, long aEndUs)
    {
        var ids = new[] { VersionIdOf(fileA), VersionIdOf(fileB) };
        var (a, b) = string.CompareOrdinal(ids[0], ids[1]) <= 0 ? (ids[0], ids[1]) : (ids[1], ids[0]);
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO match_spans(version_a, version_b, a_start_us, a_end_us, b_start_us, b_end_us, offset_us, scale, confidence_flags, verify_version)
            VALUES ($a, $b, $as, $ae, $bs, $be, 0, 1.0, 'visual-lsh', 'bogus');
            """;
        cmd.Parameters.AddWithValue("$a", a);
        cmd.Parameters.AddWithValue("$b", b);
        cmd.Parameters.AddWithValue("$as", aStartUs);
        cmd.Parameters.AddWithValue("$ae", aEndUs);
        cmd.Parameters.AddWithValue("$bs", aStartUs);
        cmd.Parameters.AddWithValue("$be", aEndUs);
        cmd.ExecuteNonQuery();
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

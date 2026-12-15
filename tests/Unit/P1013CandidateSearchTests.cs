using Archive.Application;
using Archive.Storage;
using System.Diagnostics;

namespace Unit;

/// <summary>
/// P1-013 Stage 7 — 영상 지문(pHash) LSH 후보 쌍 산출. 후보는 "조사 대상"이지 판정이 아니다(PRD §7.3).
/// 같은 콘텐츠(다른 해상도·다른 바이트)는 후보가 되고, 다른 콘텐츠는 후보가 아니다.
/// </summary>
public class P1013CandidateSearchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1013c", Guid.NewGuid().ToString("N"), "src");
    private readonly Database _db;

    public P1013CandidateSearchTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-p1013c", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    [Fact]
    public void Stage7_같은_콘텐츠는_후보가_되고_다른_콘텐츠는_아니다()
    {
        CreateVideo("same-a.mkv", "testsrc2", width: 320, height: 180, seconds: 20);
        CreateVideo("same-b.mkv", "testsrc2", width: 160, height: 90, seconds: 20); // 같은 패턴·다른 해상도·다른 바이트
        CreateVideo("other.mkv", "smptebars", width: 160, height: 90, seconds: 20);

        var report = new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        Assert.True(report.FingerprintCandidates >= 1, $"후보 미산출: {report.FingerprintCandidates}");
        // 같은 Analyze 실행에서 Stage 8이 상태를 갱신하므로 상태 불문 source_flags로 조회한다
        Assert.Equal(1, CountVisualLshEdges("same-a.mkv", "same-b.mkv")); // 동일 콘텐츠 → 후보 쌍
        Assert.Equal(0, CountVisualLshEdges("same-a.mkv", "other.mkv"));  // 다른 콘텐츠 → 비후보
    }

    [Fact]
    public void Stage7_재실행시_후보_쌍이_중복_저장되지_않는다()
    {
        CreateVideo("same-a.mkv", "testsrc2", width: 320, height: 180, seconds: 20);
        CreateVideo("same-b.mkv", "testsrc2", width: 160, height: 90, seconds: 20);

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        var first = CountAllVisualLshEdges();
        Assert.True(first >= 1, $"1차 후보 미산출: {first}");

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep); // 지문 캐시 재사용 재실행
        Assert.Equal(first, CountAllVisualLshEdges());
    }

    [Fact]
    public void Stage7_Quick은_후보_검색을_하지_않는다()
    {
        CreateVideo("same-a.mkv", "testsrc2", width: 320, height: 180, seconds: 20);
        CreateVideo("same-b.mkv", "testsrc2", width: 160, height: 90, seconds: 20);

        var report = new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Quick);

        Assert.Equal(0, report.FingerprintCandidates);
        Assert.Equal(0, CountAllVisualLshEdges());
    }

    private void CreateVideo(string name, string pattern, int width, int height, double seconds)
    {
        var path = Path.Combine(_root, name);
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
            "-f", "lavfi", "-i", $"{pattern}=size={width}x{height}:rate=30:duration={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", path,
        })
        {
            si.ArgumentList.Add(a);
        }
        using var p = Process.Start(si)!;
        p.WaitForExit(120_000);
        Assert.Equal(0, p.ExitCode);
    }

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

    private int CountVisualLshEdges(string fileA, string fileB)
    {
        var ids = new[] { VersionIdOf(fileA), VersionIdOf(fileB) };
        var (a, b) = string.CompareOrdinal(ids[0], ids[1]) <= 0 ? (ids[0], ids[1]) : (ids[1], ids[0]);
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*) FROM candidate_edges
            WHERE source_flags = 'visual-lsh' AND version_a = $a AND version_b = $b;
            """;
        cmd.Parameters.AddWithValue("$a", a);
        cmd.Parameters.AddWithValue("$b", b);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private int CountAllVisualLshEdges()
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM candidate_edges WHERE source_flags = 'visual-lsh';";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
}

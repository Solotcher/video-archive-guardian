using Archive.Application;
using Archive.Storage;
using System.Diagnostics;

namespace Unit;

/// <summary>
/// P1-013 Stage 8 — 영상·오디오 교차 검증. LSH 후보 쌍에 실제 오디오 비교를 수행한다
/// (지문 생성만으로 오디오 비교 완료 처리 금지 — next3.md §7). 무음·저정보 오디오는 구분하며,
/// 영상(후보)과 오디오가 상충하면 CROSS_CONFLICT(REVIEW/HOLD 대상)로 분류한다.
/// 임계값은 합성 실측 기준(동일 1.0 / 이종 0.10 / 저정보 다양성 0.02)의 실험 기본값이다.
/// </summary>
public class P1013CrossValidationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1013x", Guid.NewGuid().ToString("N"), "src");
    private readonly Database _db;

    public P1013CrossValidationTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-p1013x", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    [Fact]
    public void PagesKeepInitialUpperBound()
    {
        N404LshTopKTests.Seed(_db, 2, 0);
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            WITH RECURSIVE nums(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM nums WHERE i<513)
            INSERT INTO candidate_edges(edge_id,version_a,version_b,state)
            SELECT i,'v-000','v-001','FINGERPRINT_CANDIDATE' FROM nums;
            INSERT INTO candidate_edges(version_a,version_b,state) VALUES ('old','v-001','FINGERPRINT_CANDIDATE');
            """;
        cmd.ExecuteNonQuery();
        var seen = new List<long>();
        foreach (var pair in CrossValidationRunner.CandidatePairs(_db))
        {
            seen.Add(pair.EdgeId);
            if (seen.Count != 512) continue;
            cmd.CommandText = """
                UPDATE candidate_edges SET state='VERIFIED' WHERE edge_id<=512;
                INSERT INTO candidate_edges(version_a,version_b,state) VALUES ('v-000','v-001','FINGERPRINT_CANDIDATE');
                """;
            cmd.ExecuteNonQuery();
        }
        Assert.Equal(Enumerable.Range(1,513).Select(x => (long)x), seen);
        Assert.Equal(new long[] {513,515}, CrossValidationRunner.CandidatePairs(_db).Select(x => x.EdgeId));
    }

    // ---- 순수 오디오 비교 단위 ----

    [Fact]
    public void 오디오_비교는_동일_콘텐츠를_Same으로_이종을_Different로_판정한다()
    {
        var same = CrossValidator.CompareAudio(RawOf("x-n1.mkv"), RawOf("x-n1b.mkv"));
        var diff = CrossValidator.CompareAudio(RawOf("x-n1.mkv"), RawOf("x-n2.mkv"));

        Assert.Equal(AudioMatchState.Same, same.State);
        Assert.Equal(AudioMatchState.Different, diff.State);
    }

    [Fact]
    public void 오디오_비교는_저정보를_구분해_무음_충돌을_방어한다()
    {
        // 사인·무음은 다양성 0.02 실측 — 값이 달라도(558758263 vs 627964279) 비교 근거 없음
        var lowInfo = CrossValidator.CompareAudio(RawOf("x-sine.m4a"), RawOf("x-sil.m4a"));

        Assert.Equal(AudioMatchState.Uncertain, lowInfo.State);
        Assert.True(lowInfo.LowInfo);
    }

    // ---- 후보 쌍 상태 갱신 통합 ----

    [Fact]
    public void Stage8은_후보_쌍을_교차_검증해_합치_상충_불명으로_갱신한다()
    {
        CreateVideo("av-same1.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateVideo("av-same2.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1", width: 320, height: 180); // 동일 내용·다른 해상도
        CreateVideo("av-conflict.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=2");   // 영상 동일·오디오 다름 → 상충
        CreateVideo("av-silent.mkv", audio: null);                                       // 오디오 없음 → 불명

        var report = new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        Assert.True(report.FingerprintCandidates >= 3, $"후보 미산출: {report.FingerprintCandidates}");
        Assert.Equal("CROSS_VERIFIED", EdgeStateOf("av-same1.mkv", "av-same2.mkv"));
        Assert.Equal("CROSS_CONFLICT", EdgeStateOf("av-same1.mkv", "av-conflict.mkv")); // 상충 — REVIEW/HOLD 대상
        Assert.Equal("CROSS_INCONCLUSIVE", EdgeStateOf("av-same1.mkv", "av-silent.mkv"));
        Assert.True(report.CrossConflicts >= 1, $"상충 미집계: {report.CrossConflicts}");
    }

    [Fact]
    public void Stage8은_재실행시_멱등이다()
    {
        CreateVideo("av-same1.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateVideo("av-same2.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1", width: 320, height: 180);

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        var first = EdgeStateOf("av-same1.mkv", "av-same2.mkv");

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep); // Stage 7이 FINGERPRINT_CANDIDATE 재생성 없이 통과
        Assert.Equal(first, EdgeStateOf("av-same1.mkv", "av-same2.mkv"));
        Assert.Equal(1, CountEdgesFor("av-same1.mkv")); // 중복 edge 없음
    }

    // ---- 헬퍼 ----

    private uint[] RawOf(string name)
    {
        var path = Path.Combine(_root, name);
        if (!File.Exists(path))
        {
            CreateAudioOnly(name);
        }
        var fpcalc = Path.Combine(
            new DirectoryInfo(AppContext.BaseDirectory).FullName, "third_party", "tools", "fpcalc-1.6.2",
            "chromaprint-fpcalc-1.6.2-windows-x86_64", "fpcalc.exe");
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null && !File.Exists(fpcalc); dir = dir.Parent)
        {
            fpcalc = Path.Combine(dir.FullName, "third_party", "tools", "fpcalc-1.6.2",
                "chromaprint-fpcalc-1.6.2-windows-x86_64", "fpcalc.exe");
        }
        var si = new ProcessStartInfo { FileName = fpcalc, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        si.ArgumentList.Add("-raw");
        si.ArgumentList.Add("-length");
        si.ArgumentList.Add("0");
        si.ArgumentList.Add(path);
        using var p = Process.Start(si)!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(60_000);
        Assert.Equal(0, p.ExitCode);
        return (output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .First(l => l.StartsWith("FINGERPRINT=", StringComparison.Ordinal))[12..])
            .Split(',').Select(uint.Parse).ToArray();
    }

    private void CreateAudioOnly(string name)
    {
        var path = Path.Combine(_root, name);
        var si = new ProcessStartInfo { FileName = "ffmpeg", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        string source = name.Contains("sine") ? "sine=frequency=440:duration=10"
            : name.Contains("sil") ? "anullsrc=r=48000:cl=mono:d=10"
            : $"anoisesrc=d=10:c=pink:r=48000:seed={(name.Contains("n2") ? 2 : 1)}";
        foreach (var a in new[] { "-y", "-v", "error", "-f", "lavfi", "-i", source, "-c:a", "aac", path })
        {
            si.ArgumentList.Add(a);
        }
        using var p = Process.Start(si)!;
        p.WaitForExit(120_000);
        Assert.Equal(0, p.ExitCode);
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

    private string EdgeStateOf(string fileA, string fileB)
    {
        var ids = new[] { VersionIdOf(fileA), VersionIdOf(fileB) };
        var (a, b) = string.CompareOrdinal(ids[0], ids[1]) <= 0 ? (ids[0], ids[1]) : (ids[1], ids[0]);
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT state FROM candidate_edges
            WHERE version_a = $a AND version_b = $b AND source_flags = 'visual-lsh';
            """;
        cmd.Parameters.AddWithValue("$a", a);
        cmd.Parameters.AddWithValue("$b", b);
        var result = cmd.ExecuteScalar() as string;
        Assert.NotNull(result);
        return result!;
    }

    private int CountEdgesFor(string fileName)
    {
        var id = VersionIdOf(fileName);
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM candidate_edges WHERE version_a = $id OR version_b = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        return Convert.ToInt32(cmd.ExecuteScalar());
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
}

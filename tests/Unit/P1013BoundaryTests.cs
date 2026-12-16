using Archive.Application;
using Archive.Storage;
using System.Diagnostics;

namespace Unit;

/// <summary>
/// P1-013 Stage 11 — 후보 경계 정밀 분석. 경계 인접 구간 dense 재추출(ffmpeg)로 시작·종료 경계를
/// 재검증하고 승격 최소 조건을 충족한 CANDIDATE 구간만 VERIFIED로 승격한다(PRD §8.2, next3 §7
/// "곧바로 Verified 승격 금지"). 검증 실패·도구 부재는 CANDIDATE 유지(fail closed — HOLD).
/// </summary>
public class P1013BoundaryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1013bd", Guid.NewGuid().ToString("N"), "src");
    private readonly Database _db;
    private readonly MediaWorker _worker = new();

    public P1013BoundaryTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-p1013bd", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db?.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    [Fact]
    public void ExtractGrayFramesDense는_지정_구간만_dense_추출한다()
    {
        var video = CreateVideo("dense-src.mkv");

        var (frames, stderr) = _worker.ExtractGrayFramesDense(video, startSeconds: 2.0, durationSeconds: 1.0, framesPerSecond: 10);

        Assert.NotEmpty(frames);
        Assert.Equal(0, frames.Length % 256); // 16×16 gray = 256B 프레임 단위
        Assert.InRange(frames.Length / 256, 8, 12); // 1s @10fps → 10프레임 ±2
        Assert.True(stderr.Length == 0, $"정상 영상에서 decode 오류 출력: {stderr}");
    }

    /// <summary>B=A[0..10] 접두 클립 — Stage 8 청크 정렬(오프셋 무시)이 성립하는 부분 중복 쌍 재료.</summary>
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

    [Fact]
    public void Dense_대응_매칭은_동일_콘텐츠에서_높고_이종에서_낮다()
    {
        // 캘리브레이션(Stage 8 선례 — 합성 실측으로 판정 기본값 근거 확보)
        var same = CreateVideo("cal-same.mkv");
        var clip = CreateClip("cal-clip.mkv", same, 0, 10);            // 동일 콘텐츠·다른 해상도
        var other = CreateVideo("cal-other.mkv", audio: null, duration: 20, source: "smptebars");

        var (sameHits, sameErr) = BoundaryProber.MatchedTimesUs(_worker, same, clip, xStartUs: 2_000_000, yStartUs: 2_000_000, durationUs: 1_000_000, framesPerSecond: 10, threshold: 24);
        var (otherHits, _) = BoundaryProber.MatchedTimesUs(_worker, same, other, xStartUs: 2_000_000, yStartUs: 2_000_000, durationUs: 1_000_000, framesPerSecond: 10, threshold: 24);

        Assert.False(sameErr);
        Assert.True(sameHits.Count >= 8, $"동일 콘텐츠 dense 매치율 부족: {sameHits.Count}/10 — {string.Join(',', sameHits)}");
        Assert.True(otherHits.Count <= 2, $"이종 콘텐츠 dense 오탐: {otherHits.Count}/10");
    }

    [Fact]
    public void Stage11은_접두_클립_쌍을_VERIFIED로_승격하고_경계를_축소한다()
    {
        var a = CreateVideo("bd-a.mkv");
        CreateClip("bd-b.mkv", a, 0, 10);
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        ResetToCandidate(); // 파이프라인 연결 여부와 무관하게 승격 경로를 직접 관측
        var report = new BoundaryPrecisionAnalyzer(_db).Analyze();

        Assert.True(report.Promoted >= 2, $"승격 미달: promoted={report.Promoted} held={report.Held}");
        var aVerified = VerifiedTotalUs("bd-a.mkv");
        var bVerified = VerifiedTotalUs("bd-b.mkv");
        Assert.True(aVerified >= 8_000_000, $"A verified {aVerified / 1_000_000.0:F1}s — 10s 클립 대비 과소 축소");
        Assert.True(bVerified >= 8_000_000, $"B verified {bVerified / 1_000_000.0:F1}s");
    }

    [Fact]
    public void Stage11은_재실행에서_멱등이다()
    {
        var a = CreateVideo("bd-a.mkv");
        CreateClip("bd-b.mkv", a, 0, 10);
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        ResetToCandidate();
        new BoundaryPrecisionAnalyzer(_db).Analyze();
        var first = AllCoverageRows();

        new BoundaryPrecisionAnalyzer(_db).Analyze();

        Assert.Equal(first, AllCoverageRows());
    }

    [Fact]
    public void Stage11은_도구_부재시_승격하지_않는다_fail_closed()
    {
        var a = CreateVideo("bd-a.mkv");
        CreateClip("bd-b.mkv", a, 0, 10);
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        ResetToCandidate();
        var before = AllCoverageRows();

        var report = new BoundaryPrecisionAnalyzer(_db, new MediaWorker("missing-ffmpeg")).Analyze();

        Assert.Equal(0, report.Promoted);
        Assert.Equal(before, AllCoverageRows()); // CANDIDATE 유지 — 실측 불가는 HOLD(next3 §7)
    }

    [Fact]
    public void 파이프라인은_Stage11_승격을_보고서로_노출한다()
    {
        var a = CreateVideo("pipe-a.mkv");
        CreateClip("pipe-b.mkv", a, 0, 10);

        var report = new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        Assert.True(report.VerifiedPromotions >= 2, $"보고서 승격 수 미달: {report.VerifiedPromotions}");
    }

    private void ResetToCandidate()
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE coverage SET status = 'CANDIDATE' WHERE comparison_scope = 'partial-duplicate';";
        cmd.ExecuteNonQuery();
    }

    private long VerifiedTotalUs(string fileName)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT COALESCE(SUM(end_us - start_us), 0) FROM coverage
            WHERE version_id = $v AND comparison_scope = 'partial-duplicate' AND status = 'VERIFIED';
            """;
        cmd.Parameters.AddWithValue("$v", VersionIdOf(fileName));
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private List<string> AllCoverageRows()
    {
        var rows = new List<string>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT version_id, start_us, end_us, status FROM coverage
            WHERE comparison_scope = 'partial-duplicate'
            ORDER BY version_id, start_us, end_us;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            rows.Add($"{r.GetString(0)}|{r.GetInt64(1)}|{r.GetInt64(2)}|{r.GetString(3)}");
        }
        return rows;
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

    // ---- BoundaryDecider 순수 판정 (PRD §8.2: 경계 미확정·내부 불일치·decode 오류는 승격 금지) ----

    private static BoundaryRun Run(long ws, long we, long? first, long? last, long fileStart, long fileEnd) =>
        new(first, last, ws, we, fileStart, fileEnd);

    private static readonly BoundaryRun OkStart = Run(3_000_000, 7_000_000, 5_100_000, 6_900_000, 0, 20_000_000);
    private static readonly BoundaryRun OkEnd = Run(13_000_000, 17_000_000, 13_100_000, 14_900_000, 0, 20_000_000);

    [Fact]
    public void 판정기는_경계와_내부가_확정된_구간을_승격하고_보수적으로_축소한다()
    {
        var d = BoundaryDecider.Decide(5_000_000, 15_000_000, OkStart, OkEnd, [true], decodeError: false);
        Assert.True(d.Promoted, d.Reason);
        Assert.Equal(5_100_000, d.StartUs); // max(candStart, firstHit) — dense 관측 하한
        Assert.Equal(14_900_000, d.EndUs);  // min(candEnd, lastHit)
    }

    [Fact]
    public void 판정기는_시작_경계가_윈도우_경계에_도달하면_보류한다()
    {
        // firstHit가 윈도우 시작에 붙음 — 경계가 윈도우 밖으로 이어짐(미확정)
        var d = BoundaryDecider.Decide(5_000_000, 15_000_000, Run(3_000_000, 7_000_000, 3_100_000, 6_900_000, 0, 20_000_000), OkEnd, [true], false);
        Assert.False(d.Promoted);
        Assert.Contains("시작", d.Reason);
    }

    [Fact]
    public void 판정기는_종료_경계가_윈도우_경계에_도달하면_보류한다()
    {
        var d = BoundaryDecider.Decide(5_000_000, 15_000_000, OkStart, Run(13_000_000, 17_000_000, 13_100_000, 16_900_000, 0, 20_000_000), [true], false);
        Assert.False(d.Promoted);
        Assert.Contains("종료", d.Reason);
    }

    [Fact]
    public void 판정기는_파일_시작에_클립된_윈도우_도달은_허용한다()
    {
        // B 파일 시작이 곧 구간 시작 — 윈도우가 [0, …]로 클립된 경우 도달해도 확정으로 인정(PRD §8.2 첫 프레임 고려)
        var d = BoundaryDecider.Decide(0, 10_000_000, Run(0, 2_000_000, 100_000, 1_900_000, 0, 10_000_000),
            Run(8_000_000, 10_000_000, 8_100_000, 9_900_000, 0, 10_000_000), [], false);
        Assert.True(d.Promoted, d.Reason);
        Assert.Equal(100_000, d.StartUs);
        Assert.Equal(9_900_000, d.EndUs); // 파일 끝 클립 도달 허용 — 단, 관측 하한으로 축소
    }

    [Fact]
    public void 판정기는_내부_불일치를_승격하지_않는다()
    {
        var d = BoundaryDecider.Decide(5_000_000, 15_000_000, OkStart, OkEnd, [true, false], false);
        Assert.False(d.Promoted);
        Assert.Contains("내부", d.Reason);
    }

    [Fact]
    public void 판정기는_decode_오류를_승격하지_않는다()
    {
        var d = BoundaryDecider.Decide(5_000_000, 15_000_000, OkStart, OkEnd, [true], decodeError: true);
        Assert.False(d.Promoted);
    }

    [Fact]
    public void 판정기는_경계_근거가_없으면_보류한다()
    {
        var noStart = Run(3_000_000, 7_000_000, null, null, 0, 20_000_000);
        var d = BoundaryDecider.Decide(5_000_000, 15_000_000, noStart, OkEnd, [true], false);
        Assert.False(d.Promoted);
    }

    [Fact]
    public void 판정기는_보수_축소가_과소한_구간을_승격하지_않는다()
    {
        var d = BoundaryDecider.Decide(5_000_000, 5_400_000, Run(3_000_000, 7_000_000, 5_050_000, 5_300_000, 0, 20_000_000),
            Run(3_000_000, 7_000_000, 5_050_000, 5_400_000, 0, 20_000_000), [], false);
        Assert.False(d.Promoted); // 350ms < MinSpanUs — 노이즈성 잔구간
    }

    [Fact]
    public void 판정기는_윈도우_끝이_파일_끝에_근접한_도달을_허용한다()
    {
        // sparse(1fps) 후보 끝 18s보다 dense 히트가 19.8s까지 이어지고 윈도우 끝(20s)이
        // 파일 끝(20.05s)에 근접 — 내용이 사실상 파일 끝까지 이어짐(PRD §8.2 마지막 프레임 고려).
        // 경계는 dense 관측(lastHit)으로 확정된다.
        var d = BoundaryDecider.Decide(0, 18_000_000,
            Run(0, 2_000_000, 0, 1_900_000, 0, 20_050_000),
            Run(16_000_000, 20_000_000, 16_000_000, 19_800_000, 0, 20_050_000),
            [true, true, true], false);
        Assert.True(d.Promoted, d.Reason);
        Assert.Equal(19_800_000, d.EndUs); // dense 관측 하한
    }

    [Fact]
    public void 판정기는_dense_관측으로_후보보다_넓은_경계를_확정한다()
    {
        // 후보 끝 18s는 sparse(1fps) 마지막 히트일 뿐 — dense가 19.8s까지 대응을 확인하면
        // 정밀 검증 구간은 관측 [firstHit, lastHit]이다(경계 재검증의 결과).
        var d = BoundaryDecider.Decide(0, 18_000_000,
            Run(0, 2_000_000, 0, 1_900_000, 0, 20_050_000),
            Run(16_000_000, 20_000_000, 16_000_000, 19_800_000, 0, 20_050_000),
            [true, true, true], false);
        Assert.True(d.Promoted, d.Reason);
        Assert.Equal(19_800_000, d.EndUs);
    }

    [Fact]
    public void 최장_런_분리는_큰_갭을_연결하지_않는다()
    {
        // 히트 [0..0.5s] · [1.7..2.0s] — 1.2s 갭을 연결하면 검증 안 된 중간이 구간에 포함된다
        var hits = new List<long> { 0, 100_000, 200_000, 300_000, 400_000, 1_700_000, 1_800_000, 1_900_000, 2_000_000 };
        var run = BoundaryProber.LongestRunUs(hits, maxGapUs: 250_000)!.Value;
        Assert.Equal(0, run.StartUs);
        Assert.Equal(400_000, run.EndUs);
    }

    private string CreateVideo(string name, string? audio = "anoisesrc=d=20:c=pink:r=48000:seed=1", int width = 160, int height = 90, double duration = 20, string source = "testsrc2")
    {
        var path = Path.Combine(_root, name);
        var si = new ProcessStartInfo { FileName = "ffmpeg", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        var args = new List<string> { "-y", "-v", "error", "-f", "lavfi", "-i", $"{source}=size={width}x{height}:rate=30:duration={duration.ToString(System.Globalization.CultureInfo.InvariantCulture)}" };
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

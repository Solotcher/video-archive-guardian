using Archive.Application;
using Archive.Storage;
using System.Diagnostics;

namespace Unit;

/// <summary>
/// P1-013 Stage 13 — 보존 권장 및 검토 상태 생성(next3 §7, PRD §8.3·§8.4). 부분 중복 쌍의
/// VERIFIED 커버리지(Stage 11)·트랙·품질 근거(Stage 12)로 검토 상태를 산정해 읽기 전용 권장을 반환한다.
/// - 단방향 완전 커버+트랙 Same+오디오 내용 검증 → 격리 후보(수동 검토 전제 — 자동 실행 아님).
/// - 트랙 충돌 → REVIEW(TRACK_MISMATCH), 오디오 내용 미검증 → HOLD(TRACK_CONTENT_UNVERIFIED).
/// - 근거 불충분(VERIFIED 커버 부족 등) → REVIEW — 불확실하면 유지(PRD §8.3).
/// - 쌍 단위 판정만 하며 A-B-C 연쇄를 직접 일치로 간주하지 않는다(PRD §8.3).
/// </summary>
public class P1013PartialPlannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1013pp", Guid.NewGuid().ToString("N"), "src");
    private readonly Database _db;

    public P1013PartialPlannerTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-p1013pp", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    [Fact]
    public void Stage13은_완전_커버_검증_쌍에서_격리_후보와_보존을_권장한다()
    {
        var a = CreateVideo("pp-a.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateClip("pp-b.mkv", a, 0, 10); // B = A[0..10] 접두 클립 — B 전체가 A로 커버

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        var recommendations = new PartialDuplicatePlanner(_db).CreatePartialDryRunPlan();

        Assert.Contains(recommendations, r => Path.GetFileName(r.Path) == "pp-b.mkv"
            && r.Decision == "QUARANTINE_CANDIDATE" && r.Reason == "PARTIAL_FULLY_COVERED");
        Assert.Contains(recommendations, r => Path.GetFileName(r.Path) == "pp-a.mkv"
            && r.Decision == "KEEP" && r.Reason == "PARTIAL_KEEPER");
    }

    [Fact]
    public void Stage13은_트랙_충돌_쌍을_REVIEW로_권장한다()
    {
        var a = CreateVideo("pp-a.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateVideo("pp-silent.mkv", audio: null); // 오디오 OnlyIn — 고유 트랙

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        var recommendations = new PartialDuplicatePlanner(_db).CreatePartialDryRunPlan();

        Assert.Contains(recommendations, r => r.Reason == "TRACK_MISMATCH"
            && (Path.GetFileName(r.Path) == "pp-a.mkv" || Path.GetFileName(r.Path) == "pp-silent.mkv"));
        Assert.DoesNotContain(recommendations, r => r.Reason == "PARTIAL_FULLY_COVERED");
    }

    [Fact]
    public void Stage13은_내용_미검증_쌍을_HOLD로_유지한다()
    {
        CreateVideo("pp-low.mkv", audio: "sine=frequency=440:duration=20");        // 저정보 — Stage 8 불명
        CreateVideo("pp-low2.mkv", audio: "sine=frequency=440:duration=20", width: 320, height: 180);

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        var recommendations = new PartialDuplicatePlanner(_db).CreatePartialDryRunPlan();

        Assert.Contains(recommendations, r => r.Decision == "HOLD" && r.Reason == "TRACK_CONTENT_UNVERIFIED");
        Assert.DoesNotContain(recommendations, r => r.Reason == "PARTIAL_FULLY_COVERED");
    }

    [Fact]
    public void Stage13은_근거_불충분_쌍을_REVIEW로_유지한다()
    {
        // 승격 전 상태 재현 — VERIFIED 커버리지를 강제로 제거하면 근거 불충분
        var a = CreateVideo("pp-a.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateClip("pp-b.mkv", a, 0, 10);
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM coverage WHERE status = 'VERIFIED';";
            cmd.ExecuteNonQuery();
        }

        var recommendations = new PartialDuplicatePlanner(_db).CreatePartialDryRunPlan();

        Assert.Contains(recommendations, r => r.Decision == "REVIEW" && r.Reason == "PARTIAL_COVERAGE_INCOMPLETE");
        Assert.DoesNotContain(recommendations, r => r.Decision == "QUARANTINE_CANDIDATE");
    }

    [Fact]
    public void 파이프라인은_부분_중복_권장을_보고서로_노출한다()
    {
        var a = CreateVideo("pp-a.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateClip("pp-b.mkv", a, 0, 10);

        var report = new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        Assert.Contains(report.Retentions, r => r.Reason == "PARTIAL_FULLY_COVERED");
    }

    /// <summary>mandelbrot(프레임별 비주기) — testsrc2 자기유사성이 역방향 오탈 매칭을 만들지 않는 재료.</summary>
    private string CreateVideo(string name, string? audio = "anoisesrc=d=20:c=pink:r=48000:seed=1", int width = 160, int height = 90, double duration = 20)
        => CreateSourceVideo(name, audio, width, height, duration, "mandelbrot");

    [Fact]
    public void 파이프라인은_커버리지_요약을_보고서로_노출한다()
    {
        var a = CreateVideo("pp-a.mkv", audio: "anoisesrc=d=20:c=pink:r=48000:seed=1");
        CreateClip("pp-b.mkv", a, 0, 10);

        var report = new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        Assert.True(report.Coverage.VerifiedIntervals >= 1, $"VERIFIED 구간 미노출: {report.Coverage.VerifiedIntervals}");
        Assert.True(report.Coverage.VerifiedTotalUs > 0, $"VERIFIED 총 길이 미노출: {report.Coverage.VerifiedTotalUs}");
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

    private string CreateSourceVideo(string name, string? audio, int width, int height, double duration, string source)
    {
        var path = Path.Combine(_root, name);
        var si = new ProcessStartInfo { FileName = "ffmpeg", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        // mandelbrot은 duration 소스 옵션이 없다 — -t 출력 제한으로 길이를 맞춘다.
        var args = new List<string> { "-y", "-v", "error", "-f", "lavfi", "-i", $"{source}=size={width}x{height}:rate=30", "-t", duration.ToString(System.Globalization.CultureInfo.InvariantCulture) };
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

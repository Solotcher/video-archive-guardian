using Archive.Application;
using Archive.Storage;
using System.Diagnostics;

namespace Unit;

/// <summary>
/// N4-03 — UniqueObserved 정밀 불일치 검증(next4 §3). Stage 11 이후 bounded 검증 단계:
/// match_spans 공백(앞·중간·뒤)을 1초 창 단위 dense(10fps) 관측해 **실제 불일치가 관측된 창만**
/// UNIQUE_OBSERVED로 기록한다.
/// - UniqueObserved는 비교 대상(버전·방향)·조사 구간 한정 증거다 — 전체 아카이브 유일성이 아니다.
/// - 대응 범위가 상대 버전 범위 밖이면 범위 밖 사유로 인정(COUNTERPART_OUT_OF_RANGE).
/// - 창별 혼합 결과(일부 매칭)는 Unknown 유지 — 창을 넘어 채우지 않는다.
/// - 정답 외 고유 승격 0건, Unknown 누수 0건(합성 코퍼스 범위).
/// </summary>
public class N403DiscrepancyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-n403dq", Guid.NewGuid().ToString("N"), "src");
    private readonly Database _db = null!;

    public N403DiscrepancyTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(_root, "analysis.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    private const string GradSource = "gradients=size=160x90:rate=30:speed=0.5:nb_colors=4:seed=42:x0=0:y0=0:x1=160:y1=90:c0=0x1e3d5f:c1=0x5f8a2b:c2=0xd4a017:c3=0x2b5f8a";

    private string RenderWithAudio(string name, string filter, double duration)
    {
        var path = Path.Combine(_root, name);
        var si = new ProcessStartInfo { FileName = "ffmpeg", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "-y", "-v", "error", "-f", "lavfi", "-i", filter, "-t", duration.ToString(System.Globalization.CultureInfo.InvariantCulture), "-f", "lavfi", "-i", "anoisesrc=d=12:c=pink:r=48000:seed=1", "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", path })
        {
            si.ArgumentList.Add(a);
        }
        using var p = Process.Start(si)!;
        p.WaitForExit(300_000);
        Assert.Equal(0, p.ExitCode);
        return path;
    }

    private string ClipWithAudio(string source, string name, double start, double duration)
    {
        var path = Path.Combine(_root, name);
        var si = new ProcessStartInfo { FileName = "ffmpeg", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "-y", "-v", "error", "-ss", start.ToString(System.Globalization.CultureInfo.InvariantCulture), "-t", duration.ToString(System.Globalization.CultureInfo.InvariantCulture), "-i", source, "-vf", "scale=320:180", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", path })
        {
            si.ArgumentList.Add(a);
        }
        using var p = Process.Start(si)!;
        p.WaitForExit(300_000);
        Assert.Equal(0, p.ExitCode);
        return path;
    }

    [Fact]
    public void 앞에_추가된_구간은_고유로_관측된다()
    {
        var a = RenderWithAudio("dq-a.mkv", GradSource, 12);
        ClipWithAudio(a, "dq-b.mkv", 5, 7); // B = A[5..12] — A 앞 5초는 B에 없음

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        var (aUnique, bUnique) = UniqueUsOf("dq-a.mkv", "dq-b.mkv");

        // 창 그리드 관측 — 1초 창 3개(0..3s) 고유, 창 미달 잔여(3.0~5.0s)는 Unknown 유지
        // (next4 §87 "실제 관측 범위를 넘어 채우지 않는다").
        Assert.True(aUnique >= 3_000_000, $"A 선행 고유 구간 미달: {aUnique / 1e6:F1}s");
        Assert.Equal(0, bUnique); // B 전체는 A에 대응 — 고유 없음
    }

    /// <summary>
    /// BLOCKED — 중간 삽입 시나리오는 Stage 8 단일 오프셋 검색·Stage 9 CROSS_VERIFIED 전용 한계로
    /// 관측 불가. Stage 9 확장(CROSS_INCONCLUSIVE 정렬)을 실측했으나 기존 정답 쌍의 경계 오차 악화
    /// (5.9s·5.0s)이 확인되어 되돌림 — piecewise 정렬·partial match 상태 등 Stage 8/9 설계 변경이
    /// 선행되어야 하며 이는 사용자 결정 사항이다(CP-060, next4 §1.5 임계값 완화 금지 준수).
    /// </summary>
    [Fact(Skip = "N4-03 BLOCKED: 중간 삽입은 Stage 8/9 설계 변경(사용자 결정) 선행 필요 — CP-060 참조")]
    public async Task 중간에_삽입된_구간은_고유로_관측된다()
    {
        var a = RenderWithAudio("dq2-a.mkv", GradSource, 12);
        var si = new ProcessStartInfo { FileName = "ffmpeg", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        var filter = """
            [0:v]trim=0:5,setpts=PTS-STARTPTS[v0];[0:a]atrim=0:5,asetpts=PTS-STARTPTS[a0];[0:v]trim=8:12,setpts=PTS-STARTPTS[v1];[0:a]atrim=8:12,asetpts=PTS-STARTPTS[a1];[v0][a0][v1][a1]concat=n=2:v=1:a=1[v][a]
            """;
        var b = Path.Combine(_root, "dq2-b.mkv");
        foreach (var arg in new[] { "-y", "-v", "error", "-i", a, "-filter_complex", filter, "-map", "[v]", "-map", "[a]", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", b })
        {
            si.ArgumentList.Add(arg);
        }
        using var proc = Process.Start(si)!;
        proc.WaitForExit(300_000);

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        var (aUnique, bUnique) = UniqueUsOf("dq2-a.mkv", "dq2-b.mkv");

        Assert.True(aUnique >= 2_000_000, $"A 중간 고유 구간 미달: {aUnique / 1e6:F1}s");
        Assert.Equal(0, bUnique);
        await Task.CompletedTask;
    }

    [Fact]
    public void 동일_복제본은_고유_증거를_만들지_않는다()
    {
        var a = RenderWithAudio("dq3-a.mkv", GradSource, 12);
        File.Copy(a, Path.Combine(_root, "dq3-b.mkv"), overwrite: true);

        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);
        var (aUnique, bUnique) = UniqueUsOf("dq3-a.mkv", "dq3-b.mkv");

        Assert.Equal(0, aUnique);
        Assert.Equal(0, bUnique);
    }

    [Fact]
    public void 고유_구간은_다른_상태와_겹치지_않고_길이_안에_있다()
    {
        var a = RenderWithAudio("dq4-a.mkv", GradSource, 12);
        ClipWithAudio(a, "dq4-b.mkv", 5, 7);
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT c.version_id, c.status, c.start_us, c.end_us, ms2.dur FROM coverage c
            JOIN (SELECT version_id AS vid, COALESCE(MAX(end_us), 0) AS dur FROM media_streams WHERE type = 'video' GROUP BY version_id) ms2
              ON ms2.vid = c.version_id
            WHERE c.comparison_scope = 'partial-duplicate' AND c.status IN ('VERIFIED','CANDIDATE','UNIQUE_OBSERVED');
            """;
        using var r = cmd.ExecuteReader();
        var seen = new List<(string Version, string Status, long S, long E, long Dur)>();
        while (r.Read())
        {
            seen.Add((r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4)));
        }

        Assert.NotEmpty(seen);
        Assert.All(seen, row =>
        {
            Assert.True(row.S >= 0 && row.E <= row.Dur, $"길이 초과: {row.Version[..8]} [{row.S}..{row.E}] dur={row.Dur}");
            Assert.True(row.E > row.S, "무효 구간");
        });
        // UNIQUE_OBSERVED와 VERIFIED/CANDIDATE 겹침 없음(같은 버전 내)
        foreach (var g in seen.Where(x => x.Status == "UNIQUE_OBSERVED"))
        {
            Assert.DoesNotContain(seen, x => x.Version == g.Version && x.Status != "UNIQUE_OBSERVED"
                && x.S < g.E && g.S < x.E);
        }
    }

    private (long AUnique, long BUnique) UniqueUsOf(string fileA, string fileB)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT pa.original_path, SUM(CASE WHEN c.status = 'UNIQUE_OBSERVED' THEN c.end_us - c.start_us ELSE 0 END)
            FROM coverage c
            JOIN file_versions v ON v.version_id = c.version_id
            JOIN files f ON f.file_id = v.file_id
            JOIN paths pa ON pa.file_id = f.file_id AND pa.online = 1
            WHERE c.comparison_scope = 'partial-duplicate'
            GROUP BY c.version_id;
            """;
        using var r = cmd.ExecuteReader();
        long a = 0, b = 0;
        while (r.Read())
        {
            if (r.GetString(0).EndsWith(fileA)) a = r.IsDBNull(1) ? 0 : r.GetInt64(1);
            if (r.GetString(0).EndsWith(fileB)) b = r.IsDBNull(1) ? 0 : r.GetInt64(1);
        }
        return (a, b);
    }
}

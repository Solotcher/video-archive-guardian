using Archive.Application;
using Archive.Storage;
using System.Diagnostics;

namespace Unit;

/// <summary>
/// N4-04 — fpcalc 멀티트랙(next4 §3 "fpcalc 첫 트랙 제한: FFmpeg의 명시적 트랙 선택 및 실제 추출
/// 경로를 검증하고 트랙별 지문/버전/시간 대응을 연결한다"). 기존은 파일 전체 fpcalc = 첫 트랙만 분석.
/// - 트랙별 ffmpeg 추출(명시적 0:a:N 맵) → fpcalc → 트랙 인덱스별 params_hash로 저장·조회.
/// - Stage 8: 트랙 수가 동일하면 트랙별 비교 — 하나라도 Different면 상충 격상(언어·인덱스만으로
///   동일 콘텐츠 확정 금지), 지원 불가 트랙은 Unknown.
/// </summary>
public class N404MultiTrackTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-n404mt", Guid.NewGuid().ToString("N"), "src");
    private readonly Database _db = null!;

    public N404MultiTrackTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(_root, "analysis.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    /// <summary>오디오 트랙 2개 영상 — 트랙 0은 pink noise, 트랙 1은 audioB 필터(기본 sine).</summary>
    private string CreateTwoTrackVideo(string name, string audioB = "sine=frequency=440:duration=8")
    {
        var path = Path.Combine(_root, name);
        var si = new ProcessStartInfo { FileName = "ffmpeg", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[]
        {
            "-y", "-v", "error",
            "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=30:duration=8",
            "-f", "lavfi", "-i", "anoisesrc=d=8:c=pink:r=48000:seed=1",
            "-f", "lavfi", "-i", audioB,
            "-map", "0:v", "-map", "1:a", "-map", "2:a",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", path,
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
    public void Compute는_모든_오디오_트랙의_지문을_저장한다()
    {
        var path = CreateTwoTrackVideo("mt-a.mkv");
        Scan();
        var versionId = VersionIdOf(path);
        var worker = new MediaWorker();
        MediaMetadataStore.Persist(_db, versionId, worker.ProbeMedia(path)); // Stage 2 — 트랙 근거
        var fingerprinter = new AudioFingerprinter(_db, worker, FindFpcalc());

        fingerprinter.Compute(versionId, path);

        Assert.True(fingerprinter.HasCachedFingerprints(versionId, trackIndex: 0), "트랙 0 지문 누락");
        Assert.True(fingerprinter.HasCachedFingerprints(versionId, trackIndex: 1), "트랙 1 지문 누락");
    }

    private void Scan()
    {
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
    }

    private string VersionIdOf(string path)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT v.version_id FROM file_versions v
            JOIN files f ON f.file_id = v.file_id
            JOIN paths p ON p.file_id = f.file_id
            WHERE p.original_path = $p AND f.current_version = v.version_id;
            """;
        cmd.Parameters.AddWithValue("$p", path);
        return (cmd.ExecuteScalar() as string) ?? throw new InvalidOperationException($"버전 미발견: {path}");
    }

    [Fact]
    public void 단일_트랙_영상은_기존_캐시_호환이_유지된다()
    {
        var path = Path.Combine(_root, "st.mkv");
        var si = new ProcessStartInfo { FileName = "ffmpeg", UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "-y", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=30:duration=8", "-f", "lavfi", "-i", "anoisesrc=d=8:c=pink:r=48000:seed=1", "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", path })
        {
            si.ArgumentList.Add(a);
        }
        using var p = Process.Start(si)!;
        p.WaitForExit(120_000);
        Scan();
        var versionId = VersionIdOf(path);

        var fingerprinter = new AudioFingerprinter(_db, new MediaWorker(), FindFpcalc());
        fingerprinter.Compute(versionId, path);

        Assert.True(fingerprinter.HasCachedFingerprints(versionId, trackIndex: 0));
        Assert.False(fingerprinter.HasCachedFingerprints(versionId, trackIndex: 1)); // 트랙 1 없음
    }

    [Fact]
    public void Stage8은_트랙별_비교로_상충을_검출한다()
    {
        // 트랙 0 동일, 트랙 1 상이 — 트랙별 비교 메커니즘 검증(합성 오디오 chromaprint 한계 우회:
        // 지문을 직접 교체해 정확한 상충 시나리오 재현 — GA-007 트랙별 증거 경로 테스트)
        CreateTwoTrackVideo("mt-x.mkv");
        CreateTwoTrackVideo("mt-y.mkv");
        Scan();
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Balanced);

        var verA = VersionIdOf(System.IO.Path.Combine(_root, "mt-x.mkv"));
        var verB = VersionIdOf(System.IO.Path.Combine(_root, "mt-y.mkv"));
        ReplaceAudioFingerprint(verA, 1, [0x11111111u, 0x22222222u, 0x33333333u, 0x44444444u, 0x55555555u, 0x66666666u, 0x77777777u, 0x88888888u, 0x99999999u, 0xAAAA0000u, 0xBBBB1111u, 0xCCCC2222u, 0xDDDD3333u, 0xEEEE4444u, 0xFFFF5555u, 0x12345678u]);
        ReplaceAudioFingerprint(verB, 1, [0xEEEEEEEEu, 0xFFFFFFFFu, 0xAAAAAAAAu, 0xBBBBBBBBu, 0xCCCCCCCCu, 0xDDDDDDDDu, 0x99999999u, 0x88888887u, 0x77777776u, 0x55550000u, 0x44441111u, 0x33332222u, 0x22223333u, 0x11114444u, 0x00005555u, 0x87654321u]);

        // edge를 FINGERPRINT_CANDIDATE로 리셋 — Stage 8이 다시 판정할 수 있도록
        using (var reset = _db.Connection.CreateCommand())
        {
            reset.CommandText = "UPDATE candidate_edges SET state = 'FINGERPRINT_CANDIDATE';";
            reset.ExecuteNonQuery();
        }

        // Stage 8 단독 실행 — 트랙별 비교로 상충 검출
        var runner = new CrossValidationRunner(_db, new AudioFingerprinter(_db, new MediaWorker(), FindFpcalc()));
        var comparison = runner.ComparePair(verA, verB);
        Console.WriteLine($"COMPARE: state={comparison.State} fa1={new AudioFingerprinter(_db, new MediaWorker(), FindFpcalc()).GetCached(verA, 0, 1)?.RawFingerprint.Length ?? -1} fb1={new AudioFingerprinter(_db, new MediaWorker(), FindFpcalc()).GetCached(verB, 0, 1)?.RawFingerprint.Length ?? -1}");
        runner.Validate();

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT state FROM candidate_edges ORDER BY edge_id;";
        var states = new List<string>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) { states.Add(r.GetString(0)); }

        Assert.Contains("CROSS_CONFLICT", states); // 트랙 1 상이 → 상충 격상(GA-007)
    }

    private void ReplaceAudioFingerprint(string versionId, int trackIndex, uint[] values)
    {
        var fp = new AudioFingerprinter(_db, new MediaWorker(), FindFpcalc());
        var paramsHash = fp.ParamsHashForTrack(0, trackIndex);
        using var del = _db.Connection.CreateCommand();
        del.CommandText = "DELETE FROM fingerprints WHERE version_id = $v AND modality = 'chromaprint-raw' AND chunk_no = $t;";
        del.Parameters.AddWithValue("$v", versionId);
        del.Parameters.AddWithValue("$t", trackIndex);
        del.ExecuteNonQuery();
        using var ins = _db.Connection.CreateCommand();
        ins.CommandText = "INSERT INTO fingerprints(version_id, modality, algorithm, algorithm_version, params_hash, chunk_no, blob_ref) VALUES ($v, 'chromaprint-raw', 'fpcalc-raw-v1', '1', $p, $t, $b);";
        ins.Parameters.AddWithValue("$v", versionId);
        ins.Parameters.AddWithValue("$p", paramsHash);
        ins.Parameters.AddWithValue("$t", trackIndex);
        ins.Parameters.AddWithValue("$b", "0|" + string.Join(",", values));
        ins.ExecuteNonQuery();
    }

    private static string? FindFpcalc()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "third_party", "tools", "fpcalc-1.6.2",
                "chromaprint-fpcalc-1.6.2-windows-x86_64", "fpcalc.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

}

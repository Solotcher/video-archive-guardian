using System.Security.Cryptography;
using System.Text.Json;
using Archive.Storage;

namespace Archive.Application;

/// <summary>manifest 항목 — 예상 매칭 쌍(정답 구간)·완전 동일 그룹·예상 격리 후보.</summary>
public sealed record CorpusExpectedPair(string FileA, string FileB, long AStartUs, long AEndUs, long BStartUs, long BEndUs);

public sealed record CorpusItem(
    string Kind,
    IReadOnlyList<string> Files,
    IReadOnlyList<CorpusExpectedPair> ExpectedPairs,
    bool ExpectedExactGroup,
    IReadOnlyList<string> ExpectedQuarantineFiles);

public sealed record CorpusManifest(string Root, IReadOnlyList<CorpusItem> Items);

/// <summary>
/// P1-016 v1 — 합성 테스트 코퍼스 생성기(next3 §10). FFmpeg 합성으로 재현 가능한 정답 코퍼스를 만들고
/// manifest.json에 정답 구간·예상 판정을 기록한다. 인코딩은 -threads 1로 결정적 재현을 보장한다.
/// </summary>
public static class SyntheticCorpus
{
    public static async Task<CorpusManifest> CreateAsync(string root, CancellationToken ct = default)
    {
        Directory.CreateDirectory(root);
        var items = new List<CorpusItem>();
        var p = (string name) => Path.Combine(root, name);

        // 1) 바이트 완전 동일 — 파일 복사. 정답: 완전 동일 그룹, 복사본이 격리 후보(EXACT_MATCH).
        var idA = p("id-a.mkv");
        var idB = p("id-b.mkv");
        await RenderAsync(idA, source: GradientSource(42), duration: 12, width: 160, height: 90, audio: "anoisesrc=d=12:c=pink:r=48000:seed=1", ct);
        File.Copy(idA, idB, overwrite: true);
        items.Add(new CorpusItem("IdenticalCopy", [idA, idB],
            [new CorpusExpectedPair(idA, idB, 0, 12_000_000, 0, 12_000_000)],
            ExpectedExactGroup: true, [idB]));

        // 2) 다른 해상도 재인코딩 — 동일 12s 콘텐츠. 정답: 양방향 완전 대응(양방향 완전 커버 → REVIEW).
        var reA = p("re-a.mkv");
        var reB = p("re-b.mkv");
        await RenderAsync(reA, GradientSource(43), 12, 160, 90, "anoisesrc=d=12:c=pink:r=48000:seed=3", ct);
        await TranscodeAsync(reA, reB, width: 320, height: 180, ct);
        items.Add(new CorpusItem("ReencodedScale", [reA, reB],
            [new CorpusExpectedPair(reA, reB, 0, 12_000_000, 0, 12_000_000)],
            ExpectedExactGroup: false, []));

        // 3) 종료 구간 제거(접두 클립) — A[0..8]. 정답: A3 [0..8s], 클립 격리 후보.
        // (시작 오프셋 클립은 Stage 8 오프셋 무시 청크 비교 한계로 CROSS_CONFLICT — CP-053 한계 기록)
        var trA = p("tr-a.mkv");
        var trB = p("tr-b.mkv");
        await RenderAsync(trA, GradientSource(44), 12, 160, 90, "anoisesrc=d=12:c=pink:r=48000:seed=5", ct);
        await TranscodeAsync(trA, trB, width: 320, height: 180, ct, startSeconds: 0, durationSeconds: 8);
        items.Add(new CorpusItem("EndTrimmed", [trA, trB],
            [new CorpusExpectedPair(trA, trB, 0, 8_000_000, 0, 8_000_000)],
            ExpectedExactGroup: false, [trB]));

        // 4) 일부만 겹침(접두 클립) — A[0..6]. 정답: A4 [0..6s], 클립 격리 후보.
        var ovA = p("ov-a.mkv");
        var ovB = p("ov-b.mkv");
        await RenderAsync(ovA, GradientSource(45), 12, 160, 90, "anoisesrc=d=12:c=pink:r=48000:seed=7", ct);
        await TranscodeAsync(ovA, ovB, width: 320, height: 180, ct, startSeconds: 0, durationSeconds: 6);
        items.Add(new CorpusItem("PrefixOverlapClip", [ovA, ovB],
            [new CorpusExpectedPair(ovA, ovB, 0, 6_000_000, 0, 6_000_000)],
            ExpectedExactGroup: false, [ovB]));

        // 4b) 시작 오프셋 클립 — A[5..12](7s). 정답: A[5..12s], 클립 격리 후보.
        // Stage 8 오프셋 검색 확장(next3 §341)으로 탐지 가능 — CP-053 한계 해소 검증 재료.
        var soA = p("so-a.mkv");
        var soB = p("so-b.mkv");
        await RenderAsync(soA, GradientSource(47), 12, 160, 90, "anoisesrc=d=12:c=pink:r=48000:seed=11", ct);
        await TranscodeAsync(soA, soB, width: 320, height: 180, ct, startSeconds: 5, durationSeconds: 10);
        items.Add(new CorpusItem("StartOffsetClip", [soA, soB],
            [new CorpusExpectedPair(soA, soB, 5_000_000, 12_000_000, 0, 7_000_000)],
            ExpectedExactGroup: false, [soB]));

        // 5) 동일 영상·다른 오디오 — 영상 동일 재생성, 오디오 시드 변경. 정답: 매칭 쌍 아님(오디오 상이 → REVIEW).
        var svA = p("sv-a.mkv");
        var svB = p("sv-b.mkv");
        await RenderAsync(svA, GradientSource(46), 12, 160, 90, "anoisesrc=d=12:c=pink:r=48000:seed=9", ct);
        await RenderAsync(svB, GradientSource(46), 12, 160, 90, "anoisesrc=d=12:c=pink:r=48000:seed=10", ct);
        items.Add(new CorpusItem("SameVisualDifferentAudio", [svA, svB], [], ExpectedExactGroup: false, []));

        // 6) 서로 무관한 정적 화면 — smptebars vs 단색 gray. 정답: 매칭 없음(오탐이면 precision 하락).
        var unA = p("un-a.mkv");
        var unB = p("un-b.mkv");
        await RenderAsync(unA, "smptebars=size=160x90:rate=30", 12, 160, 90, audio: null, ct);
        await RenderAsync(unB, "color=c=gray:size=160x90:rate=30", 12, 160, 90, audio: null, ct);
        items.Add(new CorpusItem("UnrelatedSimilar", [unA, unB], [], ExpectedExactGroup: false, []));

        var corpus = new CorpusManifest(root, items);
        var manifest = JsonSerializer.Serialize(corpus, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
        });
        await File.WriteAllTextAsync(Path.Combine(root, "manifest.json"), manifest, ct);
        return corpus;
    }

    /// <summary>결정적 비주기 그라디언트 소스 — 항목별 시드 분리로 서로 무관한 콘텐츠를 보장한다.</summary>
    private static string GradientSource(int seed) =>
        $"gradients=size=160x90:rate=30:speed=0.5:nb_colors=4:seed={seed}:x0=0:y0=0:x1=160:y1=90:c0=0x1e3d5f:c1=0x5f8a2b:c2=0xd4a017:c3=0x2b5f8a";
    private static async Task RenderAsync(string path, string source, double duration, int width, int height,
        string? audio, CancellationToken ct)
    {
        // source는 완전한 lavfi 필터 문자열(size·rate 포함)이며 무한 스트림일 수 있다 —
        // -t는 출력 옵션 위치(출력 지정 직전)에 두어 길이를 제한한다. 입력 옵션 위치에 두면
        // 그 다음 입력에 적용되어 무한 소스가 멈추지 않는다.
        var args = new List<string>
        {
            "-y", "-v", "error", "-threads", "1",
            "-f", "lavfi", "-i", source,
        };
        if (audio is not null)
        {
            args.AddRange(new[] { "-f", "lavfi", "-i", audio, "-map", "0:v", "-map", "1:a", "-c:a", "aac" });
        }
        args.AddRange(new[]
        {
            "-t", duration.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-c:v", "libx264", "-pix_fmt", "yuv420p", path,
        });
        await RunFfmpegAsync(args, ct);
    }

    private static async Task TranscodeAsync(string source, string path, int width, int height, CancellationToken ct,
        double? startSeconds = null, double? durationSeconds = null)
    {
        var args = new List<string> { "-y", "-v", "error", "-threads", "1" };
        if (startSeconds is not null)
        {
            args.AddRange(new[] { "-ss", startSeconds.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        }
        args.Add("-i");
        args.Add(source);
        if (durationSeconds is not null)
        {
            args.AddRange(new[] { "-t", durationSeconds.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        }
        args.AddRange(new[] { "-vf", $"scale={width}:{height}", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", path });
        await RunFfmpegAsync(args, ct);
    }

    private static async Task RunFfmpegAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "ffmpeg",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }
        using var p = System.Diagnostics.Process.Start(psi)!;
        await p.WaitForExitAsync(ct);
        if (p.ExitCode != 0)
        {
            throw new InvalidOperationException($"코퍼스 생성 실패(exit {p.ExitCode}): {string.Join(' ', args)}");
        }
    }
}

/// <summary>manifest 대조 실측 지표 — 정답이 있는 것만 점수로 주장한다(next3 §10).</summary>
public sealed record CorpusReport(
    int ExactExpected,
    int ExactDetected,
    int PartialExpected,
    int PartialDetected,
    double PartialPrecision,
    double PartialRecall,
    IReadOnlyList<long> BoundaryErrorsUs,
    int WrongRecommendations,
    bool FilesUnchanged);

/// <summary>
/// P1-016 v1 — 코퍼스 평가기. 읽기 전용 Deep 파이프라인을 실행하고 manifest 정답과 대조한다.
/// 지표: 완전 동일 탐지, 매칭 precision/recall(예상 쌍 vs CROSS_VERIFIED+match_spans 쌍),
/// 경계 오차(정답 구간 vs VERIFIED 최장 구간), 정답 외 격리 후보 건수, 파일 무변경(해시 대조).
/// </summary>
public sealed class CorpusEvaluator
{
    private readonly Database _db;

    public CorpusEvaluator(Database db)
    {
        _db = db;
    }

    public async Task<CorpusReport> EvaluateAsync(CorpusManifest corpus, string root, CancellationToken ct = default)
    {
        var allFiles = corpus.Items.SelectMany(i => i.Files).ToList();
        var hashesBefore = allFiles.ToDictionary(f => f, Sha256);

        new AnalysisPipeline(_db).Analyze([root], AnalysisMode.Deep, ct);

        var expectedPairs = corpus.Items.SelectMany(i => i.ExpectedPairs).ToList();
        var expectedMatchSet = expectedPairs
            .Select(p => PairKey(p.FileA, p.FileB))
            .ToHashSet();
        var exactExpected = corpus.Items.Count(i => i.ExpectedExactGroup);
        var expectedQuarantine = corpus.Items.SelectMany(i => i.ExpectedQuarantineFiles)
            .Select(Path.GetFullPath).ToHashSet();

        var detectedMatches = DetectedMatchPairs();
        var hits = detectedMatches.Count(expectedMatchSet.Contains);
        var precision = detectedMatches.Count > 0 ? (double)hits / detectedMatches.Count : 1.0;
        var recall = expectedMatchSet.Count > 0 ? (double)hits / expectedMatchSet.Count : 1.0;

        var exactDetected = CountExactEdges();
        var boundaryErrors = BoundaryErrorsUs(expectedPairs);
        var wrong = CountWrongQuarantineRecommendations(expectedQuarantine);
        var unchanged = allFiles.All(f => Sha256(f) == hashesBefore[f]);

        return new CorpusReport(exactExpected, exactDetected, expectedMatchSet.Count, detectedMatches.Count,
            precision, recall, boundaryErrors, wrong, unchanged);
    }

    /// <summary>CROSS_VERIFIED + match_spans가 존재하는 쌍 — 파일 경로 쌍(ordinal 정렬) 집합.</summary>
    private HashSet<string> DetectedMatchPairs()
    {
        var pairs = new HashSet<string>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT DISTINCT ms.version_a, ms.version_b
            FROM match_spans ms
            JOIN candidate_edges e ON (e.version_a = ms.version_a AND e.version_b = ms.version_b)
                OR (e.version_a = ms.version_b AND e.version_b = ms.version_a)
            WHERE e.state = 'CROSS_VERIFIED';
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var a = PathOf(r.GetString(0));
            var b = PathOf(r.GetString(1));
            if (a is not null && b is not null)
            {
                pairs.Add(PairKey(a, b));
            }
        }
        return pairs;
    }

    private int CountExactEdges()
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(DISTINCT e.version_a || '|' || e.version_b)
            FROM candidate_edges e JOIN files f ON f.current_version = e.version_a
            WHERE e.state = 'EXACT_BYTES';
            """;
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private List<long> BoundaryErrorsUs(IReadOnlyList<CorpusExpectedPair> expectedPairs)
    {
        var errors = new List<long>();
        foreach (var p in expectedPairs)
        {
            var idA = VersionIdOf(p.FileA);
            if (idA is null)
            {
                continue;
            }
            // A축 VERIFIED 최장 구간 — 정답 구간 대비 경계 오차
            using var cmd = _db.Connection.CreateCommand();
            cmd.CommandText = """
                SELECT c.start_us, c.end_us, c.evidence_set_id FROM coverage c
                WHERE c.version_id = $a AND c.comparison_scope = $s AND c.status = 'VERIFIED'
                ORDER BY c.end_us - c.start_us DESC LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$a", idA);
            cmd.Parameters.AddWithValue("$s", SpanCoverageWriter.Scope);
            using var r = cmd.ExecuteReader();
            if (!r.Read())
            {
                continue; // 승격 없음 — 경계 오차 산출 불가(누락은 recall로 이미 반영)
            }
            var vs = r.GetInt64(0);
            var ve = r.GetInt64(1);
            errors.Add(Math.Max(Math.Abs(vs - p.AStartUs), Math.Abs(ve - p.AEndUs)));
        }
        return errors;
    }

    private int CountWrongQuarantineRecommendations(HashSet<string> expectedQuarantine)
    {
        var actual = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in new PartialDuplicatePlanner(_db).CreatePartialDryRunPlan())
        {
            if (r.Decision == "QUARANTINE_CANDIDATE")
            {
                actual.Add(Path.GetFullPath(r.Path));
            }
        }
        foreach (var item in new RetentionPlanner(_db).CreateExactDryRunPlan().Items)
        {
            if (item.Action == PlanItemAction.QuarantineCandidate && PathOf(item.VersionId) is { } path)
            {
                actual.Add(Path.GetFullPath(path));
            }
        }
        return actual.Except(expectedQuarantine).Count();
    }

    private static string PairKey(string a, string b) =>
        string.CompareOrdinal(a, b) <= 0 ? $"{a}|{b}" : $"{b}|{a}";

    private string? VersionIdOf(string filePath)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT v.version_id FROM file_versions v
            JOIN files f ON f.file_id = v.file_id
            JOIN paths p ON p.file_id = f.file_id
            WHERE p.original_path = $p AND f.current_version = v.version_id;
            """;
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(filePath));
        return cmd.ExecuteScalar() as string;
    }

    private string? PathOf(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT p.original_path FROM paths p
            JOIN files f ON f.file_id = p.file_id
            WHERE f.current_version = $id AND p.online = 1
            ORDER BY p.original_path LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        return cmd.ExecuteScalar() as string;
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}

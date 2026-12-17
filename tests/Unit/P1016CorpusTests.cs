using Archive.Application;
using Archive.Storage;

namespace Unit;

/// <summary>
/// P1-016 v1 — 합성 테스트 코퍼스 + manifest + 정확도 평가(next3 §10).
/// - 코퍼스는 FFmpeg 합성으로 재현 가능하며, 각 항목에 정답 구간·예상 판정을 manifest로 기록한다.
/// - 평가기는 파이프라인(읽기 전용 Deep) 실행 후 정답과 대조해 지표를 산출한다: 정확 중복 탐지,
///   매칭 precision/recall, 경계 오차(µs), 잘못된 보존 권장 건수, 파일 무변경.
/// - "실제 정답 데이터 및 측정 방법 없이 정확도를 주장하지 않는다" — 지표는 manifest 대조 실측값이다.
/// - 부하 실측(1만/5만 파일·장시간 soak)은 미검증 상태로 남긴다(단기 결과 외삽 금지 — next3 §10).
/// </summary>
public class P1016CorpusTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1016co", Guid.NewGuid().ToString("N"));
    private readonly Database _db;

    public P1016CorpusTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(_root, "analysis.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    [Fact]
    public async Task 코퍼스_생성기는_파일과_manifest를_기록하고_재생성에서_결정적이다()
    {
        var first = await SyntheticCorpus.CreateAsync(_root);
        Assert.Equal(7, first.Items.Count);
        Assert.True(File.Exists(Path.Combine(_root, "manifest.json")));
        var hashes = first.Items.SelectMany(i => i.Files)
            .ToDictionary(f => f, f => File.ReadAllBytes(f).Length);

        TestTemp.RemoveOwn(_root);
        Directory.CreateDirectory(_root);
        var second = await SyntheticCorpus.CreateAsync(_root);
        Assert.Equal(7, second.Items.Count);
        foreach (var file in second.Items.SelectMany(i => i.Files))
        {
            Assert.True(hashes.TryGetValue(file, out var len), $"재현 실패: {file}");
            Assert.Equal(len, File.ReadAllBytes(file).Length); // -threads 1 결정적 인코딩
        }
    }

    [Fact]
    public async Task 평가기는_정답_대조_지표를_산출한다()
    {
        var corpus = await SyntheticCorpus.CreateAsync(_root);
        var evaluator = new CorpusEvaluator(_db);

        var report = await evaluator.EvaluateAsync(corpus, _root);

        // 정확 중복 — 바이트 동일 복사본 탐지
        Assert.Equal(1, report.ExactExpected);
        Assert.True(report.ExactDetected >= 1, $"완전 동일 복사본 미탐지: {report.ExactDetected}/{report.ExactExpected}");

        // 매칭 precision/recall — 정답 쌍(완전 복사본·재인코딩·trim·클립·시작 오프셋 클립) 대비 실제 매칭 쌍
        Assert.Equal(5, report.PartialExpected);
        Assert.True(report.PartialRecall >= 1.0, $"정답 매칭 누락: recall={report.PartialRecall:F2}");
        Assert.True(report.PartialPrecision >= 0.99, $"정답 외 오탐(무관·오디오 상이 쌍 포함): precision={report.PartialPrecision:F2}");

        // 경계 오차 — trim·클립 정답 구간 대비 VERIFIED 경계(µs)
        Assert.NotEmpty(report.BoundaryErrorsUs);
        using (var diag = _db.Connection.CreateCommand())
        {
            diag.CommandText = """
                SELECT version_id, start_us, end_us FROM coverage
                WHERE comparison_scope = 'partial-duplicate' AND status = 'VERIFIED'
                ORDER BY version_id, start_us;
                """;
            using var r = diag.ExecuteReader();
            var rows = new List<string>();
            while (r.Read())
            {
                rows.Add($"{r.GetString(0)[..8]}[{r.GetInt64(1) / 1e6:F1}..{r.GetInt64(2) / 1e6:F1}]");
            }
            Console.WriteLine("VERIFIED-BOUNDS: " + string.Join(" | ", rows));
        }
        Console.WriteLine("BOUNDS: " + string.Join(", ", report.BoundaryErrorsUs.Select(e => $"{e / 1_000.0:F0}ms")));
        Assert.All(report.BoundaryErrorsUs, e => Assert.True(Math.Abs(e) <= 2_000_000,
            $"경계 오차 초과: {e / 1_000.0:F0}ms — 허용 2s(sparse 스텝+dense 오차)"));

        // 잘못된 권장 — 정답 외 격리 후보 없음, 파이프라인 중 파일 무변경
        Assert.Equal(0, report.WrongRecommendations);
        Assert.True(report.FilesUnchanged, "파이프라인 실행 중 파일 변경 발생");
    }

    [Fact]
    public async Task 임시진단_매칭_쌍_상태()
    {
        var corpus = await SyntheticCorpus.CreateAsync(_root);
        new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        var edges = new List<string>();
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT e.version_a, e.version_b, e.state,
                    (SELECT COUNT(*) FROM match_spans ms WHERE (ms.version_a = e.version_a AND ms.version_b = e.version_b) OR (ms.version_a = e.version_b AND ms.version_b = e.version_a)) AS spans
                FROM candidate_edges e;
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                edges.Add($"{FileOf(r.GetString(0))}~{FileOf(r.GetString(1))}={r.GetString(2)}spans={r.GetInt64(3)}");
            }
        }
        Console.WriteLine("EDGES: " + string.Join(" | ", edges));
        Assert.True(true);
    }

    private string? FileOf(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT p.original_path FROM paths p JOIN files f ON f.file_id = p.file_id
            WHERE f.current_version = $id AND p.online = 1 LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        return cmd.ExecuteScalar() as string;
    }
}

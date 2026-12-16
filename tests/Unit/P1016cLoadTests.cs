using Archive.Application;
using Archive.Storage;
using System.Diagnostics;
using Xunit.Abstractions;

namespace Unit;

/// <summary>
/// P1-016/GATE B — 파일 인벤토리 부하 실측(next3 §10 "1만 및 5만 파일 인벤토리").
/// Quick 모드(인벤토리 수집+정확 중복) 대상 — 지문 전체 대상 실행은 Stage 4 미연결 한계로 제외(STATUS 기재).
/// 실측 시간을 출력으로 남기고, 완료·정확 중복 탐지만 단언한다. 장시간 soak는 미검증(외삽 금지).
/// 실행 30분+(1만 2분·5만 35분) — Category=Load로 분리(회귀는 Category!=Load로 실행).
/// </summary>
[Trait("Category", "Load")]
public class P1016cLoadTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1016load", Guid.NewGuid().ToString("N"));
    private readonly Database _db;

    public P1016cLoadTests(ITestOutputHelper output)
    {
        _out = output;
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(_root, "analysis.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    private void CreateInventory(int total, int duplicates)
    {
        var dirs = 100;
        for (int i = 0; i < dirs; i++)
        {
            Directory.CreateDirectory(Path.Combine(_root, $"d{i:D3}"));
        }
        var payload = new byte[200];
        for (int i = 0; i < total - duplicates; i++)
        {
            new Random(i).NextBytes(payload);
            File.WriteAllBytes(Path.Combine(_root, $"d{i % dirs:D3}", $"f{i:D6}.mkv"), payload);
        }
        for (int i = 0; i < duplicates; i++)
        {
            File.WriteAllBytes(Path.Combine(_root, $"d{i % dirs:D3}", $"dup{i:D6}.mkv"), new byte[200]); // 서로 동일
        }
    }

    [Fact]
    public void 만_파일_인벤토리_스캔과_정확_중복_실측()
    {
        RunLoad(total: 10_000, duplicates: 500);
    }

    [Fact]
    public void 오만_파일_인벤토리_스캔과_정확_중복_실측()
    {
        RunLoad(total: 50_000, duplicates: 1_000);
    }

    private void RunLoad(int total, int duplicates)
    {
        var swCreate = Stopwatch.StartNew();
        CreateInventory(total, duplicates);
        swCreate.Stop();

        var scanner = new Scanner(_db);
        var swScan = Stopwatch.StartNew();
        var rootId = scanner.RegisterRoot(_root);
        var scan = scanner.Scan(rootId);
        swScan.Stop();

        var swDup = Stopwatch.StartNew();
        new ExactCandidateFinder(_db).FindCandidates();
        swDup.Stop();

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(DISTINCT e.version_a || '|' || e.version_b) FROM candidate_edges e WHERE e.state = 'EXACT_BYTES';";
        var exactPairs = Convert.ToInt64(cmd.ExecuteScalar());

        _out.WriteLine($"[{total:N0} 파일] 생성={swCreate.Elapsed.TotalSeconds:F1}s 스캔={swScan.Elapsed.TotalSeconds:F1}s " +
            $"스캔수={scan.ScannedFiles} 중복탐색={swDup.Elapsed.TotalSeconds:F1}s 정확중복쌍={exactPairs} (예상 {duplicates - 1})");
        Assert.Equal(total, scan.ScannedFiles);
        Assert.True(exactPairs >= duplicates - 1, $"정확 중복 미탐지: {exactPairs}/{duplicates - 1}");
    }
}

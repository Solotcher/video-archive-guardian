using Archive.Application;
using Archive.Storage;

namespace Unit;

/// <summary>
/// N4-01/AUDIT-003 — 스캔 비선형 원인 관측(next4 §3 N4-01 "먼저 원인을 실측한다").
/// ① files.fs_file_id 단독 조회가 복합 인덱스(volume_id, fs_file_id)를 우회해 SCAN으로 떨어진다 —
///   파일당 files 전체 스캔 → N² 비선형. ② paths.file_id 인덱스 부재 — link_count 서브쿼리가
///   paths 전체 스캔. ③ synchronous=FULL + autocommit — 파일당 다수 fsync.
/// </summary>
public class N401ScanDiagTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vag-n401", Guid.NewGuid().ToString("N"));
    private readonly Database _db;

    public N401ScanDiagTests()
    {
        Directory.CreateDirectory(_dir);
        _db = Database.Open(Path.Combine(_dir, "diag.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_dir);
    }

    private string PlanFor(string sql)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "EXPLAIN QUERY PLAN " + sql;
        cmd.Parameters.AddWithValue("$fid", "some-file-id");
        cmd.Parameters.AddWithValue("$f", 1L);
        cmd.Parameters.AddWithValue("$v", "vol-test");
        var plan = new List<string>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            plan.Add(r.GetString(3));
        }
        return string.Join(" | ", plan);
    }

    [Fact]
    public void fs_file_id_조회는_복합_인덱스를_SEARCH로_사용한다_개선_검증()
    {
        // 개선 전: SCAN files USING COVERING INDEX(전체 인덱스 스캔 — O(N²) 비선형, AUDIT-004 관측)
        // 개선 후: volume_id 조건 추가로 SEARCH 전환(N4-01) — 실제 plan 문자열을 진단 출력으로 확인
        var plan = PlanFor("SELECT file_id FROM files WHERE volume_id = $v AND fs_file_id = $fid;");

        Console.WriteLine("PLAN: " + plan);
        Assert.Contains("SEARCH files", plan);
        Assert.DoesNotContain("SCAN", plan);
    }

    [Fact]
    public void paths_file_id_조회는_인덱스를_사용한다_개선_검증()
    {
        // 개선 전: SCAN paths(link_count 서브쿼리·seen_generation 갱신 양쪽 전체 스캔)
        // 개선 후: idx_paths_file 가산 마이그레이션(N4-01 — IF NOT EXISTS, DROP INDEX로 롤백 가능)
        var countPlan = PlanFor("SELECT COUNT(*) FROM paths WHERE file_id = $f");

        Console.WriteLine("PLAN: " + countPlan);
        Assert.Contains("SEARCH paths", countPlan);
        Assert.DoesNotContain("SCAN paths", countPlan);
    }
}

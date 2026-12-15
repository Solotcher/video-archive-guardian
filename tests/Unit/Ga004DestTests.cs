using System.Diagnostics;
using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

/// <summary>
/// GA-004 재현/검증 테스트 — 목적지 경로·볼륨 검증 보강.
/// 현재 GetFullPath + 문자열 접두사 비교라서 junction으로 스캔 루트 내부를 가리키는 목적지가 통과된다(감사 결함).
/// </summary>
public class Ga004DestTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-ga004", Guid.NewGuid().ToString("N"), "src");
    private readonly string _destRoot = Path.Combine(Path.GetTempPath(), "vag-ga004", Guid.NewGuid().ToString("N"), "dest");
    private readonly Database _db;

    public Ga004DestTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_destRoot);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-ga004", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-ga004"), recursive: true); } catch { }
    }

    private static void MklinkJunction(string linkPath, string targetPath)
    {
        var psi = new ProcessStartInfo("cmd", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
        };
        using var p = Process.Start(psi)!;
        p.WaitForExit(10_000);
        Assert.True(Directory.Exists(linkPath), $"junction 생성 실패: {linkPath}");
    }

    private (Database Db, string PlanId, string CandidatePath) Prepare(string? destinationRoot = null)
    {
        File.WriteAllBytes(Path.Combine(_root, "file_a.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "file_b.mkv"), new byte[] { 1, 2, 3 });
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        new ExactCandidateFinder(_db).FindCandidates();
        var plan = new RetentionPlanner(_db).CreateExactDryRunPlan();
        Assert.True(new QuarantineViewModel(_db).Approve(plan.PlanId, plan.SnapshotDigest, destinationRoot ?? _destRoot));
        return (_db, plan.PlanId, Path.Combine(_root, "file_b.mkv"));
    }

    private static string VersionIdOf(Database db, string path)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT f.current_version FROM files f
            JOIN paths p ON p.file_id = f.file_id
            WHERE p.original_path = $p;
            """;
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(path));
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("version 없음"));
    }

    [Fact]
    public void GA004_junction으로_스캔루트_내부를_가리키는_목적지는_거부된다()
    {
        // 목적지 경로 자체는 스캔 루트 밖이지만, junction이 스캔 루트 내부를 가리킨다
        var junction = Path.Combine(_destRoot, "link-inside");
        MklinkJunction(junction, _root);
        // GA-003 — 목적지는 승인 시 바인딩되므로 junction 경로로 승인해야 게이트가 검사 대상이 된다
        var (db, planId, candidatePath) = Prepare(junction);

        var executor = new SafeExecutor(db);
        var e = Assert.Throws<InvalidOperationException>(() =>
            executor.ExecuteQuarantine(planId, VersionIdOf(db, candidatePath), junction));
        Assert.Contains("스캔", e.Message);
        Assert.True(File.Exists(candidatePath));
    }

    [Fact]
    public void GA004_해석_불가_reparse_목적지는_보수적으로_거부된다()
    {
        // 대상이 존재하지 않는 dangling junction — 실제 경로 해석 실패 → fail closed
        var dangling = Path.Combine(_destRoot, "dangling");
        MklinkJunction(dangling, Path.Combine(_destRoot, "존재하지않는-대상"));
        var (db, planId, candidatePath) = Prepare(dangling);

        var executor = new SafeExecutor(db);
        var e = Assert.Throws<InvalidOperationException>(() =>
            executor.ExecuteQuarantine(planId, VersionIdOf(db, candidatePath), dangling));
        // 볼륨 게이트(핸들 열기 실패 fail closed) 또는 목적지 게이트(실경로 해석 실패) 어느 쪽이든 보수적 거부
        Assert.True(e.Message.Contains("reparse") || e.Message.Contains("판별") || e.Message.Contains("스캔"),
            $"보수적 거부 사유 아님: {e.Message}");
        Assert.True(File.Exists(candidatePath));
    }

    [Fact]
    public void GA004_스캐너는_partial_파일을_분석하지_않는다()
    {
        File.WriteAllBytes(Path.Combine(_root, "normal.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "movie.mkv.partial"), new byte[] { 1, 2, 3 });

        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*) FROM paths p WHERE p.original_path LIKE '%.partial';
            """;
        Assert.Equal(0L, (long)(cmd.ExecuteScalar() ?? 0L));
    }

    [Fact]
    public void GA004_스캐너는_등록된_격이_목적지_내부를_분석하지_않는다()
    {
        // 전체 드라이브 스캔 시나리오 — 과거 계획의 목적지 루트는 분석에서 제외된다
        var destInside = Path.Combine(_root, "q-inside");
        Directory.CreateDirectory(destInside);
        File.WriteAllBytes(Path.Combine(_root, "keep.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(destInside, "quarantined.mkv"), new byte[] { 1, 2, 3 });

        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO plans(plan_id, policy_hash, snapshot_digest, status, created_at_utc, destination_root)
                VALUES ('plan-dest-1', 'h', 'd', 'EXECUTED', '2026-01-01T00:00:00.0000000+00:00', $dest);
                """;
            cmd.Parameters.AddWithValue("$dest", Path.GetFullPath(destInside).ToLowerInvariant());
            cmd.ExecuteNonQuery();
        }

        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);

        using var cmd2 = _db.Connection.CreateCommand();
        cmd2.CommandText = """
            SELECT COUNT(*) FROM paths p WHERE p.original_path LIKE '%quarantined.mkv';
            """;
        Assert.Equal(0L, (long)(cmd2.ExecuteScalar() ?? 0L));
        // 목적지 밖 파일은 정상 분석
        using var cmd3 = _db.Connection.CreateCommand();
        cmd3.CommandText = "SELECT COUNT(*) FROM paths p WHERE p.original_path LIKE '%keep.mkv';";
        Assert.Equal(1L, (long)(cmd3.ExecuteScalar() ?? 0L));
    }

    [Fact]
    public void GA004_실제_경로_해석이_동작한다()
    {
        var junction = Path.Combine(_destRoot, "resolve-check");
        MklinkJunction(junction, _root);

        var real = ExactHasher.GetRealPath(junction);
        Assert.NotNull(real);
        // 실제 경로는 스캔 루트를 가리킨다(대소문자 무관 비교)
        Assert.StartsWith(Path.GetFullPath(_root).TrimEnd('\\'), real, StringComparison.OrdinalIgnoreCase);
        // 일반 경로는 자기 자신으로 해석된다
        var self = ExactHasher.GetRealPath(_destRoot);
        Assert.NotNull(self);
        Assert.StartsWith(Path.GetFullPath(_destRoot).TrimEnd('\\'), self, StringComparison.OrdinalIgnoreCase);
    }
}

using Archive.Application;
using Archive.Storage;

namespace Unit;

/// <summary>
/// AUD-005 재현 테스트 — exact 후보 분석이 과거 버전까지 대상화하는 감사 결함을 재현한다.
/// </summary>
public class Aud005CacheTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-aud005", Guid.NewGuid().ToString("N"));
    private readonly Database _db;

    public Aud005CacheTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-aud005", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-aud005"), recursive: true); } catch { }
    }

    private void ScanAll()
    {
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
    }

    private string VersionIdOf(string fileName)
    {
        // AUD-005 — current_version 기준 조회(경로 매칭 시 과거 버전 전부 매칭되는 것 방지)
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT v.version_id FROM file_versions v
            JOIN files f ON f.file_id = v.file_id AND f.current_version = v.version_id
            JOIN paths p ON p.file_id = f.file_id
            WHERE p.original_path = $p;
            """;
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(Path.Combine(_root, fileName)));
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("version 없음"));
    }

    private bool IsCurrentVersion(string fileName, string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT f.current_version FROM files f
            JOIN paths p ON p.file_id = f.file_id
            WHERE p.original_path = $p;
            """;
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(Path.Combine(_root, fileName)));
        return (cmd.ExecuteScalar() as string) == versionId;
    }

    [Fact]
    public void AUD005_과거_버전은_exact_후보에서_제외된다()
    {
        var a = Path.Combine(_root, "a.mkv");
        File.WriteAllBytes(a, new byte[] { 1, 2, 3 });
        ScanAll();
        var oldVersion = VersionIdOf("a.mkv");

        File.WriteAllBytes(a, new byte[] { 1, 2, 3, 4, 5 }); // 내용 변경
        var b = Path.Combine(_root, "b.mkv");
        File.WriteAllBytes(b, new byte[] { 1, 2, 3, 4, 5 }); // 현재 내용과 동일
        ScanAll();
        var currentVersion = VersionIdOf("a.mkv");

        new ExactCandidateFinder(_db).FindCandidates();

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT version_a, version_b FROM candidate_edges;";
        var edges = new List<(string A, string B)>();
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                edges.Add((r.GetString(0), r.GetString(1)));
            }
        }
        Assert.Contains(edges, e => e.A == currentVersion || e.B == currentVersion); // 현재 버전-B 후보
        Assert.DoesNotContain(edges, e => e.A == oldVersion || e.B == oldVersion);  // 과거 버전 제외
    }

    [Fact]
    public void AUD005_과거_버전에_현재_해시가_기록되지_않는다()
    {
        var a = Path.Combine(_root, "a.mkv");
        File.WriteAllBytes(a, new byte[] { 1, 2, 3 });
        ScanAll();
        var oldVersion = VersionIdOf("a.mkv");

        File.WriteAllBytes(a, new byte[] { 1, 2, 3, 4, 5 });
        var b = Path.Combine(_root, "b.mkv");
        File.WriteAllBytes(b, new byte[] { 1, 2, 3, 4, 5 });
        ScanAll();
        var currentVersion = VersionIdOf("a.mkv");

        new ExactCandidateFinder(_db).FindCandidates();

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT version_id, COUNT(sha256) FROM file_versions
            WHERE version_id IN ($old, $cur)
            GROUP BY version_id;
            """;
        cmd.Parameters.AddWithValue("$old", oldVersion);
        cmd.Parameters.AddWithValue("$cur", currentVersion);
        using var r = cmd.ExecuteReader();
        var hashCount = 0;
        while (r.Read())
        {
            hashCount += (int)(long)r[1];
        }
        Assert.Equal(1, hashCount); // 현재 버전만 해시 기록 — 과거 버전에 오기록 금지
    }

    [Fact]
    public void AUD005_파일이_과거_내용으로_돌아가면_current_version이_전환된다()
    {
        var file = Path.Combine(_root, "back.mkv");
        File.WriteAllBytes(file, new byte[] { 1, 1, 1 });
        // GA-005 — Switched는 강한 증거(sha256 캐시 일치)가 필요하므로 쌍둥이로 size 그룹을 만들어 캐시한다
        File.WriteAllBytes(Path.Combine(_root, "back-twin.mkv"), new byte[] { 1, 1, 1 });
        var v1Mtime = DateTime.UtcNow; // 과거 버전의 mtime을 기록 — "크기+mtime이 돌아간" 시나리오
        File.SetLastWriteTimeUtc(file, v1Mtime);
        File.SetLastWriteTimeUtc(Path.Combine(_root, "back-twin.mkv"), v1Mtime);
        ScanAll();
        new ExactCandidateFinder(_db).FindCandidates();
        var v1 = VersionIdOf("back.mkv");

        File.WriteAllBytes(file, new byte[] { 2, 2, 2, 2 });
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        ScanAll();
        var v2 = VersionIdOf("back.mkv");
        Assert.True(IsCurrentVersion("back.mkv", v2));

        // 크기+mtime이 과거 값으로 복원 — 감사 시나리오 "과거 크기 및 mtime으로 돌아간 파일"
        File.WriteAllBytes(file, new byte[] { 1, 1, 1 });
        File.SetLastWriteTimeUtc(file, v1Mtime);
        ScanAll();

        Assert.True(IsCurrentVersion("back.mkv", v1),
            "되돌아간 파일의 current_version이 전환되지 않음 — 캐시 불일치 위험(AUD-005)");
    }

    [Fact]
    public void AUD005_오래된_edge는_STALE로_무효화된다()
    {
        var a = Path.Combine(_root, "s.mkv");
        File.WriteAllBytes(a, new byte[] { 1, 2, 3 });
        var b = Path.Combine(_root, "t.mkv");
        File.WriteAllBytes(b, new byte[] { 1, 2, 3 });
        ScanAll();
        var aOld = VersionIdOf("s.mkv");
        new ExactCandidateFinder(_db).FindCandidates(); // edge 생성

        File.WriteAllBytes(a, new byte[] { 1, 2, 3, 4, 5 });
        File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddMinutes(1));
        ScanAll(); // a의 current_version 갱신 — aOld는 과거 버전

        var finder = new ExactCandidateFinder(_db);
        finder.FindCandidates(); // STALE 무효화 수행

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*) FROM candidate_edges ce
            WHERE (ce.version_a = $v OR ce.version_b = $v) AND ce.state != 'STALE';
            """;
        cmd.Parameters.AddWithValue("$v", aOld);
        Assert.Equal(0L, (long)(cmd.ExecuteScalar() ?? 0L)); // 과거 버전 참조 edge는 STALE
    }

    [Fact]
    public void AUD005_경로_기반_임시_ID와_강한_신원은_접두로_구분된다()
    {
        // 강한 신원(FILE_ID_INFO 기반)은 'vol' 접두, 경로 기반 임시 ID는 'pathhash-' 접두 — 구분 보장
        var file = Path.Combine(_root, "identity.mkv");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
        ScanAll();

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT f.fs_file_id FROM files f
            JOIN paths p ON p.file_id = f.file_id
            WHERE p.original_path = $p;
            """;
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(file));
        var fsId = (string)(cmd.ExecuteScalar() ?? "");

        Assert.StartsWith("vol", fsId);      // 강한 신원 — NTFS FILE_ID_INFO
        Assert.False(fsId.StartsWith("pathhash-", StringComparison.Ordinal));
    }
}

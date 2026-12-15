using Archive.Application;
using Archive.Storage;

namespace Unit;

/// <summary>
/// GA-005 재현/검증 테스트 — 파일 버전·해시 캐시 재검증.
/// 현재 Scanner는 size+mtime만으로 과거 버전으로 되돌리고(내용 증거 없음),
/// ExactHasher는 공유 쓰기를 허용한 채 해시를 계산하며, 파인더는 current_version 변경을 감지하지 못한다(감사 결함).
/// </summary>
public class Ga005VersionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-ga005", Guid.NewGuid().ToString("N"));
    private readonly Database _db;

    public Ga005VersionTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-ga005", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-ga005"), recursive: true); } catch { }
    }

    private long ScanAll()
    {
        var scanner = new Scanner(_db);
        var rootId = scanner.RegisterRoot(_root);
        scanner.Scan(rootId);
        return rootId;
    }

    private string VersionIdOf(string fileName)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT f.current_version FROM files f
            JOIN paths p ON p.file_id = f.file_id
            WHERE p.original_path = $p;
            """;
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(Path.Combine(_root, fileName)));
        return (string)(cmd.ExecuteScalar() ?? throw new InvalidOperationException("version 없음"));
    }

    private string? ShaOf(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT sha256 FROM file_versions WHERE version_id = $id;";
        cmd.Parameters.AddWithValue("$id", versionId);
        return cmd.ExecuteScalar() as string;
    }

    private void WriteWithMtime(string fileName, byte[] content, DateTime mtimeUtc)
    {
        var path = Path.Combine(_root, fileName);
        File.WriteAllBytes(path, content);
        File.SetLastWriteTimeUtc(path, mtimeUtc);
    }

    [Fact]
    public void GA005_동일_size_mtime_다른_내용은_과거_버전으로_전환되지_않는다()
    {
        // 쌍둥이 파일로 size 그룹을 만들어 v1 해시를 캐시한다
        var t0 = DateTime.UtcNow;
        WriteWithMtime("twin.mkv", new byte[] { 1, 1, 1 }, t0);
        WriteWithMtime("back.mkv", new byte[] { 1, 1, 1 }, t0);
        ScanAll();
        new ExactCandidateFinder(_db).FindCandidates();
        var v1 = VersionIdOf("back.mkv");
        var v1Sha = ShaOf(v1);
        Assert.False(string.IsNullOrEmpty(v1Sha), "사전 조건: v1 해시 캐시");

        // 같은 size + 같은 mtime으로 되돌린 "척"하지만 내용은 다르다
        WriteWithMtime("back.mkv", new byte[] { 1, 1, 2 }, t0);
        ScanAll();

        // sha 불일치 → 과거 버전 전환 금지, 새 버전이어야 한다
        var current = VersionIdOf("back.mkv");
        Assert.NotEqual(v1, current);
        // 과거 버전의 해시 캐시는 오염되지 않는다
        Assert.Equal(v1Sha, ShaOf(v1));
    }

    [Fact]
    public void GA005_되돌아간_파일은_해시_증거가_있으면_Switched된다()
    {
        var t0 = DateTime.UtcNow;
        WriteWithMtime("twin.mkv", new byte[] { 1, 1, 1 }, t0);
        WriteWithMtime("back.mkv", new byte[] { 1, 1, 1 }, t0);
        ScanAll();
        new ExactCandidateFinder(_db).FindCandidates();
        var v1 = VersionIdOf("back.mkv");

        // 내용 변경(다른 size) → 새 버전
        WriteWithMtime("back.mkv", new byte[] { 2, 2, 2, 2 }, t0.AddMinutes(1));
        ScanAll();
        var v2 = VersionIdOf("back.mkv");
        Assert.NotEqual(v1, v2);

        // 원래 내용 + 원래 size/mtime으로 되돌림 — sha 증거가 일치하므로 v1으로 전환 허용
        WriteWithMtime("back.mkv", new byte[] { 1, 1, 1 }, t0);
        ScanAll();
        Assert.Equal(v1, VersionIdOf("back.mkv"));
    }

    [Fact]
    public void GA005_캐시_증거_없는_되돌아간_파일은_새_버전으로_기록된다()
    {
        // 쌍둥이 없음 → v1 해시 캐시 없음 → 되돌림 판별 증거 없음
        var t0 = DateTime.UtcNow;
        WriteWithMtime("solo.mkv", new byte[] { 1, 1, 1 }, t0);
        ScanAll();
        var v1 = VersionIdOf("solo.mkv");

        WriteWithMtime("solo.mkv", new byte[] { 2, 2, 2, 2 }, t0.AddMinutes(1));
        ScanAll();
        var v2 = VersionIdOf("solo.mkv");
        Assert.NotEqual(v1, v2);

        // size/mtime 복원 + 내용도 복원했지만 증거(캐시)가 없으면 전환 금지 — 보수적 새 버전
        WriteWithMtime("solo.mkv", new byte[] { 1, 1, 1 }, t0);
        ScanAll();
        var v3 = VersionIdOf("solo.mkv");
        Assert.NotEqual(v1, v3);
    }

    [Fact]
    public void GA005_공유_쓰기_중인_파일의_전체_해시는_계산을_거부한다()
    {
        var path = Path.Combine(_root, "busy.mkv");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });

        // 다른 프로세스가 쓰기 핸들을 보유 중(읽기 공유 허용) — 안정된 콘텐츠 증명 불가
        using (var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read))
        {
            Assert.ThrowsAny<IOException>(() => ExactHasher.ComputeFull(path));
        }

        // 쓰기 핸들이 닫히면 정상 계산된다
        var result = ExactHasher.ComputeFull(path);
        Assert.False(string.IsNullOrEmpty(result.Hex));
    }

    [Fact]
    public void GA005_현재_버전이_아니면_해시를_저장하지_않는다()
    {
        WriteWithMtime("a.mkv", new byte[] { 1, 1, 1 }, DateTime.UtcNow);
        ScanAll();
        var v1 = VersionIdOf("a.mkv");

        // 내용 변경 → v2 생성(현재 버전)
        WriteWithMtime("a.mkv", new byte[] { 2, 2, 2, 2 }, DateTime.UtcNow.AddMinutes(1));
        ScanAll();
        var v2 = VersionIdOf("a.mkv");
        Assert.NotEqual(v1, v2);

        var finder = new ExactCandidateFinder(_db);
        // 과거 버전 v1에 대한 저장 시도는 거부되어야 한다(조건부 트랜잭션)
        Assert.False(finder.TrySaveFullHash(v1, "deadbeef"));
        Assert.Null(ShaOf(v1));
        // 현재 버전 v2에는 저장된다
        Assert.True(finder.TrySaveFullHash(v2, "feedface"));
        Assert.Equal("feedface", ShaOf(v2));
    }
}

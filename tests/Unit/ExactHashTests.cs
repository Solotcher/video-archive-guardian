using Archive.Application;
using Archive.Storage;

namespace Unit;

public class ExactHashTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "vag-t020", Guid.NewGuid().ToString("N"));
    private readonly Database _db;
    private readonly Scanner _scanner;

    public ExactHashTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-t020", Guid.NewGuid().ToString("N") + ".db"));
        _scanner = new Scanner(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-t020"), recursive: true); } catch { }
    }

    private long ScanRoot()
    {
        var rootId = _scanner.RegisterRoot(_root);
        _scanner.Scan(rootId);
        return rootId;
    }

    [Fact]
    public void 동일_내용_두_파일은_EXACT_BYTES_edge를_만든다_equality()
    {
        File.WriteAllBytes(Path.Combine(_root, "a.mkv"), new byte[] { 1, 2, 3, 4, 5 });
        File.WriteAllBytes(Path.Combine(_root, "b.mkv"), new byte[] { 1, 2, 3, 4, 5 });
        ScanRoot();

        var result = new ExactCandidateFinder(_db).FindCandidates();
        Assert.Equal(1, result.ExactPairsFound);

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT version_a, version_b, state FROM candidate_edges;";
        using var r = cmd.ExecuteReader();
        Assert.True(r.Read());
        Assert.Equal("EXACT_BYTES", r.GetString(2));
        Assert.True(string.CompareOrdinal(r.GetString(0), r.GetString(1)) < 0); // ordered
        Assert.False(r.Read()); // 정확히 1개

        // sha256 캐시가 file_versions에 기록됨
        using var sha = _db.Connection.CreateCommand();
        sha.CommandText = "SELECT COUNT(*) FROM file_versions WHERE sha256 IS NOT NULL;";
        Assert.Equal(2L, (long)(sha.ExecuteScalar() ?? 0L));
    }

    [Fact]
    public void 동일_크기_다른_내용은_size_collision으로_edge가_없다()
    {
        File.WriteAllBytes(Path.Combine(_root, "x.mkv"), new byte[] { 1, 2, 3, 4, 5 });
        File.WriteAllBytes(Path.Combine(_root, "y.mkv"), new byte[] { 9, 8, 7, 6, 5 }); // 같은 크기, 다른 내용
        ScanRoot();

        var result = new ExactCandidateFinder(_db).FindCandidates();
        Assert.Equal(0, result.ExactPairsFound);
        // 전체 해시까지 갔어야 한다 — 부분 해시(head+tail)가 다르면 스킵이지만 5바이트는 head에 모두 포함되므로
        // partial도 다르다. 이 경우에도 edge는 0이어야 한다.
    }

    [Fact]
    public void 다른_크기는_그룹화에서_제외된다()
    {
        File.WriteAllBytes(Path.Combine(_root, "small.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "large.mkv"), new byte[] { 1, 2, 3, 4, 5 });
        ScanRoot();

        var result = new ExactCandidateFinder(_db).FindCandidates();
        Assert.Equal(0, result.SizeGroupsExamined); // 동일 크기 그룹 없음
        Assert.Equal(0, result.ExactPairsFound);
    }

    [Fact]
    public void 부분_해시가_다르면_전체_해시를_스킵한다()
    {
        var big1 = new byte[300 * 1024]; big1[0] = 1; // 300KB — head 청크와 구분
        var big2 = new byte[300 * 1024]; big2[0] = 2; // 첫 바이트만 다름
        big1.AsSpan(1).Fill(7); big2.AsSpan(1).Fill(7);
        File.WriteAllBytes(Path.Combine(_root, "p1.mkv"), big1);
        File.WriteAllBytes(Path.Combine(_root, "p2.mkv"), big2);
        ScanRoot();

        var result = new ExactCandidateFinder(_db).FindCandidates();
        Assert.Equal(0, result.ExactPairsFound);
        Assert.Equal(0, result.FullHashComputed); // 부분 해시 불일치 → 전체 해시 스킵
        Assert.Equal(2, result.PartialHashComputed);
    }

    [Fact]
    public void 재실행하면_해시_캐시를_재사용한다_증분()
    {
        File.WriteAllBytes(Path.Combine(_root, "c1.mkv"), new byte[] { 7, 7, 7 });
        File.WriteAllBytes(Path.Combine(_root, "c2.mkv"), new byte[] { 7, 7, 7 });
        ScanRoot();

        var first = new ExactCandidateFinder(_db).FindCandidates();
        Assert.Equal(1, first.ExactPairsFound);
        Assert.Equal(2, first.FullHashComputed); // bucket 내 두 버전 각각 계산(버전별 해시 캐시)

        var second = new ExactCandidateFinder(_db).FindCandidates();
        Assert.Equal(0, second.PartialHashComputed); // 전부 캐시
        Assert.Equal(0, second.FullHashComputed);
        Assert.Equal(1, second.ExactPairsFound); // 동일 결과 재확인
    }

    [Fact]
    public void 취소_토큰은_즉시_취소된다()
    {
        File.WriteAllBytes(Path.Combine(_root, "big.bin"), new byte[1024 * 1024]);
        ScanRoot();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            ExactHasher.ComputeFull(Path.Combine(_root, "big.bin"), cts.Token));
    }

    [Fact]
    public void 전체_해시와_수동_sha256이_일치한다()
    {
        var payload = System.Text.Encoding.UTF8.GetBytes("VAG 해시 검증 데이터");
        var file = Path.Combine(_root, "verify.bin");
        File.WriteAllBytes(file, payload);

        var result = ExactHasher.ComputeFull(file);
        var expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload));
        Assert.Equal(expected, result.Hex);
        Assert.Equal(payload.Length, result.FileSize);
    }
}

using Archive.Application;
using Archive.Storage;
using System.Diagnostics;
using System.Text;

namespace Unit;

public class ScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "vag-t012", Guid.NewGuid().ToString("N"));
    private readonly Database _db;
    private readonly Scanner _scanner;

    public ScannerTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-t012", Guid.NewGuid().ToString("N") + ".db"));
        _scanner = new Scanner(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(Path.Combine(Path.GetTempPath(), "vag-t012"), recursive: true); } catch { }
    }

    private static void RunCmd(string args)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c {args}")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
        });
        p!.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    [Fact]
    public void 스캔은_files_paths_versions를_기록하고_재스캔은_증분이다()
    {
        var rootId = _scanner.RegisterRoot(_root);
        File.WriteAllText(Path.Combine(_root, "clip_a.mkv"), "data-a");
        File.WriteAllText(Path.Combine(_root, "clip_b.mkv"), "data-b");

        var first = _scanner.Scan(rootId);
        Assert.Equal(ScanStatus.Completed, first.Status);
        Assert.Equal(2, first.ScannedFiles);
        Assert.Equal(2, first.NewFiles);

        var second = _scanner.Scan(rootId); // 증분 — 재스캔에서 신규·변경 0건 (PRD §12.2)
        Assert.Equal(2, second.ScannedFiles);
        Assert.Equal(0, second.NewFiles);
        Assert.Equal(0, second.ChangedFiles);
        Assert.Equal(0, second.MarkedMissing);
    }

    [Fact]
    public void 한글과_공백이_포함된_경로의_원문이_보존된다()
    {
        var rootId = _scanner.RegisterRoot(_root);
        var dir = Directory.CreateDirectory(Path.Combine(_root, "가 나 다 방송 녹화"));
        var file = Path.Combine(dir.FullName, "파일 하나 (1).txt");
        File.WriteAllText(file, "내용");

        var result = _scanner.Scan(rootId);
        Assert.Equal(1, result.ScannedFiles);

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT original_path FROM paths;";
        var stored = (string)(cmd.ExecuteScalar() ?? "");
        Assert.Equal(Path.GetFullPath(file), stored);
    }

    [Fact]
    public void hardlink는_동일_파일로_재연결되고_paths에_alias가_생긴다()
    {
        var rootId = _scanner.RegisterRoot(_root);
        var a = Path.Combine(_root, "original.mkv");
        var b = Path.Combine(_root, "alias.mkv");
        File.WriteAllText(a, "same-bytes");
        RunCmd($@"mklink /H ""{b}"" ""{a}""");

        var result = _scanner.Scan(rootId);
        Assert.Equal(2, result.ScannedFiles);

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*) FROM paths p
            JOIN files f ON f.file_id = p.file_id
            WHERE f.fs_file_id LIKE 'vol%';
            """;
        var pathCount = (long)(cmd.ExecuteScalar() ?? 0L);
        Assert.Equal(2, pathCount); // 두 경로가 하나의 files 행에 alias로 기록

        using var files = _db.Connection.CreateCommand();
        files.CommandText = "SELECT link_count, COUNT(*) FROM files GROUP BY file_id";
        using var r = files.ExecuteReader();
        Assert.True(r.Read());
        Assert.Equal(2L, r.GetInt64(0)); // link_count = 2
        Assert.Equal(1L, r.GetInt64(1)); // files 행은 1개
    }

    [Fact]
    public void junction은_순회하지_않는다_순환_차단()
    {
        var rootId = _scanner.RegisterRoot(_root);
        var target = Directory.CreateDirectory(Path.Combine(_root, "target"));
        File.WriteAllText(Path.Combine(target.FullName, "inner.txt"), "x");
        var link = Path.Combine(_root, "junction");
        RunCmd($@"mklink /J ""{link}"" ""{target.FullName}""");

        var result = _scanner.Scan(rootId);
        Assert.Equal(1, result.ScannedFiles);      // inner.txt는 순회 제외
        Assert.Equal(1, result.SkippedReparseDirs); // junction 1개 카운트
        Assert.Equal(0, result.MarkedMissing);
    }

    [Fact]
    public void mtime변경_후_재스캔하면_새_file_version이_생긴다()
    {
        var rootId = _scanner.RegisterRoot(_root);
        var file = Path.Combine(_root, "growing.mkv");
        File.WriteAllText(file, "v1");
        _scanner.Scan(rootId);

        File.WriteAllText(file, "v2-with-more-bytes"); // 크기 변경
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(5));
        var second = _scanner.Scan(rootId);
        Assert.Equal(1, second.ChangedFiles);

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*) FROM file_versions fv
            JOIN files f ON f.file_id = fv.file_id;
            """;
        Assert.Equal(2L, (long)(cmd.ExecuteScalar() ?? 0L)); // 버전 2개
    }

    [Fact]
    public void 오프라인_루트는_기존_경로를_확정하지_않고_실패한다()
    {
        var rootId = _scanner.RegisterRoot(_root);
        File.WriteAllText(Path.Combine(_root, "keep.mkv"), "x");
        _scanner.Scan(rootId);

        Directory.Delete(_root, recursive: true); // 루트 오프라인 (USB 제거 시뮬레이션)
        var offline = _scanner.Scan(rootId);
        Assert.Equal(ScanStatus.RootOffline, offline.Status);

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM paths WHERE online = 1;";
        Assert.Equal(1L, (long)(cmd.ExecuteScalar() ?? 0L)); // 기존 경로 유지 — missing 확정 금지 (PRD §12.2)
    }

    [Fact]
    public void 스캔은_파일_내용을_변경하지_않는다_읽기_전용()
    {
        var rootId = _scanner.RegisterRoot(_root);
        var file = Path.Combine(_root, "readonly-check.bin");
        var payload = Encoding.UTF8.GetBytes("안전 확인용 데이터 12345");
        File.WriteAllBytes(file, payload);
        var before = File.ReadAllBytes(file);
        var beforeHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(before));

        _scanner.Scan(rootId);
        var after = File.ReadAllBytes(file);
        var afterHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(after));
        Assert.Equal(beforeHash, afterHash);
        Assert.Equal(payload.Length, after.Length);
    }

    [Fact]
    public void 루트가_존재하지_않으면_등록이_거부된다()
    {
        Assert.Throws<InvalidOperationException>(() =>
            _scanner.RegisterRoot(Path.Combine(_root, "없는-폴더")));
    }
}

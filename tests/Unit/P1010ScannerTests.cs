using Archive.Application;
using Archive.Storage;
using Xunit.Abstractions;

namespace Unit;

/// <summary>
/// P1-010 재현/검증 테스트 — 스캐너·작업 기반 개선.
/// 현재 recursive 설정이 무시되고(항상 재귀), 비영상 파일도 수집되며,
/// 파일 단위 오류·취소가 스캔 전체를 깨뜨리고, 접근 불가 디렉터리가 삭제로 오판된다(감사 결함).
/// </summary>
public class P1010ScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1010", Guid.NewGuid().ToString("N"), "src");
    private readonly Database _db;
    private readonly ITestOutputHelper _out;

    public P1010ScannerTests(ITestOutputHelper output)
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-p1010", Guid.NewGuid().ToString("N") + ".db"));
        _out = output;
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    private static readonly byte[] MkvSig = [0x1A, 0x45, 0xDF, 0xA3, 0x01, 0x02, 0x03];
    private static readonly byte[] Mp4Sig = [0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70, 0x69, 0x73, 0x6F, 0x6D]; // ....ftypisom

    private Scanner Scanner() => new(_db);

    private int PathCount(string like)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM paths WHERE original_path LIKE $p;";
        cmd.Parameters.AddWithValue("$p", like);
        return (int)(long)(cmd.ExecuteScalar() ?? 0L);
    }

    [Fact]
    public void P1010_recursive_설정이_실제_적용된다()
    {
        Directory.CreateDirectory(Path.Combine(_root, "sub"));
        File.WriteAllBytes(Path.Combine(_root, "top.mkv"), MkvSig);
        File.WriteAllBytes(Path.Combine(_root, "sub", "deep.mkv"), MkvSig);

        var rootId = Scanner().RegisterRoot(_root, recursive: false);
        Scanner().Scan(rootId);
        Assert.Equal(1, PathCount("%top.mkv"));      // 직하위만
        Assert.Equal(0, PathCount("%deep.mkv"));     // 하위 미수집

        var rootId2 = Scanner().RegisterRoot(_root, recursive: true);
        Scanner().Scan(rootId2);
        Assert.Equal(1, PathCount("%deep.mkv"));     // 재귀 수집
    }

    [Fact]
    public void P1010_비디오_시그니처면_확장자_무관_수집하고_비영상은_제외한다()
    {
        File.WriteAllBytes(Path.Combine(_root, "a.dat"), MkvSig);   // 확장자 잘못됨 — 영상
        File.WriteAllBytes(Path.Combine(_root, "b.dat"), Mp4Sig);   // 확장자 잘못됨 — 영상
        File.WriteAllBytes(Path.Combine(_root, "c.txt"), "hello world"u8.ToArray()); // 비영상
        File.WriteAllBytes(Path.Combine(_root, "d.mkv"), MkvSig);   // 정상

        var rootId = Scanner().RegisterRoot(_root);
        var result = Scanner().Scan(rootId);

        Assert.Equal(1, PathCount("%a.dat"));  // 시그니처로 영상 판정
        Assert.Equal(1, PathCount("%b.dat"));
        Assert.Equal(0, PathCount("%c.txt"));  // 비영상 제외
        Assert.Equal(1, PathCount("%d.mkv"));
    }

    [Fact]
    public void P1010_파일_단위_오류는_작업을_중단시키지_않는다()
    {
        File.WriteAllBytes(Path.Combine(_root, "ok.mkv"), MkvSig);
        var locked = Path.Combine(_root, "locked.mkv");
        File.WriteAllBytes(locked, MkvSig);

        var rootId = Scanner().RegisterRoot(_root);
        Scanner().Scan(rootId); // 1차 스캔(정상 등록)

        // 파일 하나를 전용 잠금으로 점유 — 읽기 불가 상태 재현
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = Scanner().Scan(rootId);
            Assert.Equal(ScanStatus.Completed, result.Status);   // 전체 작업은 완료
            Assert.Equal(1, PathCount("%ok.mkv"));               // 다른 파일은 계속 수집
        }
    }

    [Fact]
    public void P1010_취소하면_중단되고_missing을_확정하지_않는다()
    {
        File.WriteAllBytes(Path.Combine(_root, "keep.mkv"), MkvSig);
        var rootId = Scanner().RegisterRoot(_root);
        Scanner().Scan(rootId); // 1차: keep.mkv 등록(online=1)

        // 파일 삭제 후 취소된 스캔 — missing 확정이 일어나면 안 된다(부분 완료)
        File.Delete(Path.Combine(_root, "keep.mkv"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => Scanner().Scan(rootId, cts.Token));

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT online FROM paths WHERE original_path LIKE '%keep.mkv';";
        Assert.Equal(1L, (long)(cmd.ExecuteScalar() ?? -1L)); // online 유지 — missing 확정 금지
    }

    [Fact]
    public void P1010_접근_불가_디렉터리는_삭제와_구분된다()
    {
        var sub = Path.Combine(_root, "protected-sub");
        Directory.CreateDirectory(sub);
        File.WriteAllBytes(Path.Combine(sub, "inside.mkv"), MkvSig);
        File.WriteAllBytes(Path.Combine(_root, "live.mkv"), MkvSig);

        var rootId = Scanner().RegisterRoot(_root);
        Scanner().Scan(rootId); // 1차: inside.mkv 등록(online=1)

        // 하위 디렉터리를 접근 불가로 만든다(deny ACL — 실제 열거 실패를 유발한다)
        var dirInfo = new DirectoryInfo(sub);
        var security = dirInfo.GetAccessControl();
        security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            Environment.UserName,
            System.Security.AccessControl.FileSystemRights.ListDirectory | System.Security.AccessControl.FileSystemRights.Read,
            System.Security.AccessControl.AccessControlType.Deny));
        dirInfo.SetAccessControl(security);
        try
        {
            var result = Scanner().Scan(rootId);

            // 접근 불가 하위는 missing(삭제)으로 확정되지 않는다 — 온라인 유지(Unknown)
            using var cmd = _db.Connection.CreateCommand();
            cmd.CommandText = "SELECT online FROM paths WHERE original_path LIKE '%inside.mkv';";
            Assert.Equal(1L, (long)(cmd.ExecuteScalar() ?? -1L));
            Assert.True(result.InaccessibleDirs >= 1, "접근 불가 디렉터리가 집계되지 않음");
            // 다른 파일은 정상 처리
            Assert.Equal(1, PathCount("%live.mkv"));
        }
        finally
        {
            var sec2 = dirInfo.GetAccessControl();
            foreach (var rule in sec2.GetAccessRules(true, true, typeof(System.Security.Principal.NTAccount)))
            {
                sec2.RemoveAccessRuleSpecific((System.Security.AccessControl.FileSystemAccessRule)rule);
            }
            dirInfo.SetAccessControl(sec2);
        }
    }
}

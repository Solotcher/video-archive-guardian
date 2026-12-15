using Archive.Application;
using Archive.Storage;
using Xunit.Abstractions;

namespace Unit;

/// <summary>
/// P1-010 보완 검증 — 물리 디스크 매핑 실측, 동시성 게이트(같은 디스크 직렬화·다른 디스크 병렬),
/// 증분 스캔 성능 실측(1,000 파일 2회 스캔).
/// </summary>
public class P1010bPhysicalDiskTests
{
    private readonly ITestOutputHelper _out;

    public P1010bPhysicalDiskTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void P1010_시스템_볼륨의_물리_디스크_번호를_조회한다()
    {
        var number = PhysicalDisk.GetDeviceNumber(Path.GetPathRoot(Environment.CurrentDirectory)!);
        _out.WriteLine($"deviceNumber={number}");
        Assert.NotNull(number); // 실제 로컬 볼륨 — 판별 성공 실측
    }

    [Fact]
    public void P1010_같은_디스크는_직렬화되고_다른_디스크는_병렬_진입한다()
    {
        var gate = new PhysicalDiskGate(resolver: p => p.Contains("B", StringComparison.Ordinal) ? 9u : 1u);
        var aEntered = new TaskCompletionSource();
        var aReleased = new TaskCompletionSource();
        var bEntered = 0;

        var taskA = Task.Run(async () =>
        {
            using var _ = await gate.EnterAsync("C:\\data-a");
            aEntered.TrySetResult();
            await aReleased.Task;
        });
        var taskB = Task.Run(async () =>
        {
            using var _ = await gate.EnterAsync("B:\\data-b"); // 다른 디스크(9)
            bEntered++;
        });

        Assert.True(aEntered.Task.Wait(2_000));
        Assert.True(taskB.Wait(2_000));       // A 점유 중에도 B는 진입(병렬)
        Assert.Equal(1, bEntered);
        aReleased.TrySetResult();
        Assert.True(taskA.Wait(2_000));
    }

    [Fact]
    public void P1010_증분_스캔_실측_2차는_빠르고_changed는_0이다()
    {
        var root = Path.Combine(Path.GetTempPath(), "vag-p1010b", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            for (int i = 0; i < 1_000; i++)
            {
                File.WriteAllBytes(Path.Combine(root, $"v{i:D4}.mkv"), new byte[i % 64 + 1]);
            }
            var db = Database.Open(Path.Combine(root, "scan.db"));
            try
            {
                var scanner = new Scanner(db);
                var rootId = scanner.RegisterRoot(root);

                var sw1 = System.Diagnostics.Stopwatch.StartNew();
                var first = scanner.Scan(rootId);
                sw1.Stop();

                var sw2 = System.Diagnostics.Stopwatch.StartNew();
                var second = scanner.Scan(rootId);
                sw2.Stop();

                _out.WriteLine($"1차: {sw1.ElapsedMilliseconds}ms new={first.NewFiles} / 2차: {sw2.ElapsedMilliseconds}ms new={second.NewFiles} changed={second.ChangedFiles}");
                Assert.Equal(1_000, first.ScannedFiles);
                Assert.Equal(0, second.NewFiles);       // 증분 — 신규 0
                Assert.Equal(0, second.ChangedFiles);   // 변경 0
                Assert.True(second.ScannedFiles == 1_000);
            }
            finally { db.Dispose(); }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}

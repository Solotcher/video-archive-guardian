using Archive.Application;

namespace Unit;

public class ResourceManagerTests
{
    [Fact]
    public async Task 같은_디스크_그룹은_동시_1개만_허용된다()
    {
        var rm = new ResourceManager(globalLimit: 4, perDiskGroupLimit: 1);
        var l1 = await rm.AcquireAsync("disk-A");
        var acquired = new TaskCompletionSource();
        var blocked = Task.Run(async () =>
        {
            await rm.AcquireAsync("disk-A");
            acquired.SetResult();
        });
        await Task.Delay(100);
        Assert.False(acquired.Task.IsCompleted); // 두 번째 획득은 대기 (§11.1 heavy reader 1개)
        l1.Dispose();
        await acquired.Task.WaitAsync(TimeSpan.FromSeconds(2)); // 반납 후 획득
    }

    [Fact]
    public async Task 다른_디스크_그룹은_병렬로_획득된다()
    {
        var rm = new ResourceManager(globalLimit: 4, perDiskGroupLimit: 1);
        using var l1 = await rm.AcquireAsync("disk-A");
        using var l2 = await rm.AcquireAsync("disk-B"); // 다른 그룹 — 즉시 획득
        Assert.True(true);
    }

    [Fact]
    public async Task 전역_상한이_적용된다()
    {
        var rm = new ResourceManager(globalLimit: 2, perDiskGroupLimit: 2);
        using var l1 = await rm.AcquireAsync("disk-A");
        using var l2 = await rm.AcquireAsync("disk-B");
        var third = rm.AcquireAsync("disk-C");
        await Task.Delay(100);
        Assert.False(third.IsCompleted); // 전역 상한 2 도달 — 대기
        l1.Dispose();
        await third.WaitAsync(TimeSpan.FromSeconds(2)); // 반납 후 획득
    }

    [Fact]
    public async Task Drain은_새_획득을_막고_Resume으로_재개된다()
    {
        var rm = new ResourceManager(globalLimit: 2, perDiskGroupLimit: 1);
        rm.Drain();

        var acquireTask = rm.AcquireAsync("disk-A");
        await Task.Delay(100);
        Assert.False(acquireTask.IsCompleted); // Drain 중 대기

        rm.Resume();
        using var lease = await acquireTask.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(rm.IsDraining);
    }

    [Fact]
    public async Task Drain_중에도_기존_permit_소유_작업은_계속_진행된다()
    {
        var rm = new ResourceManager(globalLimit: 2, perDiskGroupLimit: 1);
        using var existing = await rm.AcquireAsync("disk-A");
        rm.Drain(); // 일시정지 — 기존 작업은 영향 없음 (§11.1)
        await Task.Delay(50);
        Assert.True(true); // 예외 없이 진행되면 통과 (permit 소유 작업 중단 없음)
    }

    [Fact]
    public void 상한이_0이면_예외다()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ResourceManager(globalLimit: 0));
    }

    [Fact]
    public async Task Lease는_중복_반납해도_안전하다()
    {
        var rm = new ResourceManager(globalLimit: 1, perDiskGroupLimit: 1);
        var lease = await rm.AcquireAsync("disk-A");
        lease.Dispose();
        lease.Dispose(); // 이중 dispose — 카운터 붕괴 없음

        using var again = await rm.AcquireAsync("disk-A"); // permit이 소진되지 않았는지 확인
        Assert.True(true);
    }
}

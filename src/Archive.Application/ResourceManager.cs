namespace Archive.Application;

/// <summary>획득한 리소스 허가 — dispose로 반납한다.</summary>
public interface IResourceLease : IDisposable { }

/// <summary>
/// M17 ResourceManager — 동시성 상한 제어 (PRD §11.1).
/// - 전역 상한(기본 2) + 디스크 그룹별 상한(기본 1): 같은 물리 디스크는 heavy reader 1개
/// - Drain: 일시정지 — 새 획득을 대기시키고, Resume으로 재개 (§11.1 일시정지)
/// - 볼륨↔물리 디스크 매핑이 불가하면 호출자가 보수적 공유 그룹("shared")을 사용해야 한다(PRD §11.1).
/// </summary>
public sealed class ResourceManager
{
    private readonly SemaphoreSlim _global;
    private readonly object _gate = new();
    private readonly Dictionary<string, SemaphoreSlim> _diskGroups = new();
    private volatile bool _draining;

    public int GlobalLimit { get; }
    public int PerDiskGroupLimit { get; }

    public bool IsDraining => _draining;

    public ResourceManager(int globalLimit = 2, int perDiskGroupLimit = 1)
    {
        if (globalLimit < 1 || perDiskGroupLimit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(globalLimit), "상한은 1 이상이어야 합니다.");
        }
        GlobalLimit = globalLimit;
        PerDiskGroupLimit = perDiskGroupLimit;
        _global = new SemaphoreSlim(globalLimit, globalLimit);
    }

    /// <summary>디스크 그룹 permit + 전역 permit을 획득한다. Drain 중이면 재개될 때까지 대기한다.</summary>
    public async Task<IResourceLease> AcquireAsync(string diskGroup, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!_diskGroups.TryGetValue(diskGroup, out var sem))
            {
                _diskGroups[diskGroup] = sem = new SemaphoreSlim(PerDiskGroupLimit, PerDiskGroupLimit);
            }
        }

        while (_draining)
        {
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
        await _global.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Drain이 획득 사이에 시작해도 전역 permit을 쥔 상태로 완료 — permit 소유 작업은 계속 진행된다(drain = 신규 차단).
            await _diskGroups[diskGroup].WaitAsync(ct).ConfigureAwait(false);
            return new Lease(this, _global, _diskGroups[diskGroup]);
        }
        catch
        {
            _global.Release();
            throw;
        }
    }

    /// <summary>일시정지 — 새로운 획득을 대기시킨다. 기존 permit 소유 작업은 계속 진행된다.</summary>
    public void Drain() => _draining = true;

    public void Resume() => _draining = false;

    private sealed class Lease(ResourceManager owner, SemaphoreSlim global, SemaphoreSlim disk) : IResourceLease
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
            {
                return;
            }
            disk.Release();
            global.Release();
        }
    }
}

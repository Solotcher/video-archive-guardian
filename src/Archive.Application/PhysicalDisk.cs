using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Archive.Application;

/// <summary>
/// P1-010 — 볼륨 → 물리 디스크 매핑(IOCTL_STORAGE_GET_DEVICE_NUMBER).
/// 물리 HDD 단위 작업 동시성 제어의 기준 키로 사용한다. 판별 실패는 null(단일 키 폴백).
/// </summary>
public static class PhysicalDisk
{
    public const int IoctlStorageGetDeviceNumber = 0x2D1080;

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_DEVICE_NUMBER
    {
        public uint DeviceType;
        public uint DeviceNumber;
        public uint PartitionNumber;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode, IntPtr lpInBuffer, uint nInBufferSize,
        out STORAGE_DEVICE_NUMBER lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

    /// <summary>볼륨 문자 경로(C:\ 등)의 물리 디스크 번호. 판별 실패(네트워크 드라이브 등)는 null.</summary>
    public static uint? GetDeviceNumber(string driveRoot)
    {
        var name = driveRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        // "C:"(현재 디렉터리 상대)가 아닌 볼륨 디바이스 "\\.\C:"로 열어야 한다
        if (name.Length == 1 || (name.Length == 2 && name[1] == ':'))
        {
            name = $"\\\\.\\{char.ToUpperInvariant(name[0])}:";
        }
        var handle = CreateFileW(name, 0, (uint)(FileShare.Read | FileShare.Write),
            IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return null;
        }
        using (handle)
        {
            if (!DeviceIoControl(handle, IoctlStorageGetDeviceNumber, IntPtr.Zero, 0,
                    out var number, (uint)Marshal.SizeOf<STORAGE_DEVICE_NUMBER>(), out _, IntPtr.Zero))
            {
                return null;
            }
            return number.DeviceNumber;
        }
    }
}

/// <summary>
/// P1-010 — 물리 디스크 단위 작업 동시성 게이트: 같은 물리 디스크의 대량 I/O 작업은 직렬화하고,
/// 다른 디스크는 병렬로 허용한다(랜덤 탐색 폭증 방지 — PRD §14.1 HDD 특성).
/// </summary>
public sealed class PhysicalDiskGate
{
    private readonly Func<string, uint?> _resolver;
    private readonly object _lock = new();
    private readonly Dictionary<uint, SemaphoreSlim> _slots = new();
    private readonly SemaphoreSlim _fallback = new(1, 1); // 판별 실패 경로 공용

    public PhysicalDiskGate(Func<string, uint?>? resolver = null)
        => _resolver = resolver ?? PhysicalDisk.GetDeviceNumber;

    public async Task<IDisposable> EnterAsync(string path, CancellationToken ct = default)
    {
        var key = _resolver(path);
        SemaphoreSlim sem;
        lock (_lock)
        {
            var slotKey = key ?? uint.MaxValue; // 판별 실패는 하나의 공용 직렬 슬롯
            if (!_slots.TryGetValue(slotKey, out sem))
            {
                _slots[slotKey] = sem = new SemaphoreSlim(1, 1);
            }
        }
        await sem.WaitAsync(ct).ConfigureAwait(false);
        return new Releaser(sem);
    }

    private sealed class Releaser(SemaphoreSlim sem) : IDisposable
    {
        public void Dispose() => sem.Release();
    }
}

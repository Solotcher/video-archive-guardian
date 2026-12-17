using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Archive.Application;

/// <summary>
/// Windows FILE_ID_INFO 기반 파일 신원 (PRD §14.2, §12.2).
/// 볼륨 일련번호 + 128비트 파일 ID로 hardlink alias 판별과 rename 재연결을 지원한다.
/// </summary>
internal static class NativeFileId
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_ID_INFO
    {
        public ulong VolumeSerialNumber;
        public FileId128 FileId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileId128
    {
        public ulong Low;
        public ulong High;
    }

    private const uint FileReadAttributes = 0x80;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const int FileIdInfoClass = 18;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle hFile,
        int FileInformationClass,
        out FILE_ID_INFO lpFileInformation,
        uint dwBufferSize);

    /// <summary>(볼륨 일련번호, 파일ID 하위/상위 64비트) 반환. 핸들 획득 실패 시 null (FAT 등 ID 한계).</summary>
    public static (ulong VolumeSerial, ulong Low, ulong High)? GetId(string path)
    {
        var handle = CreateFileW(
            path, FileReadAttributes,
            (uint)(FileShare.ReadWrite | FileShare.Delete),
            IntPtr.Zero, 3 /* OPEN_EXISTING */, FileFlagBackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return null;
        }
        using (handle)
        {
            if (!GetFileInformationByHandleEx(handle, FileIdInfoClass, out var info,
                    (uint)Marshal.SizeOf<FILE_ID_INFO>()))
            {
                return null;
            }
            return (info.VolumeSerialNumber, info.FileId.Low, info.FileId.High);
        }
    }

    /// <summary>
    /// N4-08 진단용 — GetId 실패 시 어느 단계(CreateFileW / FILE_ID_INFO 조회)에서
    /// 어떤 Win32 오류로 실패했는지 반환한다. 동작은 GetId와 동일(관측 전용, 판정 불변).
    /// </summary>
    public static (ulong VolumeSerial, ulong Low, ulong High)? GetIdForDiagnostics(string path, out int lastWin32Error)
    {
        lastWin32Error = 0;
        var handle = CreateFileW(
            path, FileReadAttributes,
            (uint)(FileShare.ReadWrite | FileShare.Delete),
            IntPtr.Zero, 3 /* OPEN_EXISTING */, FileFlagBackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            lastWin32Error = Marshal.GetLastWin32Error();
            return null;
        }
        using (handle)
        {
            if (!GetFileInformationByHandleEx(handle, FileIdInfoClass, out var info,
                    (uint)Marshal.SizeOf<FILE_ID_INFO>()))
            {
                lastWin32Error = Marshal.GetLastWin32Error();
                return null;
            }
            return (info.VolumeSerialNumber, info.FileId.Low, info.FileId.High);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

    /// <summary>
    /// GA-004 — junction·symlink·mount를 해석한 실제 경로(GetFinalPathNameByHandle).
    /// 핸들 획득 실패·해석 실패(dangling reparse)·과대 경로는 null — 호출자가 보수적으로 거부한다.
    /// </summary>
    public static string? GetRealPath(string path)
    {
        var handle = CreateFileW(
            path, FileReadAttributes,
            (uint)(FileShare.ReadWrite | FileShare.Delete),
            IntPtr.Zero, 3 /* OPEN_EXISTING */, FileFlagBackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return null;
        }
        using (handle)
        {
            var sb = new StringBuilder(1024);
            var len = GetFinalPathNameByHandleW(handle, sb, 1024, dwFlags: 0);
            if (len == 0 || len > 1024)
            {
                return null;
            }
            var result = sb.ToString(0, (int)len);
            if (result.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                result = result[4..];
            }
            return result;
        }
    }

    /// <summary>
    /// RGA-002 — **열린 핸들**에서 FILE_ID_INFO를 조회한다. 경로를 다시 여는 방식과 달리
    /// 실제로 읽고 있는 파일 객체의 신원을 반환한다. 핸들이 닫혔거나 조회 실패면 null —
    /// 호출자는 null을 검증 통과로 처리하지 않는다(fail closed).
    /// </summary>
    public static (ulong VolumeSerial, ulong Low, ulong High)? GetIdFromHandle(SafeFileHandle handle)
    {
        if (handle.IsInvalid || handle.IsClosed)
        {
            return null;
        }
        if (!GetFileInformationByHandleEx(handle, FileIdInfoClass, out var info,
                (uint)Marshal.SizeOf<FILE_ID_INFO>()))
        {
            return null;
        }
        return (info.VolumeSerialNumber, info.FileId.Low, info.FileId.High);
    }

    /// <summary>RGA-002 — DELETE 접근이 포함된 핸들 획득(핸들 기반 rename PoC용).</summary>
    public static SafeFileHandle OpenWithDeleteAccess(string path)
    {
        const uint GenericRead = 0x80000000;
        const uint Delete = 0x00010000;
        var handle = CreateFileW(
            path, GenericRead | Delete,
            (uint)FileShare.Read,
            IntPtr.Zero, 3 /* OPEN_EXISTING */, FileFlagBackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            throw new IOException($"DELETE 접근 핸들 획득 실패: {path}");
        }
        return handle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_RENAME_INFO
    {
        [MarshalAs(UnmanagedType.Bool)] // Windows BOOLEAN/DWORD union - 4바이트 명시
        public bool ReplaceIfExists;
        public IntPtr RootDirectory;
        public uint FileNameLength;
        public char FileName; // 가변 길이 첫 문자
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(
        SafeFileHandle hFile, int FileInformationClass, IntPtr lpFileInformation, uint dwBufferSize);

    private const int FileRenameInfoClass = 3;

    /// <summary>
    /// RGA-002 — 핸들 기반 rename PoC(SetFileInformationByHandle, FileRenameInfo).
    /// 경로 기반 File.Move와 달리 **열린 파일 객체 자체**를 대상으로 이동한다. 성공 여부를 반환.
    /// </summary>
    public static bool RenameByHandle(SafeFileHandle handle, string newPath)
    {
        if (handle.IsInvalid || handle.IsClosed)
        {
            return false;
        }
        var newName = Path.GetFullPath(newPath);
        var nameChars = newName.ToCharArray();
        // FileName 필드의 실제 오프셋(정렬 패딩 포함) 이후에 가변 이름을 붙인다.
        // N4-08 결함 수정 — MSDN FILE_RENAME_INFO는 FileName을 "NUL-terminated"로 기술한다.
        // NUL 종결 없이는 파일 시스템이 버퍼 뒤 힙 쓰레기를 이어 읽어 실제 파일명이 손상되는
        // 것이 실측으로 확정됐다(이름 뒤 쓰레기·간헐 Win32Error=123). FileNameLength는
        // NUL 미포함 바이트 수를 유지한다(문서 "null not required" 항목과 호환).
        var fixedSize = (int)Marshal.OffsetOf<FILE_RENAME_INFO>(nameof(FILE_RENAME_INFO.FileName));
        var bufferSize = fixedSize + nameChars.Length * 2 + 2; // + NUL 종결 2바이트
        var buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            Marshal.StructureToPtr(new FILE_RENAME_INFO
            {
                ReplaceIfExists = false,
                RootDirectory = IntPtr.Zero,
                FileNameLength = (uint)(nameChars.Length * 2),
                FileName = '\0',
            }, buffer, false);
            for (int i = 0; i < nameChars.Length; i++)
            {
                Marshal.WriteInt16(buffer, fixedSize + i * 2, nameChars[i]);
            }
            Marshal.WriteInt16(buffer, fixedSize + nameChars.Length * 2, '\0'); // NUL 종결
            if (!SetFileInformationByHandle(handle, FileRenameInfoClass, buffer, (uint)bufferSize))
            {
                // PoC 진단 — 실패 원인(Win32 오류 코드)을 노출한다.
                throw new IOException($"핸들 기반 rename 실패(SetFileInformationByHandle): Win32Error={Marshal.GetLastWin32Error()}");
            }
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}

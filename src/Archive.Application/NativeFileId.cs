using System.Runtime.InteropServices;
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
}

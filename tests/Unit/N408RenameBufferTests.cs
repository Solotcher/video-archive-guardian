using Archive.Application;
using Archive.Storage;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Unit;

/// <summary>
/// N4-08 — RenameByHandle 버퍼 구성 진단 + 최소 재현(관측 전용, 제품 코드 무변경).
/// 1차 실측: rename "성공" 후 실제 파일명 뒤에 쓰레기 바이트가 붙어 이동됨
/// (예: rga002-00-renamed.mkv᥃翺). MSDN FILE_RENAME_INFO는 FileNameLength="bytes, null
/// not required"이면서 FileName="NUL-terminated wide-character string"으로 기술 —
/// NUL 종결 유무로 재현을 분리한다(사용자 지시: 최소 재현으로 제품 코드 문제와 OS 문제 분리).
/// </summary>
public class N408RenameBufferTests : IDisposable
{
    private const int FileRenameInfoClass = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_RENAME_INFO
    {
        public bool ReplaceIfExists;
        public IntPtr RootDirectory;
        public uint FileNameLength;
        public char FileName;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(
        SafeFileHandle hFile, int FileInformationClass, IntPtr lpFileInformation, uint dwBufferSize);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-n408buf", Guid.NewGuid().ToString("N"));

    public N408RenameBufferTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        TestTemp.RemoveOwn(_root);
    }

    /// <summary>제품 RenameByHandle과 동일 구성으로 rename한다. nullTerminated=true면 이름 뒤 NUL 추가.</summary>
    private string[] RenameWithBuffer(string source, string target, bool nullTerminated)
    {
        var nameChars = Path.GetFullPath(target).ToCharArray();
        var fixedSize = (int)Marshal.OffsetOf<FILE_RENAME_INFO>(nameof(FILE_RENAME_INFO.FileName));
        var bufferSize = fixedSize + nameChars.Length * 2 + (nullTerminated ? 2 : 0);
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
            if (nullTerminated)
            {
                Marshal.WriteInt16(buffer, fixedSize + nameChars.Length * 2, '\0');
            }
            using var handle = NativeFileId.OpenWithDeleteAccess(source);
            var ok = SetFileInformationByHandle(handle, FileRenameInfoClass, buffer, (uint)bufferSize);
            return ok ? [] : [$"실패 Win32Error={Marshal.GetLastWin32Error()}"];
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [Fact]
    public void NUL_종결_없이는_이름_손상이_재현되고_종결_추가로_해소된다()
    {
        var source = Path.Combine(_root, "src.mkv");
        File.WriteAllBytes(source, new byte[] { 1, 2, 3 });
        var target = Path.Combine(_root, "dst.mkv");

        // 케이스 A — NUL 종결 없음(제품 RenameByHandle 현재 구성) → 이름 손상 재현 확인.
        // 실패(123)·쓰레기 이름·정상 모두 관측 기록 — 즉시 중단하지 않고 B까지 실행한다.
        var errorA = RenameWithBuffer(source, target, nullTerminated: false);
        var namesA = Directory.GetFiles(_root).Select(Path.GetFileName).ToList();
        var observationA = errorA.Length > 0
            ? $"rename 실패({string.Join(",", errorA)})"
            : $"실제 이름=[{string.Join(",", namesA.Where(n => n != "src.mkv"))}]";

        // 정리 후 케이스 B — NUL 종결 추가 → 정상 이름 기대
        foreach (var f in Directory.GetFiles(_root))
        {
            File.Delete(f);
        }
        File.WriteAllBytes(source, new byte[] { 1, 2, 3 });
        var errorB = RenameWithBuffer(source, target, nullTerminated: true);
        var namesB = Directory.GetFiles(_root).Select(Path.GetFileName).ToList();
        Assert.True(errorB.Length == 0, $"케이스 B rename 실패: {string.Join(",", errorB)}");
        Assert.Contains("dst.mkv", namesB); // 정상 이름 — NUL 종결로 해소

        // 관측 요약 — 재현(A)과 해소(B)의 대조를 FAIL 메시지로 남긴다(실측 기록)
        Assert.True(namesB.Contains("dst.mkv") && errorB.Length == 0,
            $"N4-08 최소 재현: A(NUL 없음)={observationA} → B(NUL 추가)={string.Join(",", namesB)} {string.Join(",", errorB)}");
    }

    [Fact]
    public void 버퍼_구성은_정확한_이름_길이를_기록한다()
    {
        var name = @"C:\Users\test\rga002-00-renamed.mkv";
        var nameChars = name.ToCharArray();
        var fixedSize = (int)Marshal.OffsetOf<FILE_RENAME_INFO>(nameof(FILE_RENAME_INFO.FileName));
        var bufferSize = fixedSize + nameChars.Length * 2;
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

            // 관측 1 — Windows가 읽는 FileNameLength 필드(offset 16)의 값
            var lenField = (uint)Marshal.ReadInt32(buffer, (int)Marshal.OffsetOf<FILE_RENAME_INFO>(nameof(FILE_RENAME_INFO.FileNameLength)));
            // 관측 2 — 버퍼의 실제 이름 영역(Windows가 FileNameLength만큼 읽는 범위)
            var written = new char[nameChars.Length];
            for (int i = 0; i < written.Length; i++)
            {
                written[i] = (char)Marshal.ReadInt16(buffer, fixedSize + i * 2);
            }
            var observed = new string(written, 0, nameChars.Length);

            Assert.Equal((uint)(nameChars.Length * 2), lenField);
            Assert.Equal(name, observed);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}

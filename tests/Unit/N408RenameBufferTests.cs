using Archive.Application;
using System.Runtime.InteropServices;

namespace Unit;

/// <summary>
/// N4-08 — RenameByHandle 버퍼 구성 진단(관측 전용, 제품 코드 무변경).
/// 1차 실측: rename "성공" 후 실제 파일명 뒤에 쓰레기 바이트가 붙어 이동됨
/// (예: rga002-00-renamed.mkv᥃翺) — FILE_RENAME_INFO 버퍼의 FileNameLength·이름 오프셋을
/// 동일 방식으로 구성해 어느 필드가 오염되는지 확인한다.
/// </summary>
public class N408RenameBufferTests
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_RENAME_INFO
    {
        public bool ReplaceIfExists;
        public IntPtr RootDirectory;
        public uint FileNameLength;
        public char FileName;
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

using System.Security.Cryptography;

namespace Archive.Application;

public sealed record PartialHashSpec(int HeadBytes, int MiddleBytes, int TailBytes)
{
    /// <summary>기본 부분 해시 규격 — head/tail/middle 각 64KiB. 알고리즘 버전에 함께 기록된다.</summary>
    public static PartialHashSpec Default { get; } = new(64 * 1024, 64 * 1024, 64 * 1024);
}

public sealed record PartialHashResult(string Hex, long FileSize);

public sealed record FullHashResult(string Hex, long FileSize);

/// <summary>
/// M04 ExactHash — 부분 해시(head/tail/middle 결합)와 SHA-256 전체 해시.
/// PRD §6 L2: 부분 해시는 증명이 아니며, 불일치 시 "다름"만 확정할 수 있다.
/// 전체 해시는 읽기 전용 스트림으로 계산하고 계산 전후 신원(size, mtime)을 재확인한다.
/// </summary>
public static class ExactHasher
{
    /// <summary>
    /// 감사 AUD-004 — 경로의 볼륨 일련번호(FILE_ID_INFO). reparse(junction)를 따라가므로
    /// 최종 실제 위치의 볼륨이 반환된다 — junction을 통한 볼륨 우회가 불가능함을 의미.
    /// 판별 실패(FAT 등)는 null.
    /// </summary>
    public static ulong? GetVolumeSerial(string path) => NativeFileId.GetId(path)?.VolumeSerial;

    /// <summary>감사 GA-002 — 경로의 파일 객체 신원(fs_file_id 형식 문자열). Scanner.BuildFileId와 동일 형식.</summary>
    public static string? GetFsFileId(string path)
    {
        var id = NativeFileId.GetId(path);
        return id is { } v ? $"vol{v.VolumeSerial:x16}-{v.Low:x16}{v.High:x16}" : null;
    }

    /// <summary>RGA-002 — 열린 핸들의 파일 객체 신원(경로 재오픈 아님). 조회 실패는 null(fail closed).</summary>
    public static string? GetFsFileIdFromHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        return NativeFileId.GetIdFromHandle(handle) is { } v
            ? $"vol{v.VolumeSerial:x16}-{v.Low:x16}{v.High:x16}"
            : null;
    }

    /// <summary>감사 GA-004 — junction·symlink·mount를 해석한 실제 경로. 해석 실패(null)는 호출자가 보수적으로 거부.</summary>
    public static string? GetRealPath(string path) => NativeFileId.GetRealPath(path);

    public static PartialHashResult ComputePartial(string path, PartialHashSpec spec, CancellationToken ct = default)
    {
        // GA-005 — 쓰기 차단 잠금으로만 읽는다: 공유 쓰기가 허용된 파일의 해시는 안정된 콘텐츠의 증명이 아니다.
        var before = new FileInfo(path);
        using var stream = OpenLockedRead(path);
        var length = stream.Length;

        using var combined = new MemoryStream();
        var head = new byte[Math.Min(spec.HeadBytes, Math.Max(0, length))];
        ReadExactly(stream, head, offset: 0, ct);
        combined.Write(head);

        var middleStart = Math.Max(0, length / 2 - spec.MiddleBytes / 2);
        var middle = new byte[Math.Min(spec.MiddleBytes, Math.Max(0, length - middleStart))];
        if (middle.Length > 0)
        {
            stream.Seek(middleStart, SeekOrigin.Begin);
            ReadExactly(stream, middle, offset: 0, ct);
            combined.Write(middle);
        }

        var tail = new byte[Math.Min(spec.TailBytes, Math.Max(0, length))];
        if (tail.Length > 0)
        {
            stream.Seek(-tail.Length, SeekOrigin.End);
            ReadExactly(stream, tail, offset: 0, ct);
            combined.Write(tail);
        }

        ct.ThrowIfCancellationRequested();
        combined.Seek(0, SeekOrigin.Begin);
        // GA-005 — 읽기 전후 (size, mtime) 대조: 부분 해시도 불완전 읽기를 정상 결과로 저장하지 않는다.
        var after = new FileInfo(path);
        if (before.Length != after.Length || before.LastWriteTimeUtc != after.LastWriteTimeUtc)
        {
            throw new InvalidOperationException($"부분 해시 계산 중 파일 변경 감지: {path}");
        }
        return new PartialHashResult(Convert.ToHexString(SHA256.HashData(combined)), length);
    }

    /// <summary>
    /// 감사 AUD-001 — **쓰기 차단 잠금** 핸들을 획득한다. FileShare.Read|Delete 구성으로
    /// (a) 다른 프로세스의 **쓰기는 차단**(내용 변경 방지 — TOCTOU 방어), (b) Delete 공유 허용은
    /// 자신의 File.Move(rename)를 가능하게 하기 위함이며, 핸들은 파일 객체를 추적하므로
    /// rename 후에도 같은 핸들로 내용 재검증이 가능하다. 잠금 획득 실패는 IOException — fail closed.
    /// </summary>
    public static FileStream OpenLockedRead(string path) => new(
        path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
        bufferSize: 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

    /// <summary>
    /// 감사 GA-002 — keeper 전용 잠금 핸들: FileShare.Read만 허용해 쓰기·삭제·rename을 모두 차단한다.
    /// keeper는 이동 대상이 아니므로 Delete 공유가 불필요하며, 잠금 유지 시 외부의 경로 교체가 불가능하다.
    /// 잠금 획득 실패는 IOException — fail closed 한다.
    /// </summary>
    public static FileStream OpenKeeperLockedRead(string path) => new(
        path, FileMode.Open, FileAccess.Read, FileShare.Read,
        bufferSize: 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

    /// <summary>열린 스트림(잠금 핸들)에서 SHA-256 전체 해시를 계산한다.</summary>
    public static FullHashResult ComputeFullFromStream(Stream stream, CancellationToken ct = default)
    {
        using var sha = SHA256.Create();
        var buffer = new byte[1024 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            sha.TransformBlock(buffer, 0, read, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return new FullHashResult(Convert.ToHexString(sha.Hash ?? Array.Empty<byte>()), stream.Length);
    }

    /// <summary>
    /// SHA-256 전체 해시. 계산 직전·직후의 (size, mtime)이 다르면 파일이 해시 중 변경된 것이므로
    /// 예외로 실패한다 (PRD M04 pre/post identity — 잘못된 해시 캐싱 방지).
    /// </summary>
    public static FullHashResult ComputeFull(string path, CancellationToken ct = default)
    {
        var before = new FileInfo(path);
        // GA-005 — 쓰기 차단 잠금으로만 읽는다: 공유 쓰기 중인 파일의 해시는 안정 증명으로 사용하지 않는다.
        // (다른 프로세스가 쓰기 핸들을 보유 중이면 열기가 실패 — fail closed)
        using var stream = OpenLockedRead(path);
        using var sha = SHA256.Create();
        var buffer = new byte[1024 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            sha.TransformBlock(buffer, 0, read, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        var after = new FileInfo(path);

        if (before.Length != after.Length || before.LastWriteTimeUtc != after.LastWriteTimeUtc)
        {
            throw new InvalidOperationException($"해시 중 파일 변경 감지: {path}");
        }
        return new FullHashResult(Convert.ToHexString(sha.Hash ?? Array.Empty<byte>()), after.Length);
    }

    private static void ReadExactly(FileStream stream, byte[] buffer, int offset, CancellationToken ct)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            ct.ThrowIfCancellationRequested();
            var read = stream.Read(buffer, offset + total, buffer.Length - total);
            if (read == 0)
            {
                break;
            }
            total += read;
        }
    }
}

using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

public enum ScanStatus { Completed, RootOffline, ScanFailed }

public sealed record ScanResult(
    long RootId,
    string RootPath,
    ScanStatus Status,
    int ScannedFiles,
    int NewFiles,
    int ChangedFiles,
    int SkippedReparseDirs,
    int MarkedMissing,
    int InaccessibleDirs = 0,
    int FailedFiles = 0);

/// <summary>
/// M02 Scanner — 루트 등록과 읽기 전용 인벤토리 스캔 (PRD §12.2, §14.2).
/// - 파일 신원: FILE_ID_INFO(fs_file_id) 기반, hardlink는 동일 files 행에 paths alias
/// - reparse point(junction/symlink)는 순회에서 제외(순환 차단)
/// - 증분: (size, mtime) 동일하면 file_version 재사용
/// - 스캔 완료 시에만 scan_generation을 기록하고, 완료된 generation 기준으로 미관측 경로를 missing 표시한다.
///   루트 자체가 오프라인이면 확정 없이 실패 상태로 종료한다.
/// </summary>
public sealed class Scanner
{
    private readonly Database _db;

    public Scanner(Database db) => _db = db;

    /// <summary>루트를 volumes+roots에 등록(멱등). 경로가 없으면 InvalidOperationException.</summary>
    public long RegisterRoot(string rootPath, bool recursive = true, bool protectedRoot = false)
    {
        var full = Path.GetFullPath(rootPath);
        if (!Directory.Exists(full))
        {
            throw new InvalidOperationException($"루트 경로가 존재하지 않음: {full}");
        }

        var volumeId = ResolveVolumeId(full);
        UpsertVolume(volumeId);
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO roots(volume_id, path, recursive, protected) VALUES ($v, $p, $r, $pr)
            ON CONFLICT(volume_id, path) DO UPDATE SET recursive = $r, protected = $pr;
            """;
        cmd.Parameters.AddWithValue("$v", volumeId);
        cmd.Parameters.AddWithValue("$p", full);
        cmd.Parameters.AddWithValue("$r", recursive ? 1 : 0);
        cmd.Parameters.AddWithValue("$pr", protectedRoot ? 1 : 0);
        cmd.ExecuteNonQuery();

        using var sel = _db.Connection.CreateCommand();
        sel.CommandText = "SELECT root_id FROM roots WHERE volume_id = $v AND path = $p;";
        sel.Parameters.AddWithValue("$v", volumeId);
        sel.Parameters.AddWithValue("$p", full);
        return (long)(sel.ExecuteScalar() ?? throw new InvalidOperationException("root 등록 직후 조회 실패"));
    }

    /// <summary>루트를 스캔해 files/paths/file_versions를 갱신한다. 순회는 읽기 전용이다.</summary>
    /// <summary>루트를 스캔해 files/paths/file_versions를 갱신한다. 열거는 읽기 전용이다(P1-010: 취소·오류 지속·접근불가 구분).</summary>
    public ScanResult Scan(long rootId, CancellationToken ct = default)
    {
        var (rootPath, generation, recursive) = ReadRoot(rootId);
        if (!Directory.Exists(rootPath))
        {
            // PRD §12.2: 오프라인 루트 missing/deleted를 확정하지 않는다.
            return new ScanResult(rootId, rootPath, ScanStatus.RootOffline, 0, 0, 0, 0, 0);
        }

        var newGeneration = generation + 1;
        int scanned = 0, added = 0, changed = 0, failed = 0, skipped = 0;
        var reparseDirs = 0;
        var inaccessibleDirs = new List<string>();
        ct.ThrowIfCancellationRequested(); // P1-010 — 이미 취소된 토큰은 missing 확정 없이 즉시 중단

        // GA-004 — 격이 목적지 하위 제외(전체 드라이브 스캔 시나리오)
        var destRoots = new List<string>();
        using (var destCmd = _db.Connection.CreateCommand())
        {
            destCmd.CommandText = "SELECT DISTINCT destination_root FROM plans WHERE destination_root IS NOT NULL;";
            using var dr = destCmd.ExecuteReader();
            while (dr.Read())
            {
                destRoots.Add(dr.GetString(0));
            }
        }

        try
        {
            // N4-01 — 배치 트랜잭션: 파일당 autocommit(synchronous=FULL fsync) 비용을 배치 커밋으로
            // 분산한다. 취소 시 현재 배치는 롤백되고 generation도 미확정이므로 missing 오판이 없다
            // (부분 기록은 다음 스캔이 재발견한다 — next4 §3 N4-01 "배치 원자성·취소 시 missing 오판 방지").
            const int batchFiles = 500;
            var tx = _db.Connection.BeginTransaction();
            try
            {
                // P1-010 — 자체 재귀 순회: recursive 설정 적용, 접근 불가 디렉터리 구분, 파일 단위 오류 지속
                Walk(rootPath, depth: 0, recursive, newGeneration, rootId, VolumeIdOf(rootId), destRoots,
                    inaccessibleDirs, ref scanned, ref added, ref changed, ref failed, ref skipped, ref reparseDirs, ct);
                tx.Commit();
            }
            catch
            {
                try { tx.Rollback(); } catch { /* 취소 중 롤백 실패는 무시 — generation 미확정으로 정합 유지 */ }
                throw;
            }
        }
        catch (OperationCanceledException)
        {
            // P1-010 — 부분 완료 스캔: generation을 확정하지 않아 missing 확정을 금지한다.
            throw;
        }

        // 접근 불가 디렉터리의 기존 파일은 삭제로 확정하지 않는다 — 온라인 유지(Unknown, INV-01).
        foreach (var dir in inaccessibleDirs)
        {
            TouchSubtreeGenerations(dir, newGeneration, rootId);
        }

        var missing = MarkMissing(rootId, newGeneration);

        using var upd = _db.Connection.CreateCommand();
        upd.CommandText = "UPDATE roots SET scan_generation = $g WHERE root_id = $id;";
        upd.Parameters.AddWithValue("$g", newGeneration);
        upd.Parameters.AddWithValue("$id", rootId);
        upd.ExecuteNonQuery();

        return new ScanResult(rootId, rootPath, ScanStatus.Completed, scanned, added, changed, reparseDirs, missing,
            inaccessibleDirs.Count, failed);

        void Walk(string dir, int depth, bool rec, long gen, long rid, string vol, List<string> dests,
            List<string> inacc, ref int sc, ref int ad, ref int ch, ref int fl, ref int sk, ref int rp, CancellationToken token)
        {
            IEnumerator<string> it;
            try
            {
                // 지연 열거 — 실제 열거 오류(MoveNext)도 접근 불가로 처리하기 위해 열거자를 직접 다룬다.
                it = Directory.EnumerateFileSystemEntries(dir).GetEnumerator();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or DirectoryNotFoundException or IOException)
            {
                inacc.Add(dir); // 접근 불가 — 삭제와 구분된다(missing 확정 금지)
                return;
            }

            using (it)
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();

                    string entry;
                    try
                    {
                        if (!it.MoveNext())
                        {
                            break;
                        }
                        entry = it.Current;
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or DirectoryNotFoundException or IOException)
                    {
                        inacc.Add(dir); // 열거 중 접근 불가 — 삭제 확정 금지(부분 열거 포함 보수 처리)
                        return;
                    }

                    FileAttributes attrs;
                    try
                    {
                        attrs = File.GetAttributes(entry);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        fl++;
                        continue;
                    }

                    if (attrs.HasFlag(FileAttributes.Directory))
                    {
                        if (attrs.HasFlag(FileAttributes.ReparsePoint))
                        {
                            rp++; // junction/symlink 순환 방지
                            continue;
                        }
                        if (rec)
                        {
                            Walk(entry, depth + 1, rec, gen, rid, vol, dests, inacc, ref sc, ref ad, ref ch, ref fl, ref sk, ref rp, token);
                        }
                        continue;
                    }

                    // GA-004 — partial 파일 제외
                    if (entry.EndsWith(".partial", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    // GA-004 — 등록된 격이 목적지 하위 제외
                    var normalizedEntry = entry.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    var underDest = false;
                    foreach (var dest in dests)
                    {
                        var destNorm = dest.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                        if (normalizedEntry.StartsWith(destNorm, StringComparison.OrdinalIgnoreCase))
                        {
                            underDest = true;
                            break;
                        }
                    }
                    if (underDest)
                    {
                        continue;
                    }

                    // P1-010 — 파일 단위 오류는 전체 작업을 중단시키지 않는다(계속 진행, 카운트).
                    try
                    {
                        // P1-010 — 실제 미디어 검증: 비디오 확장자 또는 컨테이너 시그니처. 비영상은 제외.
                        var head = ReadHead(entry, out var headLen);
                        var isVideo = IsVideoExtension(entry) || IsVideoContainerSignature(head, headLen);
                        if (!isVideo)
                        {
                            sk++;
                            continue;
                        }

                        sc++;
                        var fsFileId = BuildFileId(entry);
                        var fileId = UpsertFile(vol, fsFileId);
                        UpsertPath(fileId, rid, entry, gen, vol);
                        switch (UpsertVersion(fileId, new FileInfo(entry)))
                        {
                            case VersionOutcome.New: ad++; break;
                            case VersionOutcome.Changed: ch++; break;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // 읽기 실패(잠금·권한) — 삭제가 아니므로 온라인 유지(missing 확정 금지)하고 계속한다.
                        fl++;
                        TouchPathGeneration(entry, gen);
                    }
                }
            }
        }
    }

    /// <summary>P1-010 — 경로 1개의 seen_generation을 갱신해 missing 확정에서 제외한다(파일 단위 오류·변경 중 파일).</summary>
    private void TouchPathGeneration(string path, long generation)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE paths SET seen_generation = $g WHERE normalized_path = $np;";
        cmd.Parameters.AddWithValue("$g", generation);
        cmd.Parameters.AddWithValue("$np", Path.GetFullPath(path).ToLowerInvariant());
        cmd.ExecuteNonQuery();
    }

    /// <summary>P1-010 — 접근 불가 디렉터리 하위의 기존 경로를 missing 확정에서 제외한다(Unknown 유지, INV-01).</summary>
    private void TouchSubtreeGenerations(string dir, long generation, long rootId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE paths SET seen_generation = $g WHERE root_id = $rid AND online = 1 AND normalized_path LIKE $np;";
        cmd.Parameters.AddWithValue("$g", generation);
        cmd.Parameters.AddWithValue("$rid", rootId);
        cmd.Parameters.AddWithValue("$np", Path.GetFullPath(dir).ToLowerInvariant().TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar + "%");
        cmd.ExecuteNonQuery();
    }

    /// <summary>P1-010 — 파일 선두 바이트 읽기(컨테이너 시그니처 판별용). 읽기 실패 시 예외(호출자가 파일 단위 처리).</summary>
    private static byte[] ReadHead(string path, out int len)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
        var buffer = new byte[512];
        len = fs.Read(buffer, 0, buffer.Length);
        return buffer;
    }

    private static readonly string[] VideoExtensions =
    [
        ".mkv", ".mp4", ".ts", ".m2ts", ".mts", ".avi", ".mov", ".wmv", ".flv", ".webm", ".mpg", ".mpeg", ".vob", ".m4v", ".3gp"
    ];

    private static bool IsVideoExtension(string path) =>
        VideoExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>P1-010 — 컨테이너 시그니처: 확장자가 잘못된 영상도 식별한다(MKV/EBML, MP4 ftyp, FLV, AVI, MPEG-TS).</summary>
    private static bool IsVideoContainerSignature(byte[] head, int len)
    {
        if (len >= 4 && head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3) return true; // EBML
        if (len >= 8 && head[4] == 0x66 && head[5] == 0x74 && head[6] == 0x79 && head[7] == 0x70) return true; // ftyp
        if (len >= 3 && head[0] == 0x46 && head[1] == 0x4C && head[2] == 0x56) return true;                    // FLV
        if (len >= 12 && head[0] == 0x52 && head[1] == 0x49 && head[2] == 0x46 && head[3] == 0x46
            && head[8] == 0x41 && head[9] == 0x56 && head[10] == 0x49) return true;                            // RIFF....AVI
        if (len >= 377 && head[0] == 0x47 && head[188] == 0x47 && head[376] == 0x47) return true;              // MPEG-TS sync
        return false;
    }

    // ---- 내부 저장 로직 ----

    private (string Path, long Generation, bool Recursive) ReadRoot(long rootId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT path, COALESCE(scan_generation, 0), recursive FROM roots WHERE root_id = $id;";
        cmd.Parameters.AddWithValue("$id", rootId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
        {
            throw new InvalidOperationException($"등록되지 않은 root_id: {rootId}");
        }
        return (r.GetString(0), (long)r[1], (long)r[2] != 0);
    }

    private void UpsertVolume(string volumeId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO volumes(volume_id, physical_group, fs_type, online) VALUES ($v, 'UNRESOLVED', NULL, 1)
            ON CONFLICT(volume_id) DO UPDATE SET online = 1, last_seen_utc = $t;
            """;
        cmd.Parameters.AddWithValue("$v", volumeId);
        cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("o"));
        cmd.ExecuteNonQuery();
    }

    /// <summary>files upsert — fs_file_id로 hardlink/rename을 재연결한다. 내부 file_id 반환.
    /// N4-01 — volume_id를 조회 조건에 포함해 복합 인덱스(idx_files_volume_fsfile)를 SEARCH로
    /// 사용한다(단독 fs_file_id 조회는 커버링 인덱스 전체 스캔 — O(N²) 비선형 원인, AUDIT-004).</summary>
    private long UpsertFile(string volumeId, string fsFileId)
    {
        using var sel = _db.Connection.CreateCommand();
        sel.CommandText = "SELECT file_id FROM files WHERE volume_id = $v AND fs_file_id = $fid LIMIT 1;";
        sel.Parameters.AddWithValue("$v", volumeId);
        sel.Parameters.AddWithValue("$fid", fsFileId);
        var existing = sel.ExecuteScalar() as long?;
        if (existing is not null)
        {
            return existing.Value;
        }

        using var insert = _db.Connection.CreateCommand();
        insert.CommandText = "INSERT INTO files(volume_id, fs_file_id, link_count, state) VALUES ($v, $fid, 1, 'normal');";
        insert.Parameters.AddWithValue("$v", volumeId);
        insert.Parameters.AddWithValue("$fid", fsFileId);
        insert.ExecuteNonQuery();

        using var sel2 = _db.Connection.CreateCommand();
        sel2.CommandText = "SELECT last_insert_rowid();";
        return (long)(sel2.ExecuteScalar() ?? throw new InvalidOperationException("file insert 직후 rowid 조회 실패"));
    }

    private string VolumeIdOf(long rootId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT volume_id FROM roots WHERE root_id = $id;";
        cmd.Parameters.AddWithValue("$id", rootId);
        return (cmd.ExecuteScalar() as string) ?? throw new InvalidOperationException("volume 조회 실패");
    }

    /// <summary>GA-005 — 버전의 sha256 캐시 조회(Switched 강한 증거 판별용).</summary>
    private string? Sha256Of(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT sha256 FROM file_versions WHERE version_id = $id AND sha256 IS NOT NULL;";
        cmd.Parameters.AddWithValue("$id", versionId);
        return cmd.ExecuteScalar() as string;
    }

    private void UpsertPath(long fileId, long rootId, string originalPath, long generation, string volumeId)
    {
        var full = Path.GetFullPath(originalPath);
        var normalized = full.ToLowerInvariant(); // Windows 대소문자 비구분 규약 (PRD §12.1)
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO paths(file_id, normalized_path, original_path, root_id, seen_generation, online)
            VALUES ($f, $np, $op, $r, $g, 1)
            ON CONFLICT(normalized_path) DO UPDATE SET
                seen_generation = $g, online = 1, file_id = $f, original_path = $op;
            UPDATE files SET link_count = (SELECT COUNT(*) FROM paths WHERE file_id = $f) WHERE file_id = $f;
            """;
        cmd.Parameters.AddWithValue("$f", fileId);
        cmd.Parameters.AddWithValue("$np", normalized);
        cmd.Parameters.AddWithValue("$op", full);
        cmd.Parameters.AddWithValue("$r", rootId);
        cmd.Parameters.AddWithValue("$g", generation);
        cmd.Parameters.AddWithValue("$v", volumeId);
        cmd.ExecuteNonQuery();
    }


    internal enum VersionOutcome { Unchanged, New, Changed, Switched }

    /// <summary>
    /// 버전 관리(AUD-005):
    /// - 파일이 현재 current_version과 (size, mtime)이 동일 → Unchanged(증분 유지).
    /// - 파일이 **과거 버전의 (size, mtime)으로 돌아간 경우** → 해당 기존 버전을 current_version으로
    ///   **전환(Switched)** — 신규 버전 생성 없이 캐시 불일치를 방지한다(감사 요구).
    /// - 그 외(값이 다른 기존 버전 존재) → 새 버전 생성(Changed), 없으면 New.
    /// </summary>
    private VersionOutcome UpsertVersion(long fileId, FileInfo info)
    {
        var mtime = info.LastWriteTimeUtc.ToString("o");
        string? currentVersionId;
        long currentSize;
        string? currentMtime;
        string? identicalVersionId;
        bool hasAnyVersion;

        using (var sel = _db.Connection.CreateCommand())
        {
            sel.CommandText = """
                SELECT
                    (SELECT current_version FROM files WHERE file_id = $f),
                    (SELECT size_bytes FROM file_versions WHERE version_id = (SELECT current_version FROM files WHERE file_id = $f)),
                    (SELECT modified_utc FROM file_versions WHERE version_id = (SELECT current_version FROM files WHERE file_id = $f)),
                    (SELECT COUNT(*) FROM file_versions WHERE file_id = $f),
                    (SELECT version_id FROM file_versions WHERE file_id = $f AND size_bytes = $s AND modified_utc = $m LIMIT 1);
                """;
            sel.Parameters.AddWithValue("$f", fileId);
            sel.Parameters.AddWithValue("$s", info.Length);
            sel.Parameters.AddWithValue("$m", mtime);
            using var r = sel.ExecuteReader();
            r.Read();
            currentVersionId = r.IsDBNull(0) ? null : r.GetString(0);
            currentSize = r.IsDBNull(1) ? -1 : r.GetInt64(1);
            currentMtime = r.IsDBNull(2) ? null : r.GetString(2);
            hasAnyVersion = r.GetInt64(3) > 0;
            identicalVersionId = r.IsDBNull(4) ? null : r.GetString(4);
        }

        // 파일이 현재 버전과 동일한 상태(변경 없음) — 단, current_version의 (size,mtime)과
        // 실제 파일이 다르면 되돌아간 것이므로 아래 Switched 분기로 간다.
        var fileMatchesCurrent = currentVersionId is not null
            && currentSize == info.Length && currentMtime == mtime;

        if (identicalVersionId is not null && fileMatchesCurrent)
        {
            // GA-005 — (size,mtime)만으로는 내용 동일을 확정할 수 없다: 현재 버전에 해시 캐시가 있으면
            // 재계산해 대조하고, 불일치하면 캐시 오염을 막기 위해 새 버전으로 기록한다(분석 대상 파일만 비용 발생).
            var cachedSha = Sha256Of(currentVersionId!);
            if (cachedSha is not null)
            {
                var full = ExactHasher.ComputeFull(info.FullName);
                if (string.Equals(full.Hex, cachedSha, StringComparison.OrdinalIgnoreCase))
                {
                    return VersionOutcome.Unchanged;
                }
                // 불일치 — 내용이 (size,mtime 보존 상태로) 변경됨 → 아래 새 버전 경로로 진행
            }
            else
            {
                return VersionOutcome.Unchanged;
            }
        }
        if (identicalVersionId is not null && !fileMatchesCurrent)
        {
            // GA-005 — size+mtime만으로는 과거 콘텐츠와 동일함을 확정할 수 없다.
            // 과거 버전 전환(Switched)은 강한 증거(과거 버전 sha256 캐시와 현재 파일 sha256 일치)가 있을 때만 허용.
            var candidateSha = Sha256Of(identicalVersionId);
            if (candidateSha is not null)
            {
                var currentFull = ExactHasher.ComputeFull(info.FullName);
                if (string.Equals(currentFull.Hex, candidateSha, StringComparison.OrdinalIgnoreCase))
                {
                    // AUD-005 — 되돌아간 파일 캐시 재사용: 과거 버전을 current_version으로 전환(신규 생성 아님)
                    using var switchCmd = _db.Connection.CreateCommand();
                    switchCmd.CommandText = "UPDATE files SET current_version = $v WHERE file_id = $f;";
                    switchCmd.Parameters.AddWithValue("$v", identicalVersionId);
                    switchCmd.Parameters.AddWithValue("$f", fileId);
                    switchCmd.ExecuteNonQuery();
                    return VersionOutcome.Switched;
                }
                // sha 불일치 — 내용이 다르므로 과거 버전 전환 금지 → 아래 새 버전 경로로 진행
            }
            // 증거(sha 캐시) 없음 — 보수적으로 새 버전으로 기록한다(과거 버전 전환 금지)
        }

        var newVersionId = Guid.NewGuid().ToString("N");
        using (var insert = _db.Connection.CreateCommand())
        {
            insert.CommandText = """
                INSERT INTO file_versions(version_id, file_id, size_bytes, modified_utc, created_at_utc, stable_state)
                VALUES ($v, $f, $s, $m, $m, 'stable');
                UPDATE files SET current_version = $v WHERE file_id = $f;
                """;
            insert.Parameters.AddWithValue("$v", newVersionId);
            insert.Parameters.AddWithValue("$f", fileId);
            insert.Parameters.AddWithValue("$s", info.Length);
            insert.Parameters.AddWithValue("$m", mtime);
            insert.ExecuteNonQuery();
        }
        return hasAnyVersion ? VersionOutcome.Changed : VersionOutcome.New;
    }

    private int MarkMissing(long rootId, long generation)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            UPDATE paths SET online = 0
            WHERE root_id = $r AND online = 1 AND seen_generation < $g;
            """;
        cmd.Parameters.AddWithValue("$r", rootId);
        cmd.Parameters.AddWithValue("$g", generation);
        return cmd.ExecuteNonQuery();
    }

    private int CountReparseSubdirs(string rootPath)
    {
        int count = 0;
        foreach (var dir in Directory.EnumerateDirectories(rootPath))
        {
            if (new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>FILE_ID_INFO 기반 fs_file_id. 획득 실패(FAT 등) 시 경로 기반 임시 ID — 강한 해시 보완은 후속(PRD §12.2).</summary>
    private string BuildFileId(string path)
    {
        var id = NativeFileId.GetId(path);
        if (id is { } v)
        {
            return $"vol{v.VolumeSerial:x16}-{v.Low:x16}{v.High:x16}";
        }
        // shortcut: 경로 기반 임시 ID — NTFS 외 파일시스템에서 안정성이 낮다. 강한 해시 보완 시 교체 (PRD §12.2)
        return "pathhash-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToLowerInvariant())))[..32];
    }

    private string ResolveVolumeId(string rootPath)
    {
        var id = NativeFileId.GetId(rootPath);
        if (id is { } v)
        {
            return $"serial-{v.VolumeSerial:x16}";
        }
        return "vol-unknown";
    }
}

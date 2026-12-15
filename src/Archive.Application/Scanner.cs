using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

public enum ScanStatus { Completed, RootOffline }

public sealed record ScanResult(
    long RootId,
    string RootPath,
    ScanStatus Status,
    int ScannedFiles,
    int NewFiles,
    int ChangedFiles,
    int SkippedReparseDirs,
    int MarkedMissing);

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
    public ScanResult Scan(long rootId)
    {
        var (rootPath, generation) = ReadRoot(rootId);
        if (!Directory.Exists(rootPath))
        {
            // PRD §12.2: 오프라인 루트를 missing/deleted로 일괄 확정하지 않는다.
            return new ScanResult(rootId, rootPath, ScanStatus.RootOffline, 0, 0, 0, 0, 0);
        }

        var newGeneration = generation + 1;
        int scanned = 0, added = 0, changed = 0;
        var reparseDirs = CountReparseSubdirs(rootPath);

        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint, // junction/symlink 순환 차단
        };

        // GA-004 — 전체 드라이브 스캔 시나리오 대비 격이 제외 정책:
        // (a) partial 파일(복사 중 조각)은 불완전 콘텐츠이므로 분석 금지,
        // (b) 과거 계획의 격이 목적지 루트 하위는 분석 대상에서 제외(격이 파일 재유입 방지).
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

        foreach (var entryPath in Directory.EnumerateFileSystemEntries(rootPath, "*", options))
        {
            var info = new FileInfo(entryPath);
            if (info.Attributes.HasFlag(FileAttributes.Directory))
            {
                continue;
            }
            // GA-004 — partial 파일 제외
            if (entryPath.EndsWith(".partial", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            // GA-004 — 등록된 격이 목적지 하위 제외
            var normalizedEntry = entryPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var isUnderDestRoot = false;
            foreach (var dest in destRoots)
            {
                var destNorm = dest.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (normalizedEntry.StartsWith(destNorm, StringComparison.OrdinalIgnoreCase))
                {
                    isUnderDestRoot = true;
                    break;
                }
            }
            if (isUnderDestRoot)
            {
                continue;
            }
            scanned++;

            var fsFileId = BuildFileId(entryPath);
            var volumeId = VolumeIdOf(rootId);
            var fileId = UpsertFile(volumeId, fsFileId);
            UpsertPath(fileId, rootId, entryPath, newGeneration, volumeId);
            switch (UpsertVersion(fileId, info))
            {
                case VersionOutcome.New: added++; break;
                case VersionOutcome.Changed: changed++; break;
            }
        }

        // 완료된 generation 기준으로만 미관측 경로를 missing 표시 (PRD §12.2)
        var missing = MarkMissing(rootId, newGeneration);

        using var upd = _db.Connection.CreateCommand();
        upd.CommandText = "UPDATE roots SET scan_generation = $g WHERE root_id = $id;";
        upd.Parameters.AddWithValue("$g", newGeneration);
        upd.Parameters.AddWithValue("$id", rootId);
        upd.ExecuteNonQuery();

        return new ScanResult(rootId, rootPath, ScanStatus.Completed, scanned, added, changed, reparseDirs, missing);
    }

    // ---- 내부 저장 로직 ----

    private (string Path, long Generation) ReadRoot(long rootId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT path, COALESCE(scan_generation, 0) FROM roots WHERE root_id = $id;";
        cmd.Parameters.AddWithValue("$id", rootId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
        {
            throw new InvalidOperationException($"등록되지 않은 root_id: {rootId}");
        }
        return (r.GetString(0), (long)r[1]);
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

    /// <summary>files upsert — fs_file_id로 hardlink/rename을 재연결한다. 내부 file_id 반환.</summary>
    private long UpsertFile(string volumeId, string fsFileId)
    {
        using var sel = _db.Connection.CreateCommand();
        sel.CommandText = "SELECT file_id FROM files WHERE fs_file_id = $fid LIMIT 1;";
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

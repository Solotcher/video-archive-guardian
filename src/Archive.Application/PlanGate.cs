using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

/// <summary>
/// AUD-003 공용 검증 게이트 — SafeExecutor·CrossVolumeCopier가 동일하게 사용한다.
/// DB가 실행의 유일한 진실 원천이며, 외부 전달 객체(PlanDraft·PlanItem)는 수용하지 않는다.
/// AUD-004: 볼륨 일련번호 기반 same/교차 판정(드라이브 문자 금지), 격이 루트 스캔 제외, 여유 공간 검증.
/// </summary>
internal sealed class PlanGate
{
    private readonly Database _db;

    public PlanGate(Database db) => _db = db;

    /// <summary>guard 1: 승인 상태(DB 기록) 확인 — APPROVED가 아니면 거부(UI 우회에도 동일 적용).</summary>
    public string RequireApproved(string planId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT status, snapshot_digest FROM plans WHERE plan_id = $id;";
        cmd.Parameters.AddWithValue("$id", planId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
        {
            throw new InvalidOperationException($"알 수 없는 계획: {planId}");
        }
        var status = r.GetString(0);
        if (status != "APPROVED")
        {
            throw new InvalidOperationException($"승인되지 않은 계획입니다(status={status}) — 사용자 승인 후에만 실행됩니다(INV-04).");
        }
        return r.GetString(1);
    }

    /// <summary>guard 2: 실행 항목 로드(DB 기반) — 격리 대상·exact 전용 검증(콘텐츠 유사성 경로 분리).</summary>
    public (int ItemId, string Reason) RequireExecutableCandidate(string planId, string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT item_id, action, reason_code FROM plan_items
            WHERE plan_id = $p AND candidate_version = $v LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$p", planId);
        cmd.Parameters.AddWithValue("$v", versionId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
        {
            throw new InvalidOperationException($"승인된 계획에 없는 항목입니다: {versionId}");
        }
        var itemId = (int)(long)r[0];
        var action = r.GetString(1);
        var reason = r.GetString(2);

        if (action != "QUARANTINECANDIDATE")
        {
            throw new InvalidOperationException($"격리 대상 항목이 아닙니다: {action}");
        }
        if (reason != "EXACT_MATCH")
        {
            throw new InvalidOperationException("콘텐츠 유사성 기반 후보는 자동 격리 경로와 분리되어 있습니다(EXACT_MATCH만 허용).");
        }
        return (itemId, reason);
    }

    /// <summary>guard 3: canonical digest 재계산 대조 — 계획 목록 조작 감지(INV-05).</summary>
    public void VerifyDigest(string planId, string storedDigest)
    {
        var items = new List<(string VersionId, string Action, string Reason)>();
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "SELECT candidate_version, action, reason_code FROM plan_items WHERE plan_id = $p ORDER BY candidate_version;";
            cmd.Parameters.AddWithValue("$p", planId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                items.Add((r.GetString(0), r.GetString(1), r.GetString(2)));
            }
        }
        var recomputed = RetentionPlanner.RecomputeDigest(items);
        if (recomputed != storedDigest)
        {
            throw new InvalidOperationException("계획 digest 재계산 불일치 — 계획 목록이 변경되었습니다(INV-05).");
        }
    }

    /// <summary>guard 4: 실행 중복 방지 — 동일 항목의 기존 operation 존재 시 거부(재사용 금지).</summary>
    public void RequireNotExecuted(string planId, string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*) FROM operations o
            JOIN plan_items pi ON pi.item_id = o.item_id
            WHERE pi.plan_id = $p AND pi.candidate_version = $v;
            """;
        cmd.Parameters.AddWithValue("$p", planId);
        cmd.Parameters.AddWithValue("$v", versionId);
        if ((long)(cmd.ExecuteScalar() ?? 0L) > 0)
        {
            throw new InvalidOperationException("이미 실행된(또는 진행 중인) 계획 항목입니다 — 재사용 금지.");
        }
    }

    /// <summary>실행 직전 재검증: version의 경로·file_id·sha256·fs_file_id·protected를 DB에서 로드(fail closed).</summary>
    public ExecutionEvidence LoadEvidence(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT f.file_id, p.original_path, v.sha256, r.protected, f.fs_file_id
            FROM file_versions v
            JOIN files f ON f.file_id = v.file_id
            JOIN paths p ON p.file_id = f.file_id AND p.online = 1
            LEFT JOIN roots r ON r.root_id = p.root_id
            WHERE v.version_id = $id
            ORDER BY p.original_path LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
        {
            throw new InvalidOperationException("실행 대상 버전의 경로가 소실되었습니다.");
        }
        var protectedRoot = r.IsDBNull(3) ? false : (long)r[3] != 0;
        if (protectedRoot)
        {
            throw new InvalidOperationException("보호 루트의 파일은 격리할 수 없습니다(INV-02).");
        }
        var sha = r.IsDBNull(2) ? null : r.GetString(2);
        if (string.IsNullOrEmpty(sha))
        {
            throw new InvalidOperationException("기대 해시가 확정되지 않아 실행할 수 없습니다(fail closed).");
        }
        var fsFileId = r.IsDBNull(4) ? null : r.GetString(4);
        return new ExecutionEvidence(versionId, (long)r[0], r.GetString(1), sha, fsFileId);
    }

    /// <summary>GA-002 — version의 DB 기록 파일 신원(fs_file_id) 조회.</summary>
    public string? FsFileIdOf(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT f.fs_file_id FROM files f
            JOIN file_versions v ON v.file_id = f.file_id
            WHERE v.version_id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>keeper 목록(DB 기반) — 경로 포함. 오프라인 keeper도 포함해 소실 검증을 우회할 수 없다.</summary>
    public List<(string VersionId, string Path)> KeeperVersions(string planId)
    {
        var list = new List<(string, string)>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT pi.candidate_version, COALESCE(p.original_path, '(offline)')
            FROM plan_items pi
            JOIN file_versions v ON v.version_id = pi.candidate_version
            JOIN files f ON f.file_id = v.file_id
            LEFT JOIN paths p ON p.file_id = f.file_id AND p.online = 1
            WHERE pi.plan_id = $p AND pi.action = 'KEEP'
            ORDER BY p.original_path;
            """;
        cmd.Parameters.AddWithValue("$p", planId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add((r.GetString(0), r.GetString(1)));
        }
        return list;
    }

    /// <summary>
    /// GA-001 — 후보별 **직접 keeper 의존 관계**(plan_dependencies)만 반환한다.
    /// 오프라인 keeper도 포함해 "조회에서 제외로 통과"를 방지하며, 후보와 동일 파일 객체
    /// (동일 file_id)는 의존 관계로 기록되지 않았으므로 자연히 제외된다.
    /// </summary>
    public List<(string VersionId, string Path)> KeeperVersionsForItem(string planId, string candidateVersionId)
    {
        var list = new List<(string, string)>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT pd.keeper_version, COALESCE(p.original_path, '(offline)')
            FROM plan_dependencies pd
            JOIN plan_items pi ON pi.item_id = pd.item_id
            JOIN file_versions kv ON kv.version_id = pd.keeper_version
            JOIN files kf ON kf.file_id = kv.file_id
            LEFT JOIN paths p ON p.file_id = kf.file_id
            WHERE pi.plan_id = $p AND pi.candidate_version = $v
              AND kf.file_id != (SELECT file_id FROM file_versions WHERE version_id = $v)
            ORDER BY pd.dependency_id;
            """;
        cmd.Parameters.AddWithValue("$p", planId);
        cmd.Parameters.AddWithValue("$v", candidateVersionId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add((r.GetString(0), r.GetString(1)));
        }
        return list;
    }

    /// <summary>GA-001 — 후보의 keeper 의존 관계가 없으면 실행 거부용으로 정보를 반환한다.</summary>
    public string? ReserveStateOf(string planId, string candidateVersionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT pd.reserve_state FROM plan_dependencies pd
            JOIN plan_items pi ON pi.item_id = pd.item_id
            WHERE pi.plan_id = $p AND pi.candidate_version = $v LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$p", planId);
        cmd.Parameters.AddWithValue("$v", candidateVersionId);
        return cmd.ExecuteScalar() as string;
    }

    public sealed record ExecutionEvidence(string VersionId, long FileId, string OriginalPath, string Sha256, string? FsFileId);
}

/// <summary>
/// AUD-004 볼륨 게이트 — 드라이브 문자가 아닌 FILE_ID_INFO 볼륨 일련번호로 판정한다.
/// resolver가 null을 반환하면 판별 실패로 fail closed 한다(junction·mount는 reparse를 따라가므로
/// 최종 실제 위치의 볼륨이 반환된다 — 우회 불가).
/// </summary>
internal sealed class VolumeGate
{
    private readonly Func<string, ulong?> _resolver;

    public VolumeGate(Func<string, ulong?>? resolver)
        => _resolver = resolver ?? ExactHasher.GetVolumeSerial;

    public ulong Resolve(string path)
        => _resolver(path) ?? throw new InvalidOperationException($"볼륨 판별 실패 — fail closed: {path}");

    /// <summary>same-volume 실행 전용: source와 dest 볼륨이 다르면 거부한다.</summary>
    public void RequireSameVolume(string sourcePath, string destRoot)
    {
        if (Resolve(sourcePath) != Resolve(destRoot))
        {
            throw new InvalidOperationException(
                "볼륨이 다릅니다 — same-volume rename을 수행할 수 없습니다. 교차 볼륨은 검증 복사 경로를 사용하십시오.");
        }
    }

    /// <summary>교차 볼륨 복사 전용: source와 dest 볼륨이 같으면 거부한다(경로 분리 원칙).</summary>
    public void RequireDifferentVolume(string sourcePath, string destRoot)
    {
        if (Resolve(sourcePath) == Resolve(destRoot))
        {
            throw new InvalidOperationException("동일 볼륨입니다 — 교차 볼륨 복사는 검증 복사 전용입니다. same-volume 격리를 사용하십시오.");
        }
    }
}

/// <summary>AUD-004 — 격이 루트 재유입 방지와 여유 공간 검증.</summary>
internal sealed class DestinationGate
{
    private readonly Database _db;
    private readonly Func<string, long>? _freeSpaceResolver;

    public DestinationGate(Database db, Func<string, long>? freeSpaceResolver)
    {
        _db = db;
        _freeSpaceResolver = freeSpaceResolver;
    }

    /// <summary>격이 루트가 등록된 스캔 루트(하위 포함) 내부면 거부한다 — 격리 파일 재유입 방지.</summary>
    public void RequireDestOutsideScanRoots(string destRoot)
    {
        var normalized = Path.GetFullPath(destRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT path FROM roots;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var root = r.GetString(0).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "격이 루트가 스캔 루트 내부입니다 — 격이 파일이 분석 대상에 재유입되므로 거부합니다.");
            }
        }
    }

    /// <summary>dest 여유 공간 ≥ required — 부족하면 거부(교차 볼륨 복사 전용).</summary>
    public void RequireFreeSpace(string destRoot, long requiredBytes)
    {
        long available = _freeSpaceResolver is not null
            ? _freeSpaceResolver(destRoot)
            : new DriveInfo(Path.GetPathRoot(Path.GetFullPath(destRoot))!).AvailableFreeSpace;
        if (available < requiredBytes)
        {
            throw new InvalidOperationException($"목적지 여유 공간 부족 — 필요 {requiredBytes}B, 가용 {available}B.");
        }
    }
}

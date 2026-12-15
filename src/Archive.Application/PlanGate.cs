using Archive.Storage;
using Microsoft.Data.Sqlite;
using System.Text;

namespace Archive.Application;

/// <summary>
/// AUD-003 공용 검증 게이트 — SafeExecutor·CrossVolumeCopier·QuarantineViewModel이 사용한다.
/// DB가 실행의 유일한 진실 원천이며, 외부 전달 객체(PlanDraft·PlanItem)는 수용하지 않는다.
/// AUD-004: 볼륨 일련번호 기반 same/교차 판정(드라이브 문자 금지), 격이 루트 스캔 제외, 여유 공간 검증.
/// </summary>
public sealed class PlanGate
{
    private readonly Database _db;

    public PlanGate(Database db) => _db = db;

    /// <summary>guard 1: 승인 상태(DB 기록) 확인 — APPROVED가 아니면 거부, 만료된 승인도 거부(GA-003).</summary>
    public string RequireApproved(string planId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT status, snapshot_digest, expires_at_utc FROM plans WHERE plan_id = $id;";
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
        // GA-003 — 승인 만료 확인: 만료된 승인은 사용자 의사가 더 이상 유효하지 않다(fail closed).
        if (!r.IsDBNull(2)
            && DateTimeOffset.TryParse(r.GetString(2), out var expires)
            && expires < DateTimeOffset.UtcNow)
        {
            throw new InvalidOperationException($"승인이 만료되었습니다(expires={r.GetString(2)}) — 재승인이 필요합니다.");
        }
        return r.GetString(1);
    }

    /// <summary>guard 2: 실행 항목 로드(DB 기반) — 격리 대상·exact 전용·현재 버전 검증(GA-003).</summary>
    public (int ItemId, string Reason) RequireExecutableCandidate(string planId, string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT item_id, action, reason_code, expected_id FROM plan_items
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
        var expectedId = r.IsDBNull(3) ? null : r.GetString(3);

        if (action != "QUARANTINECANDIDATE")
        {
            throw new InvalidOperationException($"격리 대상 항목이 아닙니다: {action}");
        }
        if (reason != "EXACT_MATCH")
        {
            throw new InvalidOperationException("콘텐츠 유사성 기반 후보는 자동 격리 경로와 분리되어 있습니다(EXACT_MATCH만 허용).");
        }
        // GA-003 — 현재 버전이 아닌 대상의 실행 금지(계획은 최신 버전 기준으로만 승인된다).
        if (!string.IsNullOrEmpty(expectedId) && long.TryParse(expectedId, out var fileId))
        {
            using var cur = _db.Connection.CreateCommand();
            cur.CommandText = "SELECT COUNT(*) FROM files WHERE file_id = $f AND current_version = $v;";
            cur.Parameters.AddWithValue("$f", fileId);
            cur.Parameters.AddWithValue("$v", versionId);
            if ((long)(cur.ExecuteScalar() ?? 0L) == 0)
            {
                throw new InvalidOperationException("현재 버전이 아닌 대상의 실행은 금지됩니다 — 승인 이후 파일이 변경되었습니다.");
            }
        }
        return (itemId, reason);
    }

    /// <summary>guard 3: 승인 스냅샷 재계산 대조 — 경로·해시·정책·목적지 변경 모두 감지(AUD-003/GA-003, INV-05).</summary>
    public void VerifyApprovalSnapshot(string planId, string storedDigest, string destinationRoot)
    {
        var recomputed = RecomputeApprovalSnapshot(_db, planId, destinationRoot);
        if (recomputed != storedDigest)
        {
            throw new InvalidOperationException("계획 digest 재계산 불일치 — 계획·경로·해시·정책·목적지가 변경되었습니다(INV-05).");
        }
    }

    /// <summary>
    /// guard 3b(GA-003) — 계획 시점 기대 상태와 실행 직전 실제 상태 대조:
    /// 승인 이후 파일 소실, 경로 변경, 내용 변경(sha256)을 모두 거부한다(fail closed).
    /// </summary>
    public void VerifyExpectedState(string planId, string versionId, ExecutionEvidence evidence)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT expected_path, expected_hash FROM plan_items
            WHERE plan_id = $p AND candidate_version = $v LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$p", planId);
        cmd.Parameters.AddWithValue("$v", versionId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
        {
            throw new InvalidOperationException($"실행 항목의 계획 기록이 없습니다: {versionId}");
        }
        var expectedPath = r.IsDBNull(0) ? null : r.GetString(0);
        var expectedHash = r.IsDBNull(1) ? null : r.GetString(1);

        if (!File.Exists(evidence.OriginalPath))
        {
            throw new InvalidOperationException($"승인 후 파일이 소실되었습니다 — 실행 불가: {evidence.OriginalPath}");
        }
        if (!string.IsNullOrEmpty(expectedPath)
            && !string.Equals(expectedPath, evidence.OriginalPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"계획 경로가 변경되었습니다 — 승인 후 경로 교체 감지: {evidence.OriginalPath}");
        }
        if (!string.IsNullOrEmpty(expectedHash) && expectedHash != evidence.Sha256)
        {
            throw new InvalidOperationException($"기대 해시가 변경되었습니다 — 승인 후 내용 변경 감지: {evidence.OriginalPath}");
        }
        // 승인 후 재스캔으로 새 버전이 생겼을 수 있다 — expected_path의 **현재 버전** sha도 대조한다
        // (호출자가 계획된 과거 version id를 전달해도 현재 파일 상태 기준으로 거부된다).
        using var cur = _db.Connection.CreateCommand();
        cur.CommandText = """
            SELECT v.sha256 FROM paths p
            JOIN files f ON f.file_id = p.file_id
            JOIN file_versions v ON v.version_id = f.current_version
            WHERE p.original_path = $ep LIMIT 1;
            """;
        cur.Parameters.AddWithValue("$ep", evidence.OriginalPath);
        var currentSha = cur.ExecuteScalar() as string;
        if (!string.IsNullOrEmpty(expectedHash) && !string.IsNullOrEmpty(currentSha) && currentSha != expectedHash)
        {
            throw new InvalidOperationException($"기대 해시가 변경되었습니다 — 승인 후 내용 변경 감지: {evidence.OriginalPath}");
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
            SELECT f.file_id, p.original_path, v.sha256, r.protected, f.fs_file_id,
                   (SELECT COUNT(*) FROM paths p2
                    JOIN roots r2 ON r2.root_id = p2.root_id
                    WHERE p2.file_id = f.file_id AND p2.online = 1 AND r2.protected = 1)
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
        // GA-003 — 동일 파일의 모든 경로 alias와 보호 루트 관계 검토: 어떤 alias라도 보호 루트면 격리 금지.
        var protectedAliasCount = r.IsDBNull(5) ? 0 : (long)r[5];
        if (protectedRoot || protectedAliasCount > 0)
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

    /// <summary>
    /// AUD-003/GA-003 — 승인 스냅샷의 canonical digest 재계산: DB에 기록된 계획 항목 상세
    /// (경로·file_id·기대 해시·action·reason)와 목적지·정책·스키마 버전을 결정적 JSON으로
    /// 직렬화한 SHA-256. 경로·해시·정책·목적지 중 하나라도 변경되면 digest가 달라진다.
    /// </summary>
    public static string RecomputeApprovalSnapshot(
        Database db, string planId, string destinationRoot, int schemaVersion = 2)
    {
        var items = new List<(string VersionId, string Action, string Reason, string Path,
            string FileId, string? Sha, long? Size, string? FsFileId)>();
        string policyHash = "";
        using (var cmd = db.Connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT pi.candidate_version, pi.action, pi.reason_code, pi.expected_path,
                       pi.expected_id, pi.expected_hash, p.policy_hash,
                       v.size_bytes, f.fs_file_id
                FROM plan_items pi
                JOIN plans p ON p.plan_id = pi.plan_id
                LEFT JOIN file_versions v ON v.version_id = pi.candidate_version
                LEFT JOIN files f ON f.file_id = v.file_id
                WHERE pi.plan_id = $p
                ORDER BY pi.candidate_version;
                """;
            cmd.Parameters.AddWithValue("$p", planId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                items.Add((r.GetString(0), r.GetString(1), r.GetString(2),
                    r.IsDBNull(3) ? "" : r.GetString(3),
                    r.IsDBNull(4) ? "" : r.GetString(4),
                    r.IsDBNull(5) ? null : r.GetString(5),
                    r.IsDBNull(7) ? null : (long)r[7],
                    r.IsDBNull(8) ? null : r.GetString(8)));
                policyHash = r.GetString(6);
            }
        }

        // GA-003 — 그룹별 keeper 의존 관계도 스냅샷에 포함(승인 이후 의존 관계 변경 무효화).
        var dependencies = new List<(string Candidate, string Keeper)>();
        using (var dep = db.Connection.CreateCommand())
        {
            dep.CommandText = """
                SELECT pi.candidate_version, pd.keeper_version
                FROM plan_dependencies pd
                JOIN plan_items pi ON pi.item_id = pd.item_id
                WHERE pi.plan_id = $p
                ORDER BY pi.candidate_version, pd.keeper_version;
                """;
            dep.Parameters.AddWithValue("$p", planId);
            using var r = dep.ExecuteReader();
            while (r.Read())
            {
                dependencies.Add((r.GetString(0), r.GetString(1)));
            }
        }

        var sorted = items.OrderBy(i => i.VersionId, StringComparer.Ordinal).ToList();
        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            schema = schemaVersion,
            planId,
            policyHash,
            mode = "quarantine",
            approvalTtlHours = 24,
            destinationRoot = Path.GetFullPath(destinationRoot).ToLowerInvariant(),
            items = sorted.Select(i => new
            {
                version = i.VersionId, action = i.Action.ToUpperInvariant(),
                reason = i.Reason, path = i.Path.ToLowerInvariant(), fileId = i.FileId,
                sha = i.Sha, size = i.Size, fsFileId = i.FsFileId,
            }),
            keepers = dependencies.OrderBy(d => d.Candidate, StringComparer.Ordinal)
                .ThenBy(d => d.Keeper, StringComparer.Ordinal)
                .Select(d => new { candidate = d.Candidate, keeper = d.Keeper }),
        }, new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = false,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    /// <summary>
    /// RGA-005 — 승인 시점 기록된 보호·백업 정책과 현재 상태를 대조한다.
    /// 계획 기록이 불명확(NULL)하거나 roots의 현재 보호·백업 상태와 다르면 fail closed.
    /// </summary>
    public void VerifyPolicyUnchanged(string planId, string versionId, ExecutionEvidence evidence)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT pi.protected_root, pi.backup_role
            FROM plan_items pi
            WHERE pi.plan_id = $p AND pi.candidate_version = $v LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$p", planId);
        cmd.Parameters.AddWithValue("$v", versionId);
        using var r = cmd.ExecuteReader();
        if (!r.Read() || r.IsDBNull(0) || r.IsDBNull(1))
        {
            throw new InvalidOperationException("보호 정책이 불명확합니다 — fail closed(RGA-005).");
        }
        var planProtected = (long)r[0] != 0;
        var planBackup = (long)r[1] != 0;
        r.Close();

        // 현재 roots 상태(모든 online 경로 기준 — alias 전수 검사)
        using var cur = _db.Connection.CreateCommand();
        cur.CommandText = """
            SELECT COALESCE(r.protected, 0), COALESCE(r.backup_policy, 0)
            FROM paths p
            JOIN roots r ON r.root_id = p.root_id
            WHERE p.file_id = $fid AND p.online = 1
            """;
        cur.Parameters.AddWithValue("$fid", evidence.FileId);
        using var cr = cur.ExecuteReader();
        if (!cr.Read())
        {
            throw new InvalidOperationException("경로 정보가 소실되어 보호 정책을 확인할 수 없습니다 — fail closed(RGA-005).");
        }
        var curProtected = (long)cr[0] != 0;
        var curBackup = (long)cr[1] != 0;

        if (curProtected != planProtected || curBackup != planBackup)
        {
            throw new InvalidOperationException(
                $"보호·백업 정책이 승인 후 변경되었습니다 — 실행 거부(RGA-005): protected {planProtected}→{curProtected}, backup {planBackup}→{curBackup}");
        }
    }
}

/// <summary>
/// AUD-004 볼륨 게이트 — 드라이브 문자가 아닌 FILE_ID_INFO 볼륨 일련번호로 판정한다.
/// resolver가 null을 반환하면 판별 실패로 fail closed 한다(junction·mount는 reparse를 따라가므로
/// 최종 실제 위치의 볼륨이 반환된다 — 우회 불가).
/// </summary>
public sealed class VolumeGate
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
public sealed class DestinationGate
{
    private readonly Database _db;
    private readonly Func<string, long>? _freeSpaceResolver;

    public DestinationGate(Database db, Func<string, long>? freeSpaceResolver)
    {
        _db = db;
        _freeSpaceResolver = freeSpaceResolver;
    }

    /// <summary>
    /// 격이 루트가 등록된 스캔 루트(하위 포함) 내부면 거부한다 — 격이 파일 재유입 방지.
    /// GA-004: 목적지·스캔 루트 모두 junction 등을 해석한 실제 경로로 비교하며,
    /// 목적지가 외부처럼 보여도 실제 스캔 루트 내부면 거부한다. 해석 불가 reparse는 보수적 거부.
    /// </summary>
    public void RequireDestOutsideScanRoots(string destRoot)
    {
        // 실제 목적지 기준 검사 — 해석 불가 reparse는 보수적으로 거부(fail closed)
        var realDest = Normalize(ResolveDestRealPath(destRoot));
        // 루트 경로: 실경로 해석을 시도하고, 실패하면 기록 경로로 폴백(루트 소실은 실행 단계에서 처리)
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT path FROM roots;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var recorded = r.GetString(0);
            var root = Normalize(ExactHasher.GetRealPath(recorded) ?? Path.GetFullPath(recorded));
            if (realDest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "격이 루트가 스캔 루트 내부입니다 — 격이 파일이 분석 대상에 재유입되므로 거부합니다.");
            }
        }
    }

    /// <summary>dest 여유 공간 ≥ required — 실제 볼륨 기준(GA-004). 부족하면 거부(교차 볼륨 복사 전용).</summary>
    public void RequireFreeSpace(string destRoot, long requiredBytes)
    {
        long available = _freeSpaceResolver is not null
            ? _freeSpaceResolver(destRoot)
            : new DriveInfo(Path.GetPathRoot(ExactHasher.GetRealPath(destRoot)
                ?? throw new InvalidOperationException(
                    $"reparse point 실제 경로 판별 실패 — 보수적으로 거부합니다(fail closed, GA-004): {destRoot}"))!).AvailableFreeSpace;
        if (available < requiredBytes)
        {
            throw new InvalidOperationException($"목적지 여유 공간 부족 — 필요 {requiredBytes}B, 가용 {available}B.");
        }
    }

    /// <summary>
    /// GA-004 - 목적지 실제 경로 해석. 검증 시점에 디렉터리가 아직 생성 전일 수 있으므로
    /// 존재하는 가장 깊은 조상의 실경로에 나머지 세그먼트를 결합한다.
    /// 존재하는 구성요소가 reparse point인데 해석에 실패하면 보수적으로 거부한다(fail closed).
    /// </summary>
    private static string ResolveDestRealPath(string path)
    {
        var real = ExactHasher.GetRealPath(path);
        if (real is not null)
        {
            return real;
        }

        // 해석 실패 - 경로 구성요소 중 존재하는 reparse point가 있으면 보수적 거부
        var probe = Path.GetFullPath(path);
        while (probe is not null)
        {
            var di = new DirectoryInfo(probe);
            if (di.Exists)
            {
                if (di.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new InvalidOperationException(
                        $"reparse point 실제 경로 판별 실패 - 보수적으로 거부합니다(fail closed, GA-004): {path}");
                }
                break;
            }
            probe = Path.GetDirectoryName(probe);
        }

        // 미생성 일반 경로 - 조상 실경로 + 잔여 세그먼트
        var anchor = Path.GetFullPath(path);
        var suffix = new List<string>();
        while (true)
        {
            var parent = Path.GetDirectoryName(anchor) ?? throw new InvalidOperationException(
                $"목적지 실제 경로 판별 실패 - 보수적으로 거부합니다(fail closed, GA-004): {path}");
            suffix.Add(Path.GetFileName(anchor));
            anchor = parent;
            real = ExactHasher.GetRealPath(anchor);
            if (real is not null)
            {
                foreach (var seg in ((IEnumerable<string>)suffix).Reverse())
                {
                    real = Path.Combine(real, seg);
                }
                return real;
            }
        }
    }
    private static string Normalize(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
}

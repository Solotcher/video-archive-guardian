using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

/// <summary>
/// AUD-003 공용 검증 게이트 — SafeExecutor·CrossVolumeCopier가 동일하게 사용한다.
/// DB가 실행의 유일한 진실 원천이며, 외부 전달 객체(PlanDraft·PlanItem)는 수용하지 않는다.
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

    /// <summary>실행 직전 재검증: version의 경로·file_id·sha256·protected를 DB에서 로드(fail closed).</summary>
    public ExecutionEvidence LoadEvidence(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT f.file_id, p.original_path, v.sha256, r.protected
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
        return new ExecutionEvidence(versionId, (long)r[0], r.GetString(1), sha);
    }

    /// <summary>keeper 목록(DB 기반) — 경로 포함. 소실 keeper는 실패 처리한다.</summary>
    public List<(string VersionId, string Path)> KeeperVersions(string planId)
    {
        var list = new List<(string, string)>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT pi.candidate_version, p.original_path
            FROM plan_items pi
            JOIN file_versions v ON v.version_id = pi.candidate_version
            JOIN files f ON f.file_id = v.file_id
            JOIN paths p ON p.file_id = f.file_id AND p.online = 1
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

    public sealed record ExecutionEvidence(string VersionId, long FileId, string OriginalPath, string Sha256);
}

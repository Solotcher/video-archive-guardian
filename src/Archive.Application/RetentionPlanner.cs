using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

public sealed record RetentionPolicy(int MinCopies)
{
    public static RetentionPolicy Default { get; } = new(1);

    public string PolicyHash => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes($"retention-v1:{MinCopies}")))[..24];
}

public enum PlanItemAction { Keep, QuarantineCandidate }

public sealed record PlanItem(
    string VersionId,
    long FileId,
    PlanItemAction Action,
    string ReasonCode,
    string OriginalPath,
    bool ProtectedRoot,
    bool BackupRole);

public sealed record PlanDraft(
    string PlanId,
    string PolicyHash,
    string SnapshotDigest,
    string Status,
    IReadOnlyList<PlanItem> Items);

/// <summary>
/// M13 RetentionPlanner — EXACT_BYTES 직접 증거만으로 격리 후보 계획을 만드는 드라이런 전용 planner.
/// 파일 작업은 전혀 수행하지 않으며(INV-04), protected/backup 루트는 격리 대상에서 제외한다(INV-07).
/// keeper는 그룹당 1개로 고정되어 격리 후보끼리 서로의 대체가 되지 않도록 한다(PRD §10.3.5).
/// GA-001: 그룹별 keeper 의존 관계를 plan_dependencies에 기록해 실행 시 해당 후보의 keeper만 검증한다.
/// </summary>
public sealed class RetentionPlanner
{
    private readonly Database _db;
    private readonly RetentionPolicy _policy;

    public RetentionPlanner(Database db, RetentionPolicy? policy = null)
    {
        _db = db;
        _policy = policy ?? RetentionPolicy.Default;
    }

    /// <summary>드라이런 계획을 생성하고 DB에 기록한다. 실행은 없다.</summary>
    public PlanDraft CreateExactDryRunPlan(CancellationToken ct = default)
    {
        var (items, dependencies) = BuildItems(ct);
        var digest = RecomputeDigest(items.Select(i => (i.VersionId, i.Action.ToString(), i.ReasonCode)));
        var planId = "plan-" + Guid.NewGuid().ToString("N")[..12];

        Persist(planId, digest, items, dependencies);
        return new PlanDraft(planId, _policy.PolicyHash, digest, "DRY_RUN", items);
    }

    /// <summary>
    /// AUD-003 — canonical digest 재계산: 항목(versionId|ACTION|reason)을 순정렬 직렬화한 SHA-256.
    /// action은 DB 저장 형식과 동일하게 대문자로 정규화한다(생성 시 PascalCase와 무관하게 일치).
    /// 실행 직전에 이 값으로 plans.snapshot_digest를 대조해 계획 목록 조작을 감지한다.
    /// </summary>
    public static string RecomputeDigest(IEnumerable<(string VersionId, string Action, string ReasonCode)> items)
    {
        var canonical = string.Join(";", items
            .OrderBy(i => i.VersionId, StringComparer.Ordinal)
            .Select(i => $"{i.VersionId}|{i.Action.ToUpperInvariant()}|{i.ReasonCode}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    /// <summary>AUD-003 — DB에 기록된 계획 항목을 digest 재계산용으로 로드. 계획이 없으면 null.</summary>
    public List<(string VersionId, string Action, string ReasonCode)>? LoadPlanItemsForDigest(string planId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT candidate_version, action, reason_code FROM plan_items
            WHERE plan_id = $p ORDER BY candidate_version;
            """;
        cmd.Parameters.AddWithValue("$p", planId);
        using var r = cmd.ExecuteReader();
        var list = new List<(string, string, string)>();
        while (r.Read())
        {
            list.Add((r.GetString(0), r.GetString(1), r.GetString(2)));
        }
        return list.Count > 0 ? list : null;
    }

    // ---- 계획 생성 ----

    private (List<PlanItem> Items, List<(string Candidate, string Keeper)> Dependencies) BuildItems(CancellationToken ct)
    {
        var items = new List<PlanItem>();
        var dependencies = new List<(string Candidate, string Keeper)>();
        foreach (var group in ExactGroups())
        {
            ct.ThrowIfCancellationRequested();
            var members = group
                .Select(GetMember)
                .Where(m => m is not null)
                .Select(m => m!)
                .ToList();

            // 게이트 1: 최신 버전만 통과 (PRD §10.3.1)
            members = members.Where(m => m.IsCurrent).ToList();
            if (members.Count == 0)
            {
                continue;
            }

            // 게이트 2: 보호·백업 역할 분리 (INV-07)
            var backup = members.Where(m => m.BackupRole).ToList();
            var protectedMembers = members.Where(m => m.ProtectedRoot).ToList();
            var ordinary = members
                .Where(m => !m.ProtectedRoot && !m.BackupRole)
                .OrderBy(m => m.OriginalPath, StringComparer.Ordinal) // 안정적 결정
                .ToList();

            // keeper 선택: backup 강제 → protected → ordinary 첫 항목 (그룹당 1개 — §10.3.5)
            var keeper =
                backup.FirstOrDefault()
                ?? protectedMembers.FirstOrDefault()
                ?? ordinary.FirstOrDefault();

            // 게이트(AUD-002): **격이 계획 전체 적용 후 남는 독립 복제 수 ≥ MinCopies**.
            // 격이 가능 수 = members.Count − MinCopies (keeper + 남는 복제 MinCopies−1이 보존됨 — INV-07).
            var quarantineLimit = members.Count - _policy.MinCopies;
            if (keeper is null || quarantineLimit <= 0)
            {
                items.AddRange(members.Select(m => Item(m, PlanItemAction.Keep, "BACKUP_POLICY")));
                continue;
            }

            var quarantined = 0;
            foreach (var m in members)
            {
                if (m == keeper)
                {
                    items.Add(Item(m, PlanItemAction.Keep, m.ProtectedRoot || m.BackupRole ? "PROTECTED" : "KEEPER"));
                }
                else if (m.ProtectedRoot || m.BackupRole)
                {
                    items.Add(Item(m, PlanItemAction.Keep, "PROTECTED")); // 보호 파일은 격이 불가
                }
                else if (quarantined < quarantineLimit)
                {
                    quarantined++;
                    dependencies.Add((m.VersionId, keeper.VersionId)); // GA-001 — 그룹별 직접 keeper 의존
                    items.Add(Item(m, PlanItemAction.QuarantineCandidate, "EXACT_MATCH")); // E5 직접 증거만
                }
                else
                {
                    items.Add(Item(m, PlanItemAction.Keep, "BACKUP_POLICY")); // 최소 복제 보존 — 격이 초과분
                }
            }
        }
        return (items.OrderBy(i => i.OriginalPath, StringComparer.Ordinal).ToList(), dependencies);
    }

    private static PlanItem Item(PlanMember m, PlanItemAction action, string reason) =>
        new(m.VersionId, m.FileId, action, reason, m.OriginalPath, m.ProtectedRoot, m.BackupRole);

    /// <summary>GA-003 — 버전의 sha256 캐시 조회(계획 기록용).</summary>
    private string? GetShaOf(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT sha256 FROM file_versions WHERE version_id = $id AND sha256 IS NOT NULL;";
        cmd.Parameters.AddWithValue("$id", versionId);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>
    /// GA-001 — 계획 저장 시 격이 후보별 keeper 의존 관계(dependencies)를 plan_dependencies에 기록한다.
    /// reserve_state에 MinCopies·보존 예약 정보를 함께 기록해 실행 직전 재확인에 사용한다.
    /// </summary>
    private void Persist(string planId, string digest, List<PlanItem> items,
        List<(string Candidate, string Keeper)> dependencies)
    {
        using var tx = _db.Connection.BeginTransaction();
        var itemIds = new Dictionary<string, long>();
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO plans(plan_id, policy_hash, snapshot_digest, status, created_at_utc)
                VALUES ($id, $ph, $dg, 'DRY_RUN', $t);
                """;
            cmd.Parameters.AddWithValue("$id", planId);
            cmd.Parameters.AddWithValue("$ph", _policy.PolicyHash);
            cmd.Parameters.AddWithValue("$dg", digest);
            cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("o"));
            cmd.ExecuteNonQuery();
        }

        foreach (var item in items)
        {
            using var cmd = _db.Connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO plan_items(plan_id, candidate_version, action, reason_code, state,
                    expected_path, expected_id, expected_hash, protected_root, backup_role)
                VALUES ($p, $v, $a, $rc, 'PROPOSED', $ep, $ei, $eh, $pr, $br);
                """;
            cmd.Parameters.AddWithValue("$p", planId);
            cmd.Parameters.AddWithValue("$v", item.VersionId);
            cmd.Parameters.AddWithValue("$a", item.Action.ToString().ToUpperInvariant());
            cmd.Parameters.AddWithValue("$rc", item.ReasonCode);
            cmd.Parameters.AddWithValue("$ep", item.OriginalPath);
            cmd.Parameters.AddWithValue("$ei", item.FileId);
            var sha = GetShaOf(item.VersionId);
            cmd.Parameters.AddWithValue("$eh", (object?)sha ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$pr", item.ProtectedRoot ? 1 : 0); // RGA-005 — 계획 시점 보호·백업 정책 기록
            cmd.Parameters.AddWithValue("$br", item.BackupRole ? 1 : 0);
            cmd.ExecuteNonQuery();

            using var last = _db.Connection.CreateCommand();
            last.Transaction = tx;
            last.CommandText = "SELECT last_insert_rowid();";
            itemIds[item.VersionId] = (long)(last.ExecuteScalar() ?? 0L);
        }

        foreach (var (candidate, keeper) in dependencies)
        {
            using var dep = _db.Connection.CreateCommand();
            dep.Transaction = tx;
            dep.CommandText = """
                INSERT INTO plan_dependencies(item_id, keeper_version, reserve_state)
                VALUES ($item, $kv, $rs);
                """;
            dep.Parameters.AddWithValue("$item", itemIds[candidate]);
            dep.Parameters.AddWithValue("$kv", keeper);
            dep.Parameters.AddWithValue("$rs", $"MINCOPIES={_policy.MinCopies};KEEPRESERVE={Math.Max(0, _policy.MinCopies - 1)}");
            dep.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>EXACT_BYTES edge로 연결된 동치 그룹 (직접 검증 에지만 사용 — INV-03).</summary>
    private List<List<string>> ExactGroups()
    {
        var adjacency = new Dictionary<string, List<string>>();
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "SELECT version_a, version_b FROM candidate_edges WHERE state = 'EXACT_BYTES';";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var a = r.GetString(0);
                var b = r.GetString(1);
                if (!adjacency.TryGetValue(a, out var la)) adjacency[a] = la = [];
                if (!adjacency.TryGetValue(b, out var lb)) adjacency[b] = lb = [];
                la.Add(b);
                lb.Add(a);
            }
        }

        var groups = new List<List<string>>();
        var visited = new HashSet<string>();
        foreach (var start in adjacency.Keys)
        {
            if (visited.Contains(start))
            {
                continue;
            }
            var component = new List<string>();
            var queue = new Queue<string>();
            queue.Enqueue(start);
            visited.Add(start);
            while (queue.Count > 0)
            {
                var node = queue.Dequeue();
                component.Add(node);
                foreach (var next in adjacency[node])
                {
                    if (visited.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }
            groups.Add(component);
        }
        return groups;
    }

    private PlanMember? GetMember(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT f.file_id, f.current_version, r.protected, r.backup_policy, p.original_path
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
            return null;
        }
        var fileId = (long)r[0];
        var currentVersion = r[1] as string;
        var protectedRoot = r[2] is long p && p != 0;
        var backupPolicy = r[3] as string;
        var originalPath = r.GetString(4);
        return new PlanMember(
            versionId, fileId, protectedRoot, backupPolicy == "backup", originalPath,
            IsCurrent: currentVersion == versionId);
    }

    private sealed record PlanMember(
        string VersionId, long FileId, bool ProtectedRoot, bool BackupRole,
        string OriginalPath, bool IsCurrent);
}

/// <summary>드라이런 JSON 보고서 생성 (PRD T021 — JSON report, M16 exit codes 대비).</summary>
public static class DryRunReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // 한글 가독성
    };

    public static string ToJson(PlanDraft draft) => JsonSerializer.Serialize(new
    {
        plan_id = draft.PlanId,
        status = draft.Status,
        policy_hash = draft.PolicyHash,
        snapshot_digest = draft.SnapshotDigest,
        disclaimer = "드라이런 계획 — 파일 작업이 수행되지 않았습니다. 격리는 별도 사용자 승인이 필요합니다(INV-04).",
        items = draft.Items.Select(i => new
        {
            version_id = i.VersionId,
            action = i.Action.ToString().ToUpperInvariant(),
            reason_code = i.ReasonCode,
            path = i.OriginalPath,
            protected_root = i.ProtectedRoot,
            backup_role = i.BackupRole,
        }),
    }, Options);
}

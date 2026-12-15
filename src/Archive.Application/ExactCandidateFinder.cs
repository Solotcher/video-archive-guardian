using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

public sealed record ExactFindResult(
    int SizeGroupsExamined,
    int PartialHashComputed,
    int FullHashComputed,
    int CachedHashesUsed,
    int ExactPairsFound);

/// <summary>
/// PRD §6 L2 — 동일 크기 그룹 → 부분 해시 bucketing → SHA-256 전체 검증으로 EXACT_BYTES 후보를 확정한다.
/// - 부분 해시는 "다름" 확정용(증명 아님), 전체 SHA-256 동일만이 EXACT_BYTES 근거다.
/// - sha256 캐시: file_versions.sha256이 있으면 재계산하지 않는다(증분).
/// - 전체 pairwise 금지 원칙 유지: 비교는 동일 크기 그룹 내 bucket에 한정된다 (PRD §7.3).
/// </summary>
public sealed class ExactCandidateFinder
{
    private readonly Database _db;
    private readonly PartialHashSpec _spec;

    public ExactCandidateFinder(Database db, PartialHashSpec? spec = null)
    {
        _db = db;
        _spec = spec ?? PartialHashSpec.Default;
    }

    public ExactFindResult FindCandidates(CancellationToken ct = default)
    {
        MarkStaleEdges(); // AUD-005: 현재 버전이 아닌 버전을 참조하는 edge를 무효화한다(INV-05)
        int groupsExamined = 0, partialComputed = 0, fullComputed = 0, cachedUsed = 0, pairsFound = 0;
        var paramsHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{_spec.HeadBytes}:{_spec.MiddleBytes}:{_spec.TailBytes}")))[..16];

        foreach (var group in SizeGroups())
        {
            if (group.Count < 2)
            {
                continue;
            }
            groupsExamined++;

            // 부분 해시 bucketing
            var buckets = new Dictionary<string, List<string>>();
            foreach (var versionId in group)
            {
                var partial = GetCachedPartial(versionId, paramsHash);
                if (partial is null)
                {
                    var versionPath = PathOf(versionId);
                    if (versionPath is null)
                    {
                        continue; // 경로 없음(삭제됨) — 후보 생성 불가, 고유로 표시 금지(PRD §7.3)
                    }
                    var computed = ExactHasher.ComputePartial(versionPath, _spec, ct);
                    partial = computed.Hex;
                    SavePartial(versionId, paramsHash, computed.Hex);
                    partialComputed++;
                }
                if (!buckets.TryGetValue(partial, out var list))
                {
                    buckets[partial] = list = [];
                }
                list.Add(versionId);
            }

            // bucket 내에서만 전체 해시 비교
            foreach (var bucket in buckets.Values)
            {
                if (bucket.Count < 2)
                {
                    continue;
                }
                var hashes = new Dictionary<string, string>();
                foreach (var versionId in bucket)
                {
                    var full = GetCachedFull(versionId);
                    if (full is null)
                    {
                        var versionPath = PathOf(versionId);
                        if (versionPath is null)
                        {
                            continue;
                        }
                        full = ExactHasher.ComputeFull(versionPath, ct).Hex;
                        SaveFull(versionId, full);
                        fullComputed++;
                    }
                    else
                    {
                        cachedUsed++;
                    }
                    hashes[versionId] = full;
                }

                foreach (var sameGroup in hashes.GroupBy(kv => kv.Value).Where(g => g.Count() > 1))
                {
                    var versions = sameGroup
                        .Select(kv => kv.Key)
                        .OrderBy(v => v, StringComparer.Ordinal)
                        .ToList();
                    for (int i = 0; i < versions.Count - 1; i++)
                    {
                        UpsertExactEdge(versions[i], versions[i + 1]);
                        pairsFound++;
                    }
                }
            }
        }

        return new ExactFindResult(groupsExamined, partialComputed, fullComputed, cachedUsed, pairsFound);
    }

    // ---- 저장 계층 ----

    /// <summary>AUD-005 — current_version이 아닌 버전을 참조하는 후보 edge를 STALE로 무효화한다.</summary>
    private void MarkStaleEdges()
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            UPDATE candidate_edges SET state = 'STALE'
            WHERE state != 'STALE' AND (
                version_a IN (SELECT v.version_id FROM file_versions v
                              JOIN files f ON f.file_id = v.file_id
                              WHERE f.current_version IS NULL OR f.current_version != v.version_id)
             OR version_b IN (SELECT v.version_id FROM file_versions v
                              JOIN files f ON f.file_id = v.file_id
                              WHERE f.current_version IS NULL OR f.current_version != v.version_id));
            """;
        cmd.ExecuteNonQuery();
    }

    private List<List<string>> SizeGroups() // AUD-005: 검증된 현재 버전만 후보 대상 (과거 버전 제외)
    {
        var groups = new Dictionary<long, List<string>>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT v.version_id, v.size_bytes FROM file_versions v
            JOIN files f ON f.file_id = v.file_id
            WHERE f.current_version = v.version_id
            ORDER BY v.size_bytes, v.version_id;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var version = r.GetString(0);
            var size = (long)r[1];
            if (!groups.TryGetValue(size, out var list))
            {
                groups[size] = list = [];
            }
            list.Add(version);
        }
        return [.. groups.Values];
    }

    private string? PathOf(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT p.original_path FROM paths p
            JOIN files f ON f.file_id = p.file_id
            JOIN file_versions v ON v.file_id = f.file_id
            WHERE v.version_id = $id AND p.online = 1
            ORDER BY p.path_id LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        return cmd.ExecuteScalar() as string;
    }

    private string? GetCachedPartial(string versionId, string paramsHash)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT blob_ref FROM fingerprints
            WHERE version_id = $id AND modality = 'sha256-partial' AND algorithm = 'sha256-part-v1' AND params_hash = $p;
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        cmd.Parameters.AddWithValue("$p", paramsHash);
        return cmd.ExecuteScalar() as string;
    }

    private void SavePartial(string versionId, string paramsHash, string hex)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO fingerprints(version_id, modality, algorithm, algorithm_version, params_hash, chunk_no, blob_ref)
            VALUES ($id, 'sha256-partial', 'sha256-part-v1', '1', $p, 0, $hex);
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        cmd.Parameters.AddWithValue("$p", paramsHash);
        cmd.Parameters.AddWithValue("$hex", hex);
        cmd.ExecuteNonQuery();
    }

    private string? GetCachedFull(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT sha256 FROM file_versions WHERE version_id = $id AND sha256 IS NOT NULL;";
        cmd.Parameters.AddWithValue("$id", versionId);
        return cmd.ExecuteScalar() as string;
    }

    private void SaveFull(string versionId, string hex)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE file_versions SET sha256 = $h WHERE version_id = $id;";
        cmd.Parameters.AddWithValue("$h", hex);
        cmd.Parameters.AddWithValue("$id", versionId);
        cmd.ExecuteNonQuery();
    }

    private void UpsertExactEdge(string a, string b)
    {
        var (low, high) = string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);
        using var check = _db.Connection.CreateCommand();
        check.CommandText = """
            SELECT COUNT(*) FROM candidate_edges
            WHERE version_a = $a AND version_b = $b AND state = 'EXACT_BYTES';
            """;
        check.Parameters.AddWithValue("$a", low);
        check.Parameters.AddWithValue("$b", high);
        if ((long)(check.ExecuteScalar() ?? 0L) > 0)
        {
            return;
        }
        using var insert = _db.Connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO candidate_edges(version_a, version_b, source_flags, state) VALUES ($a, $b, 'exact', 'EXACT_BYTES');
            """;
        insert.Parameters.AddWithValue("$a", low);
        insert.Parameters.AddWithValue("$b", high);
        insert.ExecuteNonQuery();
    }
}

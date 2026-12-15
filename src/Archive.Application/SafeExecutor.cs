using System.Text.Json;
using Archive.Domain;
using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

public sealed record QuarantineOutcome(
    string OpId,
    string QuarantineId,
    string Phase,
    bool Success,
    string? Error);

/// <summary>
/// M14 SafeExecutor — 승인된 격리 후보를 저널 상태 머신으로 이동한다 (same-volume, PRD §14.3).
/// - 저널(durable manifest)이 파일 작업보다 항상 앞선다: SQLite synchronous=FULL로 PREPARED가 먼저 기록된다.
/// - overwrite 금지, 실패 시 source·dest 보존(INV-06), phase는 실제 완료 단계만 기록한다.
/// - 크래시 후 판정은 Recovery.ReconcileAll이 담당한다.
/// </summary>
public sealed class SafeExecutor
{
    private readonly Database _db;

    public SafeExecutor(Database db) => _db = db;

    public QuarantineOutcome ExecuteQuarantine(PlanDraft plan, PlanItem item, string quarantineRoot, CancellationToken ct = default)
    {
        if (item.Action != PlanItemAction.QuarantineCandidate)
        {
            throw new InvalidOperationException($"격리 대상 항목이 아닙니다: {item.Action}");
        }
        Directory.CreateDirectory(quarantineRoot);

        var opId = "op-" + Guid.NewGuid().ToString("N")[..12];
        var quarantineId = "q-" + Guid.NewGuid().ToString("N")[..12];
        var destPath = Path.Combine(quarantineRoot, opId + Path.GetExtension(item.OriginalPath));
        if (File.Exists(destPath)) // UUID 경로라 사실상 불가능하나 overwrite 금지 원칙상 명시 검사
        {
            throw new InvalidOperationException($"dest 충돌(선점): {destPath}");
        }

        // expected 해시 — sha256 캐시가 없으면 지금 계산해 저널에 고정한다 (manifest의 checksum)
        var expectedHash = GetCachedSha256(item.VersionId)
            ?? ExactHasher.ComputeFull(item.OriginalPath, ct).Hex;

        // ---- PREPARED: 저널이 파일 작업보다 앞선다 (PRD §14.3) ----
        using (var tx = _db.Connection.BeginTransaction())
        {
            using (var op = _db.Connection.CreateCommand())
            {
                op.Transaction = tx;
                op.CommandText = """
                    INSERT INTO operations(op_id, source_path, dest_path, expected_id, expected_hash, expected_size, phase)
                    VALUES ($op, $src, $dst, $fid, $hash, $size, 'PREPARED');
                    """;
                op.Parameters.AddWithValue("$op", opId);
                op.Parameters.AddWithValue("$src", item.OriginalPath);
                op.Parameters.AddWithValue("$dst", destPath);
                op.Parameters.AddWithValue("$fid", item.FileId);
                op.Parameters.AddWithValue("$hash", expectedHash);
                op.Parameters.AddWithValue("$size", new FileInfo(item.OriginalPath).Length);
                op.ExecuteNonQuery();
            }
            using (var q = _db.Connection.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = """
                    INSERT INTO quarantine(quarantine_id, op_id, manifest, source_path, dest_path, sha256, state)
                    VALUES ($q, $op, $m, $src, $dst, $h, 'PENDING');
                    """;
                q.Parameters.AddWithValue("$q", quarantineId);
                q.Parameters.AddWithValue("$op", opId);
                q.Parameters.AddWithValue("$m", JsonSerializer.Serialize(new
                {
                    plan_id = plan.PlanId,
                    plan_digest = plan.SnapshotDigest,
                    version_id = item.VersionId,
                    reason_code = item.ReasonCode,
                    created_utc = DateTimeOffset.UtcNow.ToString("o"),
                }));
                q.Parameters.AddWithValue("$src", item.OriginalPath);
                q.Parameters.AddWithValue("$dst", destPath);
                q.Parameters.AddWithValue("$h", expectedHash);
                q.ExecuteNonQuery();
            }
            tx.Commit();
        }

        var outcome = RunPhases(opId, quarantineId, item.OriginalPath, destPath, expectedHash, plan, ct);
        return new QuarantineOutcome(opId, quarantineId, outcome.Phase, outcome.Success, outcome.Error);
    }

    private (string Phase, bool Success, string? Error) RunPhases(
        string opId, string quarantineId, string sourcePath, string destPath, string expectedHash, PlanDraft plan, CancellationToken ct)
    {
        try
        {
            // VERIFIED_SOURCE_KEEPERS — source 재검증 + keeper lock (PRD §14.2 처리 직전 재확인)
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(sourcePath))
            {
                throw new FileNotFoundException("source 소실", sourcePath);
            }
            var sourceHash = ExactHasher.ComputeFull(sourcePath, ct);
            if (sourceHash.Hex != expectedHash)
            {
                throw new InvalidDataException("source 해시 불일치 — 변경된 파일은 격리하지 않는다");
            }
            foreach (var keeper in plan.Items.Where(i => i.Action == PlanItemAction.Keep))
            {
                if (!File.Exists(keeper.OriginalPath))
                {
                    throw new FileNotFoundException($"keeper 소실(keeper lock): {keeper.OriginalPath}");
                }
            }
            SetPhase(opId, "VERIFIED_SOURCE_KEEPERS");

            // RENAME_INTENT → RENAMED (no replace, same volume)
            SetPhase(opId, "RENAME_INTENT");
            File.Move(sourcePath, destPath, overwrite: false);
            SetPhase(opId, "RENAMED");

            // VERIFIED_DEST
            ct.ThrowIfCancellationRequested();
            var destHash = ExactHasher.ComputeFull(destPath, ct);
            if (destHash.Hex != expectedHash)
            {
                throw new InvalidDataException("dest 해시 불일치 — 이동 검증 실패");
            }
            SetPhase(opId, "VERIFIED_DEST");

            // COMMITTED
            SetPhase(opId, "COMMITTED");
            SetQuarantineState(quarantineId, "COMMITTED");
            return ("COMMITTED", true, null);
        }
        catch (Exception e)
        {
            // INV-06: 실패는 보존 우선 — 파일을 임의로 되돌리거나 삭제하지 않고 Recovery가 판정한다.
            SetQuarantineState(quarantineId, "FAILED", e.Message);
            return (GetPhase(opId), false, e.Message);
        }
    }

    public string GetPhase(string opId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT phase FROM operations WHERE op_id = $id;";
        cmd.Parameters.AddWithValue("$id", opId);
        return cmd.ExecuteScalar() as string ?? "UNKNOWN";
    }

    private void SetPhase(string opId, string phase)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE operations SET phase = $p WHERE op_id = $id;";
        cmd.Parameters.AddWithValue("$p", phase);
        cmd.Parameters.AddWithValue("$id", opId);
        cmd.ExecuteNonQuery();
    }

    private void SetQuarantineState(string quarantineId, string state, string? error = null)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE quarantine SET state = $s WHERE quarantine_id = $id;";
        cmd.Parameters.AddWithValue("$s", state);
        cmd.Parameters.AddWithValue("$id", quarantineId);
        cmd.ExecuteNonQuery();
        if (error is not null)
        {
            using var ev = _db.Connection.CreateCommand();
            ev.CommandText = "UPDATE operations SET error = $e WHERE op_id = (SELECT op_id FROM quarantine WHERE quarantine_id = $id);";
            ev.Parameters.AddWithValue("$e", error);
            ev.Parameters.AddWithValue("$id", quarantineId);
            ev.ExecuteNonQuery();
        }
    }

    private string? GetCachedSha256(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT sha256 FROM file_versions WHERE version_id = $id AND sha256 IS NOT NULL;";
        cmd.Parameters.AddWithValue("$id", versionId);
        return cmd.ExecuteScalar() as string;
    }
}

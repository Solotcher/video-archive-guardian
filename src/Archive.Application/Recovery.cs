using Archive.Domain;
using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

public enum ReconcileVerdict
{
    Committed,          // dest만 존재 + 저널 대조 일치 → 이동 완료 확정
    RetryableRename,    // source만 존재 → rename 미수행, 재시도 가능 상태
    RecoveryRequired,   // 양쪽 존재 / 양쪽 없음 / 해시 불일치 → 실패 closed (INV-06)
}

public sealed record ReconcileResult(string OpId, ReconcileVerdict Verdict, string Phase, string SourcePath, string DestPath);

/// <summary>
/// M15 Recovery — 저널과 실제 파일 위치를 대조해 장애 후 상태를 판정한다 (PRD §14.3 재시작 규칙, AUD-009).
/// - source+dest 둘 다 → 둘 다 보존하고 RECOVERY_REQUIRED (자동 재삭제 금지, INV-06)
/// - dest만 + 해시 일치 → 이동 완료 확정(COMMITTED)
/// - source만 → rename이 안 된 것 — RENAME_INTENT로 정규화(재시도 가능)
/// - 어느 쪽이든 해시 불일치 또는 둘 다 없음 → RECOVERY_REQUIRED (fail closed)
/// - Restore는 **사전 저널(RESTORE_PREPARED)이 이동에 선행**하며, 멱등 재개를 지원한다.
/// </summary>
public sealed class Recovery
{
    private readonly Database _db;

    public Recovery(Database db) => _db = db;

    /// <summary>
    /// AUD-009 — 복구에도 사전 저널을 기록한다: operations에 'rop-' op(phase=RESTORE_PREPARED)를
    /// 먼저 기록하고 이동 후 원본 격이 저널 phase를 RESTORED로 갱신한다. 멱등 재개 지원.
    /// </summary>
    private void InsertRestoreJournal(string restoreOpId, string originalOpId, string sourcePath, string destPath, string expectedHash)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO operations(op_id, source_path, dest_path, expected_hash, phase)
            VALUES ($op, $src, $dst, $h, 'RESTORE_PREPARED');
            """;
        cmd.Parameters.AddWithValue("$op", restoreOpId);
        cmd.Parameters.AddWithValue("$src", sourcePath); // 복구 원천(격이 위치)
        cmd.Parameters.AddWithValue("$dst", destPath);   // 복구 목적지(원래 경로)
        cmd.Parameters.AddWithValue("$h", expectedHash);
        cmd.ExecuteNonQuery();
    }

    public List<ReconcileResult> ReconcileAll(CancellationToken ct = default)
    {
        var results = new List<ReconcileResult>();
        foreach (var op in PendingOperations())
        {
            ct.ThrowIfCancellationRequested();
            results.Add(Reconcile(op));
        }
        return results;
    }

    private ReconcileResult Reconcile(PendingOp op)
    {
        var sourceExists = File.Exists(op.SourcePath);
        var destExists = File.Exists(op.DestPath);
        ReconcileVerdict verdict;

        if (op.IsCrossVolumeCopy)
        {
            // cross-volume 복사는 source 유지가 정상(MVP) — dest 존재·해시가 판정 기준 (PRD §14.3)
            if (destExists)
            {
                var destHash = TryHash(op.DestPath);
                if (destHash == op.ExpectedHash)
                {
                    SetPhase(op.OpId, "COMMITTED");
                    SetQuarantineState(op.OpId, "COMMITTED");
                    verdict = ReconcileVerdict.Committed;
                }
                else
                {
                    verdict = SetRecovery(op, reason: "dest 해시 불일치");
                }
            }
            else
            {
                verdict = SetRecovery(op, reason: "source와 dest가 모두 없음", critical: true);
            }
            return new ReconcileResult(op.OpId, verdict, GetPhase(op.OpId), op.SourcePath, op.DestPath);
        }

        if (sourceExists && destExists)
        {
            verdict = SetRecovery(op, reason: "source와 dest가 동시에 존재 — 둘 다 보존(INV-06)");
        }
        else if (destExists && !sourceExists)
        {
            var destHash = TryHash(op.DestPath);
            if (destHash == op.ExpectedHash)
            {
                SetPhase(op.OpId, "COMMITTED");
                SetQuarantineState(op.OpId, "COMMITTED");
                verdict = ReconcileVerdict.Committed;
            }
            else
            {
                verdict = SetRecovery(op, reason: "dest 해시 불일치");
            }
        }
        else if (sourceExists)
        {
            // rename이 수행되지 않음 — 재시도 가능 상태로 정규화. RENAMED 이후 phase에서 source만
            // 존재하는 것은 신원 불일치(모순)이므로 recovery로 간다.
            verdict = op.Phase is "RENAMED" or "VERIFIED_DEST"
                ? SetRecovery(op, reason: "RENAMED 이후 source 재출현 — 신원 불일치")
                : NormalizeRetryable(op);
        }
        else
        {
            verdict = SetRecovery(op, reason: "source와 dest가 모두 없음 — 원본 손실 의심(critical)", critical: true);
        }

        return new ReconcileResult(op.OpId, verdict, GetPhase(op.OpId), op.SourcePath, op.DestPath);
    }

    /// <summary>INV-06: 복구 요구 상태는 보존 우선 — 파일을 임의로 조작하지 않는다.</summary>
    private ReconcileVerdict SetRecovery(PendingOp op, string reason, bool critical = false)
    {
        SetPhase(op.OpId, "RECOVERY_REQUIRED");
        SetQuarantineState(op.OpId, critical ? "CRITICAL" : "RECOVERY_REQUIRED", reason);
        return ReconcileVerdict.RecoveryRequired;
    }

    private ReconcileVerdict NormalizeRetryable(PendingOp op)
    {
        SetPhase(op.OpId, "RENAME_INTENT");
        SetQuarantineState(op.OpId, "PENDING");
        return ReconcileVerdict.RetryableRename;
    }

    /// <summary>
    /// 격이된 파일을 원래 경로로 복구한다 (PRD §14.4 — AUD-009: 사전 저널·해시 재검증·멱등 재개).
    /// overwrite 금지, 충돌 시 다른 이름.
    /// </summary>
    public string Restore(string quarantineId)
    {
        var record = GetQuarantine(quarantineId)
            ?? throw new InvalidOperationException($"알 수 없는 quarantine_id: {quarantineId}");
        var (sourcePath, destPath, expectedHash, state, originalOpId) = record;

        // AUD-009 — 멱등 재개: 이미 복구 완료 상태면 현재 위치를 검증해 반환한다(오류 아님).
        if (state == "RESTORED")
        {
            var restored = GetRestoredPath(quarantineId);
            if (restored is not null && File.Exists(restored))
            {
                return restored;
            }
            throw new InvalidOperationException(
                $"복구 완료 기록이 있으나 파일이 소실되었습니다: {restored ?? "(기록 없음)"} — fail closed");
        }
        if (state != "COMMITTED")
        {
            throw new InvalidOperationException($"복구 가능 상태가 아님: {state}");
        }

        // AUD-009 — 복구 사전 저널 기록 (파일 이동에 선행)
        var restoreOpId = "rop-" + Guid.NewGuid().ToString("N")[..12];
        InsertRestoreJournal(restoreOpId, originalOpId, destPath, sourcePath, expectedHash);

        if (!File.Exists(destPath))
        {
            throw new FileNotFoundException("격이 파일(dest) 소실", destPath);
        }
        var destHash = ExactHasher.ComputeFull(destPath).Hex;
        if (destHash != expectedHash)
        {
            throw new InvalidDataException("복구 전 해시 불일치 — fail closed");
        }
        SetPhase(restoreOpId, "RESTORE_VERIFY");

        string target = sourcePath;
        if (File.Exists(sourcePath))
        {
            // 원래 경로 점유 — overwrite 금지, 같은 디렉토리에 다른 이름으로 복구
            var dir = Path.GetDirectoryName(sourcePath) ?? ".";
            var name = Path.GetFileNameWithoutExtension(sourcePath);
            var ext = Path.GetExtension(sourcePath);
            do
            {
                target = Path.Combine(dir, $"{name}-restored-{Guid.NewGuid().ToString("N")[..8]}{ext}");
            }
            while (File.Exists(target));
        }
        else
        {
            var dir = Path.GetDirectoryName(sourcePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }

        File.Move(destPath, target, overwrite: false);

        // 이동 후 원본 격이 저널 phase를 RESTORED로 갱신 — COMMITTED↔상태 갱신 사이 크래시는
        // restore op(RESTORE_PREPARED/DONE)와 quarantine.state로 재개 판정된다.
        SetOriginalPhase(originalOpId, "RESTORED");
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE quarantine SET state = 'RESTORED', restored_path = $rp WHERE quarantine_id = $id;";
        cmd.Parameters.AddWithValue("$rp", target);
        cmd.Parameters.AddWithValue("$id", quarantineId);
        cmd.ExecuteNonQuery();
        SetPhase(restoreOpId, "RESTORED");
        return target;
    }

    // ---- 저널·DB 헬퍼 ----

    private sealed record PendingOp(string OpId, string SourcePath, string DestPath, string ExpectedHash, string Phase, bool IsCrossVolumeCopy);

    private List<PendingOp> PendingOperations()
    {
        var list = new List<PendingOp>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT o.op_id, o.source_path, o.dest_path, o.expected_hash, o.phase, COALESCE(q.manifest, '')
            FROM operations o
            LEFT JOIN quarantine q ON q.op_id = o.op_id
            WHERE o.phase != 'COMMITTED'
            ORDER BY o.rowid;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var manifest = r.IsDBNull(5) ? "" : r.GetString(5);
            list.Add(new PendingOp(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                IsCrossVolumeCopy: manifest.Contains("cross-volume-copy", StringComparison.Ordinal)));
        }
        return list;
    }

    private (string SourcePath, string DestPath, string ExpectedHash, string State, string OpId)? GetQuarantine(string quarantineId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT o.source_path, o.dest_path, o.expected_hash, q.state, o.op_id
            FROM quarantine q JOIN operations o ON o.op_id = q.op_id
            WHERE q.quarantine_id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", quarantineId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
        {
            return null;
        }
        return (r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4));
    }

    private string? GetRestoredPath(string quarantineId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT restored_path FROM quarantine WHERE quarantine_id = $id;";
        cmd.Parameters.AddWithValue("$id", quarantineId);
        return cmd.ExecuteScalar() as string;
    }

    private string? TryHash(string path)
    {
        try
        {
            return ExactHasher.ComputeFull(path).Hex;
        }
        catch
        {
            return null;
        }
    }

    private string GetPhase(string opId)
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

    private void SetQuarantineState(string opId, string state, string? error = null)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE quarantine SET state = $s WHERE op_id = $id;";
        cmd.Parameters.AddWithValue("$s", state);
        cmd.Parameters.AddWithValue("$id", opId);
        cmd.ExecuteNonQuery();
        if (error is not null)
        {
            using var ev = _db.Connection.CreateCommand();
            ev.CommandText = "UPDATE operations SET error = $e WHERE op_id = $id;";
            ev.Parameters.AddWithValue("$e", error);
            ev.Parameters.AddWithValue("$id", opId);
            ev.ExecuteNonQuery();
        }
    }

    private void SetOriginalPhase(string originalOpId, string phase)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE operations SET phase = $p WHERE op_id = $id;";
        cmd.Parameters.AddWithValue("$p", phase);
        cmd.Parameters.AddWithValue("$id", originalOpId);
        cmd.ExecuteNonQuery();
    }
}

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
    private readonly Func<string, ulong?>? _volumeResolver;

    /// <summary>P1-000/RGA-007 — volumeResolver 주입(테스트·특수 환경). null이면 실제 볼륨 판별.</summary>
    public Recovery(Database db, Func<string, ulong?>? volumeResolver = null)
    {
        _db = db;
        _volumeResolver = volumeResolver;
    }

    /// <summary>
    /// GA-008 — 복구 저널: 최종 목적지 확정 후 작성하며 원본 격이 op를 related_op_id로 명시 연결하고,
    /// 복구 원천의 파일 신원(fs_file_id)을 expected_id에 기록해 재호출 검증에 사용한다.
    /// </summary>
    private void InsertRestoreJournal(string restoreOpId, string originalOpId, string sourcePath, string destPath, string expectedHash, string? fsFileId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO operations(op_id, related_op_id, source_path, dest_path, expected_id, expected_hash, phase)
            VALUES ($op, $rel, $src, $dst, $fid, $h, 'RESTORE_PREPARED');
            """;
        cmd.Parameters.AddWithValue("$op", restoreOpId);
        cmd.Parameters.AddWithValue("$rel", originalOpId);
        cmd.Parameters.AddWithValue("$src", sourcePath); // 복구 원천(격이 위치)
        cmd.Parameters.AddWithValue("$dst", destPath);   // 복구 목적지(확정된 최종 경로)
        cmd.Parameters.AddWithValue("$fid", (object?)fsFileId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$h", expectedHash);
        cmd.ExecuteNonQuery();
    }

    public List<ReconcileResult> ReconcileAll(CancellationToken ct = default)
    {
        var results = new List<ReconcileResult>();

        // GA-008 — 정상 종료된 복구 작업의 상태 불일치(COMMITTED↔quarantine)를 자동 발견·수정한다.
        FixRestoredInconsistencies();

        // GA-008 — 크래시로 중단된 복구 작업(RESTORE_PREPARED/VERIFY + RESTORING)을 재개 판정한다.
        results.AddRange(ReconcileInterruptedRestores(ct));

        foreach (var op in PendingOperations())
        {
            ct.ThrowIfCancellationRequested();
            results.Add(Reconcile(op));
        }
        return results;
    }

    /// <summary>GA-008 — 원본 op는 RESTORED인데 quarantine이 다른 상태인 불일치를 자동 수정한다.
    /// 저널 없이 예약만 남은 크래시(RESTORING, 복구 저널 부재)도 예약 해제한다.</summary>
    private void FixRestoredInconsistencies()
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            UPDATE quarantine SET state = 'RESTORED', restored_path = (
                SELECT o.dest_path FROM operations o WHERE o.related_op_id = quarantine.op_id
                ORDER BY o.rowid DESC LIMIT 1)
            WHERE state != 'RESTORED'
              AND op_id IN (SELECT op_id FROM operations WHERE phase = 'RESTORED');
            """;
        cmd.ExecuteNonQuery();

        // 예약(RESTORING)만 남고 복구 저널이 없는 크래시 — 이동이 시작되지 않았으므로 예약을 해제한다.
        using var rel = _db.Connection.CreateCommand();
        rel.CommandText = """
            UPDATE quarantine SET state = 'COMMITTED'
            WHERE state = 'RESTORING'
              AND op_id NOT IN (SELECT o.related_op_id FROM operations o
                                WHERE o.phase IN ('RESTORE_PREPARED', 'RESTORE_VERIFY')
                                AND o.related_op_id IS NOT NULL);
            """;
        rel.ExecuteNonQuery();
    }

    /// <summary>GA-008 — 크래시로 중단된 복구(예약 RESTORING + 저널 RESTORE_PREPARED/VERIFY)를 판정한다.</summary>
    private List<ReconcileResult> ReconcileInterruptedRestores(CancellationToken ct)
    {
        var results = new List<ReconcileResult>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT o.op_id, o.source_path, o.dest_path, o.expected_hash, o.phase, o.related_op_id
            FROM operations o
            JOIN quarantine q ON q.op_id = o.related_op_id
            WHERE o.phase IN ('RESTORE_PREPARED', 'RESTORE_VERIFY') AND q.state = 'RESTORING'
            ORDER BY o.rowid;
            """;
        using var r = cmd.ExecuteReader();
        var interrupted = new List<(string OpId, string QuarantineSrc, string Target, string Hash, string Phase, string OriginalOpId)>();
        while (r.Read())
        {
            interrupted.Add((r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)));
        }
        r.Close();

        foreach (var (opId, quarantineSrc, target, hash, phase, originalOpId) in interrupted)
        {
            ct.ThrowIfCancellationRequested();
            var quarantineDestExists = File.Exists(quarantineSrc);
            var targetExists = File.Exists(target);
            // partial 파일은 복사 중단의 흔적 — 최종 목적지 판정과 구분한다(GA-008 §12).
            if (targetExists && TryHash(target) == hash)
            {
                // 이동/복사는 완료, 상태 확정만 누락 → 완료로 정규화
                FinalizeRestore(opId, originalOpId, target);
                results.Add(new ReconcileResult(opId, ReconcileVerdict.Committed, "RESTORED", quarantineSrc, target));
            }
            else if (quarantineDestExists)
            {
                // 이동 전 중단 — 예약을 해제해 재복구 가능 상태로 되돌린다
                SetPhase(opId, "RESTORE_ABORTED");
                using var rel = _db.Connection.CreateCommand();
                rel.CommandText = "UPDATE quarantine SET state = 'COMMITTED' WHERE op_id = $id AND state = 'RESTORING';";
                rel.Parameters.AddWithValue("$id", originalOpId);
                rel.ExecuteNonQuery();
                results.Add(new ReconcileResult(opId, ReconcileVerdict.RetryableRename, "RESTORE_ABORTED", quarantineSrc, target));
            }
            else
            {
                SetPhase(opId, "RESTORE_FAILED");
                SetQuarantineState(originalOpId, "RECOVERY_REQUIRED", "복구 중단: 격이 원본과 대상 모두 소실");
                results.Add(new ReconcileResult(opId, ReconcileVerdict.RecoveryRequired, "RESTORE_FAILED", quarantineSrc, target));
            }
        }
        return results;
    }

    private void FinalizeRestore(string restoreOpId, string originalOpId, string target)
    {
        using var tx = _db.Connection.BeginTransaction();
        using (var op = _db.Connection.CreateCommand())
        {
            op.Transaction = tx;
            op.CommandText = "UPDATE operations SET phase = 'RESTORED' WHERE op_id IN ($orig, $rop);";
            op.Parameters.AddWithValue("$orig", originalOpId);
            op.Parameters.AddWithValue("$rop", restoreOpId);
            op.ExecuteNonQuery();
        }
        using (var q = _db.Connection.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = "UPDATE quarantine SET state = 'RESTORED', restored_path = $rp WHERE op_id = $id;";
            q.Parameters.AddWithValue("$rp", target);
            q.Parameters.AddWithValue("$id", originalOpId);
            q.ExecuteNonQuery();
        }
        tx.Commit();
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
            else if (sourceExists)
            {
                // GA-008 — 원본만 존재: 복사가 수행되지 않은 것(또는 partial만 존재) — 재시도 가능.
                // partial 파일은 최종 목적지가 아니므로 존재 판정에서 제외한다.
                verdict = NormalizeRetryable(op);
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
    /// 격이된 파일을 원래 경로로 복구한다 (PRD §14.4 — GA-008: 최종 목적지 확정 후 저널·
    /// 원자적 예약·전후 해시·신원 검증·단일 트랜잭션 상태 확정·교차 볼륨 검증 복사).
    /// overwrite 금지, 충돌 시 다른 이름.
    /// </summary>
    public string Restore(string quarantineId)
    {
        FileMutationGate.RequireAllowed(nameof(Restore)); // P1-000 — 읽기 전용 잠금
        var record = GetQuarantine(quarantineId)
            ?? throw new InvalidOperationException($"알 수 없는 quarantine_id: {quarantineId}");
        var (sourcePath, destPath, expectedHash, state, originalOpId) = record;

        // AUD-009/GA-008 — 멱등 재개: 복구 완료 상태면 존재 여부뿐 아니라 기대 해시·신원을 확인한다.
        if (state == "RESTORED")
        {
            var restored = GetRestoredPath(quarantineId);
            if (restored is null || !File.Exists(restored))
            {
                throw new InvalidOperationException(
                    $"복구 완료 기록이 있으나 파일이 소실되었습니다: {restored ?? "(기록 없음)"} — fail closed");
            }
            var restoredHash = TryHash(restored);
            if (restoredHash != expectedHash)
            {
                throw new InvalidDataException($"복구 완료 파일의 해시가 기대와 다릅니다 — fail closed: {restored}");
            }
            var expectedFsId = GetRestoreJournalFsId(originalOpId);
            var actualFsId = ExactHasher.GetFsFileId(restored);
            if (expectedFsId is not null && actualFsId is not null && actualFsId != expectedFsId)
            {
                throw new InvalidDataException($"복구 완료 파일의 신원이 기대와 다릅니다 — fail closed: {restored}");
            }
            return restored;
        }
        if (state == "RESTORING")
        {
            throw new InvalidOperationException("복구가 이미 진행 중입니다 — 장애 후 ReconcileAll로 재개 판정 후 시도하십시오.");
        }
        if (state != "COMMITTED")
        {
            throw new InvalidOperationException($"복구 가능 상태가 아님: {state}");
        }

        if (!File.Exists(destPath))
        {
            throw new FileNotFoundException("격이 파일(dest) 소실", destPath);
        }
        var destHash = ExactHasher.ComputeFull(destPath).Hex;
        if (destHash != expectedHash)
        {
            throw new InvalidDataException("복구 전 해시 불일치 — fail closed");
        }

        // GA-008 — 동일 복구의 중복 실행·경쟁 방어: 조건부 갱신으로 예약을 획득한다(원자적).
        using var tx = _db.Connection.BeginTransaction(System.Data.IsolationLevel.Serializable);
        using (var res = _db.Connection.CreateCommand())
        {
            res.Transaction = tx;
            res.CommandText = "UPDATE quarantine SET state = 'RESTORING' WHERE quarantine_id = $id AND state = 'COMMITTED';";
            res.Parameters.AddWithValue("$id", quarantineId);
            if (res.ExecuteNonQuery() == 0)
            {
                tx.Rollback();
                throw new InvalidOperationException("이미 복구가 진행 중입니다 — 원자적 예약 충돌(GA-008).");
            }
        }

        try
        {
            // GA-008 — 최종 목적지를 확정한 뒤 durable journal을 작성한다(충돌 시 저널·실제 불일치 제거).
            string target = sourcePath;
            if (File.Exists(sourcePath))
            {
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

            // GA-008 — 교차 볼륨 복구에서 일반 File.Move에 의존하지 않는다: 동일 볼륨은 rename,
            // 교차 볼륨은 검증 복사(.partial → 해시 검증 → rename).
            // 볼륨 비교는 존재하는 디렉터리 기준(대상 파일은 아직 생성 전이다).
            // RGA-007 — 볼륨 판별: 주입 resolver(테스트) 우선, 없으면 실제 FILE_ID_INFO 판별
            Func<string, ulong?> resolve = _volumeResolver ?? ExactHasher.GetVolumeSerial;
            var sameVolume = resolve(destPath) == resolve(Path.GetDirectoryName(target)!);

            // rename은 파일 객체를 보존하므로 신원(fs_file_id)을 저널에 기록해 재호출 검증에 사용한다.
            // 복사는 새 객체를 만들므로 해시가 유일한 증거다(신원 기록 생략).
            var sourceFsId = sameVolume ? ExactHasher.GetFsFileId(destPath) : null;
            var restoreOpId = "rop-" + Guid.NewGuid().ToString("N")[..12];
            InsertRestoreJournal(restoreOpId, originalOpId, destPath, target, expectedHash, sourceFsId);
            SetPhase(restoreOpId, "RESTORE_VERIFY");

            if (sameVolume)
            {
                File.Move(destPath, target, overwrite: false);
            }
            else
            {
                var partial = target + ".partial";
                File.Copy(destPath, partial, overwrite: false);
                var partialHash = TryHash(partial);
                if (partialHash != expectedHash)
                {
                    throw new InvalidDataException("교차 볼륨 복구 복사 해시 불일치 — fail closed");
                }
                File.Move(partial, target, overwrite: false);
                File.Delete(destPath);
            }

            // GA-008 — 복구 이후 실제 목적지의 해시를 재검증한다.
            var finalHash = TryHash(target);
            if (finalHash != expectedHash)
            {
                SetPhase(restoreOpId, "RESTORE_FAILED");
                SetQuarantineState(originalOpId, "RECOVERY_REQUIRED", "복구 후 해시 재검증 실패");
                throw new InvalidDataException($"복구 후 해시 재검증 실패 — fail closed: {target}");
            }

            // GA-008 — 작업 상태와 quarantine 상태를 동일 트랜잭션으로 확정한다.
            // RGA-004 — 외부 BEGIN IMMEDIATE 트랜잭션에 상태 확정을 포함시킨다(중첩 BEGIN 금지).
            using (var op = _db.Connection.CreateCommand())
            {
                op.Transaction = tx;
                op.CommandText = """
                    UPDATE operations SET phase = 'RESTORED' WHERE op_id IN ($orig, $rop);
                    """;
                op.Parameters.AddWithValue("$orig", originalOpId);
                op.Parameters.AddWithValue("$rop", restoreOpId);
                op.ExecuteNonQuery();
            }
            using (var q = _db.Connection.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "UPDATE quarantine SET state = 'RESTORED', restored_path = $rp WHERE quarantine_id = $id;";
                q.Parameters.AddWithValue("$rp", target);
                q.Parameters.AddWithValue("$id", quarantineId);
                q.ExecuteNonQuery();
            }
            tx.Commit();
            return target;
        }
        catch
        {
            // 예약 해제는 ReconcileAll의 몫이다(크래시 재개 경로와 동일) — 실패 상태 보존(INV-06).
            throw;
        }
    }

    /// <summary>GA-008 — 원본 op에 연결된 복구 저널의 기대 신원(fs_file_id) 조회.</summary>
    private string? GetRestoreJournalFsId(string originalOpId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT expected_id FROM operations WHERE related_op_id = $id ORDER BY rowid DESC LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", originalOpId);
        return cmd.ExecuteScalar() is string s && s.Length > 0 ? s : null;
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
              AND o.phase NOT LIKE 'RESTORE%'
              AND o.phase != 'RESTORED'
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

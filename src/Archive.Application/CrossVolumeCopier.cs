using Archive.Domain;
using Archive.Storage;
using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Archive.Application;

public sealed record CopyOutcome(string OpId, string QuarantineId, string Phase, bool Success, string? Error);

/// <summary>
/// PRD §14.3 다른 볼륨 검증 복사 (MVP: **원본 제거 없음** — COMMITTED 후에도 source가 유지된다).
/// - PREPARED 저널 선행 → COPYING(.partial, CreateNew exclusive) → FLUSHED(flushToDisk)
///   → DEST_HASH_VERIFIED → DEST_FINALIZED(no replace) → DEST_RECHECKED → COMMITTED
/// - 실패 시 .partial은 유지된다(임의 덮어쓰기·삭제 금지) — 재시도는 새 operation으로 수행한다.
/// </summary>
public sealed class CrossVolumeCopier
{
    private readonly Database _db;

    public CrossVolumeCopier(Database db) => _db = db;

    public CopyOutcome CopyToVolume(PlanDraft plan, PlanItem item, string destinationRoot, CancellationToken ct = default)
    {
        if (item.Action != PlanItemAction.QuarantineCandidate)
        {
            throw new InvalidOperationException($"복사 대상 항목이 아닙니다: {item.Action}");
        }
        Directory.CreateDirectory(destinationRoot);

        var opId = "xop-" + Guid.NewGuid().ToString("N")[..12];
        var quarantineId = "xq-" + Guid.NewGuid().ToString("N")[..12];
        var finalPath = Path.Combine(destinationRoot, opId + Path.GetExtension(item.OriginalPath));
        var partialPath = finalPath + ".partial";
        if (File.Exists(finalPath) || File.Exists(partialPath))
        {
            throw new InvalidOperationException($"dest 충돌(선점): {finalPath}");
        }

        var expectedHash = GetCachedSha256(item.VersionId)
            ?? ExactHasher.ComputeFull(item.OriginalPath, ct).Hex;

        // ---- PREPARED: 저널 선행 ----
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
                op.Parameters.AddWithValue("$dst", finalPath);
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
                    version_id = item.VersionId,
                    mode = "cross-volume-copy",
                    note = "MVP — 원본 제거 없음",
                }));
                q.Parameters.AddWithValue("$src", item.OriginalPath);
                q.Parameters.AddWithValue("$dst", finalPath);
                q.Parameters.AddWithValue("$h", expectedHash);
                q.ExecuteNonQuery();
            }
            tx.Commit();
        }

        var outcome = RunPhases(opId, quarantineId, item.OriginalPath, finalPath, partialPath, expectedHash, plan, ct);
        return new CopyOutcome(opId, quarantineId, outcome.Phase, outcome.Success, outcome.Error);
    }

    private (string Phase, bool Success, string? Error) RunPhases(
        string opId, string quarantineId, string sourcePath, string finalPath, string partialPath,
        string expectedHash, PlanDraft plan, CancellationToken ct)
    {
        FileStream? sourceHandle = null;
        try
        {
            // ---- VERIFIED_SOURCE_KEEPERS — keeper 잠금·신원 검증(AUD-001) + source TOCTOU 방어 ----
            ct.ThrowIfCancellationRequested();

            foreach (var keeper in plan.Items.Where(i => i.Action == PlanItemAction.Keep))
            {
                if (!File.Exists(keeper.OriginalPath))
                {
                    throw new FileNotFoundException($"keeper 소실(keeper lock): {keeper.OriginalPath}");
                }
                using var keeperHandle = ExactHasher.OpenLockedRead(keeper.OriginalPath);
                var keeperHash = ExactHasher.ComputeFullFromStream(keeperHandle, ct);
                if (keeperHash.Hex != expectedHash)
                {
                    throw new InvalidDataException($"keeper 내용이 계획 시점과 다름 — exact 관계 붕괴: {keeper.OriginalPath}");
                }
                var keeperCache = GetCachedSha256(keeper.VersionId);
                if (keeperCache is not null && keeperCache != keeperHash.Hex)
                {
                    throw new InvalidDataException($"keeper 캐시 해시 불일치: {keeper.OriginalPath}");
                }
            }

            // source: 쓰기 잠금 획득 — 복사 완료까지 핸들 유지(TOCTOU 방어)
            sourceHandle = ExactHasher.OpenLockedRead(sourcePath);
            var sourceHash = ExactHasher.ComputeFullFromStream(sourceHandle, ct);
            if (sourceHash.Hex != expectedHash)
            {
                throw new InvalidDataException("source 해시 불일치");
            }
            SetPhase(opId, "VERIFIED_SOURCE_KEEPERS");

            // COPYING — 잠금 핸들에서 직접 .partial로 복사 (CreateNew: 임의 덮어쓰기 금지)
            SetPhase(opId, "COPYING");
            using (var dest = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                sourceHandle.Seek(0, SeekOrigin.Begin);
                var buffer = new byte[1024 * 1024];
                int read;
                while ((read = sourceHandle.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested(); // 취소·disk full 등 IO 오류는 아래 catch에서 처리
                    dest.Write(buffer, 0, read);
                }
                dest.Flush(flushToDisk: true);
            }
            SetPhase(opId, "FLUSHED");

            // DEST_HASH_VERIFIED — .partial 재읽기 검증
            ct.ThrowIfCancellationRequested();
            var partialHash = ExactHasher.ComputeFull(partialPath, ct);
            if (partialHash.Hex != expectedHash)
            {
                throw new InvalidDataException(".partial 해시 불일치");
            }
            SetPhase(opId, "DEST_HASH_VERIFIED");

            // DEST_FINALIZED — no replace
            File.Move(partialPath, finalPath, overwrite: false);
            SetPhase(opId, "DEST_FINALIZED");

            // DEST_RECHECKED — 최종 파일 재확인
            var finalHash = ExactHasher.ComputeFull(finalPath, ct);
            if (finalHash.Hex != expectedHash)
            {
                throw new InvalidDataException("최종 파일 해시 불일치");
            }
            SetPhase(opId, "DEST_RECHECKED");

            // COMMITTED — source는 유지된다 (MVP: 원본 제거 없음)
            SetPhase(opId, "COMMITTED");
            SetQuarantineState(quarantineId, "COMMITTED");
            return ("COMMITTED", true, null);
        }
        catch (Exception e)
        {
            // INV-06: 실패 시 source 유지, .partial 유지(임의 삭제 금지), Recovery가 판정
            SetQuarantineState(quarantineId, "FAILED", e.Message);
            return (GetPhase(opId), false, e.Message);
        }
        finally
        {
            sourceHandle?.Dispose(); // 복사 완료 후 잠금 반납 — source는 유지(MVP)
        }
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

    private string GetPhase(string opId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT phase FROM operations WHERE op_id = $id;";
        cmd.Parameters.AddWithValue("$id", opId);
        return cmd.ExecuteScalar() as string ?? "UNKNOWN";
    }

    private string? GetCachedSha256(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT sha256 FROM file_versions WHERE version_id = $id AND sha256 IS NOT NULL;";
        cmd.Parameters.AddWithValue("$id", versionId);
        return cmd.ExecuteScalar() as string;
    }
}

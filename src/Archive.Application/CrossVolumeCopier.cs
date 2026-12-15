using System.Text.Json;
using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

public sealed record CopyOutcome(string OpId, string QuarantineId, string Phase, bool Success, string? Error);

/// <summary>
/// PRD §14.3 다른 볼륨 검증 복사 (MVP: **원본 제거 없음** — COMMITTED 후에도 source가 유지된다).
/// AUD-003: **DB가 실행의 유일한 진실 원천** — planId+versionId 식별자만 받고 검증은 PlanGate로 통일한다.
/// AUD-004: 볼륨 일련번호 기반 교차 볼륨 전용 — 동일 볼륨 전달 시 거부, 격이 루트 재유입 방지, 여유 공간 검증.
/// PREPARED 저널 선행 → COPYING(.partial, CreateNew exclusive, **잠금 핸들에서 직접 복사** — TOCTOU 방어)
/// → FLUSHED → DEST_HASH_VERIFIED → DEST_FINALIZED(no replace) → DEST_RECHECKED → COMMITTED.
/// 실패 시 .partial 유지(임의 삭제 금지) + source 유지 + state=FAILED; 재시도는 새 operation으로 수행한다.
/// </summary>
public sealed class CrossVolumeCopier
{
    private readonly Database _db;
    private readonly PlanGate _gate;
    private readonly VolumeGate _volumeGate;
    private readonly DestinationGate _destGate;

    public CrossVolumeCopier(Database db, Func<string, ulong?>? volumeResolver = null, Func<string, long>? freeSpaceResolver = null)
    {
        _db = db;
        _gate = new PlanGate(db);
        _volumeGate = new VolumeGate(volumeResolver);
        _destGate = new DestinationGate(db, freeSpaceResolver);
    }

    public CopyOutcome CopyToVolume(string planId, string versionId, string destinationRoot, CancellationToken ct = default)
    {
        FileMutationGate.RequireAllowed(nameof(CopyToVolume)); // P1-000 — 읽기 전용 잠금
        // GA-003 — 목적지 디렉터리 생성도 모든 게이트 통과 후로 지연(미승인 상태 파일시스템 변경 금지).
        // ---- AUD-003 게이트: 승인·항목·digest·중복·protected·기대 해시 (SafeExecutor와 동일) ----
        var storedDigest = _gate.RequireApproved(planId);
        var (itemId, _) = _gate.RequireExecutableCandidate(planId, versionId);
        _gate.VerifyApprovalSnapshot(planId, storedDigest, destinationRoot);
        _gate.RequireNotExecuted(planId, versionId);
        var evidence = _gate.LoadEvidence(versionId);
        _gate.VerifyExpectedState(planId, versionId, evidence);

        // ---- AUD-004 게이트: 교차 볼륨 전용 + 격이 루트 재유입 방지 + 여유 공간 ----
        _volumeGate.RequireDifferentVolume(evidence.OriginalPath, destinationRoot);
        _destGate.RequireDestOutsideScanRoots(destinationRoot);
        _destGate.RequireFreeSpace(destinationRoot, new FileInfo(evidence.OriginalPath).Length);

        // 모든 게이트 통과 — 이제 파일시스템 변경 허용
        Directory.CreateDirectory(destinationRoot);
        var opId = "xop-" + Guid.NewGuid().ToString("N")[..12];
        var quarantineId = "xq-" + Guid.NewGuid().ToString("N")[..12];
        var finalPath = Path.Combine(destinationRoot, opId + Path.GetExtension(evidence.OriginalPath));
        var partialPath = finalPath + ".partial";
        if (File.Exists(finalPath) || File.Exists(partialPath))
        {
            throw new InvalidOperationException($"dest 충돌(선점): {finalPath}");
        }

        // ---- PREPARED: 저널 선행 ----
        using (var tx = _db.Connection.BeginTransaction())
        {
            using (var op = _db.Connection.CreateCommand())
            {
                op.Transaction = tx;
                op.CommandText = """
                    INSERT INTO operations(op_id, item_id, source_path, dest_path, expected_id, expected_hash, expected_size, phase)
                    VALUES ($op, $item, $src, $dst, $fid, $hash, $size, 'PREPARED');
                    """;
                op.Parameters.AddWithValue("$op", opId);
                op.Parameters.AddWithValue("$item", itemId);
                op.Parameters.AddWithValue("$src", evidence.OriginalPath);
                op.Parameters.AddWithValue("$dst", finalPath);
                op.Parameters.AddWithValue("$fid", evidence.FileId);
                op.Parameters.AddWithValue("$hash", evidence.Sha256);
                op.Parameters.AddWithValue("$size", new FileInfo(evidence.OriginalPath).Length);
                try
                {
                    op.ExecuteNonQuery();
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode == 19) // ux_operations_item
                {
                    // GA-003 — 조회와 INSERT 사이 경쟁 제거: DB 고유 제약이 최종 방어선.
                    throw new InvalidOperationException("이미 실행 예약된 계획 항목입니다 — 원자적 실행 예약 충돌(GA-003).", ex);
                }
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
                    plan_id = planId,
                    version_id = evidence.VersionId,
                    mode = "cross-volume-copy",
                    note = "MVP — 원본 제거 없음",
                }));
                q.Parameters.AddWithValue("$src", evidence.OriginalPath);
                q.Parameters.AddWithValue("$dst", finalPath);
                q.Parameters.AddWithValue("$h", evidence.Sha256);
                q.ExecuteNonQuery();
            }
            tx.Commit();
        }

        var outcome = RunPhases(opId, quarantineId, versionId, evidence.OriginalPath, finalPath, partialPath, evidence.Sha256, planId, ct);
        return new CopyOutcome(opId, quarantineId, outcome.Phase, outcome.Success, outcome.Error);
    }

    private (string Phase, bool Success, string? Error) RunPhases(
        string opId, string quarantineId, string versionId, string sourcePath, string finalPath, string partialPath,
        string expectedHash, string planId, CancellationToken ct)
    {
        FileStream? sourceHandle = null;
        try
        {
            // ---- VERIFIED_SOURCE_KEEPERS — 후보별 keeper(GA-001) 잠금·신원 검증 ----
            ct.ThrowIfCancellationRequested();
            // GA-004 — 게이트 통과 이후 목적지가 junction 등으로 교체되었을 수 있다: 복사 직전 재검증
            _destGate.RequireDestOutsideScanRoots(Path.GetDirectoryName(finalPath)!);

            var keepers = _gate.KeeperVersionsForItem(planId, versionId);
            if (keepers.Count == 0)
            {
                throw new InvalidOperationException("keeper 의존 관계가 없어 실행할 수 없습니다(GA-001 fail closed).");
            }
            foreach (var (keeperVersion, keeperPath) in keepers)
            {
                if (!File.Exists(keeperPath))
                {
                    throw new FileNotFoundException($"keeper 소실(keeper lock): {keeperPath}");
                }
                using var keeperHandle = ExactHasher.OpenLockedRead(keeperPath);
                var keeperHash = ExactHasher.ComputeFullFromStream(keeperHandle, ct);
                if (keeperHash.Hex != expectedHash)
                {
                    throw new InvalidDataException($"keeper 내용이 계획 시점과 다름 — exact 관계 붕괴: {keeperPath}");
                }
                var keeperCache = GetCachedSha256(keeperVersion);
                if (keeperCache is not null && keeperCache != keeperHash.Hex)
                {
                    throw new InvalidDataException($"keeper 캐시 해시 불일치: {keeperPath}");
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

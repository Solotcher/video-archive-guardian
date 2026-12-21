using System.Text.Json;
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
/// M14 SafeExecutor — 승인된 계획을 저널 상태 머신으로 실행한다 (same-volume, PRD §14.3, AUD-003).
/// **DB가 실행의 유일한 진실 원천**이며 검증은 PlanGate로 통일되어 있다:
/// 승인 상태(APPROVED) → 실행 항목 로드(격리 대상·exact 전용) → canonical digest 재계산 대조 →
/// 실행 중복 방지 → protected 실행 직전 재검증 → 기대 해시 미확정 시 fail closed.
/// keeper 잠금·신원 검증과 source TOCTOU 방어는 AUD-001 구현을 유지한다.
/// 저널(durable manifest)이 파일 작업보다 항상 앞선다(PRD §14.3). overwrite 금지, 실패 시 보존(INV-06).
/// </summary>
public sealed class SafeExecutor
{
    /// <summary>RGA-001/006 — 실행 경계 관찰 훅(테스트 전용, internal). keeper 검증 완료 직후 호출.</summary>
    internal Action? OnKeeperVerifiedForTest;

    /// <summary>RGA-002 — 소스 잠금 핸들 오픈·해시 검증 직후 훅(테스트 전용: 오픈 후 경로 교체 재현).</summary>
    internal Action? OnSourceOpenedForTest;
    private readonly Database _db;
    private readonly PlanGate _gate;
    private readonly VolumeGate _volumeGate;
    private readonly DestinationGate _destGate;

    public SafeExecutor(Database db, Func<string, ulong?>? volumeResolver = null, Func<string, long>? freeSpaceResolver = null)
    {
        _db = db;
        _gate = new PlanGate(db);
        _volumeGate = new VolumeGate(volumeResolver);
        _destGate = new DestinationGate(db, freeSpaceResolver);
    }

    /// <summary>
    /// RGA-006 장애 주입용 관측 훅(테스트 전용 — 동작 불변, null이면 무동작). 각 phase 경계 도달 시 호출.
    /// 기존 OnSourceOpenedForTest 훅과 동일한 테스트 하네스 관행. 환경변수·CLI로는 접근 불가.
    /// </summary>
    public Action<string, string>? OnPhaseReachedForTest { get; set; }

    public QuarantineOutcome ExecuteQuarantine(string planId, string versionId, string quarantineRoot, CancellationToken ct = default)
    {
        FileMutationGate.RequireAllowed(nameof(ExecuteQuarantine)); // P1-000 — 읽기 전용 잠금
        // GA-003 — 격이 디렉터리 생성은 모든 게이트 통과 후로 지연(미승인 상태에서 파일시스템 변경 금지).
        // ---- AUD-003 게이트: 승인·항목·digest·중복·protected·기대 해시 ----
        var storedDigest = _gate.RequireApproved(planId);
        var (itemId, _) = _gate.RequireExecutableCandidate(planId, versionId);
        _gate.VerifyApprovalSnapshot(planId, storedDigest, quarantineRoot);
        _gate.RequireNotExecuted(planId, versionId);
        var evidence = _gate.LoadEvidence(versionId);
        _gate.VerifyExpectedState(planId, versionId, evidence);
        _gate.VerifyPolicyUnchanged(planId, versionId, evidence); // RGA-005 — 보호·백업 정책 재검증

        // ---- AUD-004 게이트: 볼륨 일련번호 기반 same-volume 검증 + 격이 루트 재유입 방지 ----
        _volumeGate.RequireSameVolume(evidence.OriginalPath, quarantineRoot);
        _destGate.RequireDestOutsideScanRoots(quarantineRoot);

        // ---- GA-001 게이트: 후보별 keeper 의존 관계 확인(저널 이전 fail closed) ----
        var keepers = _gate.KeeperVersionsForItem(planId, versionId);
        if (keepers.Count == 0)
        {
            throw new InvalidOperationException("keeper 의존 관계가 없어 실행할 수 없습니다(GA-001 fail closed).");
        }

        // 모든 게이트 통과 — 이제 파일시스템 변경 허용
        Directory.CreateDirectory(quarantineRoot);

        var opId = "op-" + Guid.NewGuid().ToString("N")[..12];
        var quarantineId = "q-" + Guid.NewGuid().ToString("N")[..12];
        var destPath = Path.Combine(quarantineRoot, opId + Path.GetExtension(evidence.OriginalPath));
        if (File.Exists(destPath))
        {
            throw new InvalidOperationException($"dest 충돌(선점): {destPath}");
        }

        // ---- PREPARED: 저널이 파일 작업보다 앞선다 (PRD §14.3) ----
        InsertJournal(opId, quarantineId, planId, itemId, evidence, destPath);
        MarkPlanItemState(planId, versionId, "EXECUTING");

        var outcome = RunPhases(opId, quarantineId, planId, versionId, evidence.OriginalPath, destPath, evidence.Sha256, evidence.FsFileId, keepers, ct);
        if (outcome.Success)
        {
            MarkPlanItemExecuted(planId, versionId);
        }
        return new QuarantineOutcome(opId, quarantineId, outcome.Phase, outcome.Success, outcome.Error);
    }

    private (string Phase, bool Success, string? Error) RunPhases(
        string opId, string quarantineId, string planId, string versionId, string sourcePath, string destPath, string expectedHash,
        string? expectedFsFileId, IReadOnlyList<(string VersionId, string Path)> keepers, CancellationToken ct)
    {
        FileStream? sourceHandle = null;
        var validKeeperFsIds = new HashSet<string>(); // RGA-004 - 유효 keeper의 서로 다른 파일 객체 수
        var keeperHandles = new List<FileStream>(); // RGA-001 — keeper 잠금을 저널 확정까지 유지
        try
        {
            // ---- VERIFIED_SOURCE_KEEPERS — 후보별 keeper(GA-001) 잠금·신원 검증 + source TOCTOU 방어 ----
            ct.ThrowIfCancellationRequested();

            foreach (var (keeperVersion, keeperPath) in keepers)
            {
                if (!File.Exists(keeperPath))
                {
                    throw new FileNotFoundException($"keeper 소실(keeper lock): {keeperPath}");
                }
                // GA-002 — keeper 쓰기·삭제·rename 차단 잠금(작업 완료까지 유지)
                var keeperHandle = ExactHasher.OpenKeeperLockedRead(keeperPath);
                keeperHandles.Add(keeperHandle);
                var keeperHash = ExactHasher.ComputeFullFromStream(keeperHandle, ct);
                if (keeperHash.Hex != expectedHash)
                {
                    throw new InvalidDataException(
                        $"keeper 내용이 계획 시점과 다름 — exact 관계 붕괴(격리 중단): {keeperPath}");
                }
                // GA-002 — keeper 열린 핸들 파일 객체 신원과 DB 기록 대조
                var keeperFsId = ExactHasher.GetFsFileId(keeperPath);
                if (!string.IsNullOrEmpty(keeperFsId))
                {
                    validKeeperFsIds.Add(keeperFsId); // RGA-004 — 유효 keeper의 distinct 파일 객체
                }
                var keeperDbFsId = _gate.FsFileIdOf(keeperVersion);
                if (keeperFsId is not null && keeperDbFsId is not null && keeperFsId != keeperDbFsId)
                {
                    throw new InvalidDataException($"keeper 파일 신원 불일치 — 경로 교체 감지(GA-002): {keeperPath}");
                }
                var keeperCache = GetCachedSha256(keeperVersion);
                if (keeperCache is not null && keeperCache != keeperHash.Hex)
                {
                    throw new InvalidDataException($"keeper 캐시 해시 불일치: {keeperPath}");
                }
            }
                // RGA-001 - keeper verification boundary hook (test observation: handle must still be held here)
                OnKeeperVerifiedForTest?.Invoke();

            // RGA-004 — 실행 직전 독립적인 유효 keeper 수(distinct 파일 객체)를 MinCopies와 대조한다.
            // alias(hardlink)가 같은 객체를 이중 계산하지 않도록 fs_file_id 기준으로 센다.
            var reserveState = GetReserveState(planId, versionId);
            if (reserveState is not null)
            {
                var m = System.Text.RegularExpressions.Regex.Match(reserveState, "MINCOPIES=(\\d+)");
                if (m.Success && int.TryParse(m.Groups[1].Value, out var requiredCopies))
                {
                    var validDistinct = validKeeperFsIds.Count(id => !string.IsNullOrEmpty(id));
                    if (validDistinct < requiredCopies)
                    {
                        throw new InvalidDataException(
                            $"유효 keeper 수가 MinCopies 미달 — 격리 중단(RGA-004): {validDistinct}/{requiredCopies}");
                    }
                }
            }

            // (2) source: 쓰기 잠금 획득 — 검증부터 이동(renamed)까지 핸들을 유지해 TOCTOU 방어.
            sourceHandle = ExactHasher.OpenLockedRead(sourcePath);
            var sourceHash = ExactHasher.ComputeFullFromStream(sourceHandle, ct);
            if (sourceHash.Hex != expectedHash)
            {
                throw new InvalidDataException("source 해시 불일치 — 변경된 파일은 격리하지 않는다");
            }
            // RGA-002 - **열린 핸들**의 FILE_ID_INFO로 원본 객체 신원을 검증한다(경로 재오픈 아님).
            // 조회 실패는 통과로 처리하지 않는다(fail closed).
            var handleFsId = ExactHasher.GetFsFileIdFromHandle(sourceHandle!.SafeFileHandle)
                ?? throw new InvalidDataException("source 파일 신원을 확인할 수 없습니다 - fail closed(RGA-002)");
            if (expectedFsFileId is not null && handleFsId != expectedFsFileId)
            {
                throw new InvalidDataException("source 핸들 신원이 DB 기록과 불일치 - fail closed(RGA-002)");
            }
            OnSourceOpenedForTest?.Invoke();
            // RGA-002 - 원본 경로가 열린 파일 객체와 동일한지 확인(오픈 후 경로 교체 감지 - 이동 전 거부)
            var pathFsId = ExactHasher.GetFsFileId(sourcePath);
            if (pathFsId is not null && pathFsId != handleFsId)
            {
                throw new InvalidDataException("source 경로가 검증한 파일 객체와 다릅니다 - 경로 교체 감지(RGA-002)");
            }
            SetPhase(opId, "VERIFIED_SOURCE_KEEPERS");
            OnPhaseReachedForTest?.Invoke(opId, "VERIFIED_SOURCE_KEEPERS");

            // ---- RENAME_INTENT → RENAMED (no replace, same volume — 잠금 핸들 유지) ----
            SetPhase(opId, "RENAME_INTENT");
            OnPhaseReachedForTest?.Invoke(opId, "RENAME_INTENT");
            // GA-004 — 게이트 통과 이후 목적지가 junction 등으로 교체되었을 수 있다: rename 직전 재검증
            _destGate.RequireDestOutsideScanRoots(Path.GetDirectoryName(destPath)!);
            File.Move(sourcePath, destPath, overwrite: false);
            SetPhase(opId, "RENAMED");
            OnPhaseReachedForTest?.Invoke(opId, "RENAMED");

            // ---- VERIFIED_DEST — 잠금 핸들 재해시 + dest 경로 신원·해시 이중 검증(GA-002) ----
            ct.ThrowIfCancellationRequested();
            sourceHandle.Seek(0, SeekOrigin.Begin);
            var destHash = ExactHasher.ComputeFullFromStream(sourceHandle, ct);
            if (destHash.Hex != expectedHash)
            {
                throw new InvalidDataException("dest 해시 불일치 — 이동 검증 실패");
            }
            // 원본 핸들 재해시만으로는 부족 — dest 경로가 검증한 파일 객체를 가리키는지 신원으로 재확인
            var destFsId = ExactHasher.GetFsFileId(destPath);
            if (destFsId is not null && destFsId != expectedFsFileId)
            {
                throw new InvalidDataException("dest 경로가 다른 파일 객체를 가리킵니다 — 경로 교체 감지(GA-002)");
            }
            SetPhase(opId, "VERIFIED_DEST");
            OnPhaseReachedForTest?.Invoke(opId, "VERIFIED_DEST");

            // ---- COMMITTED ----
            SetPhase(opId, "COMMITTED");
            OnPhaseReachedForTest?.Invoke(opId, "COMMITTED");
            SetQuarantineState(quarantineId, "COMMITTED");
            return ("COMMITTED", true, null);
        }
        catch (Exception e)
        {
            // INV-06: 실패는 보존 우선 — 파일을 임의로 되돌리거나 삭제하지 않고 Recovery가 판정한다.
            SetQuarantineState(quarantineId, "FAILED", e.Message);
            return (GetPhase(opId), false, e.Message);
        }
        finally
        {
            foreach (var h in keeperHandles) { try { h.Dispose(); } catch { } } // RGA-001 - success/failure all release
            sourceHandle?.Dispose(); // 모든 단계 완료 후 잠금 반납
        }
    }

    // ---- 저널·DB 헬퍼 ----

    /// <summary>RGA-004 — 계획에 기록된 reserve_state(MinCopies 등) 조회.</summary>
    private string? GetReserveState(string planId, string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT pd.reserve_state FROM plan_dependencies pd
            JOIN plan_items pi ON pi.item_id = pd.item_id
            WHERE pi.plan_id = $p AND pi.candidate_version = $v LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$p", planId);
        cmd.Parameters.AddWithValue("$v", versionId);
        return cmd.ExecuteScalar() as string;
    }

    private void InsertJournal(
        string opId, string quarantineId, string planId, int itemId,
        PlanGate.ExecutionEvidence evidence, string destPath)
    {
        using var tx = _db.Connection.BeginTransaction();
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
            op.Parameters.AddWithValue("$dst", destPath);
            op.Parameters.AddWithValue("$fid", evidence.FileId);
            op.Parameters.AddWithValue("$hash", evidence.Sha256);
            if (!File.Exists(evidence.OriginalPath))
            {
                // RGA-004 — 검증과 저널 사이 파일이 소실(경쟁) — 다른 실행이 이미 처리했다
                throw new InvalidOperationException("실행 중 파일이 소실되었습니다 — 경쟁 감지(RGA-004).");
            }
            op.Parameters.AddWithValue("$size", new FileInfo(evidence.OriginalPath).Length);
            try
            {
                op.ExecuteNonQuery();
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19) // SQLITE_CONSTRAINT
            {
                // GA-003/RGA-004 — 조회와 INSERT 사이 경쟁 제거: DB 고유 제약이 최종 방어선.
                var isCrossPlan = ex.Message.Contains("operations.source_path", StringComparison.Ordinal); // RGA-004 활성 소스 인덱스
                throw new InvalidOperationException(
                    isCrossPlan
                        ? "다른 계획에서 예약·실행 중인 파일입니다 — 계획 간 중복 실행 차단(RGA-004)."
                        : "이미 실행 예약된 계획 항목입니다 — 원자적 실행 예약 충돌(GA-003).",
                    ex);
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
                file_id = evidence.FileId,
                reason_code = "EXACT_MATCH",
                created_utc = DateTimeOffset.UtcNow.ToString("o"),
            }));
            q.Parameters.AddWithValue("$src", evidence.OriginalPath);
            q.Parameters.AddWithValue("$dst", destPath);
            q.Parameters.AddWithValue("$h", evidence.Sha256);
            q.ExecuteNonQuery();
        }
        tx.Commit();
    }

    private void MarkPlanItemState(string planId, string versionId, string state)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            UPDATE plan_items SET state = $s
            WHERE plan_id = $p AND candidate_version = $v;
            """;
        cmd.Parameters.AddWithValue("$s", state);
        cmd.Parameters.AddWithValue("$p", planId);
        cmd.Parameters.AddWithValue("$v", versionId);
        cmd.ExecuteNonQuery();
    }

    private void MarkPlanItemExecuted(string planId, string versionId)
    {
        MarkPlanItemState(planId, versionId, "EXECUTED");
        // 모든 격리 후보가 실행 완료되면 계획을 EXECUTED로 — 승인 재사용 방지(AUD-003)
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            UPDATE plans SET status = 'EXECUTED'
            WHERE plan_id = $p
              AND NOT EXISTS (SELECT 1 FROM plan_items pi WHERE pi.plan_id = $p AND pi.state != 'EXECUTED');
            """;
        cmd.Parameters.AddWithValue("$p", planId);
        cmd.ExecuteNonQuery();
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

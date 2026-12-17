using Archive.Domain;
using Archive.Storage;

namespace Archive.Application;

/// <summary>Stage 4 실행 결과 — 예약·실제 계산·캐시 재사용·그룹 공유·실패 건수(next4 §3 진행률 재료).</summary>
public sealed record Stage4Report(int Reserved, int Completed, int Reused, int Shared, int Failed);

/// <summary>
/// next4 N4-02 — Stage 4 분석 분류·예약 연결. Stage 3 정확 중복과 Stage 2 메타데이터를 결합해
/// Stage 5/6(영상·오디오 지문) 작업을 예약·실행한다.
/// - 바이트 동일(SHA-256·EXACT_BYTES) 그룹은 **대표 1개만 계산**하고 지문 행을 멤버 버전에 복제한다 —
///   각 버전의 경로·근거는 별도 유지되며, 대표 계산 실패 시 접근 가능한 다음 멤버로 재선정한다(§2 승인 범위).
/// - 멱등 키 = 버전|모달리티·알고리즘|파라미터|모드. 기존 완전 캐시는 재사용, 구버전 캐시(params_hash
///   불일치)는 재계산된다 — 불완전 캐시를 성공으로 처리하지 않는다.
/// - ResourceManager lease(매핑 불명 → "shared" 보수적 공유, 전역 2)로 동시 읽기를 제한하고
///   순차 실행한다 — 무제한 Task 생성 금지.
/// - 완료 상태(Succeeded)는 지문 행 저장 성공 이후에만 기록한다. 실패는 FAILED로 남겨 재시도 대상이며
///   부분 증거(영상 지문만)를 성공으로 처리하지 않는다.
/// </summary>
public sealed class Stage4Scheduler
{
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(10);
    private const double VisualFps = 1.0;

    private readonly Database _db;
    private readonly VisualFingerprinter _visual;
    private readonly AudioFingerprinter _audio;
    private readonly JobStore _jobs;
    private readonly ResourceManager _resources;

    public Stage4Scheduler(Database db, VisualFingerprinter visual, AudioFingerprinter audio,
        JobStore jobs, ResourceManager resources)
    {
        _db = db;
        _visual = visual;
        _audio = audio;
        _jobs = jobs;
        _resources = resources;
    }

    public Stage4Report Run(AnalysisMode mode, CancellationToken ct = default)
    {
        int reserved = 0, completed = 0, reused = 0, shared = 0, failed = 0;
        var targets = CurrentTargets();
        var groups = ExactGroups();
        var groupOf = new Dictionary<string, int>();
        foreach (var (index, members) in groups.Index())
        {
            foreach (var member in members)
            {
                groupOf[member] = index;
            }
        }
        var processedGroups = new HashSet<int>();

        foreach (var (versionId, path) in targets)
        {
            ct.ThrowIfCancellationRequested();
            if (groupOf.TryGetValue(versionId, out var groupIndex))
            {
                if (!processedGroups.Add(groupIndex))
                {
                    continue; // 그룹은 대표 1회만 처리
                }
                var (c, r, s, f) = ProcessGroup(groups[groupIndex], mode, ct, ref reserved);
                completed += c;
                reused += r;
                shared += s;
                failed += f;
            }
            else
            {
                var outcome = ProcessVersion(versionId, path, mode, ct, ref reserved);
                if (outcome == Outcome.Completed) completed++;
                else if (outcome == Outcome.Reused) reused++;
                else failed++;
            }
        }
        return new Stage4Report(reserved, completed, reused, shared, failed);
    }

    private enum Outcome { Completed, Reused, Failed }

    private Outcome ProcessVersion(string versionId, string path, AnalysisMode mode, CancellationToken ct, ref int reserved)
    {
        var key = JobKey(versionId, mode);
        var existing = _jobs.FindByIdempotencyKey(key);
        if (existing is { State: JobState.Succeeded } && HasFingerprints(versionId))
        {
            return Outcome.Reused; // 기존 완전 캐시 재사용
        }
        if (existing is null)
        {
            _jobs.Enqueue("analyze-fingerprints", key);
            reserved++; // 새로 예약된 작업 수 — 진행률 실제 분모(next4 §3)
        }
        var job = _jobs.TryAcquireLeaseByIdempotencyKey(key, Lease);
        if (job is null || job.State != JobState.Running)
        {
            return Outcome.Reused; // 다른 worker가 유효 lease 보유 — 이번 실행 스킵
        }

        try
        {
            using var _ = _resources.AcquireAsync("shared", ct).ConfigureAwait(false).GetAwaiter().GetResult();
            if (!File.Exists(path))
            {
                throw new MediaToolException($"파일 없음: {path}");
            }
            _visual.Compute(versionId, path, VisualFps, ct);
            _audio.Compute(versionId, path, 0, ct);
        }
        catch (OperationCanceledException)
        {
            _jobs.ResetToQueued(job.JobId); // 취소 — QUEUED 복원(재실행 대상)
            throw;
        }
        catch (Exception ex) when (ex is MediaToolException or IOException or InvalidOperationException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _jobs.Fail(job.JobId, "COMPUTE_ERROR"); // 실패 이력 보존 — 재시도 대상
            return Outcome.Failed;
        }
        _jobs.Complete(job.JobId); // 증거(지문 행) 저장 성공 이후에만 완료
        return Outcome.Completed;
    }

    private (int Completed, int Reused, int Shared, int Failed) ProcessGroup(
        IReadOnlyList<string> members, AnalysisMode mode, CancellationToken ct, ref int reserved)
    {
        int completed = 0, reused = 0, shared = 0, failed = 0;
        var computed = members.FirstOrDefault(HasFingerprints);
        if (computed is not null)
        {
            reused++; // 그룹 전체 — 캐시 재사용
        }
        else
        {
            foreach (var rep in members) // 대표 재선정 — 접근 가능한 멤버 순서
            {
                var path = PathOf(rep);
                if (path is null || !File.Exists(path))
                {
                    continue; // 접근 불가 대표 — 다음 멤버
                }
                var outcome = ProcessVersion(rep, path, mode, ct, ref reserved);
                if (outcome == Outcome.Failed)
                {
                    failed++;
                    continue; // 재선정
                }
                if (outcome == Outcome.Completed) completed++;
                else reused++;
                computed = rep;
                break;
            }
            if (computed is null)
            {
                return (completed, reused, shared, Math.Max(failed, members.Count - reused)); // 그룹 전체 실패
            }
        }

        foreach (var member in members) // 대표 지문 → 멤버 복제(경로·근거는 버전별 유지)
        {
            if (member == computed)
            {
                continue;
            }
            if (CopyFingerprints(computed, member))
            {
                shared++;
            }
        }
        return (completed, reused, shared, failed);
    }

    /// <summary>대표 버전의 지문 행을 멤버 버전에 복제한다(PK 충돌 무시 — 재실행 멱등).</summary>
    private bool CopyFingerprints(string representative, string member)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO fingerprints(version_id, modality, algorithm, algorithm_version, params_hash, chunk_no, blob_ref)
            SELECT $m, modality, algorithm, algorithm_version, params_hash, chunk_no, blob_ref
            FROM fingerprints WHERE version_id = $rep
            ON CONFLICT DO NOTHING;
            """;
        cmd.Parameters.AddWithValue("$m", member);
        cmd.Parameters.AddWithValue("$rep", representative);
        return cmd.ExecuteNonQuery() > 0;
    }

    private bool HasFingerprints(string versionId) =>
        _visual.HasCachedFingerprints(versionId, VisualFps)
        && _audio.HasCachedFingerprints(versionId);

    private string JobKey(string versionId, AnalysisMode mode) =>
        $"{versionId}|visual:{VisualFingerprinter.Algorithm}:{VisualFingerprinter.ParamsHash(VisualFps)}"
        + $"|audio:{AudioFingerprinter.Algorithm}|mode:{mode}";

    private List<(string VersionId, string Path)> CurrentTargets()
    {
        var targets = new List<(string, string)>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT f.current_version, p.original_path FROM files f
            JOIN paths p ON p.file_id = f.file_id AND p.online = 1
            WHERE f.current_version IS NOT NULL;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            targets.Add((r.GetString(0), r.GetString(1)));
        }
        return targets;
    }

    /// <summary>EXACT_BYTES(전체 SHA-256 동일) edge의 연결요소 — 버전 그룹.</summary>
    private List<List<string>> ExactGroups()
    {
        var parent = new Dictionary<string, string>();
        string Find(string v)
        {
            while (parent.TryGetValue(v, out var p) && p != v)
            {
                v = p;
            }
            return v;
        }
        void Union(string x, string y)
        {
            var (rx, ry) = (Find(x), Find(y));
            if (rx != ry)
            {
                parent[ry] = rx;
            }
        }

        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT e.version_a, e.version_b FROM candidate_edges e
            JOIN files fa ON fa.current_version = e.version_a
            JOIN files fb ON fb.current_version = e.version_b
            WHERE e.state = 'EXACT_BYTES';
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var a = r.GetString(0);
            var b = r.GetString(1);
            parent.TryAdd(a, a);
            parent.TryAdd(b, b);
            Union(a, b);
        }

        var groups = new Dictionary<string, List<string>>();
        foreach (var v in parent.Keys)
        {
            var root = Find(v);
            if (!groups.TryGetValue(root, out var list))
            {
                groups[root] = list = [];
            }
            list.Add(v);
        }
        return groups.Values.ToList();
    }

    private string? PathOf(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT p.original_path FROM paths p
            JOIN files f ON f.file_id = p.file_id
            WHERE f.current_version = $id AND p.online = 1
            ORDER BY p.original_path LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        return cmd.ExecuteScalar() as string;
    }
}

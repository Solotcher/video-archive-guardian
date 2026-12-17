using Microsoft.Data.Sqlite;

namespace Archive.Storage;

public enum JobState { Queued, Running, Succeeded, Failed, Canceled }

public sealed record Job(
    string JobId,
    string Kind,
    string IdempotencyKey,
    JobState State,
    int Priority,
    int Attempts,
    string? LeaseUntilUtc,
    string? Checkpoint,
    string? ErrorCode,
    int? Generation);

/// <summary>
/// jobs 테이블 연산 (PRD §12.2). lease 만료된 RUNNING 작업은 다른 worker가 재획득(resume)하며,
/// idempotency_key로 이중 enqueue를 차단한다. 체크포인트는 작업 중간 상태의 내구성 담당.
/// </summary>
public sealed class JobStore
{
    private readonly Database _db;

    public JobStore(Database db) => _db = db;

    /// <summary>작업 등록. 동일 idempotency_key가 이미 있으면 예외 (이중 등록 방지).</summary>
    public Job Enqueue(string kind, string idempotencyKey, int priority = 0, int? generation = null)
    {
        var jobId = Guid.NewGuid().ToString("N");
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO jobs(job_id, kind, idempotency_key, state, priority, generation)
            VALUES ($id, $kind, $key, 'QUEUED', $prio, $gen);
            """;
        cmd.Parameters.AddWithValue("$id", jobId);
        cmd.Parameters.AddWithValue("$kind", kind);
        cmd.Parameters.AddWithValue("$key", idempotencyKey);
        cmd.Parameters.AddWithValue("$prio", priority);
        cmd.Parameters.AddWithValue("$gen", (object?)generation ?? DBNull.Value);
        try
        {
            cmd.ExecuteNonQuery();
        }
        catch (SqliteException e) when (e.SqliteErrorCode == 19) // SQLITE_CONSTRAINT
        {
            throw new InvalidOperationException($"idempotency_key 중복: {idempotencyKey}", e);
        }
        return Get(jobId) ?? throw new InvalidOperationException("insert 직후 조회 실패");
    }

    /// <summary>QUEUED 또는 lease 만료(RUNNING) 작업을 획득해 RUNNING으로 전환한다. 없으면 null.</summary>
    public Job? TryAcquireLease(TimeSpan leaseDuration)
    {
        var now = DateTimeOffset.UtcNow;
        var until = now.Add(leaseDuration).ToString("o");

        using var select = _db.Connection.CreateCommand();
        select.CommandText = """
            SELECT job_id FROM jobs
            WHERE (state = 'QUEUED')
               OR (state = 'RUNNING' AND lease_until_utc IS NOT NULL AND lease_until_utc < $now)
            ORDER BY priority DESC, job_id
            LIMIT 1;
            """;
        select.Parameters.AddWithValue("$now", now.ToString("o"));
        var jobId = select.ExecuteScalar() as string;
        if (jobId is null)
        {
            return null;
        }

        using var update = _db.Connection.CreateCommand();
        update.CommandText = """
            UPDATE jobs
            SET state = 'RUNNING', attempts = attempts + 1, lease_until_utc = $until
            WHERE job_id = $id AND (state = 'QUEUED' OR state = 'RUNNING');
            """;
        update.Parameters.AddWithValue("$until", until);
        update.Parameters.AddWithValue("$id", jobId);
        update.ExecuteNonQuery();
        return Get(jobId);
    }

    /// <summary>
    /// N4-02 — 멱등 키로 작업을 획득한다(단일 worker 경로). QUEUED 또는 lease 만료 RUNNING이면
    /// RUNNING 전환(attempts+1) 후 반환, 다른 worker가 유효 lease로 보유 중이면 null, Succeeded/Failed면
    /// 현재 상태 그대로 반환한다.
    /// </summary>
    public Job? TryAcquireLeaseByIdempotencyKey(string idempotencyKey, TimeSpan leaseDuration)
    {
        var job = FindByIdempotencyKey(idempotencyKey);
        if (job is null)
        {
            return null;
        }
        var now = DateTimeOffset.UtcNow;
        var acquirable = job.State == JobState.Queued
            || (job.State == JobState.Running
                && job.LeaseUntilUtc is not null
                && DateTimeOffset.Parse(job.LeaseUntilUtc, System.Globalization.CultureInfo.InvariantCulture) < now);
        if (!acquirable)
        {
            return job; // Succeeded/Failed 또는 유효 lease 보유 중
        }

        var until = now.Add(leaseDuration).ToString("o");
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            UPDATE jobs SET state = 'RUNNING', attempts = attempts + 1, lease_until_utc = $until
            WHERE job_id = $id AND (state = 'QUEUED' OR state = 'RUNNING');
            """;
        cmd.Parameters.AddWithValue("$until", until);
        cmd.Parameters.AddWithValue("$id", job.JobId);
        cmd.ExecuteNonQuery();
        return Get(job.JobId);
    }

    /// <summary>N4-02 — 취소·중단된 RUNNING 작업을 QUEUED로 되돌린다(lease 폐기 — 재실행 대상).</summary>
    public void ResetToQueued(string jobId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            UPDATE jobs SET state = 'QUEUED', lease_until_utc = NULL
            WHERE job_id = $id AND state IN ('QUEUED', 'RUNNING');
            """;
        cmd.Parameters.AddWithValue("$id", jobId);
        cmd.ExecuteNonQuery();
    }

    public void UpdateCheckpoint(string jobId, string checkpoint)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE jobs SET checkpoint = $cp WHERE job_id = $id;";
        cmd.Parameters.AddWithValue("$cp", checkpoint);
        cmd.Parameters.AddWithValue("$id", jobId);
        cmd.ExecuteNonQuery();
    }

    public void Complete(string jobId) => SetState(jobId, JobState.Succeeded);

    public void Fail(string jobId, string errorCode)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE jobs SET state = 'FAILED', error_code = $err, lease_until_utc = NULL WHERE job_id = $id;";
        cmd.Parameters.AddWithValue("$err", errorCode);
        cmd.Parameters.AddWithValue("$id", jobId);
        cmd.ExecuteNonQuery();
    }

    public Job? FindByIdempotencyKey(string key)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM jobs WHERE idempotency_key = $key LIMIT 1;";
        cmd.Parameters.AddWithValue("$key", key);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? Map(reader) : null;
    }

    public Job? Get(string jobId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM jobs WHERE job_id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", jobId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? Map(reader) : null;
    }

    private void SetState(string jobId, JobState state)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE jobs SET state = $s, lease_until_utc = NULL WHERE job_id = $id;";
        cmd.Parameters.AddWithValue("$s", state.ToString().ToUpperInvariant());
        cmd.Parameters.AddWithValue("$id", jobId);
        cmd.ExecuteNonQuery();
    }

    private static Job Map(SqliteDataReader r) => new(
        r.GetString(r.GetOrdinal("job_id")),
        r.GetString(r.GetOrdinal("kind")),
        r.GetString(r.GetOrdinal("idempotency_key")),
        ParseState(r.GetString(r.GetOrdinal("state"))),
        (int)(long)r[r.GetOrdinal("priority")],
        (int)(long)r[r.GetOrdinal("attempts")],
        r[r.GetOrdinal("lease_until_utc")] as string,
        r[r.GetOrdinal("checkpoint")] as string,
        r[r.GetOrdinal("error_code")] as string,
        r[r.GetOrdinal("generation")] is int or long ? (int)(long)r[r.GetOrdinal("generation")] : null);

    private static JobState ParseState(string s) => s switch
    {
        "QUEUED" => JobState.Queued,
        "RUNNING" => JobState.Running,
        "SUCCEEDED" => JobState.Succeeded,
        "FAILED" => JobState.Failed,
        "CANCELED" => JobState.Canceled,
        _ => throw new FormatException($"알 수 없는 job 상태: {s}"),
    };
}

using Archive.Domain;
using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Unit;

public class StorageTests : IDisposable
{
    private readonly string _path = Path.Combine(
        Path.GetTempPath(), "vag-t011", Guid.NewGuid().ToString("N") + ".db");
    private readonly Database _db;
    private readonly JobStore _jobs;

    public StorageTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        _db = Database.Open(_path);
        _jobs = new JobStore(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { File.Delete(_path); } catch { }
    }

    [Fact]
    public void 초기화는_멱등하다_버전은_1이다()
    {
        // 생성자에서 이미 1회 실행, 같은 파일 재오픈으로 2회차 실행
        using var again = Database.Open(_path);
        Assert.Equal(1, again.AppliedSchemaVersion());
        Assert.Equal(Database.CurrentSchemaVersion, _db.AppliedSchemaVersion());
    }

    [Fact]
    public void WAL과_synchronous_FULL이_설정된다()
    {
        Assert.Equal("wal", _db.Pragma("journal_mode"));
        Assert.Equal("2", _db.Pragma("synchronous")); // 2 = FULL
        Assert.Equal("1", _db.Pragma("foreign_keys"));
    }

    [Fact]
    public void 외래키_위반은_거부된다()
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "INSERT INTO paths(path_id, file_id, normalized_path, original_path) VALUES (1, 99999, 'a', 'b');";
        Assert.ThrowsAny<SqliteException>(() => cmd.ExecuteNonQuery());
    }

    [Fact]
    public void 동일_idempotency_key의_재등록은_거부된다()
    {
        _jobs.Enqueue("scan", "gen-1");
        Assert.Throws<InvalidOperationException>(() => _jobs.Enqueue("scan", "gen-1"));
    }

    [Fact]
    public void idempotency_key로_기존_작업을_재조회한다()
    {
        var created = _jobs.Enqueue("scan", "gen-1");
        var found = _jobs.FindByIdempotencyKey("gen-1");
        Assert.NotNull(found);
        Assert.Equal(created.JobId, found.JobId);
        Assert.Equal(JobState.Queued, found.State);
    }

    [Fact]
    public void lease를_획득하면_RUNNING이되고_attempts가_증가한다()
    {
        var job = _jobs.Enqueue("hash", "k1");
        var acquired = _jobs.TryAcquireLease(TimeSpan.FromMinutes(1));
        Assert.NotNull(acquired);
        Assert.Equal(job.JobId, acquired.JobId);
        Assert.Equal(JobState.Running, acquired.State);
        Assert.Equal(1, acquired.Attempts);
        Assert.NotNull(acquired.LeaseUntilUtc);
    }

    [Fact]
    public void lease만료_작업은_다른_worker가_재획득한다_resume()
    {
        var job = _jobs.Enqueue("hash", "k2");
        _jobs.TryAcquireLease(TimeSpan.FromMilliseconds(50)); // worker 1 — 곧 만료
        Thread.Sleep(120); // lease 만료 유도
        var reacquired = _jobs.TryAcquireLease(TimeSpan.FromMinutes(1)); // worker 2
        Assert.NotNull(reacquired);
        Assert.Equal(job.JobId, reacquired.JobId);
        Assert.Equal(2, reacquired.Attempts);
    }

    [Fact]
    public void checkpoint는_갱신_후_조회에_일치한다_resume()
    {
        var job = _jobs.Enqueue("fingerprint", "k3");
        _jobs.TryAcquireLease(TimeSpan.FromMinutes(1));
        _jobs.UpdateCheckpoint(job.JobId, """{"file_index": 42}""");
        Assert.Equal("""{"file_index": 42}""", _jobs.Get(job.JobId)?.Checkpoint);
    }

    [Fact]
    public void 완료된_작업은_SUCCEEDED가_되고_lease가_비워진다()
    {
        var job = _jobs.Enqueue("hash", "k4");
        _jobs.TryAcquireLease(TimeSpan.FromMinutes(1));
        _jobs.Complete(job.JobId);
        var done = _jobs.Get(job.JobId);
        Assert.Equal(JobState.Succeeded, done?.State);
        Assert.Null(done?.LeaseUntilUtc);
    }

    [Fact]
    public void backup은_작업_데이터를_보존한다()
    {
        _jobs.Enqueue("scan", "bk-1");
        _jobs.Enqueue("scan", "bk-2");
        var dest = Path.Combine(Path.GetDirectoryName(_path)!, "backup-" + Guid.NewGuid().ToString("N") + ".db");
        _db.BackupTo(dest);
        try
        {
            using var restored = Database.Open(dest);
            var store = new JobStore(restored);
            Assert.NotNull(store.FindByIdempotencyKey("bk-1"));
            Assert.NotNull(store.FindByIdempotencyKey("bk-2"));
        }
        finally
        {
            try { File.Delete(dest); } catch { }
        }
    }

    [Fact]
    public void FileVersionId는_Domain과_함께_저장_조회된다()
    {
        // Domain 타입과 Storage 스키마의 결합이 정상 동작하는지 최소 확인
        var versionId = new FileVersionId(Guid.NewGuid()).Value.ToString();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO volumes(volume_id) VALUES ($v);
            INSERT INTO files(file_id, volume_id, state) VALUES (1, $v, 'normal');
            INSERT INTO file_versions(version_id, file_id, size_bytes, modified_utc, created_at_utc, stable_state)
            VALUES ($ver, 1, 123, $m, $m, 'stable');
            """;
        cmd.Parameters.AddWithValue("$v", "vol-1");
        cmd.Parameters.AddWithValue("$ver", versionId);
        cmd.Parameters.AddWithValue("$m", DateTimeOffset.UtcNow.ToString("o"));
        cmd.ExecuteNonQuery();

        using var check = _db.Connection.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM file_versions WHERE version_id = $ver;";
        check.Parameters.AddWithValue("$ver", versionId);
        Assert.Equal(1L, (long)(check.ExecuteScalar() ?? 0L));
    }
}

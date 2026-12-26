using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

/// <summary>한 실행의 대칭 후보 쌍을 제한된 버퍼로 병합한다. 영구 DB와 연결을 공유하지 않는다.</summary>
internal sealed class DiskCandidatePairs : IDisposable
{
    private readonly Dictionary<(int A, int B), int> _buffer = [];
    private readonly int _limit;
    private readonly FileStream _lease;
    private readonly SqliteConnection _db = new();
    private bool _complete;
    internal string DirectoryPath { get; } = "";
    internal long Count { get; private set; }
    internal Exception? CleanupError { get; private set; }

    internal DiskCandidatePairs(string databasePath, int bufferSize = 8192)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferSize);
        _limit = bufferSize;
        var key = Path.GetFullPath(databasePath);
        if (OperatingSystem.IsWindows()) key = key.ToUpperInvariant();
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        _lease = new FileStream(Path.Combine(Path.GetTempPath(), $"vag-{id}.lock"),
            FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        try
        {
            DirectoryPath = Directory.CreateTempSubdirectory("vag-pairs-").FullName;
            OpenStore();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void OpenStore()
    {
        CheckSpace(DirectoryPath);
        _db.ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(DirectoryPath, "pairs.db"), Pooling = false
        }.ToString();
        _db.Open();
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "CREATE TABLE pairs(a INTEGER,b INTEGER,d INTEGER NOT NULL,PRIMARY KEY(a,b)) WITHOUT ROWID";
        cmd.ExecuteNonQuery();
    }

    private const long Reserve = 10L << 30;

    internal static bool AllowsFullRun(long maxPairs, long bytesPerPair, long free) =>
        maxPairs is > 0 and <= int.MaxValue && bytesPerPair > 0 && free >= Reserve &&
        bytesPerPair <= (free - Reserve) / 2 / maxPairs;

    internal static void CheckSpace(string path)
    {
        if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace < Reserve)
            throw new IOException("후보 처리에 필요한 예비 공간 10GiB가 부족합니다.");
    }

    internal void Add(int a, int b, int distance, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_complete) throw new InvalidOperationException("집계가 종료되었습니다.");
        if (a == b) return;
        var key = a < b ? (a,b) : (b,a);
        if (!_buffer.TryGetValue(key, out var prior) || distance < prior)
            _buffer[key] = distance;
        if (_buffer.Count >= _limit) Flush(ct);
    }

    private void Flush(CancellationToken ct)
    {
        if (_buffer.Count == 0) return;
        CheckSpace(DirectoryPath);
        using var tx = _db.BeginTransaction();
        using var cmd = _db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO pairs VALUES($a,$b,$d)
            ON CONFLICT(a,b) DO UPDATE SET d=excluded.d WHERE excluded.d < pairs.d
            """;
        var a = cmd.Parameters.Add("$a", SqliteType.Integer);
        var b = cmd.Parameters.Add("$b", SqliteType.Integer);
        var d = cmd.Parameters.Add("$d", SqliteType.Integer);
        foreach (var (key, distance) in _buffer)
        {
            ct.ThrowIfCancellationRequested();
            a.Value = key.A;
            b.Value = key.B;
            d.Value = distance;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        _buffer.Clear();
    }

    internal void Complete(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Flush(ct);
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM pairs";
        Count = (long)cmd.ExecuteScalar()!;
        _complete = true;
    }

    internal IEnumerable<(int A, int B, int Distance)> Read(CancellationToken ct)
    {
        if (!_complete) throw new InvalidOperationException("집계가 끝나지 않았습니다.");
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT a,b,d FROM pairs ORDER BY a,b";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            yield return (reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
        }
    }

    public void Dispose()
    {
        try
        {
            _db.Dispose();
            if (DirectoryPath.Length == 0) return;
            foreach (var name in new[] { "pairs.db-journal", "pairs.db-wal", "pairs.db-shm", "pairs.db" })
                File.Delete(Path.Combine(DirectoryPath, name));
            Directory.Delete(DirectoryPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException)
        {
            CleanupError = error;
            System.Diagnostics.Trace.TraceWarning("후보 임시 DB 정리 실패: {0}", error.GetType().Name);
        }
        finally { _lease.Dispose(); }
    }
}

using Archive.Application;
using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Unit;

public sealed class N404DiskCandidateTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("vag-disk-test-").FullName;
    private readonly Database _db;

    public N404DiskCandidateTests()
    {
        _db = Database.Open(Path.Combine(_root, "test.db"));
        N404LshTopKTests.Seed(_db, 5, 0);
        Exec("UPDATE fingerprints SET blob_ref='0000000000000003' WHERE version_id='v-003';" +
             "UPDATE fingerprints SET blob_ref='ffffffffffffffff' WHERE version_id='v-004';");
    }

    public void Dispose()
    {
        _db.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private void Exec(string sql)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private List<(string, string, double, string)> Rows()
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT version_a,version_b,retrieval_score,state FROM candidate_edges ORDER BY version_a,version_b,source_flags";
        using var r = cmd.ExecuteReader();
        var rows = new List<(string,string,double,string)>();
        while (r.Read()) rows.Add((r.GetString(0),r.GetString(1),r.GetDouble(2),r.GetString(3)));
        return rows;
    }

    [Fact]
    public void MatchesMemory()
    {
        var index = new CandidateIndex(16, 4, 65536);
        var data = FrameHashStore.LoadCurrent(_db, 1);
        foreach (var (id, frames) in data)
            foreach (var f in frames) index.AddFrame(id, f.FrameIndex, f.Hash);
        var expected = new List<(string,string,double,string)>();
        foreach (var (id, frames) in data)
        {
            var all = index.FindCandidates(frames[0].Hash, 24, data.Count);
            var limited = index.FindCandidates(frames[0].Hash, 24, 2);
            Assert.Equal(all.Hits.Take(2), limited.Hits);
            Assert.Equal(all.Hits.Count > 2, limited.TopKTruncated);
            foreach (var hit in all.Hits.Where(x => string.CompareOrdinal(id, x.VersionId) < 0))
                expected.Add((id, hit.VersionId, hit.MinHamming, FingerprintCandidateSearcher.EdgeState));
        }
        expected.Sort();
        Assert.Equal(6L, new FingerprintCandidateSearcher(_db).SearchDisk(1, default));
        Assert.Equal(expected, Rows());
    }

    [Fact]
    public void PreservesExisting()
    {
        Exec("INSERT INTO candidate_edges(version_a,version_b,source_flags,retrieval_score,state) VALUES " +
             "('v-000','v-001','visual-lsh',7,'VERIFIED'),('v-000','v-002','other',8,'OTHER')");
        var search = new FingerprintCandidateSearcher(_db);
        Assert.Equal(6L, search.SearchDisk(2, default));
        var rows = Rows();
        Assert.Equal(7, rows.Count);
        Assert.Contains(("v-000","v-001",7d,"VERIFIED"), rows);
        Assert.Contains(("v-000","v-002",8d,"OTHER"), rows);
        Assert.Equal(6L, search.SearchDisk(2, default));
        Assert.Equal(rows, Rows());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Rollback(bool cancel)
    {
        using var cts = new CancellationTokenSource();
        _db.Connection.CreateFunction("stop_search", () => { cts.Cancel(); return 1; });
        string stop = cancel ? "stop_search()" : "RAISE(ABORT,'test')";
        Exec($"CREATE TEMP TRIGGER stop AFTER INSERT ON candidate_edges WHEN new.edge_id=2 BEGIN SELECT {stop}; END;");
        var before = Rows();
        void Run() => new FingerprintCandidateSearcher(_db).SearchDisk(2, cts.Token);
        if (cancel) Assert.Throws<OperationCanceledException>(Run);
        else Assert.Throws<SqliteException>(Run);
        Assert.Equal(before, Rows());
    }

    [Fact]
    public void MergeAcrossFlushes()
    {
        using var store = new DiskCandidatePairs(Guid.NewGuid().ToString(), 1);
        store.Add(2, 1, 9, default);
        store.Add(1, 2, 4, default);
        store.Add(2, 1, 7, default);
        store.Complete(default);
        Assert.Equal(1L, store.Count);
        Assert.Equal((1, 2, 4), Assert.Single(store.Read(default)));
    }

    [Fact]
    public void CleanupPreservesCancellationAndUnownedFiles()
    {
        var store = new DiskCandidatePairs(Guid.NewGuid().ToString());
        var foreign = Path.Combine(store.DirectoryPath, "foreign");
        try
        {
            File.WriteAllText(foreign, "keep");
            Assert.Throws<OperationCanceledException>(() =>
            {
                using (store) store.Complete(new CancellationToken(true));
            });
            Assert.True(File.Exists(foreign));
            Assert.NotNull(store.CleanupError);
        }
        finally
        {
            if (File.Exists(foreign)) File.Delete(foreign);
            if (Directory.Exists(store.DirectoryPath)) Directory.Delete(store.DirectoryPath);
        }
    }

    [Fact]
    public void IsolatedCleanup()
    {
        var id = Guid.NewGuid().ToString();
        using var other = new DiskCandidatePairs(id + "b", 2);
        string? dir = null;
        Assert.Throws<OperationCanceledException>(() =>
        {
            using var store = new DiskCandidatePairs(id, 2);
            dir = store.DirectoryPath;
            Assert.True(Directory.Exists(dir));
            Assert.Throws<IOException>(() => new DiskCandidatePairs(id, 2));
            store.Complete(new CancellationToken(true));
        });
        Assert.False(Directory.Exists(dir));
        Assert.True(Directory.Exists(other.DirectoryPath));
        using var retry = new DiskCandidatePairs(id, 2);
    }
}

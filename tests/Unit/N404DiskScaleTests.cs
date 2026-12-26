using Archive.Application;
using Archive.Storage;
using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using Xunit.Abstractions;

namespace Unit;

public sealed class N404DiskScaleTests(ITestOutputHelper output)
{
    [Fact]
    public void PackedRoundTrip()
    {
        string[] ids = ["a", "나", "z"];
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        using var reader = new BinaryReader(data);
        (int A,int B,int Distance)[] pairs = [(0,1,0),(0,2,24),(1,2,3)];
        Pack(writer, ids, pairs, pairs.Length);
        data.Position = 0;
        Assert.Equal(pairs, Unpack(reader, ids).ToArray());
        data.SetLength(data.Length - 1);
        data.Position = 0;
        Assert.Throws<EndOfStreamException>(() => Unpack(reader, ids).ToArray());
    }

    // 실험 전용: 정렬된 신규 후보의 간격과 거리만 저장한다. 승격 상태가 있는 본 DB 대체용이 아니다.
    private static void Pack(BinaryWriter writer, string[] ids,
        IEnumerable<(int A,int B,int Distance)> pairs, long count)
    {
        writer.Write(ids.Length);
        foreach (var id in ids) writer.Write(id);
        writer.Write(count);
        long previous = -1;
        foreach (var (a,b,d) in pairs)
        {
            long key = (long)a * ids.Length + b;
            if (a < 0 || a >= b || b >= ids.Length || key <= previous || d is < 0 or > 24)
                throw new InvalidDataException();
            writer.Write7BitEncodedInt64(checked((key - previous - 1) * 32 + d));
            previous = key;
        }
    }

    private static IEnumerable<(int A,int B,int Distance)> Unpack(BinaryReader reader, string[] ids)
    {
        if (reader.ReadInt32() != ids.Length) throw new InvalidDataException();
        foreach (var id in ids)
            if (reader.ReadString() != id) throw new InvalidDataException();
        long count = reader.ReadInt64();
        if (count < 0 || count > (long)ids.Length * (ids.Length - 1) / 2) throw new InvalidDataException();
        long key = -1;
        for (long i = 0; i < count; i++)
        {
            long value = reader.Read7BitEncodedInt64();
            key = checked(key + 1 + (value >> 5));
            if (value < 0 || (value & 31) > 24 || key >= (long)ids.Length * ids.Length ||
                key / ids.Length >= key % ids.Length) throw new InvalidDataException();
            yield return ((int)(key / ids.Length), (int)(key % ids.Length), (int)(value & 31));
        }
        if (reader.BaseStream.Position != reader.BaseStream.Length) throw new InvalidDataException();
    }

    private void CheckPacked(string path, DiskCandidatePairs store, string[] ids)
    {
        var clock = Stopwatch.StartNew();
        using (var writer = new BinaryWriter(File.Open(path, FileMode.CreateNew, FileAccess.Write)))
            Pack(writer, ids, store.Read(default), store.Count);
        var writeMs = clock.ElapsedMilliseconds;
        clock.Restart();
        using var reader = new BinaryReader(File.OpenRead(path));
        Assert.True(store.Read(default).SequenceEqual(Unpack(reader, ids)));
        output.WriteLine($"PACK bytes={reader.BaseStream.Length} writeMs={writeMs} compareMs={clock.ElapsedMilliseconds}");
    }

    [Fact]
    public void Budget()
    {
        const long reserve = 10L << 30;
        Assert.False(DiskCandidatePairs.AllowsFullRun(1, 0, long.MaxValue));
        Assert.False(DiskCandidatePairs.AllowsFullRun(1, 10, reserve + 19));
        Assert.False(DiskCandidatePairs.AllowsFullRun(2, long.MaxValue, long.MaxValue));
        Assert.False(DiskCandidatePairs.AllowsFullRun(4_999_950_000, 1, long.MaxValue));
        Assert.True(DiskCandidatePairs.AllowsFullRun(1, 10, reserve + 20));
    }

    [Fact, Trait("Category", "Load")]
    public void TenThousand() => Run(1000, 0, 1, 473539, 475459);

    [Fact, Trait("Category", "Load")]
    public void HundredThousandSample() => Run(10000, 5000, 100, 4696, 4708);

    [Fact, Trait("Category", "Load")]
    public void MillionSample() => Run(100000, 9000, 1000, 4715, 4732);

    private void Run(int versions, int offset, int stride, int expected, int oracle)
    {
        var dir = Directory.CreateTempSubdirectory("vag-scale-");
        try
        {
            var path = Path.Combine(dir.FullName, "results.db");
            using var db = Database.Open(path);
            using var store = new DiskCandidatePairs(path);
            var ids = Enumerable.Range(0,versions).Select(i => $"v-{i:D6}").ToArray();
            SeedCurrent(db, versions);
            var index = new CandidateIndex(16,4,65536);
            var sources = new Dictionary<ulong,List<int>>();
            Build(index, ids, offset, stride, sources);
            Assert.Equal(160L * versions, index.PostingCount);
            var search = new FingerprintCandidateSearcher(db);
            var clock = Stopwatch.StartNew();
            search.CollectDisk(index, ids, sources, store, default);
            var collect = clock.Elapsed.TotalSeconds;
            Assert.Equal((0L,0L), search.DiskWarnings);
            Assert.Equal(expected, store.Read(default).LongCount(p => p.A % stride == 0 && p.B % stride == 0));
            clock.Restart();
            search.SaveDisk(ids, store, default);
            var save = clock.Elapsed.TotalSeconds;
            Report(dir, db, store, versions, collect, save, expected, oracle);
            CheckPacked(Path.Combine(dir.FullName, "candidate.pack"), store, ids);
        }
        finally { dir.Delete(true); }
    }

    private static void Build(CandidateIndex index, string[] ids, int offset, int stride,
        Dictionary<ulong,List<int>> sources)
    {
        for (var v = 0; v < ids.Length; v++)
        {
            var copy = offset == 0 && v <= 29 && v % 7 == 1;
            for (int f = 0; f < 10; f++)
            {
                var seed = BitConverter.GetBytes(42).Concat(BitConverter.GetBytes(copy ? v-1 : v))
                    .Concat(BitConverter.GetBytes(f + offset)).ToArray();
                var h = BitConverter.ToUInt64(SHA256.HashData(seed),0);
                if (copy) h ^= 0x0F0000000000000FUL;
                index.AddFrame(ids[v], f, h);
                if (v % stride == 0) sources.Add(h, [v]);
            }
        }
    }

    private static void SeedCurrent(Database db, int versions)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO volumes(volume_id,online,last_seen_utc) VALUES ('test',1,'2026-12-22');
            WITH RECURSIVE n(i) AS (VALUES(0) UNION ALL SELECT i+1 FROM n WHERE i+1<$count)
            INSERT INTO files(volume_id,current_version,state) SELECT 'test',printf('v-%06d',i),'online' FROM n;
            """;
        cmd.Parameters.AddWithValue("$count", versions);
        cmd.ExecuteNonQuery();
    }

    private void Report(DirectoryInfo dir, Database db, DiskCandidatePairs store, int versions,
        double collect, double save, int expected, int oracle)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM candidate_edges";
        Assert.Equal(store.Count, (long)cmd.ExecuteScalar()!);
        var watch = Stopwatch.StartNew();
        Assert.Equal(1024, CrossValidationRunner.CandidatePairs(db).Take(1024).Count());
        watch.Stop();
        Assert.True(watch.Elapsed.TotalSeconds < 10, $"Stage 8 두 페이지 조회 {watch.Elapsed}");
        long temp = new DirectoryInfo(store.DirectoryPath).GetFiles().Sum(f => f.Length);
        long result = dir.GetFiles().Sum(f => f.Length);
        var free = new DriveInfo(dir.Root.FullName).AvailableFreeSpace;
        var upper = (long)versions * (versions - 1) / 2;
        var allowed = DiskCandidatePairs.AllowsFullRun(upper, (temp + result + store.Count - 1) / store.Count, free);
        using var process = Process.GetCurrentProcess();
        output.WriteLine($"SCALE {versions} recall={expected}/{oracle} pairs={store.Count} collect={collect:F2} save={save:F2}");
        output.WriteLine($"SPACE temp={temp} db={result} free={free} ws={process.WorkingSet64} pageMs={watch.ElapsedMilliseconds} allowed={allowed}");
        if (versions == 100000) Assert.False(allowed);
    }
}

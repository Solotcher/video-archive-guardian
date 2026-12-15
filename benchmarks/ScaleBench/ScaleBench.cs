using System.Diagnostics;
using Archive.Application;

// T070 ScaleBench — 10k~50k 합성 규모 실측 (PRD §11.2·§17.2·M18).
// 결과는 stdout과 benchmarks/results/ 파일로 기록된다. 실제 사용자 파일은 접근하지 않는다.

var version = new MediaWorker().ProbeFfmpeg();
var stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmmss");
var resultsDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "results");
Directory.CreateDirectory(resultsDir);
var reportPath = Path.Combine(resultsDir, $"scale-bench-{stamp}.txt");
var report = new List<string>
{
    $"ScaleBench — {stamp}",
    $"ffmpeg: {version}",
    $"환경: {Environment.OSVersion}, {Environment.ProcessorCount} cores",
    "",
};

void Log(string line)
{
    Console.WriteLine(line);
    report.Add(line);
}

// ---- 1. CandidateIndex: 10k 버전 × 10 프레임 = 100k 해시 ----
Log("== CandidateIndex 10k 버전 × 10 프레임 (100k 해시, 8밴드×8비트) ==");
var index = new CandidateIndex(bands: 8, width: 8);
var rng = new Random(20261215);
var hashes = new List<(string Version, int Frame, ulong Hash)>();

var sw = Stopwatch.StartNew();
for (int v = 0; v < 10_000; v++)
{
    for (int f = 0; f < 10; f++)
    {
        var h = rng.NextUInt64();
        index.AddFrame($"v{v}", f, h);
        hashes.Add(($"v{v}", f, h));
    }
}
sw.Stop();
Log($"삽입 wall time: {sw.Elapsed.TotalSeconds:F2}s (100k 프레임)");

var memAfter = GC.GetTotalMemory(forceFullCollection: true);
Log($"관리 메모리(삽입 후, 강제 GC): {memAfter / 1024 / 1024} MB");

// ---- 2. 조회 성능: 100 쿼리 ----
var queries = Enumerable.Range(0, 100).Select(_ => rng.NextUInt64()).ToList();
sw.Restart();
foreach (var q in queries)
{
    _ = index.FindCandidates(q, threshold: 12, topK: 20);
}
sw.Stop();
Log($"조회: 쿼리 100개 총 {sw.Elapsed.TotalMilliseconds:F1}ms → 평균 {sw.Elapsed.TotalMilliseconds / 100:F2}ms/쿼리 (threshold 12)");

// ---- 3. hot key 상태: 밴드 키당 평균 posting ----
// 8밴드×8비트 → 밴드 키 값 공간 256개/밴드. 평균 posting = 100k×8밴드 / (256×8키) = ~390
Log($"PostingCount(밴드 포함 총수): {index.PostingCount:N0} → 키당 평균 ≈ {index.PostingCount / (8 * 256):F0} (상한 4096 이내 예상)");

// ---- 4. brute-force 대비 속도비 ----
var bruteQueries = queries.Take(10).ToList();
sw.Restart();
foreach (var q in bruteQueries)
{
    foreach (var (_, _, h) in hashes)
    {
        _ = System.Numerics.BitOperations.PopCount(h ^ q) <= 12;
    }
}
sw.Stop();
var brutePerQuery = sw.Elapsed.TotalMilliseconds / bruteQueries.Count;
sw.Restart();
foreach (var q in bruteQueries)
{
    _ = index.FindCandidates(q, threshold: 12, topK: 20);
}
sw.Stop();
var indexPerQuery = sw.Elapsed.TotalMilliseconds / bruteQueries.Count;
Log($"brute-force {brutePerQuery:F2}ms/쿼리 vs 인덱스 {indexPerQuery:F2}ms/쿼리 → 속도비 {brutePerQuery / Math.Max(indexPerQuery, 0.001):F1}×");
Log("주의: 소규모(100k)에서는 brute-force도 빠르다 — 인덱스 가치는 메모리·확장성이며 수치는 환경 의존적이다.");

// ---- 5. SQLite: 10k/50k rows ----
Log("");
Log("== SQLite file_versions 10k rows ==");
var dbPath = Path.Combine(Path.GetTempPath(), $"vag-scale-{Guid.NewGuid():N}.db");
using (var db = Archive.Storage.Database.Open(dbPath))
{
    sw.Restart();
    using (var tx = db.Connection.BeginTransaction())
    {
        using var vol = db.Connection.CreateCommand();
        vol.Transaction = tx;
        vol.CommandText = "INSERT INTO volumes(volume_id) VALUES ('vol-bench');";
        vol.ExecuteNonQuery();
        using var f = db.Connection.CreateCommand();
        f.Transaction = tx;
        f.CommandText = "INSERT INTO files(file_id, volume_id, state) VALUES (1, 'vol-bench', 'normal');";
        f.ExecuteNonQuery();
        for (int i = 0; i < 10_000; i++)
        {
            using var cmd = db.Connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO file_versions(version_id, file_id, size_bytes, modified_utc, created_at_utc, stable_state)
                VALUES ($v, 1, $s, $m, $m, 'stable');
                """;
            cmd.Parameters.AddWithValue("$v", Guid.NewGuid().ToString("N"));
            cmd.Parameters.AddWithValue("$s", 1_000_000L + i);
            cmd.Parameters.AddWithValue("$m", DateTimeOffset.UtcNow.ToString("o"));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
    sw.Stop();
    Log($"10k rows 삽입(단일 트랜잭션): {sw.Elapsed.TotalSeconds:F2}s");
}

using (var db2 = Archive.Storage.Database.Open(dbPath))
{
    sw.Restart();
    using var cmd = db2.Connection.CreateCommand();
    cmd.CommandText = "SELECT COUNT(*), SUM(size_bytes) FROM file_versions;";
    _ = cmd.ExecuteScalar();
    sw.Stop();
    Log($"10k rows 전체 집계 조회: {sw.Elapsed.TotalMilliseconds:F1}ms");
}
Log($"DB 파일 크기(10k rows): {new FileInfo(dbPath).Length / 1024} KB");

Log("");
Log("== SQLite 50k rows 확장 ==");
using (var db3 = Archive.Storage.Database.Open(dbPath))
{
    sw.Restart();
    using (var tx = db3.Connection.BeginTransaction())
    {
        for (int i = 10_000; i < 50_000; i++)
        {
            using var cmd = db3.Connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO file_versions(version_id, file_id, size_bytes, modified_utc, created_at_utc, stable_state)
                VALUES ($v, 1, $s, $m, $m, 'stable');
                """;
            cmd.Parameters.AddWithValue("$v", Guid.NewGuid().ToString("N"));
            cmd.Parameters.AddWithValue("$s", 1_000_000L + i);
            cmd.Parameters.AddWithValue("$m", DateTimeOffset.UtcNow.ToString("o"));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
    sw.Stop();
    Log($"+40k rows(누적 50k) 삽입: {sw.Elapsed.TotalSeconds:F2}s");
}
Log($"DB 파일 크기(50k rows): {new FileInfo(dbPath).Length / 1024} KB");
try { File.Delete(dbPath); File.Delete(dbPath + "-wal"); File.Delete(dbPath + "-shm"); } catch { }

// ---- 6. ResourceManager cap 확인 ----
Log("");
Log("== ResourceManager 동시 상한 ==");
var rm = new ResourceManager(globalLimit: 2, perDiskGroupLimit: 1);
var concurrent = 0;
var maxConcurrent = 0;
var tasks = Enumerable.Range(0, 10).Select(async _ =>
{
    using var lease = await rm.AcquireAsync("shared");
    var now = Interlocked.Increment(ref concurrent);
    maxConcurrent = Math.Max(maxConcurrent, now); // 보고서용 근사치 — 경합 시 약간 낮게 기록될 수 있음
    await Task.Delay(20);
    Interlocked.Decrement(ref concurrent);
});
await Task.WhenAll(tasks);
Log($"동시 작업 10개 중 최대 동시 획득: {maxConcurrent} (상한 2 — {(maxConcurrent <= 2 ? "준수" : "위반")})");

File.WriteAllLines(reportPath, report);
Log("");
Log($"[완료] 결과 저장: {reportPath}");

internal static class RandomExtensions
{
    public static ulong NextUInt64(this Random rng)
    {
        var bytes = new byte[8];
        rng.NextBytes(bytes);
        return BitConverter.ToUInt64(bytes, 0);
    }
}

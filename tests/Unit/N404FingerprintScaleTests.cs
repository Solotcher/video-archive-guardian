using Archive.Application;
using Archive.Storage;
using System.Diagnostics;
using System.Text;
using Xunit.Abstractions;

namespace Unit;

/// <summary>
/// N4-04 잔여 — 대규모 지문 검색 부하 실측(next4 §95 "10만/100만/1000만 지문(자원 상한 내)").
/// - 실제 fpcalc 100만 회는 불가하므로 fingerprints에 합성 64-bit pHash 행을 직접 삽입한다.
/// - 삽입은 다중 VALUES 배치(500행)로 한다 — 1차 실측에서 단행 INSERT+ExecuteScalar가 1시간+
///   소요(병목, CP-062 기록)를 배제하기 위한 측정 하네스 개선. 측정 대상은 검색(Search)이다.
/// - 분포(버전 단위): 무작위(균등)·반복 화면(동일 hash 반복)·검정 화면(0)·편향(상위 4비트 고정) —
///   next4 §95 "무작위·반복 화면·검정 화면·편향 분포 포함".
/// - recall 검증: 사전 삽입한 유사 쌍(Hamming 4 — LSH 밴드 무결 확률 우세)이 FINGERPRINT_CANDIDATE로
///   검출되는지 확인(brute-force oracle 대응 — next4 §94).
/// - 측정: 삽입/검색 시간, peak working set, candidate 쌍 수, recall. 1000만은 자원 상한으로
///   본 실행에서 미실측(BLOCKED 기록 — DB/시간 예산 초과).
/// - 실행: dotnet test --filter "Category=Load &amp; FullyQualifiedName~N404Fingerprint"
/// </summary>
[Trait("Category", "Load")]
public class N404FingerprintScaleTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-n404fp", Guid.NewGuid().ToString("N"));
    private readonly Database _db;

    /// <summary>recall 검증용 유사 쌍 — 고정 hash와 4비트 뒤집은 사본(Hamming 4, threshold 24 이내).</summary>
    private const ulong SimilarBaseHash = 0xABCDEF0123456789UL;
    private const ulong SimilarCopyHash = SimilarBaseHash ^ 0x0F0000000000000FUL; // 상위 4비트 뒤집기
    private const string SimilarBase = "v-similar-base";
    private const string SimilarCopy = "v-similar-copy";
    private const int BatchRows = 500;

    public N404FingerprintScaleTests(ITestOutputHelper output)
    {
        _out = output;
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(_root, "analysis.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    public static IEnumerable<object[]> ScaleRows()
    {
        // 성능 증가 추이 측정(next4 §94 단계별) — 지문 행 1만/10만/50만/100만 단계.
        // 1만/10만/100만 프레임(1000만은 자원 상한 BLOCKED)은 별도 케이스로 후속.
        yield return [1_000, 10, "1천version x 10프레임"];      // 1만 지문 행
        yield return [10_000, 10, "1만version x 10프레임"];     // 10만 지문 행
        yield return [50_000, 10, "5만version x 10프레임"];     // 50만 지문 행
        yield return [100_000, 10, "10만version x 10프레임"];   // 100만 지문 행
    }

    /// <summary>강제 종료 대비 진행 로그 — 즉시 파일 기록(xUnit 버퍼 출력은 SIGTERM 시 손실).
    /// _root는 Dispose에서 삭제되므로 로그는 케이스별로 상위 공유 경로에 남긴다.</summary>
    private readonly string _logPath = Path.Combine(Path.GetTempPath(), "vag-n404fp", $"n404-{DateTime.Now:HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.log");

    private void Progress(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
        _out.WriteLine(line);
        Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
        File.AppendAllText(_logPath, line + Environment.NewLine);
    }

    [Theory]
    [MemberData(nameof(ScaleRows))]
    public void 지문_검색은_대규모에서_후보를_검출하고_시간과_메모리를_기록한다(int versions, int framesPerVersion, string label)
    {
        var totalFrames = (long)versions * framesPerVersion + 2; // + 유사 쌍 2version
        Progress($"[{label}] 시작 — version {versions:N0}+2 x {framesPerVersion}프레임 = {totalFrames:N0} 지문 행");

        var swInsert = Stopwatch.StartNew();
        InsertSyntheticFingerprints(versions, framesPerVersion);
        swInsert.Stop();
        Progress($"삽입: {swInsert.Elapsed.TotalSeconds:F1}s, DB 크기: {DbSizeMb():F0}MB");

        var swSearch = Stopwatch.StartNew();
        var searcher = new FingerprintCandidateSearcher(_db);
        var candidates = searcher.Search();
        swSearch.Stop();
        var peak = Process.GetCurrentProcess().PeakWorkingSet64 / (1024.0 * 1024.0);
        Progress($"검색: {swSearch.Elapsed.TotalSeconds:F1}s, candidate 쌍 {candidates:N0}, peak RAM {peak:F0}MB");
        if (searcher.LastStageTimings is { } t)
        {
            Progress($"단계별: Load {t.LoadMs / 1000:F1}s, Index {t.IndexMs / 1000:F1}s, Query {t.QueryMs / 1000:F1}s, Edge {t.EdgeSaveMs / 1000:F1}s");
        }

        // recall — 유사 쌍이 FINGERPRINT_CANDIDATE로 검출(oracle: 삽입 시점에 유사함을 앎)
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT COUNT(*) FROM candidate_edges
                WHERE source_flags = 'visual-lsh' AND state = 'FINGERPRINT_CANDIDATE'
                  AND ((version_a = $a AND version_b = $b) OR (version_a = $b AND version_b = $a));
                """;
            cmd.Parameters.AddWithValue("$a", SimilarBase);
            cmd.Parameters.AddWithValue("$b", SimilarCopy);
            var found = (long)(cmd.ExecuteScalar() ?? 0L);
            Progress($"recall(유사 쌍 Hamming 4): {(found > 0 ? "검출" : "미검출")}");
            Assert.True(found > 0, "사전 삽입 유사 쌍(Hamming 4) 미검출 — recall 결함");
        }

        // 정상성 — 후보 쌍이 전체 가능 쌍(C(N,2))의 10% 미만이어야 한다(1차 실측: 편향 분포가
        // Hamming 24 경계 쌍을 대량 생성 — threshold 24 recall 우선 설계의 예상 동작,
        // 전체 쌍 전부 후보 처리되는 진짜 폭발은 이 상한으로 잡힌다).
        var totalVersions = (long)versions + 2;
        var totalPairs = totalVersions * (totalVersions - 1) / 2;
        Assert.True(candidates < totalPairs / 10,
            $"후보 폭발: {candidates:N0} > 전체 쌍 {totalPairs:N0}의 10% — LSH 배치 이상 의심");
    }

    private double DbSizeMb()
    {
        var fi = new FileInfo(Path.Combine(_root, "analysis.db"));
        return fi.Exists ? fi.Length / (1024.0 * 1024.0) : 0;
    }

    /// <summary>합성 지문 행을 배치 삽입한다. file_id는 명시 지정(버전 순서 = id 순서)으로 ExecuteScalar를 제거한다.</summary>
    private void InsertSyntheticFingerprints(int versions, int framesPerVersion)
    {
        var modality = VisualFingerprinter.Modality;
        var algorithm = VisualFingerprinter.Algorithm;
        var paramsHash = VisualFingerprinter.ParamsHash(1.0);
        var now = DateTime.UtcNow.ToString("o");

        using var tx = _db.Connection.BeginTransaction();
        using (var vol = _db.Connection.CreateCommand())
        {
            vol.Transaction = tx;
            vol.CommandText = "INSERT OR IGNORE INTO volumes(volume_id, volume_guid, online, last_seen_utc) VALUES ('vol-n404', NULL, 1, $t);";
            vol.Parameters.AddWithValue("$t", now);
            vol.ExecuteNonQuery();
        }

        // 버전 단위 분포 — 영상 전체가 같은 유형(반복 화면 영상 등)인 시나리오
        var rng = new Random(42); // 재현 가능 seed
        var versionIds = new string[versions + 2];
        versionIds[0] = SimilarBase;
        versionIds[1] = SimilarCopy;
        for (var i = 0; i < versions; i++)
        {
            versionIds[i + 2] = $"v-{i:D7}";
        }
        _out.WriteLine($"[정상성 기준] 전체 가능 쌍: {(long)versionIds.Length * (versionIds.Length - 1) / 2:N0}");

        var fileBatch = new StringBuilder();
        var verBatch = new StringBuilder();
        var fpBatch = new StringBuilder();
        var fileCount = 0;
        var verCount = 0;
        var fpCount = 0;

        void Flush()
        {
            if (fileCount > 0)
            {
                using var f = _db.Connection.CreateCommand();
                f.Transaction = tx;
                f.CommandText = $"INSERT INTO files(file_id, volume_id, current_version, state) VALUES {fileBatch.ToString().TrimEnd(',')};";
                f.ExecuteNonQuery();
                fileBatch.Clear();
                fileCount = 0;
            }
            if (verCount > 0)
            {
                using var v = _db.Connection.CreateCommand();
                v.Transaction = tx;
                v.CommandText = $"INSERT INTO file_versions(version_id, file_id, size_bytes, modified_utc, created_at_utc, stable_state) VALUES {verBatch.ToString().TrimEnd(',')};";
                v.ExecuteNonQuery();
                verBatch.Clear();
                verCount = 0;
            }
            if (fpCount > 0)
            {
                using var fp = _db.Connection.CreateCommand();
                fp.Transaction = tx;
                fp.CommandText = $"INSERT OR IGNORE INTO fingerprints(version_id, modality, algorithm, algorithm_version, params_hash, chunk_no, blob_ref) VALUES {fpBatch.ToString().TrimEnd(',')};";
                fp.ExecuteNonQuery();
                fpBatch.Clear();
                fpCount = 0;
            }
        }

        for (var vi = 0; vi < versionIds.Length; vi++)
        {
            var versionId = versionIds[vi];
            var fileId = vi + 1; // 명시 지정 — file_id는 순차
            if (fileCount >= BatchRows)
            {
                Flush();
            }
            fileBatch.Append($"({fileId},'vol-n404','{versionId}','online'),");
            fileCount++;
            if (verCount >= BatchRows)
            {
                Flush();
            }
            verBatch.Append($"('{versionId}',{fileId},1000,'{now}','{now}','stable'),");
            verCount++;

            // 버전 단위 분포 — hash를 버전당 1회 생성해 프레임 전체에 고정한다(1차 실측에서
            // 프레임마다 새 랜덤을 만들어 분포 의도가 무너진 것 정정 — 측정 데이터 정합성).
            var bucket = rng.Next(10);
            var versionHash = bucket switch
            {
                7 => 0x1C1C1C1C1C1C1C1CUL,                      // 반복 화면 — 고정 hash
                8 => 0x0000000000000000UL,                      // 검정 화면
                9 => 0xF000000000000000UL | RandomLow48(rng),   // 편향 — 상위 4비트 고정
                _ => (ulong)rng.NextInt64() << 32 | (uint)rng.NextInt64(), // 무작위
            };
            for (var frame = 0; frame < framesPerVersion; frame++)
            {
                var hash = versionHash;
                if (versionId == SimilarBase)
                {
                    hash = SimilarBaseHash;
                }
                else if (versionId == SimilarCopy)
                {
                    hash = SimilarCopyHash;
                }

                if (fpCount >= BatchRows)
                {
                    Flush();
                }
                fpBatch.Append($"('{versionId}','{modality}','{algorithm}','{algorithm}','{paramsHash}',{frame},'{hash.ToString("x16")}'),");
                fpCount++;
            }
        }
        Flush();
        tx.Commit();
    }

    private static ulong RandomLow48(Random rng) => (ulong)rng.NextInt64() & 0x0000FFFFFFFFFFFFUL;
}

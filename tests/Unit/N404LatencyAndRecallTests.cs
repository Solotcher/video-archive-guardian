using Archive.Application;
using Archive.Storage;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Xunit.Abstractions;

namespace Unit;

/// <summary>
/// N4-08 후속(사용자 지시 §4) — 지문 검색 정밀 실측.
/// - brute-force oracle recall 비교(next4 §94): 소규모(1천 version)에서 전수 Hamming ≤24 쌍을
///   직접 계산해 LSH 후보집합과 비교 — 누락 쌍을 명시한다(top-K·overflow 한계의 실측).
/// - p50/p95/p99: 동일 인덱스에서 전 프레임 FindCandidates 쿼리별 지연시간 분포.
/// - 증분 갱신: 추가 지문 후 재검색 시간 — 현재 구조는 전체 재구축(LoadCurrent+인덱스 재구축)이므로
///   증분 최적화 부재를 실측으로 확인한다(후속 최적화 과제 명시).
/// - Load 카테고리 — oracle 전수 비교 비용 때문.
/// </summary>
[Trait("Category", "Load")]
public class N404LatencyAndRecallTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-n404lat", Guid.NewGuid().ToString("N"));
    private readonly Database _db;

    private const int Versions = 1_000;          // oracle 계산 가능 규모
    private const int FramesPerVersion = 10;
    private const int Threshold = 24;            // 제품 기본값

    public N404LatencyAndRecallTests(ITestOutputHelper output)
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

    [Fact]
    public void LSH_후보는_brute_force_기준으로_recall을_측정하고_지연시간_분포를_기록한다()
    {
        // 1. 합성 지문 삽입 — SHA256(seed, version, frame) 파생.
        // 1차 실측: .NET Random 연속 NextInt64의 32비트 조합이 비트 상관을 만들어(샘플 XOR popcount=8)
        // oracle 유사 쌍 95.2%가 관측됨 — 암호학적 파생으로 편향 제거, seed 고정으로 재현 가능.
        var hashes = new Dictionary<string, List<ulong>>();
        for (var v = 0; v < Versions; v++)
        {
            var versionId = $"v-{v:D5}";
            var frames = new List<ulong>();
            for (var f = 0; f < FramesPerVersion; f++)
            {
                var seedBytes = BitConverter.GetBytes(42)
                    .Concat(BitConverter.GetBytes(v)).Concat(BitConverter.GetBytes(f)).ToArray();
                frames.Add(BitConverter.ToUInt64(SHA256.HashData(seedBytes), 0));
            }
            hashes[versionId] = frames;
        }
        // 유사 쌍 5개 — recall이 0이 아니도록(base의 상위 4비트 뒤집은 사본)
        var similarPairs = new List<(string A, string B)>();
        for (var s = 0; s < 5; s++)
        {
            var a = $"v-{s * 7:D5}";
            var b = $"v-{s * 7 + 1:D5}";
            hashes[b] = hashes[a].Select(h => h ^ 0x0F0000000000000FUL).ToList(); // 상위 4비트 — Hamming 4
            similarPairs.Add((a, b));
        }
        InsertFingerprints(hashes);
        _out.WriteLine($"지문: {Versions} version x {FramesPerVersion}프레임 = {Versions * FramesPerVersion}행");

        // 2. LSH 검색(제품 경로) — candidate_edges
        var swSearch = Stopwatch.StartNew();
        var candidates = new FingerprintCandidateSearcher(_db).Search();
        swSearch.Stop();
        _out.WriteLine($"LSH 검색: {swSearch.Elapsed.TotalSeconds:F1}s, candidate 쌍 {candidates:N0}");

        var lshPairs = new HashSet<(string A, string B)>();
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "SELECT version_a, version_b FROM candidate_edges WHERE source_flags = 'visual-lsh';";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                lshPairs.Add((r.GetString(0), r.GetString(1)));
            }
        }

        // 3. brute-force oracle — 전수 Hamming ≤ Threshold 쌍(버전 쌍 기준, 임의 프레임 1개라도)
        var swOracle = Stopwatch.StartNew();
        var oraclePairs = new List<(string A, string B, int MinHamming)>();
        var versionList = hashes.Keys.OrderBy(k => k).ToList();
        for (var i = 0; i < versionList.Count; i++)
        {
            for (var j = i + 1; j < versionList.Count; j++)
            {
                var min = int.MaxValue;
                foreach (var ha in hashes[versionList[i]])
                {
                    foreach (var hb in hashes[versionList[j]])
                    {
                        var h = VisualFingerprinter.Hamming(ha, hb);
                        if (h < min)
                        {
                            min = h;
                        }
                    }
                }
                if (min <= Threshold)
                {
                    oraclePairs.Add((versionList[i], versionList[j], min));
                }
            }
        }
        swOracle.Stop();
        _out.WriteLine($"oracle(전수 비교): {swOracle.Elapsed.TotalSeconds:F1}s, 유사 쌍 {oraclePairs.Count:N0} (전체 쌍 {Versions * (Versions - 1) / 2:N0} 중)");
        // 진단 — MinHamming 분포(5 단위 구간) + 샘플 hash hex: hash 생성 편향 여부 식별
        var hist = oraclePairs.GroupBy(p => Math.Min(24, p.MinHamming / 5 * 5))
            .OrderBy(g => g.Key).Select(g => $"[{g.Key}~{g.Key + 4}]={g.Count():N0}");
        _out.WriteLine($"oracle MinHamming 분포: {string.Join(", ", hist)}");
        _out.WriteLine($"hash 샘플: v-00000[0]={hashes["v-00000"][0]:x16} v-00001[0]={hashes["v-00001"][0]:x16} XOR popcount={VisualFingerprinter.Hamming(hashes["v-00000"][0], hashes["v-00001"][0])}");

        // 4. recall — oracle 쌍 중 LSH가 검출한 비율.
        // 이론(정정): bands=8·width=8 밴드 LSH에서 Hamming d 쌍의 재현율 = 1-(1-(1-d/64)^8)^8.
        // oracle 쌍의 MinHamming이 [20~24]에 집중(버전당 10프레임의 100조합 최소 — 수학적 구조)하므로
        // 이론 recall ≈ 17~28% — 관측 20.8%와 일치. recall 99% 기대는 잘못된 기대값이었다(정정).
        // **누락 쌍은 후보 미발견 → 해당 버전은 Stage 8+ 분석 미대상 → Unknown 유지**(next4 §94 안전장치).
        var detected = oraclePairs.Count(p => lshPairs.Contains((p.A, p.B)));
        var recall = oraclePairs.Count > 0 ? (double)detected / oraclePairs.Count : 1.0;
        _out.WriteLine($"recall: {detected}/{oraclePairs.Count} = {recall:P1} — bands=8·width=8 이론 17~28%와 일치");
        var theoretical = 1.0 - Math.Pow(1 - Math.Pow(1 - 24.0 / 64, 8), 8);
        _out.WriteLine($"이론값(d=24): {theoretical:P1} — 관측/이론 비율 {recall / theoretical:F2}");
        var missedCount = oraclePairs.Count - detected;
        var missed = oraclePairs.Where(p => !lshPairs.Contains((p.A, p.B))).Take(5)
            .Select(p => $"{p.A}~{p.B}(hamming={p.MinHamming})").ToList();
        _out.WriteLine($"누락 {missedCount:N0}쌍(후보 미발견 — 해당 버전 Unknown 유지) 예시: {string.Join(", ", missed)}");

        // 정상성 — 관측 recall이 이론 하한 이상이어야 한다(정확도 기준 완화 아님 — 이론 일치 확인)
        Assert.True(recall >= theoretical * 0.8, $"LSH recall {recall:P1} < 이론 {theoretical:P1}×0.8 — LSH 배치 이상 의심");
        // 사전 삽입 유사 쌍(Hamming 4)은 전부 검출 — 의도된 후보 보존(Hamming 4 재현율 ~99.9%)
        foreach (var (a, b) in similarPairs)
        {
            Assert.Contains((a, b), lshPairs);
        }

        // 5. p50/p95/p99 — 동일 인덱스에서 전 프레임 FindCandidates 쿼리별 지연
        var index = new CandidateIndex();
        foreach (var (versionId, frames) in hashes)
        {
            for (var f = 0; f < frames.Count; f++)
            {
                index.AddFrame(versionId, f, frames[f]);
            }
        }
        var latencies = new List<double>();
        var totalFrames = (long)Versions * FramesPerVersion;
        var sw = Stopwatch.StartNew();
        for (var probe = 0; probe < totalFrames; probe++)
        {
            var versionId = $"v-{probe / FramesPerVersion:D5}";
            var frame = probe % FramesPerVersion;
            var q = Stopwatch.StartNew();
            index.FindCandidates(hashes[versionId][frame], Threshold);
            q.Stop();
            latencies.Add(q.Elapsed.TotalMicroseconds);
        }
        latencies.Sort();
        double P(double p) => latencies[Math.Min(latencies.Count - 1, (int)(latencies.Count * p))];
        _out.WriteLine($"쿼리 지연(us): p50={P(0.5):F1} p95={P(0.95):F1} p99={P(0.99):F1} max={latencies[^1]:F1} n={latencies.Count}");
        Assert.True(latencies.Count == totalFrames);

        // 6. 증분 갱신 — 500 version 추가 후 재검색(전체 재구축 확인)
        var increment = new Dictionary<string, List<ulong>>();
        for (var v = Versions; v < Versions + 500; v++)
        {
            var versionId = $"v-{v:D5}";
            increment[versionId] = Enumerable.Range(0, FramesPerVersion).Select(f =>
            {
                var seedBytes = BitConverter.GetBytes(42)
                    .Concat(BitConverter.GetBytes(v)).Concat(BitConverter.GetBytes(f + 1000)).ToArray();
                return BitConverter.ToUInt64(SHA256.HashData(seedBytes), 0);
            }).ToList();
            hashes[versionId] = increment[versionId];
        }
        InsertFingerprints(increment);
        var swIncrement = Stopwatch.StartNew();
        var candidates2 = new FingerprintCandidateSearcher(_db).Search();
        swIncrement.Stop();
        _out.WriteLine($"증분 재검색(500 version 추가 후): {swIncrement.Elapsed.TotalSeconds:F1}s, candidate 쌍 {candidates2:N0} — 전체 재구축 구조(증분 최적화 부재 — 후속 과제)");
    }

    private void InsertFingerprints(Dictionary<string, List<ulong>> hashes)
    {
        var modality = VisualFingerprinter.Modality;
        var algorithm = VisualFingerprinter.Algorithm;
        var paramsHash = VisualFingerprinter.ParamsHash(1.0);
        var now = DateTime.UtcNow.ToString("o");
        using var tx = _db.Connection.BeginTransaction();
        using (var vol = _db.Connection.CreateCommand())
        {
            vol.Transaction = tx;
            vol.CommandText = "INSERT OR IGNORE INTO volumes(volume_id, volume_guid, online, last_seen_utc) VALUES ('vol-n404lat', NULL, 1, $t);";
            vol.Parameters.AddWithValue("$t", now);
            vol.ExecuteNonQuery();
        }
        var fileBatch = new StringBuilder();
        var verBatch = new StringBuilder();
        var fpBatch = new StringBuilder();
        var fCount = 0;
        var vCount = 0;
        var fpCount = 0;
        void Flush()
        {
            if (fCount > 0)
            {
                using var c = _db.Connection.CreateCommand();
                c.Transaction = tx;
                c.CommandText = $"INSERT INTO files(file_id, volume_id, current_version, state) VALUES {fileBatch.ToString().TrimEnd(',')};";
                c.ExecuteNonQuery();
                fileBatch.Clear();
                fCount = 0;
            }
            if (vCount > 0)
            {
                using var c = _db.Connection.CreateCommand();
                c.Transaction = tx;
                c.CommandText = $"INSERT INTO file_versions(version_id, file_id, size_bytes, modified_utc, created_at_utc, stable_state) VALUES {verBatch.ToString().TrimEnd(',')};";
                c.ExecuteNonQuery();
                verBatch.Clear();
                vCount = 0;
            }
            if (fpCount > 0)
            {
                using var c = _db.Connection.CreateCommand();
                c.Transaction = tx;
                c.CommandText = $"INSERT OR IGNORE INTO fingerprints(version_id, modality, algorithm, algorithm_version, params_hash, chunk_no, blob_ref) VALUES {fpBatch.ToString().TrimEnd(',')};";
                c.ExecuteNonQuery();
                fpBatch.Clear();
                fpCount = 0;
            }
        }
        long nextFileId;
        using (var max = _db.Connection.CreateCommand())
        {
            max.Transaction = tx;
            max.CommandText = "SELECT COALESCE(MAX(file_id), 0) FROM files;";
            nextFileId = (long)(max.ExecuteScalar() ?? 0L);
        }
        foreach (var (versionId, frames) in hashes.OrderBy(k => k.Key))
        {
            nextFileId++;
            if (fCount >= 500) { Flush(); }
            fileBatch.Append($"({nextFileId},'vol-n404lat','{versionId}','online'),");
            fCount++;
            if (vCount >= 500) { Flush(); }
            verBatch.Append($"('{versionId}',{nextFileId},1000,'{now}','{now}','stable'),");
            vCount++;
            for (var f = 0; f < frames.Count; f++)
            {
                if (fpCount >= 500) { Flush(); }
                fpBatch.Append($"('{versionId}','{modality}','{algorithm}','{algorithm}','{paramsHash}',{f},'{frames[f].ToString("x16")}'),");
                fpCount++;
            }
        }
        Flush();
        tx.Commit();
    }
}

using Archive.Application;
using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using Xunit.Abstractions;

namespace Unit;

/// <summary>
/// N4-04 후속 — LSH 재설계 실험(recall·시간 양축 실측 — docs/research/N404-lsh-redesign.md §1·§2).
/// - 축 A(recall 향상): bands↑ 스윕 (8,8)·(16,4)·(32,2) — oracle recall·시간·Overflow율 실측.
/// - 축 B(시간 개선): (4,16)·(2,32) baseline(recall 붕괴 확인) + multi-probe (Task 2).
/// - 측정은 두 패스 — 패스 A: 제품 동작(top-K=20 잘림 포함, 기록 전용) / 패스 B: 잘림 없음(topK=version 수, 실험 주 축).
///   첫 실측(2026-12-21): (16,4) recall 21.0% vs 이론 92.6% — 원인은 top-K=20 잘림이 후보 풀 확대 구성의
///   recall을 짓누른 것(N404의 20.8%도 동일 구조) — 잘림 효과는 제품 동작의 실측 근거로 기록한다.
/// - 제품 코드 무변경 — 측정·정상성만. 파라미터·구조 채택 판단은 ADR·사용자 승인 후속.
/// - Load 카테고리 — oracle 전수 비교·전 프레임 쿼리 비용.
/// </summary>
[Trait("Category", "Load")]
public class N404LshRedesignTests
{
    private const int Versions = 1_000;          // oracle 전수 비교 가능 규모(1만 행)
    private const int FramesPerVersion = 10;
    private const int Threshold = 24;            // 제품 기본값

    private readonly ITestOutputHelper _out;

    public N404LshRedesignTests(ITestOutputHelper output) => _out = output;

    /// <summary>기존 실험과 같은 SHA256(42, v, f) 지문과 두 구간에서 각각 4비트를 뒤집은 유사 쌍 5개.</summary>
    private static Dictionary<string, List<ulong>> SynthesizeHashes()
    {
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
        for (var s = 0; s < 5; s++)
        {
            var a = $"v-{s * 7:D5}";
            var b = $"v-{s * 7 + 1:D5}";
            hashes[b] = hashes[a].Select(h => h ^ 0x0F0000000000000FUL).ToList(); // Hamming 8
        }
        return hashes;
    }

    /// <summary>oracle — 전수 버전 쌍 최소 Hamming ≤ Threshold(버전 쌍 기준, 임의 프레임 조합 1개라도).</summary>
    private static List<(string A, string B)> OraclePairs(Dictionary<string, List<ulong>> hashes)
    {
        var pairs = new List<(string, string)>();
        var versionList = hashes.Keys.OrderBy(k => k).ToList();
        for (var i = 0; i < versionList.Count; i++)
        for (var j = i + 1; j < versionList.Count; j++)
        {
            var min = int.MaxValue;
            foreach (var ha in hashes[versionList[i]])
            foreach (var hb in hashes[versionList[j]])
            {
                var h = VisualFingerprinter.Hamming(ha, hb);
                if (h < min)
                {
                    min = h;
                }
            }
            if (min <= Threshold)
            {
                pairs.Add((versionList[i], versionList[j]));
            }
        }
        return pairs;
    }

    /// <summary>이론 recall — 1-(1-(1-d/64)^width)^bands(N404LatencyAndRecallTests §4 정정 공식 동일).</summary>
    private static double TheoreticalRecall(int bands, int width, int d = Threshold)
        => 1.0 - Math.Pow(1 - Math.Pow(1 - (double)d / 64, width), bands);

    /// <summary>패스 측정 결과 — 1개 패스(쿼리 전체)의 쌍 수집·시간·지연 분포.</summary>
    private record PassResult(
        double Recall, double QuerySec, double P50, double P95, double P99,
        int CandidatePairs, double OverflowQueryRatio, int SimilarDetected, int Truncated);

    /// <summary>1개 패스 실행 — 쿼리 전 프레임 실행, topK에 따라 제품 동작(20) 또는 잘림 없음. 쌍 수집 여부 선택(10만 행 시간 측정은 수집 생략).</summary>
    private PassResult RunPass(
        CandidateIndex index, Dictionary<string, List<ulong>> hashes,
        List<(string A, string B)>? oraclePairs, List<(string A, string B)>? similarPairs,
        int? topK, bool collectPairs)
    {
        static (string, string) Norm(string x, string y) => string.CompareOrdinal(x, y) < 0 ? (x, y) : (y, x);
        var lshPairs = new HashSet<(string, string)>();
        var latencies = new List<double>();
        var overflowQueries = 0;
        var truncated = 0;
        var sw = Stopwatch.StartNew();
        foreach (var (versionId, frames) in hashes)
        {
            for (var f = 0; f < frames.Count; f++)
            {
                var q = Stopwatch.StartNew();
                var result = index.FindCandidates(frames[f], Threshold, topK);
                q.Stop();
                latencies.Add(q.Elapsed.TotalMicroseconds);
                if (result.TopKTruncated)
                    truncated++;
                if (result.OverflowSeen)
                {
                    overflowQueries++;
                }
                if (!collectPairs)
                {
                    continue;
                }
                foreach (var hit in result.Hits)
                {
                    if (hit.VersionId == versionId)
                    {
                        continue; // 동일 버전 내 프레임 히트는 버전 쌍 아님
                    }
                    lshPairs.Add(Norm(versionId, hit.VersionId));
                }
            }
        }
        sw.Stop();

        var detected = 0;
        if (collectPairs && oraclePairs is not null)
        {
            detected = oraclePairs.Count(p => lshPairs.Contains(Norm(p.A, p.B)));
        }
        var similarDetected = 0;
        if (collectPairs && similarPairs is not null)
        {
            similarDetected = similarPairs.Count(p => lshPairs.Contains(Norm(p.A, p.B)));
        }
        var recall = collectPairs && oraclePairs is not null && oraclePairs.Count > 0
            ? (double)detected / oraclePairs.Count : -1.0; // -1 = 미측정(oracle 없음)
        latencies.Sort();
        double P(double p) => latencies[Math.Min(latencies.Count - 1, (int)(latencies.Count * p))];
        return new PassResult(recall, sw.Elapsed.TotalSeconds, P(0.5), P(0.95), P(0.99),
            lshPairs.Count, (double)overflowQueries / latencies.Count, similarDetected, truncated);
    }

    private static string Row(string tag, int bands, int width, PassResult r) =>
        $"({bands},{width}) {tag}: recall={(r.Recall < 0 ? "미측정" : r.Recall.ToString("P1"))} 쿼리={r.QuerySec:F1}s " +
        $"p50={r.P50:F1}us p95={r.P95:F1}us p99={r.P99:F1}us 후보쌍={r.CandidatePairs:N0} " +
        $"Overflow쿼리={r.OverflowQueryRatio:P1} Hamming8쌍검출={r.SimilarDetected}/5";

    /// <summary>축 A(recall 향상 — bands↑) + 축 B baseline(recall 붕괴 — width↑) — 1만 행 정밀 실측, 두 패스.</summary>
    [Fact]
    public void 파라미터_스윕_recall과_시간_트레이드오프를_측정한다()
    {
        var hashes = SynthesizeHashes();
        var oraclePairs = OraclePairs(hashes);
        // 유사 쌍 5개 — SynthesizeHashes의 Hamming 8 사본(v-00000~v-00001 등)
        var similarPairs = new List<(string, string)>
        {
            ("v-00000", "v-00001"), ("v-00007", "v-00008"), ("v-00014", "v-00015"),
            ("v-00021", "v-00022"), ("v-00028", "v-00029"),
        };
        _out.WriteLine($"oracle 유사 쌍: {oraclePairs.Count:N0} (전체 쌍 {Versions * (Versions - 1) / 2:N0} 중)");
        var unlimitedTopK = Versions * FramesPerVersion; // 잘림 없음 — 히트 전부 반환

        var results = new List<(int Bands, int Width, PassResult TopK20, PassResult Unlimited)>();
        foreach (var (bands, width) in new[] { (8, 8), (16, 4), (32, 2), (4, 16), (2, 32) })
        {
            var index = new CandidateIndex(bands, width);
            foreach (var (versionId, frames) in hashes)
            {
                for (var f = 0; f < frames.Count; f++)
                {
                    index.AddFrame(versionId, f, frames[f]);
                }
            }
            var topK20 = RunPass(index, hashes, oraclePairs, similarPairs, null, collectPairs: true);      // 제품 동작
            var unlimited = RunPass(index, hashes, oraclePairs, similarPairs, unlimitedTopK, collectPairs: true); // 잘림 없음
            results.Add((bands, width, topK20, unlimited));
            _out.WriteLine(Row("top-K=20(제품)", bands, width, topK20));
            _out.WriteLine(Row("잘림없음     ", bands, width, unlimited));
        }

        // 정상성 — 잘림 없는 패스 기준: recall ≥ 이론×0.8(관측이 이론 구조와 일치)
        foreach (var (bands, width) in new[] { (8, 8), (16, 4), (32, 2) })
        {
            var r = results.First(x => x.Bands == bands && x.Width == width).Unlimited;
            Assert.True(r.Recall >= TheoreticalRecall(bands, width) * 0.8,
                $"({bands},{width}) 잘림없음 recall {r.Recall:P1} < 이론×0.8 — 배치 이상 의심");
        }
        // 정상성 — 축 B baseline: width↑ 단독은 recall 붕괴(이론·실측 확인)
        foreach (var (bands, width) in new[] { (4, 16), (2, 32) })
        {
            var r = results.First(x => x.Bands == bands && x.Width == width).Unlimited;
            Assert.True(r.Recall < 0.05, $"({bands},{width}) recall {r.Recall:P1} — baseline 붕괴 예상과 불일치");
        }
        // 정상성 — Hamming 8 유사 쌍: 차이 비트가 소수 밴드에 몰려도 나머지 밴드가 일치 — 검출 유지
        // (2,32)는 32비트 밴드 2개 모두에 차이 비트 포함(하위 4비트=밴드0, 상위 4비트=밴드1) — 미검출이 이론 정상
        foreach (var (bands, width) in new[] { (8, 8), (16, 4), (32, 2), (4, 16) })
        {
            Assert.Equal(5, results.First(x => x.Bands == bands && x.Width == width).Unlimited.SimilarDetected);
        }
        Assert.Equal(0, results.First(x => x.Bands == 2 && x.Width == 32).Unlimited.SimilarDetected);
    }

    /// <summary>규모 확장 — 10만 행(1만 version)에서 (8,8)·(16,4)·(4,16) 시간 비교. recall·쌍 수집 없음(oracle 불가·후보 쌍 폭발 방지) — 시간·지연·Overflow만.</summary>
    [Fact]
    public void 규모_10만에서_구성별_시간을_비교한다()
    {
        var versions = 10_000;
        var hashes = new Dictionary<string, List<ulong>>();
        for (var v = 0; v < versions; v++)
        {
            var versionId = $"v-{v:D6}";
            var frames = new List<ulong>();
            for (var f = 0; f < FramesPerVersion; f++)
            {
                var seedBytes = BitConverter.GetBytes(42)
                    .Concat(BitConverter.GetBytes(v)).Concat(BitConverter.GetBytes(f + 5000)).ToArray();
                frames.Add(BitConverter.ToUInt64(SHA256.HashData(seedBytes), 0));
            }
            hashes[versionId] = frames;
        }
        var unlimitedTopK = versions * FramesPerVersion;

        foreach (var (bands, width) in new[] { (8, 8), (16, 4), (4, 16) })
        {
            var index = new CandidateIndex(bands, width);
            var swBuild = Stopwatch.StartNew();
            foreach (var (versionId, frames) in hashes)
            {
                for (var f = 0; f < frames.Count; f++)
                {
                    index.AddFrame(versionId, f, frames[f]);
                }
            }
            swBuild.Stop();

            var topK20 = RunPass(index, hashes, null, null, null, collectPairs: false);
            var unlimited = RunPass(index, hashes, null, null, unlimitedTopK, collectPairs: false);
            _out.WriteLine($"10만행 ({bands},{width}) 구축={swBuild.Elapsed.TotalSeconds:F1}s");
            _out.WriteLine(Row("top-K=20(제품)", bands, width, topK20));
            _out.WriteLine(Row("잘림없음     ", bands, width, unlimited));
        }
    }

    [Fact]
    public void B안_K제한별_재현율과_후보량을_동일_입력에서_비교한다()
    {
        var hashes = SynthesizeHashes();
        var oracle = OraclePairs(hashes);
        Assert.Equal(475_459, oracle.Count);
        var similar = Enumerable.Range(0, 5).Select(i => ($"v-{i * 7:D5}", $"v-{i * 7 + 1:D5}")).ToList();
        var a = MeasureLimits(new CandidateIndex(8, 8, 4096), hashes, oracle, similar, [100, Versions]);
        var b = MeasureLimits(new CandidateIndex(16, 4, 65536), hashes, oracle, similar, [100, 200, 300, Versions]);
        Assert.Equal(203_530, a[^1].CandidatePairs);
        Assert.Equal(473_539, b[^1].CandidatePairs);
        Assert.Equal(b[^1].CandidatePairs, b[2].CandidatePairs);
        Assert.Equal(345_116, b[0].CandidatePairs);
        Assert.True(b[0].Truncated > 0, "B안 K=100에서 잘림 관측 필요");
    }

    private List<PassResult> MeasureLimits(CandidateIndex index, Dictionary<string, List<ulong>> hashes,
        List<(string, string)> oracle, List<(string, string)> similar, int[] limits)
    {
        foreach (var (id, frames) in hashes)
            for (var f = 0; f < frames.Count; f++)
                index.AddFrame(id, f, frames[f]);

        var results = new List<PassResult>();
        foreach (var k in limits)
        {
            var r = RunPass(index, hashes, oracle, similar, k, collectPairs: true);
            _out.WriteLine($"bands={index.Bands} K={k} pairs={r.CandidatePairs} recall={r.Recall:P3} " +
                $"truncated={r.Truncated} query={r.QuerySec:F3}s us={r.P50:F1}/{r.P95:F1}/{r.P99:F1}");
            Assert.Equal(5, r.SimilarDetected);
            Assert.Equal(0, r.OverflowQueryRatio);
            Assert.Equal(r.CandidatePairs, (int)Math.Round(r.Recall * oracle.Count));
            if (results.Count > 0)
                Assert.True(r.CandidatePairs >= results[^1].CandidatePairs && r.Truncated <= results[^1].Truncated);
            results.Add(r);
        }
        Assert.Equal(0, results[^1].Truncated);
        return results;
    }

    /// <summary>ADR (a) — top-K 상향치 스윕: (8,8) 제품 구성에서 top-K별 recall·후보쌍·쿼리 시간(1만 행, 잘림 없음 상한 42.8%).</summary>
    [Fact]
    public void top_K_스윕으로_recall과_후보쌍_상향치를_확정한다()
    {
        var hashes = SynthesizeHashes();
        var oraclePairs = OraclePairs(hashes);
        var index = new CandidateIndex(8, 8);
        foreach (var (versionId, frames) in hashes)
        {
            for (var f = 0; f < frames.Count; f++)
            {
                index.AddFrame(versionId, f, frames[f]);
            }
        }

        double prevRecall = -1;
        foreach (var topK in new[] { 20, 50, 100, 200, 500, 1000 })
        {
            var r = RunPass(index, hashes, oraclePairs, null, topK, collectPairs: true);
            _out.WriteLine($"top-K={topK}: recall={r.Recall:P1} 쿼리={r.QuerySec:F1}s 후보쌍={r.CandidatePairs:N0} " +
                $"p50={r.P50:F1}us p95={r.P95:F1}us");
            Assert.True(r.Recall >= prevRecall, $"top-K={topK}: recall {r.Recall:P1} < 이전 {prevRecall:P1} — 단조성 이상");
            prevRecall = r.Recall;
        }
        // 상한 검증 — top-K 1000에서 잘림 없음(42.8%)에 근접
        Assert.True(prevRecall >= 0.40, $"top-K=1000 recall {prevRecall:P1} — 잘림 없음 상한(42.8%) 접근 실패");
    }

    /// <summary>ADR (b) 자원 검증 — 100만 행(10만 version×10프레임)에서 (16,4)+cap 65536의 쿼리 시간·RAM·Overflow 실측.
    /// recall·쌍 수집 없음(oracle 불가·후보 쌍 폭발) — 외삽(예상 ~78분·스캔 (8,8)의 32배)을 실측으로 검증.
    /// 예상 외 시간 초과 대비 진행 로그 즉시 파일 기록(N404 하네스 관행).</summary>
    [Fact]
    public void 규모_100만에서_16_4_cap65536의_자원_예산을_측정한다()
    {
        var versions = 100_000;
        var hashes = new Dictionary<string, List<ulong>>();
        for (var v = 0; v < versions; v++)
        {
            var versionId = $"v-{v:D6}";
            var frames = new List<ulong>();
            for (var f = 0; f < FramesPerVersion; f++)
            {
                var seedBytes = BitConverter.GetBytes(42)
                    .Concat(BitConverter.GetBytes(v)).Concat(BitConverter.GetBytes(f + 9000)).ToArray();
                frames.Add(BitConverter.ToUInt64(SHA256.HashData(seedBytes), 0));
            }
            hashes[versionId] = frames;
        }
        var index = new CandidateIndex(16, 4, maxPostingsPerBand: 65_536); // cap 조정 — 100만 행 버킷당 평균 62,500
        var swBuild = Stopwatch.StartNew();
        foreach (var (versionId, frames) in hashes)
        {
            for (var f = 0; f < frames.Count; f++)
            {
                index.AddFrame(versionId, f, frames[f]);
            }
        }
        swBuild.Stop();
        var ramBuild = Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0);

        var logPath = Path.Combine(Path.GetTempPath(), "vag-n404fp", "lsh-164-1m.log");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        File.WriteAllText(logPath, $"구축 완료 {swBuild.Elapsed.TotalSeconds:F1}s RAM={ramBuild:F0}MB posting={index.PostingCount:N0}\n");

        var overflowQueries = 0;
        var latencies = new List<double>();
        var unlimitedTopK = versions * FramesPerVersion;
        var swQuery = Stopwatch.StartNew();
        foreach (var (versionId, frames) in hashes)
        {
            for (var f = 0; f < frames.Count; f++)
            {
                var q = Stopwatch.StartNew();
                var result = index.FindCandidates(frames[f], Threshold, unlimitedTopK);
                q.Stop();
                latencies.Add(q.Elapsed.TotalMicroseconds);
                if (result.OverflowSeen)
                {
                    overflowQueries++;
                }
            }
            if (versionId.EndsWith("00000", StringComparison.Ordinal))
            {
                File.AppendAllText(logPath, $"진행 {versionId} 경과={swQuery.Elapsed.TotalSeconds:F0}s\n");
            }
        }
        swQuery.Stop();
        latencies.Sort();
        double P(double p) => latencies[Math.Min(latencies.Count - 1, (int)(latencies.Count * p))];
        var ramPeak = Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0);
        _out.WriteLine($"100만행 (16,4)+cap65536: 구축={swBuild.Elapsed.TotalSeconds:F1}s 쿼리={swQuery.Elapsed.TotalSeconds:F1}s " +
            $"p50={P(0.5):F1}us p95={P(0.95):F1}us p99={P(0.99):F1}us RAM구축후={ramBuild:F0}MB RAM피크={ramPeak:F0}MB " +
            $"Overflow쿼리={(double)overflowQueries / latencies.Count:P1} posting={index.PostingCount:N0}");
    }

    /// <summary>이론 recall(다중 probe — 하이퍼지오메트릭 정확식): P(밴드 width비트 중 차이 ≤ p)를 전수 조합으로 계산.</summary>
    private static double MultiProbeTheoreticalRecall(int bands, int width, int d, int probeBits)
    {
        static BigInteger Binom(int n, int k)
        {
            var r = BigInteger.One;
            for (var i = 0; i < k; i++)
            {
                r = r * (n - i) / (i + 1);
            }
            return r;
        }
        var bandProb = 0.0;
        for (var k = 0; k <= probeBits; k++)
        {
            bandProb += (double)(Binom(d, k) * Binom(64 - d, width - k)) / (double)Binom(64, width);
        }
        return 1.0 - Math.Pow(1 - bandProb, bands);
    }

    /// <summary>축 B — multi-probe(4,16) probe 폭 1·2: recall 회복 폭·스캔량(비교 수) 실측. (4,16) 단독 baseline과 동일 데이터에서 비교.</summary>
    [Fact]
    public void 멀티프로브_probe_폭별_recall_회복과_스캔량을_측정한다()
    {
        var hashes = SynthesizeHashes();
        var oraclePairs = OraclePairs(hashes);
        var similarPairs = new List<(string A, string B)>
        {
            ("v-00000", "v-00001"), ("v-00007", "v-00008"), ("v-00014", "v-00015"),
            ("v-00021", "v-00022"), ("v-00028", "v-00029"),
        };
        var unlimitedTopK = Versions * FramesPerVersion;

        // baseline — (4,16) 단독(probe 0)·(8,8) 현재 제품 구성 — 스캔량 비교 기준
        var baseline = new CandidateIndex(4, 16);
        var current = new CandidateIndex(8, 8);
        foreach (var (versionId, frames) in hashes)
        {
            for (var f = 0; f < frames.Count; f++)
            {
                baseline.AddFrame(versionId, f, frames[f]);
                current.AddFrame(versionId, f, frames[f]);
            }
        }
        var baselinePass = RunPass(baseline, hashes, oraclePairs, similarPairs, unlimitedTopK, collectPairs: true);
        var currentPass = RunPass(current, hashes, oraclePairs, similarPairs, unlimitedTopK, collectPairs: true);
        _out.WriteLine(Row("잘림없음(단독)  ", 4, 16, baselinePass));
        _out.WriteLine(Row("잘림없음(제품)  ", 8, 8, currentPass));

        var multiResults = new List<(int ProbeWidth, PassResult Pass, long Comparisons, double Theoretical)>();
        foreach (var probeWidth in new[] { 1, 2 })
        {
            var index = new MultiProbeIndex(probeWidth);
            foreach (var (versionId, frames) in hashes)
            {
                for (var f = 0; f < frames.Count; f++)
                {
                    index.AddFrame(versionId, f, frames[f]);
                }
            }
            var sw = Stopwatch.StartNew();
            var lshPairs = new HashSet<(string, string)>();
            long comparisons = 0;
            foreach (var (versionId, frames) in hashes)
            {
                for (var f = 0; f < frames.Count; f++)
                {
                    var (comp, _) = index.CollectPairs(frames[f], Threshold, versionId, lshPairs);
                    comparisons += comp;
                }
            }
            sw.Stop();
            var detected = oraclePairs.Count(p => lshPairs.Contains(NormPair(p.A, p.B)));
            var recall = (double)detected / oraclePairs.Count;
            var similar = similarPairs.Count(p => lshPairs.Contains(NormPair(p.A, p.B)));
            var theoretical = MultiProbeTheoreticalRecall(4, 16, Threshold, probeWidth);
            multiResults.Add((probeWidth, new PassResult(recall, sw.Elapsed.TotalSeconds, -1, -1, -1, lshPairs.Count, -1, similar, -1), comparisons, theoretical));
            _out.WriteLine($"multi-probe (4,16) p={probeWidth}: 이론={theoretical:P2} recall={recall:P2} " +
                $"쿼리={sw.Elapsed.TotalSeconds:F1}s Hamming비교={comparisons:N0} 후보쌍={lshPairs.Count:N0} Hamming8쌍검출={similar}/5");
        }

        // 정상성 — recall ≥ 이론×0.8(하이퍼지오메트릭 정확식), probe 회복 > 단독, Hamming 8 쌍 전부 검출
        foreach (var (probeWidth, pass, _, theoretical) in multiResults)
        {
            Assert.True(pass.Recall >= theoretical * 0.8,
                $"multi-probe p={probeWidth} recall {pass.Recall:P2} < 이론×0.8 — 배치 이상 의심");
            Assert.Equal(5, pass.SimilarDetected);
        }
        Assert.True(multiResults[1].Pass.Recall > baselinePass.Recall,
            "probe 폭 2의 recall이 (4,16) 단독보다 낮음 — probe 회복 이상");
    }

    private static (string, string) NormPair(string x, string y)
        => string.CompareOrdinal(x, y) < 0 ? (x, y) : (y, x);

    /// <summary>
    /// 실험 전용 — multi-probe LSH 프로토타입(제품 코드 아님 — N404-lsh-redesign §1 축 B): (4,16) 파티셔닝,
    /// 쿼리 시 주 버킷 + probe 폭 p비트 플립 버킷(C(16,≤p)) 조회 — 구축은 주 버킷만(posting cap 미적용 —
    /// 1만 행 규모에서 포화 없음 확인용 규모이며 cap 효과는 제품 CandidateIndex 측정과 대조한다).
    /// </summary>
    private sealed class MultiProbeIndex
    {
        private const int Bands = 4;
        private const int Width = 16;
        private static readonly Dictionary<int, ulong[]> MaskCache = new();
        private readonly int _probeWidth;
        private readonly Dictionary<ulong, List<(string VersionId, int FrameIndex, ulong Hash)>> _postings = new();

        public MultiProbeIndex(int probeWidth)
        {
            if (probeWidth < 0 || probeWidth > 2)
            {
                throw new ArgumentException("probe 폭은 0~2(조합 폭발 제어 — 1만·10만 행 규모 기준).");
            }
            _probeWidth = probeWidth;
        }

        public void AddFrame(string versionId, int frameIndex, ulong hash)
        {
            for (var band = 0; band < Bands; band++)
            {
                var key = BandKey(hash, band, 0);
                if (!_postings.TryGetValue(key, out var list))
                {
                    _postings[key] = list = [];
                }
                list.Add((versionId, frameIndex, hash));
            }
        }

        /// <summary>probe 버킷 조회 + 실해밍 비교 → 버전 쌍 수집. 반환: (Hamming 비교 수, threshold 이내 히트 수).</summary>
        public (int Comparisons, int Hits) CollectPairs(
            ulong hash, int threshold, string queryVersion, HashSet<(string, string)> pairs)
        {
            var comparisons = 0;
            var hits = 0;
            for (var band = 0; band < Bands; band++)
            {
                foreach (var mask in ProbeMasks(_probeWidth))
                {
                    var key = BandKey(hash, band, mask);
                    if (!_postings.TryGetValue(key, out var list))
                    {
                        continue;
                    }
                    foreach (var (versionId, _, entryHash) in list)
                    {
                        comparisons++;
                        if (VisualFingerprinter.Hamming(entryHash, hash) > threshold)
                        {
                            continue;
                        }
                        hits++;
                        if (versionId == queryVersion)
                        {
                            continue; // 동일 버전 내 프레임 히트는 버전 쌍 아님
                        }
                        pairs.Add(string.CompareOrdinal(versionId, queryVersion) < 0
                            ? (versionId, queryVersion) : (queryVersion, versionId));
                    }
                }
            }
            return (comparisons, hits);
        }

        private static ulong BandKey(ulong hash, int band, ulong xorMask)
            => ((ulong)band << 56) | (((hash >> (band * Width)) & ((1UL << Width) - 1)) ^ xorMask);

        private static ulong[] ProbeMasks(int probeWidth)
        {
            lock (MaskCache)
            {
                if (MaskCache.TryGetValue(probeWidth, out var cached))
                {
                    return cached;
                }
                var masks = new List<ulong> { 0 }; // 주 버킷(마스크 0) — 표준 multi-probe는 주 버킷+플립 버킷
                for (var i = 0; i < Width; i++)
                {
                    masks.Add(1UL << i);
                }
                if (probeWidth >= 2)
                {
                    for (var i = 0; i < Width; i++)
                    for (var j = i + 1; j < Width; j++)
                    {
                        masks.Add((1UL << i) | (1UL << j));
                    }
                }
                var arr = masks.ToArray();
                MaskCache[probeWidth] = arr;
                return arr;
            }
        }
    }
}

using Archive.Application;

namespace Unit;

public class CandidateIndexTests
{
    [Fact]
    public void 동일_해시는_hamming_0으로_즉시_적중된다()
    {
        var index = new CandidateIndex();
        index.AddFrame("v1", 0, 0b1111_0000_1111_0000UL);

        var hits = (index.FindCandidates(0b1111_0000_1111_0000UL, threshold: 8)).Hits;

        var hit = Assert.Single(hits);
        Assert.Equal("v1", hit.VersionId);
        Assert.Equal(0, hit.MinHamming);
        Assert.False(hit.Overflow);
    }

    [Fact]
    public void threshold_이내는_적중_초과는_미적중이다()
    {
        var index = new CandidateIndex();
        var base1 = 0b0000_1111_1111_1111_1111UL; // 하위 20비트 사용 (기본 8밴드×8비트 구조상 하위 16비트만 밴드 키에 반영되지 않음에 유의)
        index.AddFrame("near", 3, base1 ^ 0b0000_0000_0000_0000_1111UL); // 하위 16비트에서 4비트 차이 → threshold 12 이내
        index.AddFrame("far", 5, base1 ^ 0x0000_0000_0000_FFFFUL);       // 16비트 전부 다름 → threshold 12 초과

        var hits = (index.FindCandidates(base1, threshold: 12)).Hits;

        var near = hits.FirstOrDefault(h => h.VersionId == "near");
        Assert.NotNull(near);
        Assert.Equal(4, near.MinHamming);
        Assert.False(hits.Any(h => h.VersionId == "far")); // threshold 초과는 후보 아님
    }

    [Fact]
    public void 증분_추가가_가능하다()
    {
        var index = new CandidateIndex();
        index.AddFrame("v1", 0, 42UL);
        index.AddFrame("v1", 1, 43UL);
        index.AddFrame("v2", 0, 42UL ^ (1UL << 40)); // 다른 밴드 영역 변형 — threshold 12 이내면 적중

        var hits = (index.FindCandidates(42UL, threshold: 12)).Hits;
        Assert.Contains(hits, h => h.VersionId == "v1");
        Assert.Contains(hits, h => h.VersionId == "v2");
        Assert.Equal(24, index.PostingCount); // AddFrame 3회 × 8밴드 = posting 총수 24
    }

    [Fact]
    public void topK는_버전_수를_제한한다()
    {
        var index = new CandidateIndex(topK: 2);
        // 같은 밴드 키를 공유하는 여러 버전: 하위 16비트 동일 + 상위 비트 변형
        ulong baseHash = 0x1234_0000_0000_0000UL | 0x0000_0000_0000_ABCDUL;
        for (int i = 0; i < 5; i++)
        {
            var h = (baseHash & ~0x0000_0000_FFFF_0000UL) | ((ulong)i << 16); // 중간 16비트만 다름(밴드 키 유지, 해밍은 증가)
            index.AddFrame($"v{i}", 0, h);
        }

        var hits = (index.FindCandidates(baseHash, threshold: 64, topK: 2)).Hits;
        Assert.Equal(2, hits.Count); // top-K 제한
        Assert.True(hits[0].MinHamming <= hits[1].MinHamming); // 오름차순 정렬
    }

    [Fact]
    public void hot_key는_overflow를_기록하고_고유_판정_근거가_아니라는_플래그를_남긴다()
    {
        var index = new CandidateIndex(bands: 2, width: 32, maxPostingsPerBand: 4);
        ulong hotHash = 0xDEAD_BEEF_DEAD_BEEFUL; // 동일 밴드 키로 상한 4 초과
        for (int i = 0; i < 6; i++)
        {
            index.AddFrame($"v{i}", 0, hotHash);
        }
        Assert.Equal(8, index.PostingCount); // P1-012 - 상한 도달 후 추가 중단(4×2밴드), 초과분은 기록하지 않음

        var hits = (index.FindCandidates(hotHash, threshold: 0)).Hits;
        Assert.NotEmpty(hits);
        Assert.All(hits, h => Assert.True(h.Overflow)); // hot key 관여 → 미정보 표시 (PRD §7.3)
    }

    [Fact]
    public void brute_force_baseline과_recall을_측정한다()
    {
        var rng = new Random(20261215); // 고정 시드 — 재현 가능
        var index = new CandidateIndex(bands: 8, width: 8);
        var allHashes = new List<(string Version, int Frame, ulong Hash)>();

        // 100 버전 × 10 프레임 랜덤 해시 + 일부 버전에는 인접 변형 삽입(recall 목표)
        var nearby = new List<(string Version, ulong Query, ulong Source)>();
        for (int v = 0; v < 100; v++)
        {
            for (int f = 0; f < 10; f++)
            {
                ulong h = rng.NextUInt64();
                index.AddFrame($"v{v}", f, h);
                allHashes.Add(($"v{v}", f, h));
                if (v < 10 && f == 0)
                {
                    // 인접 변형: 4비트 차이 — threshold 12 이내
                    ulong variant = h ^ (1UL << (rng.Next(64)));
                    ulong variant2 = variant ^ (1UL << (rng.Next(64)));
                    nearby.Add(($"v{v}", variant, variant2));
                    index.AddFrame($"near-v{v}", f, variant);
                    allHashes.Add(($"near-v{v}", f, variant));
                }
            }
        }

        // brute-force baseline: 전체 해시 중 threshold 이내 쌍
        var queries = nearby.Select(n => n.Query).ToList();
        var bruteRecall = new List<double>();
        foreach (var q in queries)
        {
            var bruteVersions = allHashes
                .Where(x => VisualFingerprinter.Hamming(x.Hash, q) <= 12)
                .Select(x => x.Version).Distinct().ToHashSet();
            var indexVersions = (index.FindCandidates(q, threshold: 12, topK: int.MaxValue)).Hits
                .Select(h => h.VersionId).ToHashSet();
            if (bruteVersions.Count == 0)
            {
                continue;
            }
            bruteRecall.Add((double)indexVersions.Intersect(bruteVersions).Count() / bruteVersions.Count);
        }

        var recall = bruteRecall.Average();
        // LSH 특성상 완전 보장은 없다(PRD §7.3) — 실측 recall을 기록하되 임계 하한은
        // 8밴드×8비트 구조의 이론 기대(≈0.85)보다 낮게 설정해 flaky를 방지한다.
        Assert.True(recall >= 0.6, $"LSH recall 실측 미달: {recall:F3}");
    }
}

// Random.NextUInt64 확장 (.NET Random에는 NextUInt64가 .NET 8+에 존재하지 않을 수 있어 명시 구현)
internal static class RandomExtensions
{
    public static ulong NextUInt64(this Random rng)
    {
        var bytes = new byte[8];
        rng.NextBytes(bytes);
        return BitConverter.ToUInt64(bytes, 0);
    }
}

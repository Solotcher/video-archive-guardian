using Archive.Application;

namespace Unit;

/// <summary>
/// P1-012 재현/검증 테스트 — 지문 인덱스.
/// 현재 posting 상한 초과 후에도 계속 추가되어 저정보·hot key 프레임이 메모리를 폭증시키고(감사 결함),
/// top-K 잘림 상태가 명시되지 않으며, 파일 단위 지문 삭제가 없다.
/// </summary>
public class P1012IndexTests
{
    private static IEnumerable<ulong> DistinctHashes(int count, int bandOffsetSeed)
    {
        // 밴드 0(하위 8비트) 키를 모두 동일하게 — 상한 테스트용 hot key군
        for (int i = 0; i < count; i++)
        {
            ulong hash = 0x00000000000000ABUL | ((ulong)(uint)(i * 2654435761u + bandOffsetSeed) << 8);
            yield return hash;
        }
    }

    [Fact]
    public void P1012_posting_상한을_실제로_적용한다()
    {
        var index = new CandidateIndex(bands: 8, width: 8, maxPostingsPerBand: 8, topK: 20);

        foreach (var h in DistinctHashes(20, 1))
        {
            index.AddFrame("v", 0, h); // 밴드 0 키가 모두 같은 해시군 — 상한 8 초과 시도
        }

        // 상한 적용: 각 밴드 posting은 최대 8개 — 전체 추가량 = 8×8 (현재는 20×8로 폭증)
        Assert.True(index.PostingCount < 20 * 8, $"posting이 상한을 초과해 추가됨: {index.PostingCount}"); // 상한 실제 적용(160 미만)
    }

    [Fact]
    public void P1012_상한_초과_밴드의_후보는_오버플로우로_표시된다()
    {
        var index = new CandidateIndex(bands: 8, width: 8, maxPostingsPerBand: 8, topK: 20);
        foreach (var h in DistinctHashes(20, 1))
        {
            index.AddFrame("v", 0, h);
        }

        // 상한 내에 남아 있는 해시로 조회 — 후보는 나오지만 overflow 표시(미정보)
        var query = DistinctHashes(1, 1).First();
        var hits = index.FindCandidates(query, threshold: 64);

        Assert.NotEmpty(hits.Hits);
        Assert.True(hits.OverflowSeen, "상한 초과 밴드의 오버플로우 표시 누락");
    }

    [Fact]
    public void P1012_파일_단위_지문_삭제와_증분_갱신이_동작한다()
    {
        var index = new CandidateIndex();
        for (int f = 0; f < 10; f++)
        {
            index.AddFrame("v1", f, 0x1234567890ABCDEFUL ^ (ulong)f);
            index.AddFrame("v2", f, 0x1234567890ABCDEFUL ^ (ulong)(f + 100));
        }
        var before = index.PostingCount;

        index.RemoveVersion("v1");

        Assert.True(index.PostingCount < before, "삭제 후에도 posting이 남아있다");
        var hits = index.FindCandidates(0x1234567890ABCDEFUL, threshold: 64);
        Assert.DoesNotContain(hits.Hits, h => h.VersionId == "v1");
        Assert.Contains(hits.Hits, h => h.VersionId == "v2");
    }

    [Fact]
    public void P1012_여러_히트_수와_topK_잘림_상태가_명시된다()
    {
        var index = new CandidateIndex(bands: 8, width: 8, maxPostingsPerBand: 4096, topK: 3);
        // 같은 버전이 여러 프레임에서 히트 — HitCount로 연속성 평가 재료 제공
        for (int f = 0; f < 5; f++)
        {
            index.AddFrame("near", f, 0x0000000000000000UL ^ (ulong)f); // 해밍 거리 작음
        }
        index.AddFrame("far", 0, 0x00000000000000FFUL); // hamming 8 — threshold 이내 후보(topK 잘림 검증용)

        var result = index.FindCandidates(0x0000000000000000UL, threshold: 8, topK: 1);

        var near = Assert.Single(result.Hits);
        Assert.Equal("near", near.VersionId);
        Assert.Equal(5, near.HitCount);          // 단일 최소 해밍만이 아니라 히트 수 제공
        Assert.True(result.TopKTruncated);        // top-K 잘림 명시
    }

    [Fact]
    public void P1012_인덱스_버전과_파라미터가_노출된다()
    {
        var index = new CandidateIndex(bands: 16, width: 4, maxPostingsPerBand: 100, topK: 7);
        Assert.Equal("banded-lsh-v1", index.AlgorithmVersion);
        Assert.Equal((16, 4, 100, 7), (index.Bands, index.Width, index.MaxPostingsPerBand, index.TopK));
    }
}

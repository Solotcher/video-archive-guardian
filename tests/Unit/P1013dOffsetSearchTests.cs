using Archive.Application;

namespace Unit;

/// <summary>
/// Stage 8 오프셋 검색 확장(next3 §341 "지문 간 시간축 대응 및 오프셋 계산 구현").
/// 기존 CompareAudio는 청크 인덱스 정렬(오프셋 무시)이라 시작 오프셋이 있는 클립(중간 클립)을
/// 오판했다(CP-053 한계). 오프셋 검색은 양방향 후보 오프셋에서 최적 매치율을 찾는다.
/// </summary>
public class P1013dOffsetSearchTests
{
    /// <summary>결정적 지문 배열 — 상위 비트에 시그니처, 하위 비트에 소량 노이즈.</summary>
    private static uint[] Signal(int length, ulong signature) =>
        Enumerable.Range(0, length).Select(i =>
            (uint)((signature + (ulong)i * 0x9E3779B9UL) & 0xFFFFFFFF)).ToArray();

    private static uint[] Jitter(uint[] source, int bits = 2) =>
        source.Select((v, i) => v ^ (uint)((i * 0x2545F491 + 1) & ((1 << bits) - 1))).ToArray();

    [Fact]
    public void 오프셋_검색은_시작_오프셋_클립의_대응을_발견한다()
    {
        var a = Signal(40, 0xAAAA);           // A — 40청크
        var b = a.Skip(12).ToArray();          // B = A[12..] — 시작 오프셋 12청크

        var comparison = CrossValidator.CompareAudioWithOffset(Jitter(a), Jitter(b));

        Assert.Equal(AudioMatchState.Same, comparison.State);
        Assert.Equal(12, comparison.OffsetChunks);
        Assert.True(comparison.MatchRatio >= 0.9, $"매치율 부족: {comparison.MatchRatio:F2}");
    }

    [Fact]
    public void 오프셋_검색은_역방향도_발견한다_수신측이_더_긴_경우()
    {
        var a = Signal(40, 0xBBBB).Skip(20).ToArray(); // A — 긴 파일의 뒷부분 클립(20청크)
        var full = Signal(40, 0xBBBB);                 // B — A[20..40]을 포함

        var comparison = CrossValidator.CompareAudioWithOffset(Jitter(a), Jitter(full));

        Assert.Equal(AudioMatchState.Same, comparison.State);
        Assert.Equal(-20, comparison.OffsetChunks); // a[i] = b[i - 20]
    }

    [Fact]
    public void 오프셋_검색은_이종_콘텐츠를_오판하지_않는다()
    {
        var a = Signal(40, 0xAAAA);
        var b = Signal(40, 0xCCCC);            // 완전 무관

        var comparison = CrossValidator.CompareAudioWithOffset(a, b);

        Assert.Equal(AudioMatchState.Different, comparison.State);
    }

    [Fact]
    public void 오프셋_검색은_겹침이_과소한_쌍을_판정_근거로_쓰지_않는다()
    {
        var a = Signal(40, 0xAAAA);
        var b = a.Skip(36).ToArray();          // 4청크만 겹침 — 최소 겹침 가드 미달

        var comparison = CrossValidator.CompareAudioWithOffset(a, b, minOverlapChunks: 8);

        Assert.Equal(AudioMatchState.NoEvidence, comparison.State);
    }

    [Fact]
    public void 오프셋_검색은_저정보_오디오를_구분한다()
    {
        var silence = Enumerable.Repeat(0xDEADBEEFu, 40).ToArray();

        var comparison = CrossValidator.CompareAudioWithOffset(silence, silence);

        Assert.Equal(AudioMatchState.Uncertain, comparison.State);
        Assert.True(comparison.LowInfo);
    }

    [Fact]
    public void 오프셋_검색은_검색_범위를_초과하는_오프셋을_찾지_않는다()
    {
        var a = Signal(40, 0xAAAA);
        var b = a.Skip(30).ToArray();          // 오프셋 30 — maxSearchChunks=20 밖

        var comparison = CrossValidator.CompareAudioWithOffset(Jitter(a), Jitter(b), maxSearchChunks: 20);

        Assert.NotEqual(AudioMatchState.Same, comparison.State);
    }
}

using Archive.Application;
using Xunit.Abstractions;

namespace Unit;

/// <summary>
/// P1-011 보완 검증 — 드리프트(재생속도 변경)·불연속 PTS 분류.
/// 정렬 결과의 오프셋 패턴을 분류한다: 단일 상수 / 드리프트 의심(선형 변화) / 편집(piecewise).
/// 드리프트는 재생속도 변경 후보이며 자동 보존 판정 근거가 아니다(PRD §6).
/// </summary>
public class P1011bDriftTests
{
    private const long Us = 1_000_000;
    private readonly ITestOutputHelper _out;

    public P1011bDriftTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void P1011_드리프트는_선형_오프셋_증가로_분류된다()
    {
        // 재생속도 1.05x: tB가 tA보다 점점 앞서짐 — 오프셋이 tA에 대해 선형 감소
        var hits = new List<TemporalHit>();
        long a = 0, b = 0;
        for (int i = 0; i < 60; i++)
        {
            hits.Add(new TemporalHit(a, b, 0));
            a += 1 * Us;
            b += 950_000; // 0.95배 속도 — 오프셋이 구간마다 선형 증가
        }
        var aligner = new TemporalAligner();
        var result = aligner.Align(hits, toleranceUs: 2_000_000);

        var classification = TemporalAligner.ClassifyMotion(result.Segments, toleranceUs: 2_000_000);
        _out.WriteLine($"segments={result.Segments.Count} classify={classification}");
        Assert.Equal("drift-suspected", classification); // 재생속도 변경 후보 — 자동 보존 근거 아님
    }

    [Fact]
    public void P1011_편집_삭제는_piecewise로_분류된다()
    {
        // 중간 구간 삭제: 오프셋이 상수 두 그룹 + 큰 tA 간격
        var hits = new List<TemporalHit>();
        for (long t = 0; t < 10 * Us; t += 1 * Us)
        {
            hits.Add(new TemporalHit(t, t, 0));
        }
        for (long t = 20 * Us; t < 30 * Us; t += 1 * Us)
        {
            hits.Add(new TemporalHit(t, t, 0));
        }
        var aligner = new TemporalAligner();
        var result = aligner.Align(hits, toleranceUs: 500_000, maxHitGapUs: 2 * Us);

        var classification = TemporalAligner.ClassifyMotion(result.Segments, toleranceUs: 500_000);
        Assert.Equal("piecewise", classification);
    }

    [Fact]
    public void P1011_불연속_PTS는_세그먼트_경계로_처리된다()
    {
        // B 시간축에 타임스탬프 불연속(점프) — 같은 A 오프셋이지만 tB가 갑자기 점프하면
        // 오프셋 변화로 분리되어야 한다(불연속 구간을 연속으로 묶지 않음)
        var hits = new List<TemporalHit>
        {
            new(0, 0, 0), new(1 * Us, 1 * Us, 0), new(2 * Us, 2 * Us, 0),
            new(3 * Us, 3 * Us, 0), new(4 * Us, 4 * Us, 0),
            new(5 * Us, 15 * Us, 0), // PTS 불연속 점프(오프셋 +10s 변화)
            new(6 * Us, 16 * Us, 0), new(7 * Us, 17 * Us, 0),
            new(8 * Us, 18 * Us, 0), new(9 * Us, 19 * Us, 0),
        };

        var result = new TemporalAligner().Align(hits, toleranceUs: 500_000);

        Assert.Equal(2, result.Segments.Count); // 불연속 지점에서 분리
    }

    [Fact]
    public void P1011_단일_상수_오프셋은_constant로_분류된다()
    {
        var hits = new List<TemporalHit>();
        for (long t = 0; t < 20 * Us; t += 1 * Us)
        {
            hits.Add(new TemporalHit(t, t + 500_000, 0));
        }
        var result = new TemporalAligner().Align(hits, toleranceUs: 500_000);

        Assert.Equal("constant", TemporalAligner.ClassifyMotion(result.Segments, toleranceUs: 500_000));
    }
}

using Archive.Application;

namespace Unit;

/// <summary>
/// AUD-008 재현 테스트 — 품질 비교의 fail closed 검증.
/// 현재 Compare는 지표가 비어 있으면 Tie를 반환하고 NaN·Infinity를 그대로 계산한다(감사 결함).
/// </summary>
public class Aud008QualityTests
{
    [Fact]
    public void AUD008_측정_지표가_없으면_Tie가_아니라_Unknown이다()
    {
        var result = QualityComparator.Compare([]);
        Assert.Equal(QualityVerdict.Unknown, result.Verdict); // Tie가 아님 — 판정 근거 없음(fail closed)
        Assert.Equal(3, result.UnknownDimensions); // GA-007 - 필수 항목(resolution/bitrate/vmaf) 누락 포함
    }

    [Fact]
    public void AUD008_NaN_값은_Unknown으로_처리된다()
    {
        var metrics = new[]
        {
            new QualityMetric("detail_score", double.NaN, 0.5, true, 0.05),
        };
        var result = QualityComparator.Compare(metrics);
        Assert.Equal(QualityVerdict.Unknown, result.Verdict);
        Assert.Equal(4, result.UnknownDimensions); // GA-007 - 무효 1 + 필수 3 누락
    }

    [Fact]
    public void AUD008_Infinity_값은_Unknown으로_처리된다()
    {
        var metrics = new[]
        {
            new QualityMetric("bitrate_bps", double.PositiveInfinity, 1_000_000, true, 0.05),
        };
        var result = QualityComparator.Compare(metrics);
        Assert.Equal(QualityVerdict.Unknown, result.Verdict);
        Assert.Equal(3, result.UnknownDimensions); // GA-007 - bitrate_bps는 prefix 매칭으로 충족, 무효 1 + 누락(resolution/vmaf) 2
    }

    [Fact]
    public void AUD008_잘못된_margin은_Unknown으로_처리된다()
    {
        var metrics = new[]
        {
            new QualityMetric("detail_score", 0.8, 0.5, true, -0.1), // 음수 margin
        };
        var result = QualityComparator.Compare(metrics);
        Assert.Equal(QualityVerdict.Unknown, result.Verdict);
    }

    [Fact]
    public void AUD008_UnknownDimensions는_실측_기준으로_계산된다()
    {
        // 미측정 차원(NaN)은 UnknownDimensions로 카운트되며 우위 판정에서 제외된다
        var metrics = new[]
        {
            new QualityMetric("detail_score", 0.8, 0.5, true, 0.05),
            new QualityMetric("bitrate_bps", double.NaN, double.NaN, true, 0.05),
        };
        var result = QualityComparator.Compare(metrics);
        Assert.Equal(3, result.UnknownDimensions);          // GA-007 - bitrate 무효 1 + 필수(resolution/vmaf) 누락 2
        Assert.Equal(QualityVerdict.SuperiorA, result.Verdict); // 측정 차원(detail)으로만 판정
    }
}

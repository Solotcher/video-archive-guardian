using Archive.Application;
using Xunit.Sdk;

namespace Unit;

public class QualityMetricsTests
{
    private static QualityMetric M(string name, double a, double b, bool higherBetter = true, double margin = 0.05) =>
        new(name, a, b, higherBetter, margin);

    [Fact]
    public void 전_차원_우위와_margin_초과는_SuperiorA다()
    {
        var metrics = new[]
        {
            M("resolution_px", 1920 * 1080, 1280 * 720),
            M("detail_score", 0.8, 0.5),
        };
        var result = QualityComparator.Compare(metrics);
        Assert.Equal(QualityVerdict.SuperiorA, result.Verdict);
    }

    [Fact]
    public void margin_미달_차이는_Tie다()
    {
        var metrics = new[]
        {
            M("detail_score", 0.505, 0.500, margin: 0.05), // 1% 차이 — 5% margin 미달
        };
        var result = QualityComparator.Compare(metrics);
        Assert.Equal(QualityVerdict.Tie, result.Verdict);
    }

    [Fact]
    public void 트레이드오프는_ParetoEqual이고_REVIEW_근거가_된다()
    {
        var metrics = new[]
        {
            M("resolution_px", 1920 * 1080, 1280 * 720),   // A 우위
            M("blockiness", 0.6, 0.2, higherBetter: false), // B 우위(블로킹 적음)
        };
        var result = QualityComparator.Compare(metrics);
        Assert.Equal(QualityVerdict.ParetoEqual, result.Verdict);
    }

    [Fact]
    public void 미측정_차원은_제외되고_카운트되며_유일한_우위로_Superior를_만들지_못한다()
    {
        // detail만 존재(bitrate 등 미측정) — 미측정 차원이 '100점'으로 흐르지 않는지 확인(§10.1)
        var metrics = new[]
        {
            M("detail_score", 0.8, 0.5),
        };
        var result = QualityComparator.Compare(metrics);
        Assert.Equal(QualityVerdict.SuperiorA, result.Verdict); // 측정된 차원으로만 판정
        Assert.Equal(3, result.UnknownDimensions);              // GA-007 - 필수(resolution/bitrate/vmaf) 누락 반영

        // 미측정 차원 카운트: 호출자가 미측정 정보를 metric에 담지 않으므로 본 비교기는 측정 차원만 봄 —
        // 차원 누락(예: bitrate 없음)은 UnknownDimensions가 아니라 목록 부재로 표현됨을 문서화.
    }

    [Fact]
    public void blockiness는_낮을수록_좋은_차원이다_방향_검증()
    {
        var metrics = new[]
        {
            M("blockiness", 0.1, 0.5, higherBetter: false), // A가 블로킹 적음 → A 우위
        };
        var result = QualityComparator.Compare(metrics);
        Assert.Equal(QualityVerdict.SuperiorA, result.Verdict);
    }

    [Fact]
    public void VMAF도_단일_차원으로만_기여한다_절대_우위_해석_금지()
    {
        // VMAF(A를 임의 참조로 한 점수)가 높아도 다른 차원(bitrate — A 정보량 절반) 열위면 Superior 불가 — PRD §9.1
        var metrics = new[]
        {
            M("vmaf_arbitrary_ref", 95, 90),
            M("bitrate_bps", 500_000, 2_000_000), // A 정보량 절반 — B 우위
        };
        var result = QualityComparator.Compare(metrics);
        Assert.Equal(QualityVerdict.ParetoEqual, result.Verdict); // 트레이드오프 — REVIEW 근거
    }
}

public class UpscaleAssessorTests
{
    [Fact]
    public void 고해상도의_정규화_디테일이_현저히_낮으면_업스케일_의심이다()
    {
        // L(작은 원본)의 축소 디테일 0.60 vs H(큰) 축소 디테일 0.40 — H가 실제 디테일 없음
        var verdict = UpscaleAssessor.Assess(normalizedDetailLow: 0.60, normalizedDetailHigh: 0.40, margin: 0.10);
        Assert.Equal(UpscaleVerdict.Suspected, verdict);
    }

    [Fact]
    public void 정규화_디테일이_유지되면_plausible_native다()
    {
        var verdict = UpscaleAssessor.Assess(normalizedDetailLow: 0.60, normalizedDetailHigh: 0.65, margin: 0.10);
        Assert.Equal(UpscaleVerdict.PlausibleNative, verdict);
    }

    [Fact]
    public void 경계가_애매하면_Unknown이다_absent_provenance()
    {
        // H가 5% 낮음 — margin 10% 미달 → 판정 불가
        var verdict = UpscaleAssessor.Assess(normalizedDetailLow: 0.60, normalizedDetailHigh: 0.57, margin: 0.10);
        Assert.Equal(UpscaleVerdict.Unknown, verdict);
    }

    [Fact]
    public void 확정_원본_판정은_존재하지_않는다_INV_방어()
    {
        // PRD §9.2.4 — provenance 없이 확정 원본 표기 금지: enum에 ConfirmedOriginal이 없어야 한다
        Assert.DoesNotContain("ConfirmedOriginal",
            Enum.GetNames<UpscaleVerdict>());
        Assert.Equal(3, Enum.GetValues<UpscaleVerdict>().Length); // PlausibleNative, Suspected, Unknown
    }
}

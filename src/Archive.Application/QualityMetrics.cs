namespace Archive.Application;

public sealed record QualityMetric(string Name, double ValueA, double ValueB, bool HigherIsBetter, double RelativeMargin);

public enum QualityVerdict { SuperiorA, SuperiorB, ParetoEqual, Tie, Unknown }

public sealed record QualityComparison(
    QualityVerdict Verdict,
    int BetterACount,
    int BetterBCount,
    int UnknownDimensions);

/// <summary>
/// M12 품질 우위 판정 — Pareto 규칙 (PRD §9.3): A가 모든 보호 차원에서 no-worse이고 최소 한 차원이
/// margin을 넘게 우수할 때만 SuperiorA/B다. 트레이드오프는 ParetoEqual — 강제 REVIEW 근거.
/// 대리 지표(해상도·비트레이트 등)는 절대 우위가 아니며 VMAF도 단일 차원으로만 기여한다(PRD §9.1).
/// 미측정 차원은 목록에서 제외(호출자 책임) — '누락 모달은 미측정이지 100점이 아님'(§10.1).
/// 본 판정을 자동 보존 결정에 사용하지 않는다(§9.3 초기 방침).
/// </summary>
public static class QualityComparator
{
    /// <summary>GA-007 — 필수 품질 평가 항목 스키마. 이 중 하나라도 측정 목록에 없으면 Unknown 차원이다.</summary>
    public static readonly string[] RequiredDimensions = ["resolution", "bitrate", "vmaf"];

    /// <summary>
    /// AUD-008 fail closed — 측정 지표가 없으면 Tie가 아니라 **Unknown**(판정 근거 없음).
    /// NaN·Infinity 값과 무효 margin(0 이하 또는 1 이상 — GA-007 허용 범위 명시)은 Unknown 차원으로 처리한다.
    /// GA-007 — 측정 목록에서 빠진 필수 항목도 UnknownDimensions에 포함한다.
    /// </summary>
    public static QualityComparison Compare(IReadOnlyList<QualityMetric> metrics)
    {
        int betterA = 0, betterB = 0, unknown = 0, valid = 0;

        foreach (var m in metrics)
        {
            if (!IsFinite(m.ValueA) || !IsFinite(m.ValueB)
                || !IsFinite(m.RelativeMargin) || m.RelativeMargin <= 0 || m.RelativeMargin >= 1)
            {
                unknown++; // 미측정·무효 차원 — 우위 판정에서 제외 (PRD §10.1 누락 모달은 미측정)
                continue;
            }
            valid++;

            var reference = Math.Max(Math.Abs(m.ValueA), Math.Abs(m.ValueB));
            var threshold = reference * m.RelativeMargin;
            var diff = m.HigherIsBetter ? m.ValueA - m.ValueB : m.ValueB - m.ValueA; // 양수 = A 우위

            if (diff > threshold)
            {
                betterA++;
            }
            else if (diff < -threshold)
            {
                betterB++;
            }
            // margin 이내 차이는 어느 쪽 우위도 아니다
        }

        // GA-007 — 필수 항목 누락도 Unknown 차원이다(대리 지표만으로 실질 품질 확정 금지).
        // 이름 매칭은 완전 일치 또는 접두어(resolution_px→resolution, bitrate_bps→bitrate).
        var names = metrics.Select(m => m.Name).ToList();
        bool Covers(string required) => names.Any(n =>
            n.Equals(required, StringComparison.OrdinalIgnoreCase)
            || n.StartsWith(required, StringComparison.OrdinalIgnoreCase));
        unknown += RequiredDimensions.Count(r => !Covers(r));

        var verdict = (betterA, betterB) switch
        {
            (0, 0) when valid == 0 => QualityVerdict.Unknown, // 유효 차원 없음 — 판정 근거 없음
            (_, 0) when betterA > 0 => QualityVerdict.SuperiorA,
            (0, _) when betterB > 0 => QualityVerdict.SuperiorB,
            (_, _) when betterA > 0 && betterB > 0 => QualityVerdict.ParetoEqual, // 트레이드오프
            _ => QualityVerdict.Tie, // 유효 차원 존재, 모두 margin 이내
        };
        return new QualityComparison(verdict, betterA, betterB, unknown);
    }

    private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
}

public enum UpscaleVerdict { PlausibleNative, Suspected, Unknown }

/// <summary>
/// 업스케일 의심 판정 (PRD §9.2) — **확정 원본 표기는 존재하지 않는다**: provenance 없이
/// 원본 계보를 단독 증명할 수 없으므로 verdict는 PlausibleNative/Suspected/Unknown 3종뿐이다.
/// 의심 또는 반대 증거가 있으면 REVIEW(PRD §9.2.4) — 본 판정은 근거 표시일 뿐 자동 결정이 아니다.
/// </summary>
public static class UpscaleAssessor
{
    /// <summary>
    /// 실효 크기 정규화된 디테일 점수로 판정 (방어적 3구간 — INV-01 정신):
    /// - H_norm이 L_norm보다 margin 초과 낮음 → Suspected (큰 해상도에 실제 디테일 없음)
    /// - H_norm ≥ L_norm → PlausibleNative (디테일 유지·증가)
    /// - 낮은 방향 margin 이내 → **Unknown** (약간 낮음은 애매 — provenance 없이 판정 불가)
    /// </summary>
    public static UpscaleVerdict Assess(double normalizedDetailLow, double normalizedDetailHigh, double margin = 0.10)
    {
        // GA-007 — NaN·Infinity·음수 입력과 비정상 margin은 판정 불가(Unknown)로 거부한다.
        if (!IsFinite(normalizedDetailLow) || !IsFinite(normalizedDetailHigh)
            || normalizedDetailLow < 0 || normalizedDetailHigh < 0
            || !IsFinite(margin) || margin <= 0 || margin >= 1)
        {
            return UpscaleVerdict.Unknown;
        }
        if (normalizedDetailHigh < normalizedDetailLow * (1 - margin))
        {
            return UpscaleVerdict.Suspected;
        }
        if (normalizedDetailHigh >= normalizedDetailLow)
        {
            return UpscaleVerdict.PlausibleNative;
        }
        return UpscaleVerdict.Unknown; // 낮은 방향 margin 이내 — 애매 구간
    }

    private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
}

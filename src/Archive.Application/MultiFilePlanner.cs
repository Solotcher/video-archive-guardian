using Archive.Domain;

namespace Archive.Application;

public sealed record RelationshipEvidence(
    string CandidateVersion,
    string KeeperVersion,
    long TotalLengthUs,
    CoverageVerification Coverage,
    TrackComparison? Tracks,
    QualityComparison? Quality,
    UpscaleVerdict? Upscale = null); // GA-007 — 업스케일 판정 전달(null = 미평가)

public enum PlanDecision { Keep, QuarantineCandidate, Conflict, Hold }

public sealed record MultiFilePlanItem(string VersionId, PlanDecision Decision, string ReasonCode);

public sealed record MultiFilePlan(
    IReadOnlyList<MultiFilePlanItem> Items,
    IReadOnlyList<string> Keepers);

/// <summary>
/// M13 확장 — 콘텐츠 매칭 증거(coverage·트랙·품질)로 다대다 보존 계획을 판정한다 (PRD §8.3, §10.3).
/// - **INV-03**: 후보는 keeper에 대한 직접 검증된 coverage로만 격리 가능 — 세그먼트 체인(A-B-C)을
///   'A-C 동치'로 추론하지 않는다. keeper가 격리 예정이 되면 의존 후보는 Hold(연쇄 격리 금지).
/// - **INV-02**: 고유 트랙이 있으면 Conflict(자동 처리 금지). **INV-01**: Unknown/고유 구간은 격리 불가.
/// - 격리 실행은 없다 — 판정 계획만 생성하며 실행은 T030 SafeExecutor가 승인 계획으로 수행한다.
/// </summary>
public sealed class MultiFilePlanner
{
    public MultiFilePlan BuildPlan(
        IReadOnlyList<RelationshipEvidence> relationships,
        IReadOnlyList<string> declaredKeepers)
    {
        var keeperSet = declaredKeepers.ToHashSet();
        var items = new List<MultiFilePlanItem>();
        foreach (var keeper in declaredKeepers)
        {
            items.Add(new MultiFilePlanItem(keeper, PlanDecision.Keep, "KEEPER"));
        }

        var keeperInvalid = new HashSet<string>();
        var decisions = new Dictionary<string, PlanDecision>();
        var reasons = new Dictionary<string, string>();

        // ---- Pass 1: 관계별 독립 판정 ----
        var byCandidate = relationships.GroupBy(r => r.CandidateVersion);
        foreach (var group in byCandidate)
        {
            var candidate = group.Key;
            var outcomes = group.Select(r => Judge(r, keeperSet)).ToList();

            // RGA-008 — 상충하는 관계 결과를 유리한 하나로 덮지 않는다:
            // 하나라도 Conflict(격리 불가 근거)면 Quarantine으로 승격하지 않는다.
            if (outcomes.Any(o => o.Decision == PlanDecision.Conflict))
            {
                SetDecision(decisions, reasons, candidate, PlanDecision.Conflict,
                    outcomes.First(o => o.Decision == PlanDecision.Conflict).ReasonCode);
            }
            else if (outcomes.Any(o => o.Decision == PlanDecision.Hold))
            {
                SetDecision(decisions, reasons, candidate, PlanDecision.Hold,
                    outcomes.First(o => o.Decision == PlanDecision.Hold).ReasonCode);
            }
            else
            {
                SetDecision(decisions, reasons, candidate, PlanDecision.QuarantineCandidate, "CONTENT_MATCH");
            }
        }

        // ---- Pass 2: keeper 유효성 재확인 — 연쇄 격리 금지 (INV-03) ----
        foreach (var keeper in keeperSet)
        {
            if (decisions.TryGetValue(keeper, out var d) && d is PlanDecision.Conflict or PlanDecision.Hold)
            {
                keeperInvalid.Add(keeper);
            }
        }
        foreach (var group in byCandidate)
        {
            var candidate = group.Key;
            if (decisions.TryGetValue(candidate, out var d) && d == PlanDecision.QuarantineCandidate)
            {
                var invalidKeeper = group.Any(r => keeperInvalid.Contains(r.KeeperVersion));
                var declared = group.All(r => keeperSet.Contains(r.KeeperVersion)) || group.Any(r => keeperSet.Contains(r.KeeperVersion));
                if (invalidKeeper || !group.Any(r => keeperSet.Contains(r.KeeperVersion)))
                {
                    SetDecision(decisions, reasons, candidate, PlanDecision.Hold, "KEEPER_CHANGED");
                }
            }
        }

        items.AddRange(decisions
            .Where(kv => !keeperSet.Contains(kv.Key))
            .Select(kv => new MultiFilePlanItem(kv.Key, kv.Value, reasons[kv.Key]))
            .OrderBy(i => i.VersionId, StringComparer.Ordinal));

        return new MultiFilePlan(items, declaredKeepers);
    }

    private static (PlanDecision Decision, string ReasonCode) Judge(
        RelationshipEvidence r, HashSet<string> keeperSet)
    {
        if (!keeperSet.Contains(r.KeeperVersion))
        {
            return (PlanDecision.Hold, "KEEPER_CHANGED"); // keeper로 선언되지 않은 대상 — 연쇄 금지
        }

        // §10.3.4 — Unknown 구간이 있으면 Hold (전 범위 직접 보존 요건 미충족, INV-01)
        if (r.Coverage.UnknownIntervals.Count > 0)
        {
            return (PlanDecision.Hold, "UNKNOWN_GAP");
        }
        // GA-006 — 검증된 고유 구간이 하나라도 있으면 격리 후보 판정 금지(INV-01)
        if (r.Coverage.UniqueObservedIntervals.Count > 0)
        {
            return (PlanDecision.Conflict, "UNIQUE_OBSERVED");
        }
        // RGA-008 — VerifiedIntervals **합집합을 직접 계산**해 영상 길이와 대조한다.
        // 전달받은 VerifiedCoverageRatio 숫자는 신뢰하지 않는다(허위 표기 가능).
        var verifiedUs = r.Coverage.VerifiedIntervals.Sum(i => i.LengthUs);
        if (r.TotalLengthUs <= 0 || verifiedUs < r.TotalLengthUs)
        {
            return (PlanDecision.Hold, "VERIFICATION_PENDING");
        }
        // 고유 구간 — 격리 불가 (INV-01, PRD §8.4) — 정밀 검증 완료 이후에도 후보 구간이 전체를 덮지 못하면 Conflict
        if (r.Coverage.CoverageRatio is null || r.Coverage.CoverageRatio < 1.0)
        {
            return (PlanDecision.Conflict, "UNIQUE_VIDEO");
        }

        // 트랙 보존 (INV-02·AUD-007) — 정보 없으면 Hold(fail closed)
        if (r.Tracks is null)
        {
            return (PlanDecision.Hold, "INSUFFICIENT_EVIDENCE");
        }
        if (r.Tracks.HasUniqueTrack || r.Tracks.HasUncertainTrack)
        {
            return (PlanDecision.Conflict, "TRACK_MISMATCH"); // Unknown 포함 — 격이 금지
        }
        // AUD-007 — 오디오 내용 검증 결과가 없고 메타가 Same이면 내용 미검증(Hold)
        if (!r.Tracks.AudioContentVerified && r.Tracks.Audio == TrackPresence.Same)
        {
            return (PlanDecision.Hold, "TRACK_CONTENT_UNVERIFIED");
        }
        if (r.Tracks.Audio == TrackPresence.Different)
        {
            return (PlanDecision.Conflict, "TRACK_MISMATCH");
        }
        // 품질 (§10.3.4 "우위 또는 동일", 불확실 시 HOLD) — 정보 없으면 Hold
        if (r.Quality is null)
        {
            return (PlanDecision.Hold, "INSUFFICIENT_EVIDENCE");
        }
        // GA-007 — 일부 필수 품질 항목이 Unknown이면 Superior/Tie를 보존 결정에 사용하지 않는다.
        if (r.Quality.UnknownDimensions > 0)
        {
            return (PlanDecision.Hold, "QUALITY_INCOMPLETE");
        }
        // GA-007 — 업스케일 판정 전달: 의심은 REVIEW(Conflict), 평가했으나 불명이면 Hold.
        if (r.Upscale == UpscaleVerdict.Suspected)
        {
            return (PlanDecision.Conflict, "UPSCALE_SUSPECTED");
        }
        if (r.Upscale == UpscaleVerdict.Unknown)
        {
            return (PlanDecision.Hold, "UPSCALE_UNKNOWN");
        }
        // RGA-008 — 업스케일 미평가(null)는 안전하게 Hold한다(격리 후보 승격 금지).
        if (r.Upscale is null)
        {
            return (PlanDecision.Hold, "UPSCALE_UNASSESSED");
        }        // RGA-008 — 업스케일 판정 전달: 의심은 REVIEW(Conflict), 평가했으나 불명이면 Hold.
        if (r.Upscale == UpscaleVerdict.Suspected)
        {
            return (PlanDecision.Conflict, "UPSCALE_SUSPECTED");
        }
        if (r.Upscale == UpscaleVerdict.Unknown)
        {
            return (PlanDecision.Hold, "UPSCALE_UNKNOWN");
        }        return r.Quality.Verdict switch
        {
            QualityVerdict.SuperiorB => (PlanDecision.QuarantineCandidate, "CONTENT_MATCH"), // keeper 우위
            QualityVerdict.Tie => (PlanDecision.QuarantineCandidate, "CONTENT_MATCH"),       // 동등
            QualityVerdict.ParetoEqual => (PlanDecision.Conflict, "QUALITY_CONFLICT"),       // 트레이드오프 — REVIEW
            QualityVerdict.SuperiorA => (PlanDecision.Conflict, "QUALITY_CONFLICT"),         // 후보가 더 좋음
            _ => (PlanDecision.Hold, "INSUFFICIENT_EVIDENCE"),
        };
    }

    private static void SetDecision(
        Dictionary<string, PlanDecision> decisions,
        Dictionary<string, string> reasons,
        string versionId, PlanDecision decision, string reason)
    {
        decisions[versionId] = decision;
        reasons[versionId] = reason;
    }
}

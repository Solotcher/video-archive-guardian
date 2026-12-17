using Archive.Domain;

namespace Archive.Application;

/// <summary>
/// AUD-006 — 커버리지 4종 분리 (PRD §8.2, 감사 요구):
/// - Candidate: 히트 뒷받침 **후보 일치 구간**(경계 미정밀)
/// - Verified: **정밀 검증 완료 구간** — 경계 재검증(L6 후속) 미수행 시 빈 목록이 정직한 표현이다
/// - UniqueObserved: 불일치가 **검증된** 구간 — 본 단계에서 불일치 검증을 수행하지 않으므로 빈 목록.
///   미분석 구간을 고유 구간 없음으로 판정하지 않는다(INV-01 보수 정책).
/// - Unknown: 나머지 전부 — 미분석(INV-01: Unknown은 누수 없이 유지)
/// GA-006 — CoverageRatio는 **후보** 기준, VerifiedCoverageRatio는 **정밀 검증** 기준으로 분리된다.
/// </summary>
public sealed record CoverageVerification(
    IReadOnlyList<Interval> CandidateIntervals,
    IReadOnlyList<Interval> VerifiedIntervals,
    IReadOnlyList<Interval> UniqueObservedIntervals,
    IReadOnlyList<Interval> UnknownIntervals,
    long TotalLengthUs,
    double? CoverageRatio,
    double? VerifiedCoverageRatio);

/// <summary>
/// M11 CoverageVerifier — 정렬 세그먼트에 속하는 inlier 히트만을 근거로 커버리지를 산출한다.
/// - 히트 필터: tA ∈ [AStart..AEnd] && |tB − tA − OffsetUs| ≤ offsetTolerance — 세그먼트 밖·
///   오프셋 불일치 히트는 제외(간격이 짧다는 이유만으로 verified 확정 금지 — 감사 AUD-006).
/// - B 시각 단조성: 세그먼트 내 tB가 감소하는(역행) 히트는 제외(반복·충돌 방어).
/// - 범위 클리핑: totalLengthUs 밖 히트는 제외하고 구간은 total 내로 제한한다.
/// - maxGap 연결 정책: 세그먼트 내 인접 히트 간격 ≤ maxGap일 때만 연결한다.
/// </summary>
public sealed class CoverageVerifier
{
    public CoverageVerification Verify(
        IReadOnlyList<AlignedSegment> segments,
        IReadOnlyList<TemporalHit> hits,
        long totalLengthUs,
        long durationBUs,
        long maxGapUs = 2_000_000,
        long offsetToleranceUs = 500_000)
    {
        // GA-006 — 실제 영상 A/B 길이와 증거의 불일치, 세그먼트 A/B 대응 관계를 검증한다(fail closed).
        foreach (var s in segments)
        {
            if (s.AStartUs < 0 || s.AEndUs > totalLengthUs
                || s.BStartUs < 0 || s.BEndUs > durationBUs
                || s.BStartUs - s.AStartUs != s.OffsetUs || s.BEndUs - s.AEndUs != s.OffsetUs)
            {
                throw new InvalidOperationException(
                    "정렬 증거가 실제 영상 길이와 불일치합니다 — 세그먼트 A/B 범위·오프셋 대응 검증 실패(GA-006).");
            }
        }

        // 세그먼트별 inlier 히트 수집 — A 범위·오프셋 적합만 수용(AUD-006)
        var inliersBySegment = segments.Select(_ => new List<TemporalHit>()).ToList();
        foreach (var h in hits)
        {
            if (h.TimeAUs < 0 || h.TimeAUs >= totalLengthUs)
            {
                continue; // 실제 길이 밖 — 클리핑 대상 제외
            }
            // GA-006 — B 시간축 검증: 음수 및 범위 초과는 거부한다
            if (h.TimeBUs < 0 || h.TimeBUs >= durationBUs)
            {
                continue;
            }
            for (int i = 0; i < segments.Count; i++)
            {
                var s = segments[i];
                if (h.TimeAUs >= s.AStartUs && h.TimeAUs <= s.AEndUs
                    && Math.Abs(h.TimeBUs - h.TimeAUs - s.OffsetUs) <= offsetToleranceUs)
                {
                    inliersBySegment[i].Add(h);
                }
            }
        }

        // GA-006 — 서로 다른 세그먼트의 히트는 maxGap으로 하나의 연속 구간으로 연결하지 않는다.
        // 세그먼트별로 구간을 만들고 겹치는 구간만 병합한다(IntervalSet).
        var allIntervals = new List<Interval>();
        foreach (var segHits in inliersBySegment)
        {
            // 세그먼트 내 B 시각 단조성 검사 — 역행 히트 제외(반복·충돌 방어)
            var monotonic = new List<TemporalHit>();
            foreach (var h in segHits.OrderBy(h => h.TimeAUs))
            {
                if (monotonic.Count == 0 || h.TimeBUs >= monotonic[^1].TimeBUs)
                {
                    monotonic.Add(h);
                }
            }

            var ordered = monotonic.Select(h => h.TimeAUs).Distinct().OrderBy(t => t).ToList();
            long? runStart = null;
            long runLast = 0;
            foreach (var t in ordered)
            {
                if (runStart is null)
                {
                    runStart = t;
                    runLast = t;
                    continue;
                }
                if (t - runLast <= maxGapUs)
                {
                    runLast = t;
                }
                else
                {
                    if (runLast > runStart)
                    {
                        allIntervals.Add(new Interval(runStart.Value, runLast));
                    }
                    runStart = t;
                    runLast = t;
                }
            }
            if (runStart is not null && runLast > runStart)
            {
                allIntervals.Add(new Interval(runStart.Value, runLast));
            }
        }

        var candidateSet = IntervalSet.From(allIntervals);
        var fullSet = totalLengthUs > 0
            ? IntervalSet.From([new Interval(0, totalLengthUs)])
            : IntervalSet.Empty;
        var unknownSet = fullSet.Difference(candidateSet);

        double? ratio = totalLengthUs > 0
            ? Math.Clamp((double)candidateSet.TotalLengthUs / totalLengthUs, 0.0, 1.0)
            : null;

        return new CoverageVerification(
            CandidateIntervals: candidateSet.Intervals,
            VerifiedIntervals: [],  // 정밀 검증(경계 재검증) 미수행 — 빈 목록이 정직한 표현
            UniqueObservedIntervals: [], // 불일치 검증 미수행 — 미분석을 고유로 판정 금지(INV-01)
            UnknownIntervals: unknownSet.Intervals,
            TotalLengthUs: totalLengthUs,
            CoverageRatio: ratio,
            VerifiedCoverageRatio: totalLengthUs > 0 ? 0.0 : null); // GA-006 — 정밀 검증 미수행 = 0%
    }
}

public enum TrackPresence { Same, OnlyInA, OnlyInB, Different, Unknown }

public sealed record TrackInfo(string Type, string? Codec, int? Channels, string? Language);

/// <summary>
/// AUD-007 확장 — HasUncertainTrack: 유형별 상태에 Unknown이 존재(미확인 속성 — 격이 금지).
/// AudioContentVerified: 오디오 **내용**(지문)이 실제로 검증되었는지 — 메타데이터 일치만으로는 false이며,
/// false인 오디오 Same은 자동 격이 근거가 될 수 없다(감사: 메타데이터만으로 내용 동일 확정 금지).
/// </summary>
public sealed record TrackComparison(
    TrackPresence Video, TrackPresence Audio, TrackPresence Subtitle,
    bool HasUniqueTrack,
    bool HasUncertainTrack = false,
    bool AudioContentVerified = false);

/// <summary>
/// 트랙 보존 비교 (PRD §8.2 — 영상/오디오/자막 구분, INV-02, AUD-007).
/// - 한쪽에만 있는 트랙은 OnlyInA/B이며 HasUniqueTrack=true — **자동 처리 금지 근거**(INV-02).
/// - 속성(코덱·채널·언어)이 미확인이면 Unknown — Same 판정 금지(fail closed), HasUncertainTrack=true.
/// - **audioContentEvidence**(오디오 지문 비교 결과): Different → 동일 코덱이어도 Different 격상;
///   Same → 내용 검증됨; 없음 → 메타데이터만 일치(내용 미검증).
/// - 다중 오디오 트랙은 언어 기준으로 대응 정렬한다(메타 누락 ≠ 트랙 부재 구분 유지).
/// </summary>
public sealed class TrackVerifier
{
    public TrackComparison VerifyTracks(
        IReadOnlyList<TrackInfo> tracksA,
        IReadOnlyList<TrackInfo> tracksB,
        TrackPresence? audioContentEvidence = null)
    {
        var video = Compare(tracksA, tracksB, "Video");
        var audio = Compare(tracksA, tracksB, "Audio");
        var subtitle = Compare(tracksA, tracksB, "Subtitle");

        // AUD-007 — 오디오 내용 검증 결과 격상: 메타 Same이어도 지문이 다르면 Different(내용 다름 구분)
        if (audioContentEvidence == TrackPresence.Different)
        {
            audio = TrackPresence.Different;
        }
        // GA-007 — 단일 증거는 오디오 트랙이 정확히 1개일 때만 전체 검증이 된다.
        // 복수 트랙에서 하나의 불리언/증거로 전체가 검증됐다고 판단하지 않는다.
        var audioCount = tracksB.Count(t => t.Type == "Audio");
        var audioContentVerified = audio == TrackPresence.Same
            && audioContentEvidence == TrackPresence.Same
            && audioCount == 1;

        var hasUnique = video is TrackPresence.OnlyInA or TrackPresence.OnlyInB
            || audio is TrackPresence.OnlyInA or TrackPresence.OnlyInB
            || subtitle is TrackPresence.OnlyInA or TrackPresence.OnlyInB;

        var hasUncertain = video == TrackPresence.Unknown
            || audio == TrackPresence.Unknown
            || subtitle == TrackPresence.Unknown;

        return new TrackComparison(video, audio, subtitle, hasUnique, hasUncertain, audioContentVerified);
    }

    /// <summary>
    /// GA-007 + AUDIT-004 — 트랙별 오디오 내용 증거: B 오디오 트랙 수와 일치하는 증거 목록으로만 전체
    /// 검증을 인정한다. AUDIT-004(N4-00): Different가 없어도 Unknown·OnlyIn 증거가 섞이면 Same으로
    /// 승격하지 않는다(fail closed) — 모든 대응 트랙의 증거가 실제 Same일 때만 AudioContentVerified=true.
    /// Different 증거는 Different 격상, Unknown/누락/중복 대응은 미검증(null 증거)으로 둔다.
    /// </summary>
    public TrackComparison VerifyTracks(
        IReadOnlyList<TrackInfo> tracksA,
        IReadOnlyList<TrackInfo> tracksB,
        IReadOnlyList<TrackPresence> audioContentEvidencePerTrack)
    {
        var bAudioCount = tracksB.Count(t => t.Type == "Audio");
        // 증거 수가 B 오디오 트랙 수와 일치할 때만 전체 커버로 인정한다(불일치면 메타만으로 판정 — 미검증).
        var fullyCovered = audioContentEvidencePerTrack.Count == bAudioCount && bAudioCount > 0;
        var hasDifferent = fullyCovered && audioContentEvidencePerTrack.Contains(TrackPresence.Different);
        var allSame = fullyCovered && audioContentEvidencePerTrack.All(e => e == TrackPresence.Same);
        var aggregate = hasDifferent ? TrackPresence.Different : allSame ? TrackPresence.Same : (TrackPresence?)null;
        var result = VerifyTracks(tracksA, tracksB, aggregate);
        if (allSame)
        {
            // 모든 대응 트랙의 증거가 Same일 때만 전체 검증 성립(GA-007 단일 증거 규칙과 무관)
            result = result with { AudioContentVerified = result.Audio == TrackPresence.Same };
        }
        return result;
    }

    private static TrackPresence Compare(IReadOnlyList<TrackInfo> a, IReadOnlyList<TrackInfo> b, string type)
    {
        // GA-007 — 언어·코덱 정렬은 각 목록 전체를 대상으로 수행한다(비교 쌍 교환 방식 폐지).
        // 트랙 순서가 바뀌어도 동일 구성이면 Same이다. 미확인 속성(null)과 트랙 없음은 구분된다.
        var inA = a.Where(t => t.Type == type).OrderBy(TrackKey).ToList();
        var inB = b.Where(t => t.Type == type).OrderBy(TrackKey).ToList();

        if (inA.Count == 0 && inB.Count == 0)
        {
            return TrackPresence.Same; // 양쪽 모두 없음 — 동일(없음)
        }
        if (inA.Count > 0 && inB.Count == 0)
        {
            return TrackPresence.OnlyInA;
        }
        if (inA.Count == 0 && inB.Count > 0)
        {
            return TrackPresence.OnlyInB;
        }
        if (inA.Count != inB.Count)
        {
            return TrackPresence.Different;
        }

        bool anyUnknown = false;
        for (int i = 0; i < inA.Count; i++)
        {
            var (x, y) = (inA[i], inB[i]);
            if ((x.Codec != null && y.Codec != null && x.Codec != y.Codec)
                || (x.Channels != null && y.Channels != null && x.Channels != y.Channels)
                || (x.Language != null && y.Language != null && x.Language != y.Language))
            {
                return TrackPresence.Different;
            }
            if (x.Codec is null || y.Codec is null)
            {
                anyUnknown = true;
            }
        }
        return anyUnknown ? TrackPresence.Unknown : TrackPresence.Same;
    }

    private static (string Lang, string Codec, int Channels) TrackKey(TrackInfo t) =>
        (t.Language ?? "", t.Codec ?? "", t.Channels ?? -1);
}

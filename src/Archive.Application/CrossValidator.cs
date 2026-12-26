using Archive.Storage;
using Microsoft.Data.Sqlite;
using System.Numerics;

namespace Archive.Application;

/// <summary>오디오 지문 비교 판정. Uncertain에는 저정보(무음·반복음)가 포함된다.</summary>
public enum AudioMatchState { Same, Different, Uncertain, NoEvidence }

/// <summary>오디오 지문 비교 결과 — 매치율·다양성은 관측용, State만 판정 재료다.
/// OffsetChunks는 발견된 시간축 대응(b[i] ↔ a[i+OffsetChunks])이며 오프셋 검색 미사용 시 0이다.</summary>
public sealed record AudioComparison(AudioMatchState State, double MatchRatio, double Diversity, bool LowInfo, int OffsetChunks = 0);

/// <summary>
/// P1-013 Stage 8 — 후보 쌍의 영상·오디오 교차 검증(next3.md §7).
/// - LSH 후보(영상 합치)에 실제 오디오 비교를 수행한다 — 지문 생성만으로 오디오 비교를 완료 처리하지 않는다.
/// - 무음·저정보 오디오는 구분한다(합성 실측: 다양성 0.02 vs 리치 0.93+) — 사인·무음의 해시 우연 일치를
///   오디오 합치 근거로 쓰지 않는다(음악 반복·무음 오탐 방어).
/// - 판정: 영상 합치+오디오 합치 → CROSS_VERIFIED, 오디오 상이 → CROSS_CONFLICT(REVIEW/HOLD 대상),
///   오디오 근거 없음·저정보 → CROSS_INCONCLUSIVE. 후보는 여전히 "조사 대상"이며 Verified 승격은 Stage 9~11이다.
/// - 임계값(0.9/0.5·다양성 0.5·청크 허용 6)은 합성 실측(동일 1.0/이종 0.10) 기준의 실험 기본값이다(PRD §10.1).
/// </summary>
public static class CrossValidator
{
    public const string VerifiedState = "CROSS_VERIFIED";
    public const string ConflictState = "CROSS_CONFLICT";
    public const string InconclusiveState = "CROSS_INCONCLUSIVE";

    /// <summary>정렬 청크 단위 raw 지문 비교(순수 함수 — 오프셋 무시, 시간축 정렬은 Stage 9).</summary>
    public static AudioComparison CompareAudio(uint[] a, uint[] b, int chunkTolerance = 6)
    {
        var n = Math.Min(a.Length, b.Length);
        if (n == 0)
        {
            return new AudioComparison(AudioMatchState.NoEvidence, 0, 0, LowInfo: false);
        }

        // 저정보 구분 — 두 배열 중 하나라도 반복값이 지배하면 비교 근거 없음(무음·반복음 오탐 방어)
        var diversity = Math.Min(DistinctRatio(a, n), DistinctRatio(b, n));
        if (diversity < 0.5)
        {
            return new AudioComparison(AudioMatchState.Uncertain, MatchRatio(a, b, n, chunkTolerance), diversity, LowInfo: true);
        }

        var ratio = MatchRatio(a, b, n, chunkTolerance);
        var state = ratio >= 0.9 ? AudioMatchState.Same
            : ratio <= 0.5 ? AudioMatchState.Different
            : AudioMatchState.Uncertain;
        return new AudioComparison(state, ratio, diversity, LowInfo: false);
    }

    /// <summary>
    /// 오프셋 검색 오디오 비교(next3 §341 "지문 간 시간축 대응 및 오프셋 계산 구현") — 양방향 후보
    /// 오프셋(-maxSearch..+maxSearch)에서 최적 매치율을 찾는다. 시작 오프셋이 있는 클립(중간 클립)도
    /// 대응을 발견한다. 저정보 guard는 기존과 동일하며, 겹침이 최소 청크 미달인 오프셋은 근거로 쓰지
    /// 않는다(작은 겹침의 우연 일치 방어). 판정 기준은 기존 0.9/0.5와 동일하다(PRD §10.1).
    /// </summary>
    public static AudioComparison CompareAudioWithOffset(
        uint[] a, uint[] b, int chunkTolerance = 6, int maxSearchChunks = 64, int minOverlapChunks = 8)
    {
        var n = Math.Min(a.Length, b.Length);
        if (n == 0)
        {
            return new AudioComparison(AudioMatchState.NoEvidence, 0, 0, LowInfo: false);
        }

        // 저정보 구분 — 기존 CompareAudio와 동일 판정(무음·반복음 오탐 방어)
        var diversity = Math.Min(DistinctRatio(a, a.Length), DistinctRatio(b, b.Length));
        if (diversity < 0.5)
        {
            return new AudioComparison(AudioMatchState.Uncertain, MatchRatio(a, b, n, chunkTolerance), diversity, LowInfo: true);
        }

        var bestRatio = -1.0;
        var bestOffset = 0;
        for (int off = -maxSearchChunks; off <= maxSearchChunks; off++)
        {
            var overlap = off >= 0
                ? Math.Min(b.Length, a.Length - off)
                : Math.Min(a.Length, b.Length + off);
            if (overlap < minOverlapChunks)
            {
                continue; // 겹침 과소 — 우연 일치 근거로 쓰지 않는다
            }
            var matches = 0;
            for (int i = 0; i < overlap; i++)
            {
                var av = off >= 0 ? a[i + off] : a[i];
                var bv = off >= 0 ? b[i] : b[i - off];
                if (System.Numerics.BitOperations.PopCount(av ^ bv) <= chunkTolerance)
                {
                    matches++;
                }
            }
            var ratio = (double)matches / overlap;
            if (ratio > bestRatio)
            {
                bestRatio = ratio;
                bestOffset = off;
            }
        }

        if (bestRatio < 0)
        {
            return new AudioComparison(AudioMatchState.NoEvidence, 0, diversity, LowInfo: false);
        }
        var state = bestRatio >= 0.9 ? AudioMatchState.Same
            : bestRatio <= 0.5 ? AudioMatchState.Different
            : AudioMatchState.Uncertain;
        return new AudioComparison(state, bestRatio, diversity, LowInfo: false, bestOffset);
    }

    private static double DistinctRatio(uint[] values, int n)
    {
        var seen = new HashSet<uint>();
        for (int i = 0; i < n; i++)
        {
            seen.Add(values[i]);
        }
        return (double)seen.Count / n;
    }

    private static double MatchRatio(uint[] a, uint[] b, int n, int tolerance)
    {
        var matches = 0;
        for (int i = 0; i < n; i++)
        {
            if (BitOperations.PopCount(a[i] ^ b[i]) <= tolerance)
            {
                matches++;
            }
        }
        return (double)matches / n;
    }
}

/// <summary>Stage 8 실행기 — FINGERPRINT_CANDIDATE 쌍을 순회해 오디오 교차 검증으로 상태를 갱신한다(멱등).</summary>
public sealed class CrossValidationRunner
{
    private readonly Database _db;
    private readonly AudioFingerprinter _audio;

    public CrossValidationRunner(Database db, AudioFingerprinter audio)
    {
        _db = db;
        _audio = audio;
    }

    /// <summary>검증 실행 — (verified, conflicts, inconclusive) 이번 실행 갱신 수.</summary>
    public (long Verified, long Conflicts, long Inconclusive) Validate(CancellationToken ct = default)
    {
        long verified = 0, conflicts = 0, inconclusive = 0;
        ct.ThrowIfCancellationRequested();
        foreach (var (edgeId, a, b) in CandidatePairs(_db, ct))
        {
            ct.ThrowIfCancellationRequested();
            var comparison = ComparePair(a, b);
            var state = comparison.State switch
            {
                AudioMatchState.Same => CrossValidator.VerifiedState,
                AudioMatchState.Different => CrossValidator.ConflictState,
                _ => CrossValidator.InconclusiveState, // Uncertain(저정보 포함)·NoEvidence — 오디오 근거 없음
            };
            if (UpdateEdgeState(edgeId, state))
            {
                switch (state)
                {
                    case CrossValidator.VerifiedState: verified++; break;
                    case CrossValidator.ConflictState: conflicts++; break;
                    default: inconclusive++; break;
                }
            }
        }
        return (verified, conflicts, inconclusive);
    }

    /// <summary>N4-04 — 쌍의 오디오 비교. 멀티트랙(양쪽 오디오 트랙 수 동일·2 이상)이면 트랙별 비교:
    /// 하나라도 Different면 Different 격상(언어·인덱스만으로 동일 확정 금지), 모두 Same이면 Same,
    /// 트랙 수 불일치·증거 누락은 Unknown으로 남긴다(GA-007 — 미검증 트랙을 Same으로 승격 금지).</summary>
    internal AudioComparison ComparePair(string a, string b)
    {
        var trackCount = _audio.AudioTrackCount(a);
        if (trackCount < 2 || _audio.AudioTrackCount(b) != trackCount)
        {
            var fa = _audio.GetCached(a);
            var fb = _audio.GetCached(b);
            return fa is null || fb is null
                ? new AudioComparison(AudioMatchState.NoEvidence, 0, 0, LowInfo: false)
                : CrossValidator.CompareAudioWithOffset(fa.RawFingerprint, fb.RawFingerprint);
        }

        AudioMatchState aggregate = AudioMatchState.Same;
        for (int track = 0; track < trackCount; track++)
        {
            var fa = _audio.GetCached(a, 0, track);
            var fb = _audio.GetCached(b, 0, track);
            if (fa is null || fb is null || fa.RawFingerprint.Length == 0 || fb.RawFingerprint.Length == 0)
            {
                aggregate = AudioMatchState.Uncertain; // 지원 불가 트랙 — Unknown
                continue;
            }
            var trackComparison = CrossValidator.CompareAudioWithOffset(fa.RawFingerprint, fb.RawFingerprint);
            if (trackComparison.State == AudioMatchState.Different)
            {
                return trackComparison; // 하나라도 상이 — 상충 격상
            }
            if (trackComparison.State != AudioMatchState.Same)
            {
                aggregate = AudioMatchState.Uncertain; // 확정 불가 트랙 — Unknown
            }
        }
        return new AudioComparison(aggregate, 0, 0, LowInfo: false);
    }

    /// <summary>현재 버전 간 FINGERPRINT_CANDIDATE 쌍만 대상(INV-05 — 과거 버전 제외).</summary>
    internal static IEnumerable<(long EdgeId, string A, string B)> CandidatePairs(Database db, CancellationToken ct = default)
    {
        const int size = 512;
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT MAX(edge_id) FROM candidate_edges";
        if (cmd.ExecuteScalar() is not long last) yield break;
        // 두 IN 조건이 쌍 인덱스에서 버전 수의 제곱만큼 탐색되는 것을 피한다.
        var current = new HashSet<string>(StringComparer.Ordinal);
        cmd.CommandText = "SELECT current_version FROM files WHERE current_version IS NOT NULL";
        using (var r = cmd.ExecuteReader())
            while (r.Read())
            {
                ct.ThrowIfCancellationRequested();
                current.Add(r.GetString(0));
            }
        cmd.CommandText = """
            SELECT edge_id, version_a, version_b FROM candidate_edges
            WHERE edge_id BETWEEN $start AND $last AND state='FINGERPRINT_CANDIDATE'
            ORDER BY edge_id LIMIT $size;
            """;
        cmd.Parameters.AddWithValue("$last", last);
        cmd.Parameters.AddWithValue("$size", size);
        var start = cmd.Parameters.AddWithValue("$start", long.MinValue);
        var page = new List<(long Id, string A, string B)>(size);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            page.Clear();
            using (var r = cmd.ExecuteReader())
                while (r.Read()) page.Add((r.GetInt64(0), r.GetString(1), r.GetString(2)));
            foreach (var pair in page)
                if (current.Contains(pair.A) && current.Contains(pair.B)) yield return pair;
            if (page.Count < size || page[^1].Id == last) yield break;
            start.Value = page[^1].Id + 1;
        }
    }

    private bool UpdateEdgeState(long edgeId, string state)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE candidate_edges SET state = $s WHERE edge_id = $id AND state = 'FINGERPRINT_CANDIDATE';";
        cmd.Parameters.AddWithValue("$s", state);
        cmd.Parameters.AddWithValue("$id", edgeId);
        return cmd.ExecuteNonQuery() > 0;
    }
}

using System.Numerics;

namespace Archive.Application;

public sealed record CandidateHit(string VersionId, int MinHamming, int HitFrameIndex, bool Overflow, int HitCount);

/// <summary>
/// P1-012 — 조회 결과에 top-K 잘림 상태와 오버플로우 관측을 명시한다.
/// OverflowSeen/TopKTruncated는 '고유 판정' 근거로 사용되어서는 안 된다(미정보 — PRD §7.3).
/// </summary>
public sealed record CandidateQueryResult(
    IReadOnlyList<CandidateHit> Hits,
    bool TopKTruncated,
    bool OverflowSeen);

/// <summary>
/// M09 CandidateIndex — 프레임 pHash의 밴드 LSH 역색인 (PRD §7.3).
/// - 64비트 해시를 bands×width로 분할, 밴드 키 → posting list(version, frameIndex, hash)
/// - FindCandidates: 밴드 키 일치 posting만 실해밍 비교(전체 pairwise 금지), 버전별 최소 해밍 + 히트 수 → top-K
/// - P1-012 — hot key: 밴당 posting 상한 도달 시 **추가를 중단**한다(메모리 상한 실제 적용) —
///   초과분은 기록되지 않으며 Overflow 마킹으로 미정보 표시. 관여 결과는 '고유 판정' 근거로 사용 금지.
/// - P1-012 — RemoveVersion: 파일 단위 지문 삭제·증분 갱신 지원.
/// - LSH 특성상 recall 완전 보장은 없다 — brute-force baseline 대비 실측 recall로만 평가한다.
/// </summary>
public sealed class CandidateIndex
{

    private readonly int _bands;
    private readonly int _width;
    private readonly int _maxPostingsPerBand;
    private readonly int _topK;
    // N4-04 잔여 — BandKey를 ulong로 인코딩한다(1차 실측: 문자열 키 1,600만 생성이 GC 병목,
    // 100만 지문 검색 45분 미완료). 인코딩만 변경 — posting 내용·판정 로직·recall 동일.
    private readonly Dictionary<ulong, BandPosting> _postings = new();
    private long _postingCount;

    public CandidateIndex(int bands = 8, int width = 8, int maxPostingsPerBand = 4096, int topK = 20)
    {
        if (bands * width != 64)
        {
            throw new ArgumentException("bands×width는 64비트를 커버해야 합니다.");
        }
        _bands = bands;
        _width = width;
        _maxPostingsPerBand = maxPostingsPerBand;
        _topK = topK;
    }

    public long PostingCount => _postingCount;
    public string AlgorithmVersion => "banded-lsh-v1";
    public int Bands => _bands;
    public int Width => _width;
    public int MaxPostingsPerBand => _maxPostingsPerBand;
    public int TopK => _topK;

    public void AddFrame(string versionId, int frameIndex, ulong hash)
    {
        for (int band = 0; band < _bands; band++)
        {
            var key = BandKey(hash, band);
            if (!_postings.TryGetValue(key, out var posting))
            {
                _postings[key] = posting = new BandPosting();
            }
            // P1-012 — 상한 도달 후에는 추가하지 않는다(메모리·posting 상한 실제 적용).
            // 초과분은 기록되지 않으며 Overflow 마킹으로 미정보 표시된다.
            if (posting.Items.Count >= _maxPostingsPerBand)
            {
                posting.Overflow = true;
                continue;
            }
            posting.Items.Add(new PostingEntry(versionId, frameIndex, hash));
            _postingCount++;
        }
    }

    /// <summary>P1-012 — 파일(버전) 단위 지문 삭제: 모든 밴드 posting에서 해당 버전 항목을 제거한다.</summary>
    public void RemoveVersion(string versionId)
    {
        foreach (var key in _postings.Keys.ToList())
        {
            var posting = _postings[key];
            var removed = posting.Items.RemoveAll(e => e.VersionId == versionId);
            if (removed > 0)
            {
                _postingCount -= removed;
            }
            if (posting.Items.Count == 0)
            {
                _postings.Remove(key);
            }
        }
    }

    public CandidateQueryResult FindCandidates(ulong hash, int threshold, int? topK = null)
    {
        var limit = topK ?? _topK;
        var best = new Dictionary<string, (int MinHamming, int Frame, bool Overflow, HashSet<int> Frames)>();
        var overflowSeen = false;

        for (int band = 0; band < _bands; band++)
        {
            var key = BandKey(hash, band);
            if (!_postings.TryGetValue(key, out var posting))
            {
                continue;
            }
            if (posting.Overflow)
            {
                overflowSeen = true; // 상한 초과 밴드 관여 — 미정보 표시
            }
            foreach (var entry in posting.Items)
            {
                var hamming = BitOperations.PopCount(entry.Hash ^ hash);
                if (hamming > threshold)
                {
                    continue;
                }
                if (best.TryGetValue(entry.VersionId, out var current))
                {
                    current.Frames.Add(entry.FrameIndex); // P1-012 - 서로 다른 프레임 히트 수(연속성 재료)
                    best[entry.VersionId] = hamming < current.MinHamming
                        ? (hamming, entry.FrameIndex, overflowSeen || current.Overflow, current.Frames)
                        : (current.MinHamming, current.Frame, overflowSeen || current.Overflow, current.Frames);
                }
                else
                {
                    best[entry.VersionId] = (hamming, entry.FrameIndex, overflowSeen, new HashSet<int> { entry.FrameIndex });
                }
            }
        }

        var ordered = best
            .OrderBy(kv => kv.Value.MinHamming)
            .ThenByDescending(kv => kv.Value.Frames.Count) // 동률 시 히트 수 우선 — 시간적 연속성 재료
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .ToList();

        return new CandidateQueryResult(
            ordered.Take(limit).Select(kv => new CandidateHit(kv.Key, kv.Value.MinHamming, kv.Value.Frame, kv.Value.Overflow, kv.Value.Frames.Count)).ToList(),
            TopKTruncated: ordered.Count > limit,
            OverflowSeen: overflowSeen);
    }

    private ulong BandKey(ulong hash, int band)
    {
        ulong value = (hash >> (band * _width)) & ((1UL << _width) - 1);
        return ((ulong)band << 56) | value; // band < 8, value < 2^width — 충돌 없음
    }

    private sealed record PostingEntry(string VersionId, int FrameIndex, ulong Hash);

    private sealed class BandPosting
    {
        public List<PostingEntry> Items { get; } = [];
        public bool Overflow { get; set; }
    }
}

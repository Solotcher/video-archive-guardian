using System.Numerics;

namespace Archive.Application;

public sealed record CandidateHit(string VersionId, int MinHamming, int HitFrameIndex, bool Overflow);

/// <summary>
/// M09 CandidateIndex — 프레임 pHash의 밴드 LSH 역색인 (PRD §7.3).
/// - 64비트 해시를 bands×width로 분할, 밴드 키 → posting list(version, frameIndex, hash)
/// - FindCandidates: 밴드 키 일치 posting만 실해밍 비교(전체 pairwise 금지), 버전별 최소 해밍 → top-K
/// - hot key: 밴드당 posting 상한 초과 시 overflow 마킹 — 관여 결과는 미정보 표시이며
///   '고유 판정' 근거로 절대 사용되지 않는다(PRD §7.3 상한 초과 후보를 고유로 표시 금지).
/// - LSH 특성상 recall 완전 보장은 없다 — brute-force baseline 대비 실측 recall로만 평가한다.
/// </summary>
public sealed class CandidateIndex
{
    private readonly int _bands;
    private readonly int _width;
    private readonly int _maxPostingsPerBand;
    private readonly int _topK;
    private readonly Dictionary<string, BandPosting> _postings = new();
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

    public void AddFrame(string versionId, int frameIndex, ulong hash)
    {
        for (int band = 0; band < _bands; band++)
        {
            var key = BandKey(hash, band);
            if (!_postings.TryGetValue(key, out var posting))
            {
                _postings[key] = posting = new BandPosting();
            }
            posting.Items.Add(new PostingEntry(versionId, frameIndex, hash));
            if (posting.Items.Count > _maxPostingsPerBand)
            {
                posting.Overflow = true; // 상한 초과 기록 — 관여 결과는 미정보로 표시된다
            }
            _postingCount++;
        }
    }

    public IReadOnlyList<CandidateHit> FindCandidates(ulong hash, int threshold, int? topK = null)
    {
        var limit = topK ?? _topK;
        var best = new Dictionary<string, (int MinHamming, int Frame, bool Overflow)>();

        for (int band = 0; band < _bands; band++)
        {
            var key = BandKey(hash, band);
            if (!_postings.TryGetValue(key, out var posting))
            {
                continue;
            }
            foreach (var entry in posting.Items)
            {
                var hamming = BitOperations.PopCount(entry.Hash ^ hash);
                if (hamming > threshold)
                {
                    continue;
                }
                var overflow = posting.Overflow;
                if (best.TryGetValue(entry.VersionId, out var current))
                {
                    best[entry.VersionId] = hamming < current.MinHamming
                        ? (hamming, entry.FrameIndex, overflow || current.Overflow)
                        : (current.MinHamming, current.Frame, overflow || current.Overflow);
                }
                else
                {
                    best[entry.VersionId] = (hamming, entry.FrameIndex, overflow);
                }
            }
        }

        return best
            .OrderBy(kv => kv.Value.MinHamming)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Take(limit)
            .Select(kv => new CandidateHit(kv.Key, kv.Value.MinHamming, kv.Value.Frame, kv.Value.Overflow))
            .ToList();
    }

    private string BandKey(ulong hash, int band)
    {
        ulong value = (hash >> (band * _width)) & ((1UL << _width) - 1);
        return $"{band}:{value:x16}";
    }

    private sealed record PostingEntry(string VersionId, int FrameIndex, ulong Hash);

    private sealed class BandPosting
    {
        public List<PostingEntry> Items { get; } = [];
        public bool Overflow { get; set; }
    }
}

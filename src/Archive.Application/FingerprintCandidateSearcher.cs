using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

/// <summary>
/// P1-013 Stage 7 — 영상 지문(pHash) 기반 후보 쌍 산출(PRD §7.3).
/// - 현재 버전의 프레임 해시를 CandidateIndex(밴드 LSH, P1-012)에 적재하고 프레임별 조회로 쌍 증거를 집계한다.
/// - 전체 pairwise 금지 원칙 유지: 비교는 밴드 키가 일치한 posting으로 한정된다.
/// - 결과는 candidate_edges에 FINGERPRINT_CANDIDATE로 기록되는 **조사 대상**이며 판정이 아니다 —
///   승격·검증은 Stage 8+(교차 검증·정렬·정밀 분석)에서 수행한다. threshold는 recall 우선의 실험 기본값이다.
/// </summary>
public sealed class FingerprintCandidateSearcher
{
    public const string EdgeState = "FINGERPRINT_CANDIDATE";

    private readonly Database _db;
    private readonly int _threshold;
    private readonly double _framesPerSecond;

    public FingerprintCandidateSearcher(Database db, int threshold = 24, double framesPerSecond = 1.0)
    {
        _db = db;
        _threshold = threshold;
        _framesPerSecond = framesPerSecond;
    }

    /// <summary>후보 쌍을 산출해 저장하고, 이번 실행에서 발견한 고유 쌍 수를 반환한다.</summary>
    public int Search(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var framesByVersion = LoadCurrentFrameHashes();
        var index = new CandidateIndex();
        foreach (var (versionId, frames) in framesByVersion)
        {
            foreach (var (frameIndex, hash) in frames)
            {
                index.AddFrame(versionId, frameIndex, hash);
            }
        }

        // 쌍 증거 집계 — 버전 쌍별 최소 해밍과 히트 프레임 수(연속성 재료)
        var evidence = new Dictionary<(string A, string B), (int MinHamming, HashSet<int> Frames)>();
        foreach (var (versionId, frames) in framesByVersion)
        {
            foreach (var (frameIndex, hash) in frames)
            {
                var result = index.FindCandidates(hash, _threshold);
                foreach (var hit in result.Hits)
                {
                    if (hit.VersionId == versionId)
                    {
                        continue; // 자기 자신 제외
                    }
                    var (a, b) = string.CompareOrdinal(versionId, hit.VersionId) <= 0
                        ? (versionId, hit.VersionId)
                        : (hit.VersionId, versionId);
                    if (!evidence.TryGetValue((a, b), out var current))
                    {
                        evidence[(a, b)] = (hit.MinHamming, [frameIndex]);
                    }
                    else
                    {
                        current.Frames.Add(frameIndex);
                        evidence[(a, b)] = (Math.Min(current.MinHamming, hit.MinHamming), current.Frames);
                    }
                }
            }
        }

        var saved = 0;
        foreach (var ((a, b), pair) in evidence)
        {
            ct.ThrowIfCancellationRequested();
            if (UpsertEdge(a, b, pair.MinHamming))
            {
                saved++;
            }
        }
        return evidence.Count;
    }

    /// <summary>현재 버전의 프레임 해시만 적재한다 — 과거 버전은 후보 대상에서 제외한다(INV-05).</summary>
    private Dictionary<string, List<(int FrameIndex, ulong Hash)>> LoadCurrentFrameHashes()
    {
        var frames = new Dictionary<string, List<(int, ulong)>>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT fr.version_id, fr.chunk_no, fr.blob_ref
            FROM fingerprints fr
            JOIN files f ON f.current_version = fr.version_id
            WHERE fr.modality = $m AND fr.algorithm = $a AND fr.params_hash = $p
            ORDER BY fr.version_id, fr.chunk_no;
            """;
        cmd.Parameters.AddWithValue("$m", VisualFingerprinter.Modality);
        cmd.Parameters.AddWithValue("$a", VisualFingerprinter.Algorithm);
        cmd.Parameters.AddWithValue("$p", VisualFingerprinter.ParamsHash(_framesPerSecond));
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var versionId = r.GetString(0);
            if (!frames.TryGetValue(versionId, out var list))
            {
                frames[versionId] = list = [];
            }
            list.Add(((int)(long)r[1], Convert.ToUInt64(r.GetString(2), 16)));
        }
        return frames;
    }

    /// <summary>후보 edge 저장(중복 방지 — 동일 쌍의 기존 visual-lsh edge는 상태가 바뀌었어도 재생성하지 않는다). 신규 저장 시 true.</summary>
    private bool UpsertEdge(string a, string b, int minHamming)
    {
        using var check = _db.Connection.CreateCommand();
        check.CommandText = """
            SELECT COUNT(*) FROM candidate_edges
            WHERE version_a = $a AND version_b = $b AND source_flags = 'visual-lsh';
            """;
        check.Parameters.AddWithValue("$a", a);
        check.Parameters.AddWithValue("$b", b);
        if ((long)(check.ExecuteScalar() ?? 0L) > 0)
        {
            return false;
        }
        using var insert = _db.Connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO candidate_edges(version_a, version_b, source_flags, retrieval_score, state)
            VALUES ($a, $b, 'visual-lsh', $score, $s);
            """;
        insert.Parameters.AddWithValue("$a", a);
        insert.Parameters.AddWithValue("$b", b);
        insert.Parameters.AddWithValue("$score", (double)minHamming);
        insert.Parameters.AddWithValue("$s", EdgeState);
        return insert.ExecuteNonQuery() > 0;
    }
}

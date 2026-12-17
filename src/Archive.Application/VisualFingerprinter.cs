using System.Numerics;
using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

public sealed record FrameHash(int FrameIndex, ulong Hash);

/// <summary>
/// M07 VisualFingerprinter — 프레임별 64비트 pHash(DCT) 제공자 (PRD §7.2 저해상도 지문).
/// 16×16 gray → 2D DCT → 좌상단 8×8 저주파 → AC 중앙값 기반 64비트.
/// **ADR-0003의 1차 지문은 PDQ(C++ 어댑터)이며, pHash는 베이스라인/보조다** — 본 제공자는 캐시·파이프라인
/// 구조 확립과 실험 baseline 목적이며, PDQ 어댑터는 별도 TASK에서 교체 투입된다.
/// 해시는 fingerprints 테이블에 chunk_no=frame index로 저장(캐시 — version_id 기반 증분).
/// </summary>
public sealed class VisualFingerprinter
{
    public const string Modality = "phash";
    public const string Algorithm = "phash-dct16-v1";
    public const int FrameSize = 16;
    public const int BytesPerFrame = FrameSize * FrameSize;

    private readonly Database _db;
    private readonly MediaWorker _worker;

    public VisualFingerprinter(Database db, MediaWorker worker)
    {
        _db = db;
        _worker = worker;
    }

    /// <summary>프레임 지문 목록 계산(캐시 우선). 반환 인덱스는 frame index(fps 기반 시간축)다.</summary>
    public List<FrameHash> Compute(string versionId, string mediaPath, double framesPerSecond, CancellationToken ct = default)
    {
        var paramsHash = ParamsHash(framesPerSecond);
        var cached = GetCached(versionId, paramsHash);
        if (cached is not null)
        {
            return cached;
        }

        var raw = _worker.ExtractGrayFrames(mediaPath, framesPerSecond, ct);
        var frames = new List<FrameHash>();
        for (int offset = 0; offset + BytesPerFrame <= raw.Length; offset += BytesPerFrame)
        {
            var hash = HashGrayFrame(raw.AsSpan(offset, BytesPerFrame));
            frames.Add(new FrameHash(offset / BytesPerFrame, hash));
        }

        SaveCache(versionId, paramsHash, frames);
        return frames;
    }

    /// <summary>16×16 gray 프레임 → 64비트 pHash (2D DCT-II → 8×8 저주파 → AC 중앙값 임계).</summary>
    public static ulong HashGrayFrame(ReadOnlySpan<byte> gray16x16)
    {
        const int n = FrameSize;
        var pixels = new double[n * n];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = gray16x16[i];
        }

        // 2D DCT-II (직접 합산 — 16×16은 비용이 매우 낮다)
        var dct = new double[n * n];
        for (int u = 0; u < n; u++)
        {
            for (int v = 0; v < n; v++)
            {
                double sum = 0;
                for (int y = 0; y < n; y++)
                {
                    for (int x = 0; x < n; x++)
                    {
                        sum += pixels[y * n + x]
                            * Math.Cos((2 * x + 1) * v * Math.PI / (2 * n))
                            * Math.Cos((2 * y + 1) * u * Math.PI / (2 * n));
                    }
                }
                dct[u * n + v] = sum;
            }
        }

        // 좌상단 8×8 저주파 — AC(0,0 제외) 중앙값으로 임계화 → 64비트
        var lowFreq = new double[64];
        for (int u = 0; u < 8; u++)
        {
            for (int v = 0; v < 8; v++)
            {
                lowFreq[u * 8 + v] = dct[u * n + v];
            }
        }
        var ac = lowFreq.Skip(1).OrderBy(x => x).ToArray();
        double median = ac[ac.Length / 2];

        ulong hash = 0;
        for (int i = 0; i < 64; i++)
        {
            if (lowFreq[i] > median)
            {
                hash |= 1UL << i;
            }
        }
        return hash;
    }

    /// <summary>해밍 거리 — 비교 실험의 시작점이며 안전 threshold가 아니다 (PRD §10.1).</summary>
    public static int Hamming(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    /// <summary>프레임 지문 파라미터 해시 — 캐시 조회·Stage 7 후보 검색이 동일 키를 사용한다.</summary>
    public static string ParamsHash(double fps) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{Algorithm}:{fps}")))[..16];

    /// <summary>N4-02 — 현재 파라미터(params_hash)로 완전 캐시가 존재하는지(구버전 캐시는 미해당).</summary>
    public bool HasCachedFingerprints(string versionId, double framesPerSecond) =>
        GetCached(versionId, ParamsHash(framesPerSecond)) is not null;

    private List<FrameHash>? GetCached(string versionId, string paramsHash)
    {
        var frames = new List<FrameHash>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT chunk_no, blob_ref FROM fingerprints
            WHERE version_id = $id AND modality = $m AND algorithm = $a AND params_hash = $p
            ORDER BY chunk_no;
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        cmd.Parameters.AddWithValue("$m", Modality);
        cmd.Parameters.AddWithValue("$a", Algorithm);
        cmd.Parameters.AddWithValue("$p", paramsHash);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            frames.Add(new FrameHash((int)(long)r[0], Convert.ToUInt64(r.GetString(1), 16)));
        }
        return frames.Count > 0 ? frames : null;
    }

    private void SaveCache(string versionId, string paramsHash, List<FrameHash> frames)
    {
        using var tx = _db.Connection.BeginTransaction();
        foreach (var frame in frames)
        {
            using var cmd = _db.Connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT OR IGNORE INTO fingerprints(version_id, modality, algorithm, algorithm_version, params_hash, chunk_no, blob_ref)
                VALUES ($id, $m, $a, '1', $p, $c, $b);
                """;
            cmd.Parameters.AddWithValue("$id", versionId);
            cmd.Parameters.AddWithValue("$m", Modality);
            cmd.Parameters.AddWithValue("$a", Algorithm);
            cmd.Parameters.AddWithValue("$p", paramsHash);
            cmd.Parameters.AddWithValue("$c", frame.FrameIndex);
            cmd.Parameters.AddWithValue("$b", frame.Hash.ToString("x16"));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
}

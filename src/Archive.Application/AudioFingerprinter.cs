using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

public sealed record AudioFingerprint(int DurationSeconds, uint[] RawFingerprint);

/// <summary>
/// M08 AudioFingerprint — fpcalc(Chromaprint) raw 지문 (PRD §7.2, ADR-0003).
/// **-length를 항상 명시 지정한다**: fpcalc 기본 120초 제한이 방송 길이 분석을 조용히 잘라내는 것을
/// 방지하기 위함(TASK-002 원문 확인). lengthSeconds=0은 전체 분석을 요청한다.
/// 캐시는 fingerprints 테이블(version_id 기반)에 저장 — 스캔 버전이 바뀌면 자동 무효(PRD §12.2 증분).
/// </summary>
public sealed class AudioFingerprinter
{
    public const string Modality = "chromaprint-raw";
    public const string Algorithm = "fpcalc-raw-v1";

    private readonly Database _db;
    private readonly MediaWorker _worker;
    private readonly string _fpcalcPath;
    private readonly long _maxOutputBytes;
    private readonly TimeSpan _timeout;

    public AudioFingerprinter(
        Database db, MediaWorker worker, string? fpcalcPath = null,
        long maxOutputBytes = 64 * 1024 * 1024, TimeSpan? timeout = null)
    {
        _db = db;
        _worker = worker;
        _fpcalcPath = fpcalcPath ?? "fpcalc"; // 경로 미지정 시 PATH에서 탐색(MediaWorker ffmpeg 규약과 동일)
        _maxOutputBytes = maxOutputBytes;
        _timeout = timeout ?? TimeSpan.FromMinutes(15);
    }

    /// <summary>raw 지문 계산(캐시 우선). lengthSeconds=0이면 전체 길이 분석.</summary>
    public AudioFingerprint Compute(string versionId, string mediaPath, int lengthSeconds = 0, CancellationToken ct = default)
    {
        var paramsHash = ParamsHash(lengthSeconds);
        var cached = GetCached(versionId, paramsHash);
        if (cached is not null)
        {
            return cached;
        }

        var (raw, _) = _worker.Run(_fpcalcPath,
        [
            "-raw",
            "-length", lengthSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            mediaPath,
        ], _maxOutputBytes, ct);

        var output = System.Text.Encoding.UTF8.GetString(raw);
        var duration = 0;
        var values = new List<uint>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("DURATION=", StringComparison.Ordinal))
            {
                _ = int.TryParse(line["DURATION=".Length..], out duration);
            }
            else if (line.StartsWith("FINGERPRINT", StringComparison.Ordinal) && line.Contains('=')) // FINGERPRINT= 또는 FINGERPRINT1=
            {
                var valuesPart = line[(line.IndexOf('=') + 1)..];
                foreach (var token in valuesPart.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (uint.TryParse(token, out var v))
                    {
                        values.Add(v);
                    }
                }
            }
        }
        if (values.Count == 0)
        {
            throw new MediaToolException($"fpcalc raw 지문 파싱 실패(오디오 없음일 수 있음): {mediaPath}");
        }

        SaveCache(versionId, paramsHash, duration, values);
        return new AudioFingerprint(duration, [.. values]);
    }

    private string ParamsHash(int lengthSeconds) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{Algorithm}:{lengthSeconds}")))[..16];

    /// <summary>N4-02 — 현재 파라미터(기본 길이)로 완전 캐시가 존재하는지(구버전 캐시는 미해당).</summary>
    public bool HasCachedFingerprints(string versionId) => GetCached(versionId, 0) is not null;

    /// <summary>캐시된 raw 지문 조회(재계산 없음). Stage 8 교차 검증이 파일 재접근 없이 사용한다.</summary>
    public AudioFingerprint? GetCached(string versionId, int lengthSeconds = 0) =>
        GetCached(versionId, ParamsHash(lengthSeconds));

    private AudioFingerprint? GetCached(string versionId, string paramsHash)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT blob_ref FROM fingerprints
            WHERE version_id = $id AND modality = $m AND algorithm = $a AND params_hash = $p AND chunk_no = 0;
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        cmd.Parameters.AddWithValue("$m", Modality);
        cmd.Parameters.AddWithValue("$a", Algorithm);
        cmd.Parameters.AddWithValue("$p", paramsHash);
        var blob = cmd.ExecuteScalar() as string;
        if (blob is null)
        {
            return null;
        }
        var duration = int.Parse(blob.Split('|')[0]);
        var values = blob.Split('|')[1].Split(',').Select(uint.Parse).ToArray();
        return new AudioFingerprint(duration, values);
    }

    private void SaveCache(string versionId, string paramsHash, int duration, List<uint> values)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO fingerprints(version_id, modality, algorithm, algorithm_version, params_hash, chunk_no, blob_ref)
            VALUES ($id, $m, $a, '1', $p, 0, $b);
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        cmd.Parameters.AddWithValue("$m", Modality);
        cmd.Parameters.AddWithValue("$a", Algorithm);
        cmd.Parameters.AddWithValue("$p", paramsHash);
        cmd.Parameters.AddWithValue("$b", $"{duration}|" + string.Join(',', values));
        cmd.ExecuteNonQuery();
    }
}

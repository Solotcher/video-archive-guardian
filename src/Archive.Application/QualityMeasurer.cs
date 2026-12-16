using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Archive.Storage;

namespace Archive.Application;

/// <summary>P1-015 실행 결과 — 실측에 성공해 기록한 쌍 수.</summary>
public sealed record QualityMeasureReport(int MeasuredPairs);

/// <summary>
/// P1-015 — 실제 품질 평가(next3 §8, AUD-015). Stage 12 대리 지표를 FFmpeg 실측으로 보강한다.
/// - 측정 대상은 참조 관계가 적절한 쌍뿐이다: Stage 11 VERIFIED 커버리지가 있어 동일 시간축 대응이
///   검증된 쌍(PRD §8 "VMAF/SSIM/PSNR은 참조 관계가 적절한 경우에만 활용").
/// - 측정 구간은 VERIFIED 최장 구간(상한 10s)의 세그먼트 대응 구간 — 동일 시간축 비교(next3 §403).
/// - 영상: libvmaf(참조 실측), blockdetect·blurdetect(파일별 무참조). 오디오: volumedetect(클리핑·무음·레벨).
/// - 측정 실패·도구 부재는 그 쌍을 건너뛴다 — 기존 Stage 12 근거를 유지한다(fail closed).
/// - 판정은 근거 표시일 뿐 자동 보존 결정에 쓰이지 않는다(PRD §9.3).
/// </summary>
public sealed class QualityMeasurer
{
    public const string MetricVersion = "p1015-v1";
    /// <summary>측정 구간 상한 — 쌍당 측정 비용 상한(샘플링 실측). 전 구간 측정은 P1-016 스케일 과제.</summary>
    public const long MaxSegmentUs = 10_000_000;
    /// <summary>VMAF 프레임 정렬용 통일 fps — 양쪽 동일 변환(측정 파라미터로 기록).</summary>
    public const double MeasureFps = 30.0;

    private readonly Database _db;
    private readonly MediaWorker _worker;

    public QualityMeasurer(Database db, MediaWorker? worker = null)
    {
        _db = db;
        _worker = worker ?? new MediaWorker();
    }

    public QualityMeasureReport Measure(CancellationToken ct = default)
    {
        string? ffmpegVersion;
        try
        {
            ffmpegVersion = _worker.ProbeFfmpeg(ct);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or MediaToolException)
        {
            return new QualityMeasureReport(0); // 도구 부재 — 측정 불가, 기존 근거 유지
        }
        var measured = 0;
        foreach (var (a, b) in Stage12Pairs())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (TryMeasure(a, b, ffmpegVersion, ct))
                {
                    measured++;
                }
                else
                {
                    InvalidatePair(a, b); // 참조 관계 소멸 — 기존 측정 근거 무효화(fail closed)
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
                or System.ComponentModel.Win32Exception or MediaToolException or JsonException)
            {
                // 측정 실패 — 기존 근거 유지, 다음 쌍 계속(fail closed)
            }
        }
        return new QualityMeasureReport(measured);
    }

    private bool TryMeasure(string a, string b, string ffmpegVersion, CancellationToken ct)
    {
        // 참조 관계 게이트 — VERIFIED(동일 시간축 대응 검증) 없는 쌍은 측정하지 않는다
        var run = LongestVerifiedRun(a, b);
        if (run is null)
        {
            return false;
        }
        var pathA = PathOf(a);
        var pathB = PathOf(b);
        if (pathA is null || pathB is null)
        {
            return false;
        }

        // 세그먼트 대응 — VERIFIED 런과 겹치는 세그먼트(최장 교집합)의 오프셋으로 Y축 구간 산정
        var segment = SpanSegments.Overlapping(_db, a, b, run.Value.StartUs, run.Value.EndUs).FirstOrDefault();
        if (segment.CeX <= segment.CsX)
        {
            return false; // 정렬 세그먼트 근거 없음 — 오프셋 미확정
        }
        var (startX, endX) = ClampTo(run.Value.StartUs, run.Value.EndUs, MaxSegmentUs);
        var (startY, endY) = (startX + segment.Off, endX + segment.Off);

        var (sizeA, sizeB) = (MediaSize(a), MediaSize(b));
        var width = Math.Min(sizeA.W, sizeB.W);
        var height = Math.Min(sizeA.H, sizeB.H);
        if (width <= 0 || height <= 0)
        {
            return false; // 해상도 근거 없음 — 측정 불가
        }

        var durSec = (endX - startX) / 1_000_000.0;
        var stderrVmaf = _worker.RunVmaf(pathA, pathB, width, height,
            startX / 1_000_000.0, startY / 1_000_000.0, durSec, ct);
        var vmaf = ParseLastNumber(stderrVmaf, "VMAF score:");
        if (vmaf is null)
        {
            return false; // VMAF 미산출 — 측정 실패(행 기록 금지)
        }

        var stderrFx = _worker.RunSegmentFilter(pathA, "blockdetect,blurdetect", startX / 1_000_000.0, durSec, audio: false, ct);
        var stderrFy = _worker.RunSegmentFilter(pathB, "blockdetect,blurdetect", startY / 1_000_000.0, durSec, audio: false, ct);
        var blockA = ParseLastNumber(stderrFx, "block mean:");
        var blurA = ParseLastNumber(stderrFx, "blur mean:");
        var blockB = ParseLastNumber(stderrFy, "block mean:");
        var blurB = ParseLastNumber(stderrFy, "blur mean:");

        var audioA = HasAudio(a) ? MeasureAudioLevels(pathA, startX, endX, ct) : null;
        var audioB = HasAudio(b) ? MeasureAudioLevels(pathB, startY, endY, ct) : null;

        Record(a, b, new
        {
            measured = new
            {
                vmaf,
                blockA,
                blockB,
                blurA,
                blurB,
                audioA,
                audioB,
            },
            @params = new
            {
                segmentStartUs = startX,
                segmentEndUs = endX,
                offsetUs = segment.Off,
                measureFps = MeasureFps,
                scaledTo = $"{width}x{height}",
                ffmpegVersion,
            },
        });
        return true;
    }

    private record AudioLevels(double PeakDb, double MeanDb);

    private AudioLevels? MeasureAudioLevels(string path, long startX, long endX, CancellationToken ct)
    {
        var stderr = _worker.RunSegmentFilter(path, "volumedetect", startX / 1_000_000.0,
            (endX - startX) / 1_000_000.0, audio: true, ct);
        var peak = ParseLastNumber(stderr, "max_volume:");
        var mean = ParseLastNumber(stderr, "mean_volume:");
        return peak is null || mean is null ? null : new AudioLevels(peak.Value, mean.Value);
    }

    private bool HasAudio(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM media_streams WHERE version_id = $v AND type = 'audio';";
        cmd.Parameters.AddWithValue("$v", versionId);
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    private (int W, int H) MediaSize(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT properties_json FROM media_streams
            WHERE version_id = $v AND type = 'video' ORDER BY stream_id LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$v", versionId);
        var raw = cmd.ExecuteScalar() as string;
        if (raw is null)
        {
            return (0, 0);
        }
        using var doc = JsonDocument.Parse(raw);
        var w = doc.RootElement.TryGetProperty("width", out var wp) && wp.TryGetInt32(out var wi) ? wi : 0;
        var h = doc.RootElement.TryGetProperty("height", out var hp) && hp.TryGetInt32(out var hi) ? hi : 0;
        return (w, h);
    }

    private (long Start, long End) ClampTo(long startUs, long endUs, long maxUs)
    {
        if (endUs - startUs <= maxUs)
        {
            return (startUs, endUs);
        }
        var center = (startUs + endUs) / 2;
        return (center - maxUs / 2, center + maxUs / 2);
    }

    /// <summary>쌍의 VERIFIED 최장 구간 — 참조 관계(동일 시간축 대응 검증)의 근거. 없으면 null.</summary>
    private (long StartUs, long EndUs)? LongestVerifiedRun(string a, string b)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT c.start_us, c.end_us FROM coverage c
            JOIN files f ON f.current_version = c.version_id
            WHERE c.version_id = $a AND c.comparison_scope = $s AND c.status = 'VERIFIED'
              AND c.evidence_set_id = $e
            ORDER BY c.end_us - c.start_us DESC LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$a", a);
        cmd.Parameters.AddWithValue("$s", SpanCoverageWriter.Scope);
        cmd.Parameters.AddWithValue("$e", PairKey(a, b));
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetInt64(0), r.GetInt64(1)) : null;
    }

    /// <summary>참조 관계(VERIFIED)가 소멸한 쌍의 기존 측정 근거를 제거한다 — 무효 근거 보존 금지.</summary>
    private void InvalidatePair(string a, string b)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = "DELETE FROM quality WHERE version_id = $a AND paired_version = $b AND metric_version = $m;";
        cmd.Parameters.AddWithValue("$a", a);
        cmd.Parameters.AddWithValue("$b", b);
        cmd.Parameters.AddWithValue("$m", MetricVersion);
        cmd.ExecuteNonQuery();
    }

    private void Record(string a, string b, object payload)
    {
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        });
        using var tx = _db.Connection.BeginTransaction();
        using (var del = _db.Connection.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM quality WHERE version_id = $a AND paired_version = $b AND metric_version = $m;";
            del.Parameters.AddWithValue("$a", a);
            del.Parameters.AddWithValue("$b", b);
            del.Parameters.AddWithValue("$m", MetricVersion);
            del.ExecuteNonQuery();
        }
        using (var ins = _db.Connection.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO quality(version_id, paired_version, range_start_us, range_end_us, metric_version, values_json, uncertainty, evidence_ref)
                VALUES ($a, $b, 0, NULL, $m, $json, NULL, 'ffmpeg-measured');
                """;
            ins.Parameters.AddWithValue("$a", a);
            ins.Parameters.AddWithValue("$b", b);
            ins.Parameters.AddWithValue("$m", MetricVersion);
            ins.Parameters.AddWithValue("$json", json);
            ins.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Stage 12가 비교한 쌍(측정 후보 — 트랙·길이 근거 보유).</summary>
    private List<(string A, string B)> Stage12Pairs()
    {
        var rows = new List<(string, string)>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT q.version_id, q.paired_version
            FROM quality q
            JOIN files fa ON fa.current_version = q.version_id
            JOIN files fb ON fb.current_version = q.paired_version
            WHERE q.metric_version = $m
            ORDER BY q.version_id, q.paired_version;
            """;
        cmd.Parameters.AddWithValue("$m", TrackQualityComparer.MetricVersion);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            rows.Add((r.GetString(0), r.GetString(1)));
        }
        return rows;
    }

    private static string PairKey(string a, string b) =>
        string.CompareOrdinal(a, b) <= 0 ? $"{a}|{b}" : $"{b}|{a}";

    private string? PathOf(string versionId)
    {
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT p.original_path FROM paths p
            JOIN files f ON f.file_id = p.file_id
            WHERE f.current_version = $id AND p.online = 1
            ORDER BY p.original_path LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", versionId);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>stderr 로그에서 "label: value" 형식의 마지막 수치를 파싱한다(초기 필터 로그 노이즈 무시).</summary>
    private static double? ParseLastNumber(string stderr, string label)
    {
        var matches = Regex.Matches(stderr, Regex.Escape(label) + @"\s*(-?\d+(?:\.\d+)?)");
        if (matches.Count == 0)
        {
            return null;
        }
        return double.Parse(matches[^1].Groups[1].Value, CultureInfo.InvariantCulture);
    }
}

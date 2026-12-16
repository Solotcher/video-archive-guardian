using System.Text.Json;
using Archive.Storage;

namespace Archive.Application;

/// <summary>Stage 12 실행 결과 — 비교·충돌(고유·불명·상이 트랙) 쌍 수.</summary>
public sealed record TrackQualityReport(int Compared, int Conflicts);

/// <summary>
/// P1-013 Stage 12 — 트랙 및 품질 비교(next3 §7). CROSS 판정 쌍의 media_streams 트랙 구성을
/// TrackVerifier(AUD-007)로 비교하고 Stage 8 오디오 판정을 내용 증거로 넣는다(GA-007 — 오디오 트랙이
/// 1개일 때만 전체 검증 인정; 다중 트랙은 메타데이터만으로 판정·미검증). 품질은 대리 지표
/// (해상도·비트레이트)만 비교하며 vmaf는 미측정 Unknown 차원으로 남는다(P1-015 실측 전 — T052 실측 금지).
/// 결과는 quality 테이블에 쌍당 교체 기록(멱등)이며 판정은 근거 표시일 뿐 자동 보존 결정에 쓰이지 않는다.
/// REVIEW/HOLD 상태 생성은 Stage 13 범위다.
/// </summary>
public sealed class TrackQualityComparer
{
    public const string MetricVersion = "stage12-v1";
    /// <summary>대리 지표 동등 margin — 실험 기본값(shortcut: 실측 캘리브레이션은 P1-015).</summary>
    public const double ProxyMargin = 0.05;

    private readonly Database _db;

    public TrackQualityComparer(Database db)
    {
        _db = db;
    }

    public TrackQualityReport Compare(CancellationToken ct = default)
    {
        int compared = 0, conflicts = 0;
        foreach (var (a, b, evidence) in CandidatePairs())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var (recorded, isConflict) = TryRecord(a, b, evidence);
                if (recorded)
                {
                    compared++;
                    if (isConflict)
                    {
                        conflicts++;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException
                or UnauthorizedAccessException or JsonException)
            {
                // 메타데이터 파싱 실패 등 — 해당 쌍만 건너뛴다(기록 없음 = 근거 없음, fail closed)
            }
        }
        return new TrackQualityReport(compared, conflicts);
    }

    private (bool Recorded, bool Conflict) TryRecord(string a, string b, TrackPresence? evidence)
    {
        var tracksA = LoadTracks(a);
        var tracksB = LoadTracks(b);
        if (tracksA.Count == 0 || tracksB.Count == 0)
        {
            return (false, false); // 트랙 근거 없음 — Stage 2 미기록 버전, 비교 불가
        }
        var comparison = new TrackVerifier().VerifyTracks(tracksA, tracksB, evidence);

        var (resA, bitrateA) = VideoProperties(a);
        var (resB, bitrateB) = VideoProperties(b);
        var metrics = new List<QualityMetric>();
        if (resA is > 0 && resB is > 0)
        {
            metrics.Add(new QualityMetric("resolution", resA.Value, resB.Value, HigherIsBetter: true, ProxyMargin));
        }
        if (bitrateA is > 0 && bitrateB is > 0)
        {
            metrics.Add(new QualityMetric("bitrate", bitrateA.Value, bitrateB.Value, HigherIsBetter: true, ProxyMargin));
        }
        var quality = QualityComparator.Compare(metrics); // vmaf 미측정 — UnknownDimensions ≥ 1 보장

        var durationA = MediaMetadataStore.EndUs(_db, a, "video");
        var durationB = MediaMetadataStore.EndUs(_db, b, "video");
        if (durationA is null || durationB is null)
        {
            return (false, false); // GA-006 — 길이 근거 없이 기록 금지
        }

        Record(a, b, comparison, quality, durationA.Value, durationB.Value, metrics);

        var isConflict = comparison.HasUniqueTrack || comparison.HasUncertainTrack
            || comparison.Video == TrackPresence.Different
            || comparison.Audio == TrackPresence.Different
            || comparison.Subtitle == TrackPresence.Different;
        return (true, isConflict);
    }

    private void Record(string a, string b, TrackComparison comparison, QualityComparison quality,
        long durationA, long durationB, List<QualityMetric> metrics)
    {
        var json = JsonSerializer.Serialize(new
        {
            tracks = new
            {
                video = comparison.Video.ToString(),
                audio = comparison.Audio.ToString(),
                subtitle = comparison.Subtitle.ToString(),
                hasUniqueTrack = comparison.HasUniqueTrack,
                hasUncertainTrack = comparison.HasUncertainTrack,
                audioContentVerified = comparison.AudioContentVerified,
            },
            quality = new
            {
                verdict = quality.Verdict.ToString(),
                betterA = quality.BetterACount,
                betterB = quality.BetterBCount,
                unknownDimensions = quality.UnknownDimensions,
            },
            // 측정 기록 — 사용한 대리 지표·값만 남긴다(next3 §422 "품질 평가 범위·측정 알고리즘 기록")
            metrics = metrics.Select(m => new { name = m.Name, valueA = m.ValueA, valueB = m.ValueB }).ToArray(),
            duration_us = new { a = durationA, b = durationB },
        });

        using var tx = _db.Connection.BeginTransaction();
        using (var del = _db.Connection.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = """
                DELETE FROM quality
                WHERE version_id = $a AND paired_version = $b AND metric_version = $m;
                """;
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
                VALUES ($a, $b, 0, $dur, $m, $json, $unc, 'media-streams+audio-evidence');
                """;
            ins.Parameters.AddWithValue("$a", a);
            ins.Parameters.AddWithValue("$b", b);
            ins.Parameters.AddWithValue("$dur", durationB);
            ins.Parameters.AddWithValue("$m", MetricVersion);
            ins.Parameters.AddWithValue("$json", json);
            ins.Parameters.AddWithValue("$unc", quality.UnknownDimensions > 0 ? 1.0 : 0.0);
            ins.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>CROSS 판정이 있는 현재 버전 쌍과 오디오 내용 증거(Stage 8 판정 — 쌍 단위).</summary>
    private List<(string A, string B, TrackPresence? Evidence)> CandidatePairs()
    {
        var pairs = new List<(string, string, TrackPresence?)>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT e.version_a, e.version_b, e.state
            FROM candidate_edges e
            JOIN files fa ON fa.current_version = e.version_a
            JOIN files fb ON fb.current_version = e.version_b
            WHERE e.state IN ('CROSS_VERIFIED', 'CROSS_CONFLICT', 'CROSS_INCONCLUSIVE')
            ORDER BY e.edge_id;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var evidence = r.GetString(2) switch
            {
                CrossValidator.VerifiedState => TrackPresence.Same,
                CrossValidator.ConflictState => TrackPresence.Different,
                _ => (TrackPresence?)null, // 불명·미비교 — 메타데이터만으로 판정(미검증 표시 유지)
            };
            pairs.Add((r.GetString(0), r.GetString(1), evidence));
        }
        return pairs;
    }

    /// <summary>media_streams → TrackInfo(채널은 properties_json에서 — Stage 2 원본 속성).</summary>
    private List<TrackInfo> LoadTracks(string versionId)
    {
        var tracks = new List<TrackInfo>();
        using var cmd = _db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT type, codec, language, properties_json FROM media_streams WHERE version_id = $v;
            """;
        cmd.Parameters.AddWithValue("$v", versionId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            int? channels = null;
            if (!r.IsDBNull(3))
            {
                using var doc = JsonDocument.Parse(r.GetString(3));
                if (doc.RootElement.TryGetProperty("channels", out var ch) && ch.TryGetInt32(out var c))
                {
                    channels = c;
                }
            }
            // ffprobe codec_type은 소문자(video/audio/subtitle) — TrackVerifier 계약은 대문자다.
            var rawType = r.GetString(0);
            var type = rawType.Length == 0 ? rawType : char.ToUpperInvariant(rawType[0]) + rawType[1..];
            tracks.Add(new TrackInfo(
                Type: type,
                Codec: r.IsDBNull(1) ? null : r.GetString(1),
                Channels: channels,
                Language: r.IsDBNull(2) ? null : r.GetString(2)));
        }
        return tracks;
    }

    /// <summary>비디오 스트림 대리 품질 — (픽셀 수, 비트레이트). 속성 부재는 null(미측정 차원).</summary>
    private (long? Pixels, long? Bitrate) VideoProperties(string versionId)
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
            return (null, null);
        }
        using var doc = JsonDocument.Parse(raw);
        long? pixels = null, bitrate = null;
        if (doc.RootElement.TryGetProperty("width", out var w) && doc.RootElement.TryGetProperty("height", out var h)
            && w.TryGetInt64(out var wi) && h.TryGetInt64(out var hi))
        {
            pixels = wi * hi;
        }
        if (doc.RootElement.TryGetProperty("bit_rate", out var br) && br.GetString() is { } bs
            && long.TryParse(bs, out var b))
        {
            bitrate = b;
        }
        return (pixels, bitrate);
    }
}

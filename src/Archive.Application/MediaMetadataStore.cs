using System.Text.Json;
using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

/// <summary>
/// P1-013 Stage 2 — ffprobe JSON을 media_streams에 기록한다(메타데이터·실제 트랙 추출).
/// - 스트림별 type·codec·start/end(µs)와 원본 스트림 속성(properties_json)을 저장한다.
/// - 현재 버전만 대상이며 재실행 시 교체한다(멱등). end_us는 Stage 10 커버리지의 실제 길이 근거다(GA-006).
/// - 파싱 실패·빈 JSON은 InvalidOperationException으로 전파한다 — 무기록 통과(fail open) 금지.
/// </summary>
public static class MediaMetadataStore
{
    public static void Persist(Database db, string versionId, string probeJson)
    {
        using var doc = JsonDocument.Parse(probeJson);
        if (!doc.RootElement.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0)
        {
            throw new InvalidOperationException("ffprobe 결과에 streams가 없습니다 — 트랙 기록 금지.");
        }
        long? formatDuration = doc.RootElement.TryGetProperty("format", out var format)
            && format.TryGetProperty("duration", out var fd)
            ? ParseSecondsToUs(fd.GetString())
            : null;

        using var tx = db.Connection.BeginTransaction();
        using (var del = db.Connection.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM media_streams WHERE version_id = $v;";
            del.Parameters.AddWithValue("$v", versionId);
            del.ExecuteNonQuery();
        }
        foreach (var stream in streams.EnumerateArray())
        {
            var type = stream.TryGetProperty("codec_type", out var t) ? t.GetString() : null;
            if (string.IsNullOrEmpty(type))
            {
                continue; // 타입 불명 스트림 — 기록 불가(데이터 첨부 data 스트림 등)
            }
            var endUs = stream.TryGetProperty("duration", out var sd)
                ? ParseSecondsToUs(sd.GetString())
                : (formatDuration ?? throw new InvalidOperationException("스트림·포맷 duration 부재 — 길이 근거 없이 기록 금지."));
            var startUs = stream.TryGetProperty("start_time", out var st) ? ParseSecondsToUs(st.GetString()) : 0;

            using var ins = db.Connection.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO media_streams(version_id, type, codec, disposition, language, start_us, end_us, properties_json)
                VALUES ($v, $t, $c, $d, $l, $s, $e, $p);
                """;
            ins.Parameters.AddWithValue("$v", versionId);
            ins.Parameters.AddWithValue("$t", type);
            ins.Parameters.AddWithValue("$c", stream.TryGetProperty("codec_name", out var c) ? c.GetString() : (object)DBNull.Value);
            ins.Parameters.AddWithValue("$d", stream.TryGetProperty("disposition", out var d) ? d.GetRawText() : (object)DBNull.Value);
            ins.Parameters.AddWithValue("$l", stream.TryGetProperty("tags", out var tags) && tags.TryGetProperty("language", out var lang) ? lang.GetString() : (object)DBNull.Value);
            ins.Parameters.AddWithValue("$s", startUs);
            ins.Parameters.AddWithValue("$e", endUs);
            ins.Parameters.AddWithValue("$p", stream.GetRawText());
            ins.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>버전의 스트림 타입별 실제 시작 시각(µs) — 반열림 [start, end) 하한(PRD §8.2). 없으면 null.</summary>
    public static long? StartUs(Database db, string versionId, string type)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT MIN(start_us) FROM media_streams WHERE version_id = $v AND type = $t;";
        cmd.Parameters.AddWithValue("$v", versionId);
        cmd.Parameters.AddWithValue("$t", type);
        var result = cmd.ExecuteScalar();
        return result is null or DBNull ? null : (long)result;
    }

    /// <summary>버전의 스트림 타입별 실제 종료 시각(µs) — 지문·커버리지 검증의 길이 근거. 없으면 null.</summary>
    public static long? EndUs(Database db, string versionId, string type)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT MAX(end_us) FROM media_streams WHERE version_id = $v AND type = $t;";
        cmd.Parameters.AddWithValue("$v", versionId);
        cmd.Parameters.AddWithValue("$t", type);
        var result = cmd.ExecuteScalar();
        return result is null or DBNull ? null : (long)result;
    }

    private static long ParseSecondsToUs(string? seconds) =>
        seconds is not null && double.TryParse(seconds, System.Globalization.CultureInfo.InvariantCulture, out var s)
            ? (long)Math.Round(s * 1_000_000)
            : throw new InvalidOperationException($"duration 파싱 실패: {seconds}");
}

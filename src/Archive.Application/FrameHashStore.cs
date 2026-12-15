using Archive.Storage;
using Microsoft.Data.Sqlite;

namespace Archive.Application;

/// <summary>프레임 지문 공용 적재기 — Stage 7(후보 검색)·Stage 9(정렬)가 동일 키를 사용한다.</summary>
internal static class FrameHashStore
{
    /// <summary>현재 버전의 프레임 해시만 적재한다 — 과거 버전은 후보 대상에서 제외한다(INV-05).</summary>
    public static Dictionary<string, List<(int FrameIndex, ulong Hash)>> LoadCurrent(Database db, double framesPerSecond)
    {
        var frames = new Dictionary<string, List<(int, ulong)>>();
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT fr.version_id, fr.chunk_no, fr.blob_ref
            FROM fingerprints fr
            JOIN files f ON f.current_version = fr.version_id
            WHERE fr.modality = $m AND fr.algorithm = $a AND fr.params_hash = $p
            ORDER BY fr.version_id, fr.chunk_no;
            """;
        cmd.Parameters.AddWithValue("$m", VisualFingerprinter.Modality);
        cmd.Parameters.AddWithValue("$a", VisualFingerprinter.Algorithm);
        cmd.Parameters.AddWithValue("$p", VisualFingerprinter.ParamsHash(framesPerSecond));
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
}

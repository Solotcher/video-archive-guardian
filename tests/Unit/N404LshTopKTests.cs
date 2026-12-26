using Archive.Application;
using Archive.Storage;

namespace Unit;

/// <summary>
/// N4-04 후속 ADR (a) — Stage 7 후보 검색 top-K 상향(20→100) 검증.
/// 배경: LSH 재설계 실험(docs/research/N404-lsh-redesign.md §4) — top-K=20이 recall의 지배 한계
/// (잘림 없는 (8,8) recall 42.8% 대비 20.8%·모든 구성 잘림 시 ~21% 수렴). top-K=100으로
/// recall 상한 도달(42.8%)·후보쌍 2배(20.4만)·쿼리 시간 변화 없음 — 사용자 ADR (a) 확정(2026-12-21).
/// 검증: 동일 해시 그룹 25버전 — top-K=20이면 히트 20개로 잘림, 100이면 24히트(자기 제외) 전부
/// → 25C2=300쌍 전부 후보화. 누락 쌍 Unknown 유지 안전장치는 불변(판정은 Stage 8+).
/// </summary>
public class N404LshTopKTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-n404topk", Guid.NewGuid().ToString("N"));
    private readonly Database _db;

    public N404LshTopKTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(_root, "analysis.db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    /// <summary>동일 해시 1프레임짜리 version N개 삽입 — 쿼리당 히트 = N-1(자기 제외).</summary>
    private void SeedIdenticalHashGroup(int versions, ulong hash)
        => Seed(_db, versions, hash);

    internal static void Seed(Database _db, int versions, ulong hash)
    {
        var modality = VisualFingerprinter.Modality;
        var algorithm = VisualFingerprinter.Algorithm;
        var paramsHash = VisualFingerprinter.ParamsHash(1.0);
        var now = DateTime.UtcNow.ToString("o");
        using var tx = _db.Connection.BeginTransaction();
        using (var vol = _db.Connection.CreateCommand())
        {
            vol.Transaction = tx;
            vol.CommandText = "INSERT OR IGNORE INTO volumes(volume_id, volume_guid, online, last_seen_utc) VALUES ('vol-topk', NULL, 1, $t);";
            vol.Parameters.AddWithValue("$t", now);
            vol.ExecuteNonQuery();
        }
        var fileBatch = new List<string>();
        var verBatch = new List<string>();
        var fpBatch = new List<string>();
        for (var v = 0; v < versions; v++)
        {
            var versionId = $"v-{v:D3}";
            fileBatch.Add($"({v + 1},'vol-topk','{versionId}','online')");
            verBatch.Add($"('{versionId}',{v + 1},1000,'{now}','{now}','stable')");
            fpBatch.Add($"('{versionId}','{modality}','{algorithm}','{algorithm}','{paramsHash}',0,'{hash.ToString("x16")}')");
        }
        using (var c = _db.Connection.CreateCommand())
        {
            c.Transaction = tx;
            c.CommandText = $"INSERT INTO files(file_id, volume_id, current_version, state) VALUES {string.Join(',', fileBatch)};";
            c.ExecuteNonQuery();
        }
        using (var c = _db.Connection.CreateCommand())
        {
            c.Transaction = tx;
            c.CommandText = $"INSERT INTO file_versions(version_id, file_id, size_bytes, modified_utc, created_at_utc, stable_state) VALUES {string.Join(',', verBatch)};";
            c.ExecuteNonQuery();
        }
        using (var c = _db.Connection.CreateCommand())
        {
            c.Transaction = tx;
            c.CommandText = $"INSERT INTO fingerprints(version_id, modality, algorithm, algorithm_version, params_hash, chunk_no, blob_ref) VALUES {string.Join(',', fpBatch)};";
            c.ExecuteNonQuery();
        }
        tx.Commit();
    }

    private static int CountEdges(Database db)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM candidate_edges WHERE source_flags = 'visual-lsh';";
        return (int)(long)(cmd.ExecuteScalar() ?? 0L);
    }

    [Fact]
    public void Search는_기본_candidateTopK_상향으로_동일_해시_그룹을_전부_후보화한다()
    {
        SeedIdenticalHashGroup(25, 0x1122334455667788UL);
        new FingerprintCandidateSearcher(_db).Search();
        // 25C2=300 — 쿼리당 히트 24(자기 제외) < 100이므로 잘림 없음 → 전 쌍 후보화
        Assert.Equal(300, CountEdges(_db));
    }

    [Fact]
    public void Search는_candidateTopK를_명시하면_해당_상한으로_잘라낸다()
    {
        SeedIdenticalHashGroup(25, 0x1122334455667788UL);
        new FingerprintCandidateSearcher(_db, candidateTopK: 20).Search();
        // 구버전 동작(top-K=20) — 쿼리당 히트 20으로 잘려 전 쌍(300)에 미달 — 상향의 효과 반증용
        Assert.True(CountEdges(_db) < 300, "top-K=20인데 300쌍 전부 후보화 — 잘림 동작 이상");
    }
}

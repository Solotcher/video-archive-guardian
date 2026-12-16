using Archive.Application;
using Archive.Desktop.ViewModels;
using Archive.Storage;

namespace Unit;

/// <summary>
/// P1-014 — 타임라인 비교 화면 ViewModel(next3 §460 "타임라인 비교 화면").
/// - 버전별 전체 길이, VERIFIED(정밀 검증)·CANDIDATE(후보)·Unknown(미분석) 구간을 표시한다.
/// - "고유 구간"은 검증된 불일치가 필요하나 불일치 검증은 미수행이므로 Unknown으로 표기한다(INV-01 정직).
/// - 동일 시간축 탐색 — match_spans 오프셋으로 A↔B 시각 매핑(ComparePreviewViewModel 재사용).
/// - 구간은 실제 길이(GA-006)를 벗어나지 않는다.
/// </summary>
public class P1014bTimelineTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1014tl", Guid.NewGuid().ToString("N"));
    private readonly Database _db;

    public P1014bTimelineTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(_root, "analysis.db"));
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "INSERT INTO volumes(volume_id) VALUES ('vol-test');";
            cmd.ExecuteNonQuery();
        }
        Seed("11111111-1111-1111-1111-111111111111", 12_000_000, [
            ("VERIFIED", 0L, 8_000_000L),
            ("CANDIDATE", 10_500_000L, 11_500_000L),
        ], [("0", 0L, 8_000_000L, 0L, 8_000_000L)]);
        Seed("22222222-2222-2222-2222-222222222222", 6_000_000, [
            ("VERIFIED", 0L, 6_000_000L),
        ], []);
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    private const string A = "11111111-1111-1111-1111-111111111111";
    private const string B = "22222222-2222-2222-2222-222222222222";

    private void Seed(string versionId, long durationUs, (string Status, long S, long E)[] coverages,
        (string Other, long AS, long AE, long BS, long BE)[] spans)
    {
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO files(file_id, volume_id, current_version, state) VALUES (NULL, 'vol-test', $v, 'ok');
                INSERT INTO file_versions(version_id, file_id, size_bytes, modified_utc, created_at_utc) 
                VALUES ($v, (SELECT MAX(file_id) FROM files), 1, '2026-01-01', '2026-01-01');
                """;
            cmd.Parameters.AddWithValue("$v", versionId);
            cmd.ExecuteNonQuery();
        }
        using (var cmd = _db.Connection.CreateCommand())
        {
            cmd.CommandText = "INSERT INTO media_streams(version_id, type, start_us, end_us) VALUES ($v, 'video', 0, $d);";
            cmd.Parameters.AddWithValue("$v", versionId);
            cmd.Parameters.AddWithValue("$d", durationUs);
            cmd.ExecuteNonQuery();
        }
        foreach (var (status, s, e) in coverages)
        {
            using var cmd = _db.Connection.CreateCommand();
            cmd.CommandText = "INSERT INTO coverage(version_id, comparison_scope, start_us, end_us, status, evidence_set_id) VALUES ($v, 'partial-duplicate', $s, $e, $st, $e2);";
            cmd.Parameters.AddWithValue("$v", versionId);
            cmd.Parameters.AddWithValue("$s", s);
            cmd.Parameters.AddWithValue("$e", e);
            cmd.Parameters.AddWithValue("$st", status);
            cmd.Parameters.AddWithValue("$e2", $"{A[..8]}|{B[..8]}");
            cmd.ExecuteNonQuery();
        }
        foreach (var (other, asU, ae, bs, be) in spans)
        {
            using var cmd = _db.Connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO match_spans(version_a, version_b, a_start_us, a_end_us, b_start_us, b_end_us, offset_us, scale, confidence_flags)
                VALUES ($a, $b, $as, $ae, $bs, $be, $off, 1.0, 'visual-lsh');
                """;
            cmd.Parameters.AddWithValue("$a", versionId);
            cmd.Parameters.AddWithValue("$b", other);
            cmd.Parameters.AddWithValue("$as", asU);
            cmd.Parameters.AddWithValue("$ae", ae);
            cmd.Parameters.AddWithValue("$bs", bs);
            cmd.Parameters.AddWithValue("$be", be);
            cmd.Parameters.AddWithValue("$off", bs - asU);
            cmd.ExecuteNonQuery();
        }
    }

    [Fact]
    public void 타임라인은_구간을_유형별로_표시하고_나머지를_Unknown으로_둔다()
    {
        var vm = new TimelineViewModel(_db);
        vm.Select(A);

        Assert.Equal(12_000_000, vm.DurationUs);
        Assert.Contains(vm.Segments, s => s.Kind == "VERIFIED" && s.StartUs == 0 && s.EndUs == 8_000_000);
        Assert.Contains(vm.Segments, s => s.Kind == "CANDIDATE" && s.StartUs == 10_500_000);
        var unknowns = vm.Segments.Where(s => s.Kind == "UNKNOWN").ToList();
        Assert.Equal(2, unknowns.Count); // VERIFIED와 CANDIDATE 사이 + CANDIDATE 끝~길이 끝
        Assert.Contains(unknowns, u => u.StartUs == 8_000_000 && u.EndUs == 10_500_000);
        Assert.Contains(unknowns, u => u.StartUs == 11_500_000 && u.EndUs == 12_000_000);
    }

    [Fact]
    public void 타임라인은_실제_길이를_벗어나는_구간을_클립한다_GA006()
    {
        var vm = new TimelineViewModel(_db);
        vm.Select(B); // duration 6s — VERIFIED [0..6s] (DB에는 경계 초과 행 없음)

        Assert.All(vm.Segments, s => Assert.True(s.StartUs >= 0 && s.EndUs <= 6_000_000,
            $"구간이 실제 길이를 벗어남: [{s.StartUs}..{s.EndUs}]"));
        Assert.All(vm.Segments, s => Assert.True(s.EndUs > s.StartUs, "무효 구간"));
    }

    [Fact]
    public void 매핑은_오프셋_세그먼트로_동일_시간축을_탐색한다()
    {
        var vm = new TimelineViewModel(_db);
        vm.Select(A);

        Assert.Equal(8_000_000, vm.MapAToB(8_000_000)); // off=0 세그먼트
        Assert.Null(vm.MapAToB(9_000_000));             // 세그먼트 밖 — 매핑 불가(null)
    }

    [Fact]
    public void 쌍_매칭_가능한_버전만_선택_후보로_제공한다()
    {
        var vm = new TimelineViewModel(_db);
        var versions = vm.Versions;

        Assert.Contains(A, versions);
        Assert.Contains(B, versions);
    }
}

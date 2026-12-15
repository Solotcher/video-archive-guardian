using Archive.Application;
using Archive.Storage;

namespace Unit;

/// <summary>
/// P1-013 — 통합 분석 파이프라인 1차 증분(읽기 전용): Stage 1(인벤토리) → Stage 3(정확 중복) →
/// Stage 13/14(보존 권장·읽기 전용 보고서). 파일 변경 경로는 FileMutationGate로 잠겨 있으며
/// 본 파이프라인은 원본을 전혀 변경하지 않는다(실측).
/// </summary>
public class P1013PipelineTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1013", Guid.NewGuid().ToString("N"), "src");
    private readonly Database _db;

    public P1013PipelineTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-p1013", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    [Fact]
    public void P1013_파이프라인이_인벤토리와_정확_중복_그룹과_보존_권장을_출력한다()
    {
        File.WriteAllBytes(Path.Combine(_root, "keeper.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "dup.mkv"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_root, "unique.mkv"), new byte[] { 7, 7, 7 });
        var before = File.ReadAllBytes(Path.Combine(_root, "keeper.mkv"));

        var report = new AnalysisPipeline(_db).Analyze([_root], cancellation: default);

        // Stage 1 — 인벤토리
        Assert.Equal(3, report.Files);
        // Stage 3 — 정확 중복 그룹: {dup, keeper}
        Assert.Single(report.ExactGroups);
        Assert.Equal(2, report.ExactGroups[0].Members.Count);
        // Stage 13 — 보존 권장: keeper 유지(경로순 정렬상 dup.mkv), keeper.mkv 격리 후보(읽기 전용 권장), unique 보존
        Assert.Equal("dup.mkv", Path.GetFileName(report.Retentions.Single(r => r.Decision == "KEEP").Path));
        var candidate = Assert.Single(report.Retentions, r => r.Decision == "QUARANTINE_CANDIDATE");
        Assert.Equal("keeper.mkv", Path.GetFileName(candidate.Path));
        // Stage 14 — 읽기 전용: 원본 무변화
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(_root, "keeper.mkv")));
        Assert.Equal(3, Directory.GetFiles(_root).Length); // 어떤 파일도 이동·삭제되지 않음
    }
}

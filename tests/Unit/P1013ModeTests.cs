using Archive.Application;
using Archive.Storage;

namespace Unit;

/// <summary>
/// P1-013 §5 — Quick/Balanced/Deep 모드의 실제 기능 차이 검증.
/// Quick은 지문 생성 단계를 건너뛰고, Balanced/Deep은 시도하며 실패(ffmpeg 부재·무효 영상)를
/// Failed에 집계해 작업을 지속한다(파일 단위 오류 처리).
/// </summary>
public class P1013ModeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vag-p1013m", Guid.NewGuid().ToString("N"), "src");
    private readonly Database _db;

    public P1013ModeTests()
    {
        Directory.CreateDirectory(_root);
        _db = Database.Open(Path.Combine(Path.GetTempPath(), "vag-p1013m", Guid.NewGuid().ToString("N") + ".db"));
    }

    public void Dispose()
    {
        _db.Dispose();
        TestTemp.RemoveOwn(_root);
    }

    [Fact]
    public void P1013_Quick은_지문_단계를_건너뛴다()
    {
        File.WriteAllBytes(Path.Combine(_root, "fake.mkv"), new byte[] { 0x1A, 0x45, 0xDF, 0xA3, 9, 9, 9 });
        var report = new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Quick);
        Assert.Equal(0, report.Failed); // 지문 시도 자체가 없음
    }

    [Fact]
    public void P1013_Deep은_지문_생성을_시도하고_실패를_집계한다()
    {
        File.WriteAllBytes(Path.Combine(_root, "fake.mkv"), new byte[] { 0x1A, 0x45, 0xDF, 0xA3, 9, 9, 9 });
        var report = new AnalysisPipeline(_db).Analyze([_root], AnalysisMode.Deep);

        // 무효 영상(또는 ffmpeg 부재) → 지문 생성 실패가 집계되고 작업은 지속된다
        Assert.True(report.Failed >= 1, $"지문 실패 미집계: {report.Failed}");
        Assert.True(report.Files >= 1); // 스캔 자체는 완료
    }
}

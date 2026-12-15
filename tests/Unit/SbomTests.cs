using System.Text.Json;

namespace Unit;

/// <summary>
/// T080 SBOM drift 검증 — 의존성 버전이 바뀌면 SBOM(sbom/cyclonedx.json) 갱신을 강제한다.
/// PRD §19.1 릴리스 gate: SBOM(CycloneDX) 존재 + 실제 구성요소와 일치.
/// </summary>
public class SbomTests
{
    private static string SbomPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VAG.slnx")))
        {
            dir = dir.Parent;
        }
        return Path.Combine(dir!.FullName, "sbom", "cyclonedx.json");
    }

    private static JsonElement LoadSbom()
    {
        var json = File.ReadAllText(SbomPath());
        return JsonDocument.Parse(json).RootElement; // 구문 유효성도 함께 검증
    }

    [Fact]
    public void sbom은_CycloneDX_15_형식이다()
    {
        var sbom = LoadSbom();
        Assert.Equal("CycloneDX", sbom.GetProperty("bomFormat").GetString());
        Assert.Equal("1.5", sbom.GetProperty("specVersion").GetString());
    }

    [Fact]
    public void sbom에_필수_구성요소와_버전이_기록되어_있다()
    {
        var sbom = LoadSbom();
        var components = sbom.GetProperty("components");
        var names = components.EnumerateArray()
            .Select(c => (Name: c.GetProperty("name").GetString(), Version: c.GetProperty("version").GetString()))
            .ToList();

        Assert.Contains(("Avalonia", "12.2.1"), names);
        Assert.Contains(("Avalonia.Themes.Fluent", "12.2.1"), names);
        Assert.Contains(("Microsoft.Data.Sqlite", "11.0.1"), names);
        Assert.Contains(("ffmpeg", "9.0.1"), names);
        Assert.Contains(("fpcalc", "1.6.2"), names);
    }

    [Fact]
    public void ffmpeg은_개발_전용으로_표기된다_GPL_번들_방지()
    {
        var sbom = LoadSbom();
        var ffmpeg = sbom.GetProperty("components").EnumerateArray()
            .Single(c => c.GetProperty("name").GetString() == "ffmpeg");
        var note = ffmpeg.GetProperty("properties")[0];
        Assert.Equal("vag:bundling", note.GetProperty("name").GetString());
        Assert.Contains("개발 전용", note.GetProperty("value").GetString()); // ADR-0005 — GPL 빌드 번들 금지
    }

    [Fact]
    public void sbom은_THIRD_PARTY_NOTICES와_라이선스를_참조한다()
    {
        var sbom = LoadSbom();
        Assert.Equal("THIRD_PARTY_NOTICES.md", sbom.GetProperty("metadata")
            .GetProperty("properties")[0].GetProperty("value").GetString());
    }
}

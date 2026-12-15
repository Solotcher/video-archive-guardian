using Archive.Application;

namespace Unit;

/// <summary>
/// AUD-007 재현 테스트 — TrackPresence.Unknown 상태와 메타데이터만 일치한 Same이
/// 격이 후보 판정으로 흐르는 감사 결함을 재현한다.
/// </summary>
public class Aud007TrackTests
{
    private static TrackInfo T(string type, string? codec, int? channels, string? lang) =>
        new(type, codec, channels, lang);

    [Fact]
    public void AUD007_Tracks_Unknown_상태는_격이_후보가_될_수_없다_INV02_확장()
    {
        var a = new List<TrackInfo> { T("Video", "h264", null, null), T("Audio", "aac", 2, "kor") };
        var b = new List<TrackInfo> { T("Video", null, null, null), T("Audio", "aac", 2, "kor") }; // Video 미확인

        var result = new TrackVerifier().VerifyTracks(a, b);

        Assert.True(result.HasUncertainTrack); // INV-02 확장 — 미확인 속성 존재
    }

    [Fact]
    public void AUD007_메타데이터만_일치한_오디오는_내용_미검증으로_자동_격이가_금지된다()
    {
        var a = new List<TrackInfo> { T("Video", "h264", null, null), T("Audio", "aac", 2, "kor") };
        var b = new List<TrackInfo> { T("Video", "h264", null, null), T("Audio", "aac", 2, "kor") };

        // 오디오 내용 검증 결과(지문 비교) 없음 — 메타데이터만 일치
        var result = new TrackVerifier().VerifyTracks(a, b);

        Assert.False(result.AudioContentVerified); // 내용 미검증
        Assert.Equal(TrackPresence.Same, result.Audio); // 메타는 Same이지만
    }

    [Fact]
    public void AUD007_오디오_지문_검증_다름은_Different로_격상된다_동일코덱_내용다름()
    {
        var a = new List<TrackInfo> { T("Video", "h264", null, null), T("Audio", "aac", 2, "kor") };
        var b = new List<TrackInfo> { T("Video", "h264", null, null), T("Audio", "aac", 2, "kor") };
        // 메타데이터는 동일하나 지문 검증에서 다름 — 동일 코덱 내용 다름 구분(감사 요구)

        var result = new TrackVerifier().VerifyTracks(a, b, audioContentEvidence: TrackPresence.Different);

        Assert.Equal(TrackPresence.Different, result.Audio);
        Assert.False(result.AudioContentVerified);
    }

    [Fact]
    public void AUD007_오디오_지문_검증_일치하면_격이_후보_유지가_가능하다()
    {
        var a = new List<TrackInfo> { T("Video", "h264", null, null), T("Audio", "aac", 2, "kor") };
        var b = new List<TrackInfo> { T("Video", "h264", null, null), T("Audio", "aac", 2, "kor") };

        var result = new TrackVerifier().VerifyTracks(a, b, audioContentEvidence: TrackPresence.Same);

        Assert.True(result.AudioContentVerified); // 내용 검증됨
        Assert.Equal(TrackPresence.Same, result.Audio);
    }
}

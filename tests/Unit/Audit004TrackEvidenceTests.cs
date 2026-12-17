using Archive.Application;

namespace Unit;

/// <summary>
/// AUDIT-004 / N4-00 — TrackVerifier 오디오 증거 승격 안전 결함(next4.md §3 N4-00).
/// 증거 수가 B 오디오 트랙 수와 일치하고 Different가 없으면 Unknown·누락 증거까지
/// Same으로 승격되어 AudioContentVerified=true가 되는 결함을 검증한다(fail closed 요구).
/// - 모든 대응 트랙의 증거가 실제 Same일 때만 완전 검증이다.
/// - Different/OnlyIn 증거는 격상·보존 경고, Unknown/누락/중복 대응은 fail closed다.
/// - fpcalc 첫 트랙 제한(fpcalc는 첫 오디오 트랙만 분석)과 별개의 안전 결함이다.
/// </summary>
public class Audit004TrackEvidenceTests
{
    private static TrackInfo Audio(string? codec = "aac", int? channels = 2, string? language = "kor") =>
        new("Audio", codec, channels, language);

    private static TrackInfo Video() => new("Video", "h264", null, null);

    [Fact]
    public void 복수_트랙에서_Unknown_증거가_섞이면_검증되지_않는다()
    {
        // B 오디오 2개, 증거 [Same, Unknown] — Unknown 트랙은 검증되지 않았다
        var tracksA = new[] { Video(), Audio(), Audio() };
        var tracksB = new[] { Video(), Audio(), Audio() };

        var result = new TrackVerifier().VerifyTracks(tracksA, tracksB, [TrackPresence.Same, TrackPresence.Unknown]);

        Assert.False(result.AudioContentVerified, "Unknown 증거 트랙이 Same으로 승격되었다 — fail closed 위반");
    }

    [Fact]
    public void 단일_트랙에서_Unknown_증거면_검증되지_않는다()
    {
        var tracksA = new[] { Video(), Audio() };
        var tracksB = new[] { Video(), Audio() };

        var result = new TrackVerifier().VerifyTracks(tracksA, tracksB, [TrackPresence.Unknown]);

        Assert.False(result.AudioContentVerified);
    }

    [Fact]
    public void 증거에_OnlyIn_계열이_섞이면_검증되지_않는다()
    {
        var tracksA = new[] { Video(), Audio(), Audio() };
        var tracksB = new[] { Video(), Audio(), Audio() };

        var result = new TrackVerifier().VerifyTracks(tracksA, tracksB, [TrackPresence.Same, TrackPresence.OnlyInA]);

        Assert.False(result.AudioContentVerified);
    }

    [Fact]
    public void 모든_증거가_Same이면_복수_트랙도_검증된다()
    {
        var tracksA = new[] { Video(), Audio(), Audio() };
        var tracksB = new[] { Video(), Audio(), Audio() };

        var result = new TrackVerifier().VerifyTracks(tracksA, tracksB, [TrackPresence.Same, TrackPresence.Same]);

        Assert.True(result.AudioContentVerified);
        Assert.Equal(TrackPresence.Same, result.Audio);
    }

    [Fact]
    public void Different_증거는_Different로_격상하고_검증하지_않는다_기존_동작_유지()
    {
        var tracksA = new[] { Video(), Audio() };
        var tracksB = new[] { Video(), Audio() };

        var result = new TrackVerifier().VerifyTracks(tracksA, tracksB, [TrackPresence.Different]);

        Assert.Equal(TrackPresence.Different, result.Audio);
        Assert.False(result.AudioContentVerified);
    }

    [Fact]
    public void 증거가_없으면_기존과_동일하게_미검증이다()
    {
        var tracksA = new[] { Video(), Audio() };
        var tracksB = new[] { Video(), Audio() };

        var result = new TrackVerifier().VerifyTracks(tracksA, tracksB, [TrackPresence.Same, TrackPresence.Same, TrackPresence.Same]);

        // 증거 수(3) > B 오디오 수(1) — 증거가 전체를 커버하지 못한다 — 미검증
        Assert.False(result.AudioContentVerified);
    }
}

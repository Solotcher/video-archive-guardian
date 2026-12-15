using Archive.Domain;

namespace Unit;

public class IdentityAndCodesTests
{
    [Fact]
    public void FileIdentity_동등성과_유효성()
    {
        var id = new FileVersionId(Guid.NewGuid());
        var x = new FileIdentity(id, 123, DateTimeOffset.UnixEpoch);
        var y = new FileIdentity(id, 123, DateTimeOffset.UnixEpoch);
        Assert.Equal(x, y); // record 동등성 — INV-05 비교 기반
        Assert.True(x.IsValid);
        Assert.False((x with { SizeBytes = -1 }).IsValid);
        Assert.False((x with { VersionId = new FileVersionId(Guid.Empty) }).IsValid);
    }

    [Fact]
    public void ReasonCode는_PRD_최소_집합을_포함한다()
    {
        var values = Enum.GetValues<ReasonCode>().Select(v => v.ToString()).ToHashSet();
        string[] required =
        [
            "ExactMatch", "ContentMatch", "UniqueVideo", "UniqueAudio", "UnknownGap",
            "TrackMismatch", "UpscaleSuspected", "QualityConflict", "LowInformation",
            "OffsetAmbiguous", "SourceChanged", "KeeperChanged", "Protected", "Offline",
            "DecodeError", "IndexOverflow", "InsufficientSpace", "DestExists", "JournalConflict",
        ];
        Assert.All(required, r => Assert.Contains(r, values));
    }

    [Fact]
    public void VerifiedStatus는_3분할이다()
    {
        Assert.Equal(3, Enum.GetValues<VerifiedStatus>().Length);
        Assert.Contains(VerifiedStatus.Unknown, Enum.GetValues<VerifiedStatus>()); // INV-01
    }
}

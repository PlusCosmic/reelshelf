using Xunit;

namespace Reelshelf.Stream.Test;

public sealed class StreamSignatureTests
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private static readonly Guid ClipId = Guid.Parse("6f1d8a52-3c1b-4c55-9a1f-2a2b3c4d5e6f");
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    /// <summary>The API signs with its own copy of this function; tests/Reelshelf.Test pins the same vector.</summary>
    [Fact]
    public void Compute_MatchesTheVectorTheApiSigns()
    {
        Assert.Equal("EKfYvlVtrM-pm-ysNbpNeimD0PhrbpOLOOl-SuMMPgk",
            StreamSignature.Compute(Key, StreamSignature.HlsPurpose, ClipId, 3, 1_800_021_600));
    }

    [Fact]
    public void IsValid_AcceptsOnlyItsOwnUnexpiredSignature()
    {
        long expires = Now.ToUnixTimeSeconds() + 60;
        string exp = expires.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string hls = StreamSignature.Compute(Key, StreamSignature.HlsPurpose, ClipId, 3, expires);

        Assert.True(StreamSignature.IsValid(Key, StreamSignature.HlsPurpose, ClipId, 3, exp, hls, Now));
        // Another version, clip, purpose or key, a moved expiry, or a tampered signature.
        Assert.False(StreamSignature.IsValid(Key, StreamSignature.HlsPurpose, ClipId, 4, exp, hls, Now));
        Assert.False(StreamSignature.IsValid(Key, StreamSignature.HlsPurpose, Guid.NewGuid(), 3, exp, hls, Now));
        Assert.False(StreamSignature.IsValid(Key, StreamSignature.DownloadPurpose, ClipId, 3, exp, hls, Now));
        Assert.False(StreamSignature.IsValid(Key + "x", StreamSignature.HlsPurpose, ClipId, 3, exp, hls, Now));
        Assert.False(StreamSignature.IsValid(Key, StreamSignature.HlsPurpose, ClipId, 3, (expires + 1).ToString(), hls, Now));
        Assert.False(StreamSignature.IsValid(Key, StreamSignature.HlsPurpose, ClipId, 3, exp, hls[..^1] + "A", Now));
        // Expired, and missing or malformed values.
        Assert.False(StreamSignature.IsValid(Key, StreamSignature.HlsPurpose, ClipId, 3, exp, hls, Now.AddSeconds(60)));
        Assert.False(StreamSignature.IsValid(Key, StreamSignature.HlsPurpose, ClipId, 3, null, hls, Now));
        Assert.False(StreamSignature.IsValid(Key, StreamSignature.HlsPurpose, ClipId, 3, "-5", hls, Now));
        Assert.False(StreamSignature.IsValid(Key, StreamSignature.HlsPurpose, ClipId, 3, exp, null, Now));
    }
}

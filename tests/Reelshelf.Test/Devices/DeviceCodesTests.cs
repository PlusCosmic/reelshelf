using Reelshelf.Devices;
using Xunit;

namespace Reelshelf.Test.Devices;

public class DeviceCodesTests
{
    [Fact]
    public void UserCodes_GenerateFormatAndNormalizeIgnoringCaseSpacesAndDash()
    {
        for (int i = 0; i < 200; i++)
        {
            string code = DeviceCodes.NewUserCode();
            Assert.Matches("^[BCDFGHJKLMNPQRSTVWXZ]{8}$", code);
            Assert.Equal($"{code[..4]}-{code[4..]}", DeviceCodes.FormatUserCode(code));
        }

        (string? Typed, string? Expected)[] cases =
        [
            ("KDRW-TPLM", "KDRWTPLM"),
            ("kdrwtplm", "KDRWTPLM"),
            (" kdrw tplm ", "KDRWTPLM"),
            ("KDRW-TPL", null),
            ("KDRW-TPLMB", null),
            ("KDRW-TPLA", null),
            ("", null),
            (null, null)
        ];
        foreach ((string? typed, string? expected) in cases)
        {
            Assert.Equal(expected, DeviceCodes.NormalizeUserCode(typed));
        }
    }

    [Fact]
    public void TokensAndDeviceCodes_AreUniqueFormattedAndHashDeterministicallyTo32Bytes()
    {
        HashSet<string> tokens = Enumerable.Range(0, 100).Select(_ => DeviceCodes.NewToken()).ToHashSet();

        Assert.Equal(100, tokens.Count);
        Assert.All(tokens, token =>
        {
            Assert.StartsWith("rsd_", token);
            Assert.Matches("^rsd_[A-Za-z0-9_-]{43}$", token);
            Assert.True(DeviceCodes.LooksLikeToken(token));
        });
        Assert.False(DeviceCodes.LooksLikeToken("a-worker-secret-of-at-least-32-characters"));
        Assert.Matches("^[A-Za-z0-9_-]{43}$", DeviceCodes.NewDeviceCode());

        byte[] first = DeviceCodes.Hash("rsd_example_token");
        byte[] again = DeviceCodes.Hash("rsd_example_token");
        byte[] other = DeviceCodes.Hash("rsd_different_token");
        Assert.Equal(32, first.Length);
        Assert.Equal(first, again);
        Assert.NotEqual(first, other);
    }

    [Fact]
    public void ClientVersionGate_ComparesUploaderVersionsAndIgnoresOtherClients()
    {
        (string? Header, string Minimum, bool TooOld)[] cases =
        [
            ("uploader/1.1.9", "1.2.0", true),
            ("uploader/1.1.9+abc", "1.2.0", true),
            ("  uploader/1.1.9  ", "1.2.0", true),
            ("uploader/1.2", "1.2.0", false),
            ("uploader/1.2.0", "1.2.0", false),
            ("  uploader/1.2.0  ", "1.2.0", false),
            ("uploader/1.2.0+abc", "1.2.0", false),
            ("uploader/1.10.0", "1.2.0", false),
            ("uploader/1.2.0-beta", "1.2.0", false),
            ("uploader/nonsense", "1.2.0", true),
            ("uploader/nonsense", "0.0", false),
            ("Uploader/0.9.0", "1.0", true),
            ("monitor/0.1.0", "9.0", false),
            ("website/0.1", "9.0", false),
            (null, "9.0", false),
            ("", "9.0", false)
        ];

        foreach ((string? header, string minimum, bool tooOld) in cases)
        {
            Assert.Equal(tooOld, ClientVersionGate.IsTooOld(header, Version.Parse(minimum)));
        }
    }
}

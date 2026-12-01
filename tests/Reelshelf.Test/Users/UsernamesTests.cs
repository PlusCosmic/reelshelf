using Reelshelf.Users;
using Xunit;

namespace Reelshelf.Test.Users;

public class UsernamesTests
{
    [Fact]
    public void TryNormalize_ValidatesAllowedCharsAndLengthBounds()
    {
        string exactMax = new('a', Usernames.MaxLength);
        foreach ((string input, string expected) in new[]
                 {
                     ("Harry", "harry"),
                     ("  harry_smith.99 ", "harry_smith.99"),
                     ("hs", "hs"),
                     (exactMax.ToUpperInvariant(), exactMax)
                 })
        {
            Assert.True(Usernames.TryNormalize(input, out string username));
            Assert.Equal(expected, username);
        }

        foreach (string? invalid in new string?[]
                 {
                     null,
                     "",
                     "h",
                     "harry smith",
                     "harry@example.com",
                     "héllo",
                     new string('a', Usernames.MaxLength + 1)
                 })
        {
            Assert.False(Usernames.TryNormalize(invalid, out _));
        }
    }

    [Fact]
    public void Suggest_NormalizesTrimsTruncatedEdgesAndAlwaysYieldsValidUsername()
    {
        (string? DisplayName, string Expected)[] cases =
        [
            ("Harry Smith", "harrysmith"),
            ("Zoë O'Brien", "zoeobrien"),
            ("_Harry_", "harry"),
            ("李", Usernames.Fallback),
            (null, Usernames.Fallback),
            ("A very long display name indeed, longer than allowed", "averylongdisplaynameindeedlonger"),
            (new string('a', 31) + "_b", new string('a', 31)),
            (new string('a', 30) + "._z", new string('a', 30))
        ];

        foreach ((string? displayName, string expected) in cases)
        {
            string suggestion = Usernames.Suggest(displayName);
            Assert.Equal(expected, suggestion);
            Assert.True(Usernames.TryNormalize(suggestion, out _));
        }
    }
}

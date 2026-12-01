using Reelshelf.Users;
using Xunit;

namespace Reelshelf.Test.Users;

public class EmailAddressTests
{
    private static readonly string MaxLengthAddress =
        $"{new string('a', 60)}@{new string('b', 60)}.{new string('c', 60)}.{new string('d', 60)}.abcdef.com";

    [Fact]
    public void TryNormalize_AcceptsValidBlankAndMaxLengthAddresses()
    {
        Assert.Equal(EmailAddress.MaxLength, MaxLengthAddress.Length);

        foreach ((string input, string expected) in new[]
                 {
                     ("Harry@Example.com", "harry@example.com"),
                     ("  harry+clips@example.co.uk ", "harry+clips@example.co.uk"),
                     (MaxLengthAddress.ToUpperInvariant(), MaxLengthAddress)
                 })
        {
            Assert.True(EmailAddress.TryNormalize(input, out string? email));
            Assert.Equal(expected, email);
        }

        foreach (string? blank in new string?[] { null, "", "   " })
        {
            Assert.True(EmailAddress.TryNormalize(blank, out string? email));
            Assert.Null(email);
        }
    }

    [Fact]
    public void TryNormalize_RejectsNonPlainAndOverlongAddresses()
    {
        string tooLong = MaxLengthAddress.Replace("abcdef.com", "abcdefg.com");
        Assert.Equal(EmailAddress.MaxLength + 1, tooLong.Length);

        foreach (string invalid in new[]
                 {
                     "harry",
                     "harry@localhost",
                     "Harry <harry@example.com>",
                     "harry@example.com, other@example.com",
                     tooLong
                 })
        {
            Assert.False(EmailAddress.TryNormalize(invalid, out string? email));
            Assert.Null(email);
        }
    }
}

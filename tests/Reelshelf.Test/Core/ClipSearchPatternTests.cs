using Reelshelf.Core;
using Xunit;

namespace Reelshelf.Test.Core;

public class ClipSearchPatternTests
{
    [Fact]
    public void ToContainsPattern_ReturnsNullWhenBlank_AndEscapesLikeMetacharacters()
    {
        (string? Input, string? Expected)[] cases =
        [
            (null, null),
            ("", null),
            ("   ", null),
            ("ranked", "%ranked%"),
            // A user typing a LIKE metacharacter means it literally; unescaped, "_" alone matches every clip.
            ("_", @"%\_%"),
            ("100%", @"%100\%%"),
            ("clip_01", @"%clip\_01%"),
            // The escape character itself has to be escaped, or it swallows the character after it.
            (@"a\b", @"%a\\b%"),
            (@"\_", @"%\\\_%")
        ];

        foreach ((string? input, string? expected) in cases)
        {
            Assert.Equal(expected, ClipsStatements.ToContainsPattern(input));
        }
    }
}

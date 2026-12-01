using Reelshelf.FFmpeg;
using Xunit;

namespace Reelshelf.Test.FFmpeg;

public class DownloadFileNameTests
{
    private static readonly Guid VideoId = Guid.Parse("80bfc1f6-7cd8-4d58-beb0-7a4659d9ac21");

    [Fact]
    public void For_SanitizesTitles_AvoidsDuplicateExtension_TruncatesAndFallsBackToVideoId()
    {
        Assert.Equal("Marvel Rivals 2026.05.09 - 17.09.03.02.DVR.mp4",
            DownloadFileName.For("Marvel Rivals 2026.05.09 - 17.09.03.02.DVR", VideoId));
        Assert.Equal("Apex Legends 2026.01.10 - 21.50.55.16.DVR.mp4",
            DownloadFileName.For("Apex Legends 2026.01.10 - 21.50.55.16.DVR.mp4", VideoId));
        Assert.Equal("Clutch 1v3 final ring.mp4",
            DownloadFileName.For("Clutch: 1v3 / final ring?", VideoId));
        Assert.Equal("spaced out.mp4",
            DownloadFileName.For("  spaced\r\n\t\0out  ", VideoId));

        // Fallbacks when nothing remains after stripping forbidden chars and dots.
        string fallback = $"{VideoId}.mp4";
        Assert.Equal(fallback, DownloadFileName.For(null, VideoId));
        Assert.Equal(fallback, DownloadFileName.For("", VideoId));
        Assert.Equal(fallback, DownloadFileName.For("///", VideoId));
        Assert.Equal(fallback, DownloadFileName.For(" . . . ", VideoId));

        // Long titles are capped at 150 chars plus ".mp4", trimming any trailing dots left by truncation.
        string longName = DownloadFileName.For(new string('a', 400), VideoId);
        Assert.Equal(150 + ".mp4".Length, longName.Length);

        string trailingDotsAfterTruncation = DownloadFileName.For(new string('a', 148) + ".....b", VideoId);
        Assert.Equal(new string('a', 148) + ".mp4", trailingDotsAfterTruncation);
    }
}

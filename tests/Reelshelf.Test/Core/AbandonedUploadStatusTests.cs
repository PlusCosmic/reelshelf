using Reelshelf.Core;
using Reelshelf.Video;
using Xunit;

namespace Reelshelf.Test.Core;

public class AbandonedUploadStatusTests
{
    [Fact]
    public void IsUploaded_MatchesEachVideoStatus()
    {
        foreach (ClipVideoStatus status in Enum.GetValues<ClipVideoStatus>())
        {
            bool expected = status is ClipVideoStatus.Uploaded or ClipVideoStatus.Processing or ClipVideoStatus.Ready;
            Assert.Equal(expected, status.IsUploaded());
        }
    }

    [Fact]
    public void IsAbandoned_OnlyWhenMissing_OrNonUploadedWithoutBytes()
    {
        Assert.True(ClipStatusRefreshService.IsAbandoned(null));

        foreach (ClipVideoStatus status in Enum.GetValues<ClipVideoStatus>())
        {
            bool expectEmptyAbandoned = !status.IsUploaded();
            Assert.Equal(expectEmptyAbandoned, ClipStatusRefreshService.IsAbandoned(Video(status, storageSize: 0)));
            Assert.Equal(expectEmptyAbandoned, ClipStatusRefreshService.IsAbandoned(Video(status, storageSize: -1)));
            // Any video with bytes is kept so a missed webhook is refreshed rather than purged.
            Assert.False(ClipStatusRefreshService.IsAbandoned(Video(status, storageSize: 1024)));
        }
    }

    private static HostedVideoInfo Video(ClipVideoStatus status, long storageSize)
    {
        return new HostedVideoInfo("clip", 0, status, 0, storageSize, DateTimeOffset.UnixEpoch, null);
    }
}

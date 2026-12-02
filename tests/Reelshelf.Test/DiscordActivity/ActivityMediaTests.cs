using Reelshelf.Discord.DiscordActivity;
using Reelshelf.Test.Core;
using Reelshelf.Video;
using Xunit;

namespace Reelshelf.Test.DiscordActivity;

public class ActivityMediaTests
{
    private static readonly Guid VideoId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    [Fact]
    public void ActivityMedia_TracksReadyStreamCodecsThumbnailsAndCover()
    {
        var urls = ClipMediaUrlsTests.Create();

        ActivityMedia withCodecs = ActivityMedia.For(urls,
            new ClipVideoRef(VideoHostNames.R2, VideoId, VideoVersion: 2, Codecs: "av01.0.08M.08,opus"));
        Assert.Equal(new ActivityMedia("r2", $"clips/{VideoId}/v2", "video/mp4; codecs=\"av01.0.08M.08,opus\"", true), withCodecs);

        ActivityMedia plainReady = ActivityMedia.For(urls,
            new ClipVideoRef(VideoHostNames.R2, VideoId, VideoVersion: 1, Codecs: null));
        Assert.Equal(new ActivityMedia("r2", $"clips/{VideoId}/v1", "video/mp4", true), plainReady);

        ClipVideoRef processing = new(VideoHostNames.R2, VideoId, Status: ClipVideoStatus.Processing);
        Assert.Equal(new ActivityMedia("r2", $"clips/{VideoId}/v1", null, false), ActivityMedia.For(urls, processing));
        Assert.Equal(new ActivityMedia("r2", $"clips/{VideoId}/v1", null, true),
            ActivityMedia.For(urls, processing with { CoverReady = true }));
        Assert.Equal(new ActivityMedia("r2", $"clips/{VideoId}/v1", null, true),
            ActivityMedia.For(urls, processing with { ThumbnailsReady = true }));
    }
}

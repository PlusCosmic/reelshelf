using Microsoft.Extensions.DependencyInjection;
using Reelshelf.Core;
using Reelshelf.Core.Models;
using Reelshelf.Video;
using Reelshelf.Video.R2;
using Xunit;

namespace Reelshelf.Test.Core;

public class ClipMediaUrlsTests
{
    private static readonly Guid VideoId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    public static ClipMediaUrls Create(string mediaBaseUrl = "https://media.example")
    {
        ServiceCollection services = new();
        services.AddKeyedSingleton<IClipVideoMediaUrls>(VideoHostNames.R2,
            new R2MediaUrls(new R2Options { MediaBaseUrl = mediaBaseUrl }));
        return new ClipMediaUrls(services.BuildServiceProvider());
    }

    [Fact]
    public void AnR2Clip_BuildsVersionedUrls_WithOptionalCodecsAndTrailingSlash()
    {
        string folder = $"https://media.example/clips/{VideoId}/v2";
        ClipVideoRef withCodecs = new(VideoHostNames.R2, VideoId, VideoVersion: 2, Codecs: "av01.0.08M.08,opus", Height: 1080);

        foreach (string baseUrl in new[] { "https://media.example", "https://media.example/" })
        {
            ClipMediaUrls urls = Create(baseUrl);
            PlaybackSource source = Assert.Single(urls.Sources(withCodecs));
            Assert.Equal(new PlaybackSource($"{folder}/av1.mp4", "video/mp4; codecs=\"av01.0.08M.08,opus\"", 1080), source);
            Assert.Equal(new Uri($"{folder}/av1.mp4"), urls.ServerStream(withCodecs));
            Assert.Equal($"{folder}/thumbnail.jpg", urls.Thumbnail(withCodecs));
            Assert.Equal(
            [
                $"{folder}/thumbnail.jpg",
                $"{folder}/thumbnail_1.jpg",
                $"{folder}/thumbnail_2.jpg",
                $"{folder}/thumbnail_3.jpg",
                $"{folder}/thumbnail_4.jpg",
                $"{folder}/thumbnail_5.jpg"
            ], urls.DetectionFrames(withCodecs));
            Assert.Equal($"clips/{VideoId}/v2", urls.MediaPath(withCodecs));
        }

        PlaybackSource plain = Assert.Single(Create().Sources(new ClipVideoRef(VideoHostNames.R2, VideoId)));
        Assert.Equal($"https://media.example/clips/{VideoId}/v1/av1.mp4", plain.Url);
        Assert.Equal("video/mp4", plain.Type);
        Assert.Null(plain.Height);
    }

    [Fact]
    public void NonReadyR2Clips_HaveNoMedia_UntilCoverOrThumbnailsAreReported()
    {
        ClipMediaUrls urls = Create();

        foreach (ClipVideoStatus status in Enum.GetValues<ClipVideoStatus>())
        {
            if (status == ClipVideoStatus.Ready)
            {
                continue;
            }

            ClipVideoRef video = new(VideoHostNames.R2, VideoId, Status: status);
            Assert.Empty(urls.Sources(video));
            Assert.Null(urls.Thumbnail(video));
            Assert.Empty(urls.DetectionFrames(video));
            // The folder is known from the start; only the files in it wait.
            Assert.Equal($"clips/{VideoId}/v1", urls.MediaPath(video));

            ClipVideoRef thumbnailsReady = video with { ThumbnailsReady = true };
            Assert.Empty(urls.Sources(thumbnailsReady));
            Assert.Equal($"https://media.example/clips/{VideoId}/v1/thumbnail.jpg", urls.Thumbnail(thumbnailsReady));
            Assert.Equal(6, urls.DetectionFrames(thumbnailsReady).Count);
        }

        ClipVideoRef coverOnly = new(VideoHostNames.R2, VideoId, Status: ClipVideoStatus.AwaitingUpload,
            ThumbnailsReady: false, CoverReady: true);
        Assert.Empty(urls.Sources(coverOnly));
        Assert.Equal($"https://media.example/clips/{VideoId}/v1/thumbnail.jpg", urls.Thumbnail(coverOnly));
        Assert.Empty(urls.DetectionFrames(coverOnly));
    }

    [Fact]
    public void AnUnregisteredHost_ThrowsAcrossEveryUrlMethod()
    {
        ClipMediaUrls urls = Create();
        ClipVideoRef unknown = new("elsewhere", VideoId);
        ClipVideoRef unknownProcessing = new("elsewhere", VideoId, Status: ClipVideoStatus.Processing);

        Assert.Throws<InvalidOperationException>(() => urls.Sources(unknown));
        Assert.Throws<InvalidOperationException>(() => urls.Sources(unknownProcessing));
        Assert.Throws<InvalidOperationException>(() => urls.ServerStream(unknown));
        Assert.Throws<InvalidOperationException>(() => urls.Thumbnail(unknown));
        Assert.Throws<InvalidOperationException>(() => urls.DetectionFrames(unknown));
        Assert.Throws<InvalidOperationException>(() => urls.MediaPath(unknown));
    }
}

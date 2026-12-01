using Reelshelf.Core;
using Reelshelf.Core.Models;
using Reelshelf.Games;
using Reelshelf.Video;
using Xunit;

namespace Reelshelf.Test.Core;

public class ClipProjectionTests
{
    private static readonly Guid VideoId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly DateTimeOffset CreatedAt = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly GameCategory Category = new()
    {
        Id = Guid.Parse("66666666-7777-8888-9999-000000000000"),
        Name = "Apex Legends",
        Slug = "apex-legends"
    };

    private static ClipProjection Create()
    {
        return new ClipProjection(ClipMediaUrlsTests.Create());
    }

    private static ClipsStatements.ClipWithTagsRow Row() => new()
    {
        Id = Guid.NewGuid(),
        OwnerId = Guid.NewGuid(),
        VideoHost = VideoHostNames.R2,
        VideoId = VideoId,
        GameCategoryId = Category.Id,
        CreatedAt = CreatedAt,
        TagNames = "clutch,squad wipe",
        Title = "Third party",
        Length = 42,
        ThumbnailFileName = "thumbnail.jpg",
        DateUploaded = CreatedAt.AddMinutes(1),
        StorageSize = 1_234_567,
        VideoState = ClipVideoStatus.Processing.ToDatabase(),
        EncodeProgress = 35
    };

    [Fact]
    public void ProjectClipAndProjectClips_FillUrlsLegendBinnedAt_AndSkipMissingCategories()
    {
        ClipProjection projection = Create();
        DateTimeOffset binnedAt = CreatedAt.AddDays(2);
        ClipsStatements.ClipWithTagsRow row = Row();
        row.VideoState = ClipVideoStatus.Ready.ToDatabase();
        row.PlayerLegend = "mad_maggie";
        row.BinnedAt = binnedAt;

        Clip clip = projection.ProjectClip(row, Category, isViewed: true, isShared: false);

        Assert.Equal(row.Id, clip.ClipId);
        Assert.Equal("apex-legends", clip.CategorySlug);
        Assert.Equal(["clutch", "squad wipe"], clip.Tags);
        Assert.True(clip.IsViewed);
        Assert.False(clip.Share.Shared);
        Assert.Equal("Mad Maggie", clip.Legend);
        Assert.Equal(binnedAt, clip.BinnedAt);
        Assert.Equal(
            [new PlaybackSource($"https://media.example/clips/{VideoId}/v1/av1.mp4", "video/mp4")],
            clip.Video.Sources);
        // Records compare lists by reference, so the sources are checked above and shared here.
        List<PlaybackSource> sources = clip.Video.Sources;
        Assert.Equal(
            new ClipVideo(
                VideoId,
                "Third party",
                42,
                ClipVideoStatus.Ready,
                35,
                1_234_567,
                CreatedAt.AddMinutes(1),
                $"https://media.example/clips/{VideoId}/v1/thumbnail.jpg",
                sources),
            clip.Video);

        // Unknown legend names canonicalize to null; ProjectClips skips rows whose category isn't in the map.
        ClipsStatements.ClipWithTagsRow missingCategory = Row();
        missingCategory.GameCategoryId = Guid.NewGuid();
        ClipsStatements.ClipWithTagsRow unknownLegend = Row();
        unknownLegend.PlayerLegend = "Not A Legend";

        List<Clip> projected = projection.ProjectClips(
            [row, missingCategory, unknownLegend],
            new Dictionary<Guid, GameCategory> { [Category.Id] = Category },
            viewedClipIds: new HashSet<Guid> { row.Id },
            sharedClipIds: new HashSet<Guid> { unknownLegend.Id });

        Assert.Equal([row.Id, unknownLegend.Id], projected.Select(c => c.ClipId));
        Assert.True(projected[0].IsViewed);
        Assert.False(projected[0].Share.Shared);
        Assert.False(projected[1].IsViewed);
        Assert.True(projected[1].Share.Shared);
        Assert.Null(projected[1].Legend);
    }

    [Fact]
    public void ProjectClip_HidesSourcesUntilReady_AndExposesThumbnailWhenReported()
    {
        ClipProjection projection = Create();

        foreach (ClipVideoStatus status in Enum.GetValues<ClipVideoStatus>())
        {
            if (status == ClipVideoStatus.Ready)
            {
                continue;
            }

            ClipsStatements.ClipWithTagsRow row = Row();
            row.VideoState = status.ToDatabase();

            ClipVideo video = projection.ProjectClip(row, Category, isViewed: false, isShared: false).Video;
            Assert.Empty(video.Sources);
            Assert.Null(video.ThumbnailUrl);
        }

        ClipsStatements.ClipWithTagsRow reported = Row();
        reported.ThumbnailsReady = true;
        ClipVideo reportedVideo = projection.ProjectClip(reported, Category, isViewed: false, isShared: false).Video;
        Assert.Equal($"https://media.example/clips/{VideoId}/v1/thumbnail.jpg", reportedVideo.ThumbnailUrl);
        Assert.Empty(reportedVideo.Sources);
    }

    [Fact]
    public void ProjectClip_DefaultsAVideoTheHostHasNotDescribedYet_AndHandlesBlankTags()
    {
        ClipProjection projection = Create();
        ClipsStatements.ClipWithTagsRow row = Row();
        row.Title = null;
        row.Length = null;
        row.StorageSize = null;
        row.EncodeProgress = null;
        row.DateUploaded = null;
        row.TagNames = null;
        row.PlayerLegend = null;
        row.BinnedAt = null;
        row.VideoState = ClipVideoStatus.AwaitingUpload.ToDatabase();

        Clip clip = projection.ProjectClip(row, Category, isViewed: false, isShared: true);
        ClipVideo video = clip.Video;

        Assert.Equal("Untitled", video.Title);
        Assert.Equal(0, video.DurationSeconds);
        Assert.Equal(0, video.StorageBytes);
        Assert.Equal(0, video.EncodeProgress);
        Assert.Equal(CreatedAt, video.UploadedAt);
        Assert.Equal(ClipVideoStatus.AwaitingUpload, video.Status);
        Assert.Empty(clip.Tags);
        Assert.Null(clip.Legend);
        Assert.Null(clip.BinnedAt);

        row.TagNames = "";
        Assert.Empty(projection.ProjectClip(row, Category, isViewed: false, isShared: false).Tags);
    }
}

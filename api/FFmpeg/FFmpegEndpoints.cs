using Microsoft.AspNetCore.Http.HttpResults;
using Reelshelf.Auth;
using Reelshelf.Core;
using Reelshelf.Playback;
using Reelshelf.Video;

namespace Reelshelf.FFmpeg;

public static class FFmpegEndpoints
{
    public static void MapFFmpegEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("ffmpeg")
            .RequireAuthorization();

        group.MapGet("download/{videoId}", DownloadVideo).WithName("DownloadVideo");
    }

    /// <summary>The AV1 file as stored (the default).</summary>
    public const string Av1Format = "av1";

    /// <summary>An H.264 MP4 made by the stream service, for devices whose photo library can't keep AV1.</summary>
    public const string H264Format = "h264";

    /// <summary>
    /// A redirect to a short-lived URL that downloads the clip as an attachment, with no work here: by default a
    /// presigned URL for the AV1 file, or with <paramref name="format"/> <c>h264</c> a signed URL on the stream service,
    /// which makes an H.264 MP4 (503 while the service isn't configured).
    /// </summary>
    private static async Task<Results<RedirectHttpResult, NotFound<string>, BadRequest<string>, ProblemHttpResult>> DownloadVideo(
        ClipsStatements clipsStatements,
        ClipVideoHosts videoHosts,
        StreamUrls streamUrls,
        AuthenticatedUser user,
        HttpContext httpContext,
        Guid videoId,
        string? format = null)
    {
        if (format is not (null or Av1Format or H264Format))
        {
            return TypedResults.BadRequest($"format must be {Av1Format} or {H264Format}");
        }

        // Only videos the caller may view can be downloaded; a video id alone is not an entitlement.
        ClipsStatements.ClipRow? clip = await clipsStatements.GetClipByVideoId(videoId);
        if (clip is null || (clip.OwnerId != user.Id && !await clipsStatements.UserCanAccessClip(clip.Id, user.Id)))
        {
            return TypedResults.NotFound("Video not found");
        }

        if (videoHosts.DownloadsFor(clip.VideoHost) is not { } downloads)
        {
            return TypedResults.NotFound("Video not found");
        }

        if (clip.VideoStatus != ClipVideoStatus.Ready)
        {
            return TypedResults.NotFound("Video is not ready to download");
        }

        string fileName = DownloadFileName.For(clip.Title, videoId);
        string? url = format == H264Format
            ? streamUrls.Download(clip.ToVideoRef(), fileName)
            : downloads.DownloadUrl(clip.ToVideoRef(), fileName);
        if (url is null)
        {
            return TypedResults.Problem("H.264 downloads aren't available right now",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        // The URL expires within the hour; never let a cache hand out the redirect after that.
        httpContext.Response.Headers.CacheControl = "no-store";
        return TypedResults.Redirect(url);
    }
}

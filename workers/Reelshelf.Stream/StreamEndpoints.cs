using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Reelshelf.Stream;

public static class StreamEndpoints
{
    public const string HlsContentType = "application/vnd.apple.mpegurl";
    public const string SegmentContentType = "video/mp2t";

    public static void MapStreamEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/health", () => TypedResults.Text("ok"));
        app.MapGet("/clips/{clipId:guid}/v{version:int}/index.m3u8", Playlist);
        app.MapGet("/clips/{clipId:guid}/v{version:int}/seg_{index:int}.ts", Segment);
        app.MapGet("/clips/{clipId:guid}/v{version:int}/download.mp4", Download);
        app.MapDelete("/internal/clips/{clipId:guid}", Purge);
    }

    /// <summary>The complete VOD playlist, answered at once from the source's length; nothing is encoded yet.</summary>
    private static async Task<IResult> Playlist(Guid clipId, int version, string? exp, string? sig, HttpContext context,
        StreamSettings settings, SourceProbes probes, TimeProvider timeProvider, ILogger<SourceProbes> logger)
    {
        if (!Signed(settings, StreamSignature.HlsPurpose, clipId, version, exp, sig, timeProvider))
        {
            return TypedResults.StatusCode(StatusCodes.Status403Forbidden);
        }

        SourceInfo source;
        try
        {
            source = await probes.GetAsync(new ClipVersion(clipId, version));
        }
        catch (Exception error) when (error is FfmpegException or OperationCanceledException)
        {
            logger.LogWarning(error, "Could not probe clip {ClipId} v{Version}", clipId, version);
            return TypedResults.StatusCode(StatusCodes.Status502BadGateway);
        }

        context.Response.Headers.CacheControl = "private, no-store";
        string query = $"?exp={Uri.EscapeDataString(exp!)}&sig={Uri.EscapeDataString(sig!)}";
        return TypedResults.Text(HlsPlaylist.Build(source.DurationSeconds, settings.SegmentDurationSeconds, query),
            HlsContentType);
    }

    private static async Task<IResult> Segment(Guid clipId, int version, int index, string? exp, string? sig,
        HttpContext context, StreamSettings settings, SegmentService segments, TimeProvider timeProvider,
        ILogger<SegmentService> logger)
    {
        if (!Signed(settings, StreamSignature.HlsPurpose, clipId, version, exp, sig, timeProvider))
        {
            return TypedResults.StatusCode(StatusCodes.Status403Forbidden);
        }

        FileOutcome outcome;
        try
        {
            outcome = await segments.GetAsync(new ClipVersion(clipId, version), index, context.RequestAborted);
        }
        catch (Exception error) when (error is FfmpegException ||
                                      (error is OperationCanceledException && !context.RequestAborted.IsCancellationRequested))
        {
            logger.LogWarning(error, "Could not make segment {Index} of clip {ClipId} v{Version}", index, clipId, version);
            return TypedResults.StatusCode(StatusCodes.Status502BadGateway);
        }

        // Signed URLs for one clip version's immutable segments: the browser may keep them briefly, nothing shared may.
        return Answer(outcome, context, path =>
        {
            context.Response.Headers.CacheControl = "private, max-age=300";
            return TypedResults.PhysicalFile(path, SegmentContentType, enableRangeProcessing: true);
        });
    }

    private static async Task<IResult> Download(Guid clipId, int version, string? exp, string? sig, string? filename,
        HttpContext context, StreamSettings settings, DownloadService downloads, TimeProvider timeProvider,
        ILogger<DownloadService> logger)
    {
        if (!Signed(settings, StreamSignature.DownloadPurpose, clipId, version, exp, sig, timeProvider))
        {
            return TypedResults.StatusCode(StatusCodes.Status403Forbidden);
        }

        FileOutcome outcome;
        try
        {
            outcome = await downloads.GetAsync(new ClipVersion(clipId, version), context.RequestAborted);
        }
        catch (Exception error) when (error is FfmpegException ||
                                      (error is OperationCanceledException && !context.RequestAborted.IsCancellationRequested))
        {
            logger.LogWarning(error, "Could not make the download of clip {ClipId} v{Version}", clipId, version);
            return TypedResults.StatusCode(StatusCodes.Status502BadGateway);
        }

        return Answer(outcome, context, path =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            return TypedResults.PhysicalFile(path, "video/mp4", DownloadFileName.Sanitize(filename, clipId),
                enableRangeProcessing: true);
        });
    }

    /// <summary>The API's purge when a clip is deleted or removed: stops its encodes and deletes every cached version.</summary>
    private static async Task<IResult> Purge(Guid clipId, HttpContext context, StreamSettings settings,
        EncodeRegistry encodes, SourceProbes probes, StreamCache cache)
    {
        if (!Authorized(context, settings.InternalSecret!))
        {
            return TypedResults.Unauthorized();
        }

        await encodes.CancelClipAsync(clipId, TimeSpan.FromSeconds(10));
        probes.Forget(clipId);
        cache.DeleteClip(clipId);
        return TypedResults.NoContent();
    }

    private static IResult Answer(FileOutcome outcome, HttpContext context, Func<string, IResult> ready)
    {
        switch (outcome.Status)
        {
            case OutcomeStatus.Ready:
                return ready(outcome.Path!);
            case OutcomeStatus.NotFound:
                return TypedResults.NotFound();
            case OutcomeStatus.Busy:
            case OutcomeStatus.TimedOut:
                context.Response.Headers.RetryAfter = (outcome.Status == OutcomeStatus.Busy ? 2 : 1)
                    .ToString(CultureInfo.InvariantCulture);
                return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
            default:
                return TypedResults.StatusCode(StatusCodes.Status502BadGateway);
        }
    }

    private static bool Signed(StreamSettings settings, string purpose, Guid clipId, int version, string? exp,
        string? sig, TimeProvider timeProvider) =>
        version >= 1 &&
        StreamSignature.IsValid(settings.SigningKey, purpose, clipId, version, exp, sig, timeProvider.GetUtcNow());

    /// <summary><c>Authorization: Bearer {InternalSecret}</c>, compared in constant time.</summary>
    internal static bool Authorized(HttpContext context, string secret)
    {
        string header = context.Request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        if (!header.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        byte[] given = SHA256.HashData(Encoding.UTF8.GetBytes(header[prefix.Length..].Trim()));
        byte[] expected = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        return CryptographicOperations.FixedTimeEquals(given, expected);
    }
}

/// <summary>What a download is saved as: the name the API asked for, made safe for a file name on any system.</summary>
public static class DownloadFileName
{
    private const int MaxLength = 150;
    private static readonly char[] Forbidden = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    public static string Sanitize(string? requested, Guid clipId)
    {
        StringBuilder name = new();
        foreach (char character in requested ?? "")
        {
            name.Append(char.IsControl(character) || Forbidden.Contains(character) ? ' ' : character);
        }

        string cleaned = string.Join(' ', name.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '.');
        if (cleaned.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^4].TrimEnd(' ', '.');
        }

        if (cleaned.Length > MaxLength)
        {
            cleaned = cleaned[..MaxLength].TrimEnd(' ', '.');
        }

        return (cleaned.Length == 0 ? clipId.ToString("D") : cleaned) + ".mp4";
    }
}

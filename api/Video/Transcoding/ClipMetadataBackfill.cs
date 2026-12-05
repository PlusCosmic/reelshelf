using Dapper;
using FFMpegCore;
using Microsoft.Extensions.Options;
using Npgsql;
using Reelshelf.Video.R2;

namespace Reelshelf.Video.Transcoding;

/// <summary>A playable video's size and frame rate, rounded to whole frames a second.</summary>
public sealed record ClipVideoMetadata(int Width, int Height, int Fps);

/// <summary>Reads a clip video's size and frame rate; null when the file has no usable video stream.</summary>
public interface IClipMetadataProbe
{
    Task<ClipVideoMetadata?> ProbeAsync(Uri video, CancellationToken cancellationToken);
}

/// <summary>
/// ffprobe through FFMpegCore over HTTP range reads of the media domain (the worker's outputs are <c>+faststart</c>,
/// so only the header is read), bounded by <see cref="Timeout"/>.
/// </summary>
public sealed class FfprobeClipMetadataProbe : IClipMetadataProbe
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public async Task<ClipVideoMetadata?> ProbeAsync(Uri video, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        IMediaAnalysis analysis = await FFProbe.AnalyseAsync(video, cancellationToken: timeout.Token);
        if (analysis.PrimaryVideoStream is not { Width: > 0, Height: > 0 } stream)
        {
            return null;
        }

        double rate = stream.AvgFrameRate > 0 ? stream.AvgFrameRate : stream.FrameRate;
        int fps = double.IsFinite(rate) ? (int)Math.Round(rate, MidpointRounding.AwayFromZero) : 0;
        return fps > 0 ? new ClipVideoMetadata(stream.Width, stream.Height, fps) : null;
    }
}

/// <summary>The clips the metadata backfill reads and writes.</summary>
public sealed class ClipMetadataBackfillStatements(NpgsqlConnection connection)
{
    public sealed record MissingClip(Guid Id, int VideoVersion);

    /// <summary>
    /// Ready R2 clips missing <c>video_width</c> or <c>video_fps</c>, in id order after <paramref name="after"/>, so one
    /// pass meets each clip once even when its probe fails.
    /// </summary>
    public async Task<List<MissingClip>> NextMissing(Guid? after, int limit)
    {
        const string sql = """
            SELECT id, video_version
            FROM clip
            WHERE video_state = 'ready'
              AND video_host = 'r2'
              AND (video_width IS NULL OR video_fps IS NULL)
              AND (@after::uuid IS NULL OR id > @after::uuid)
            ORDER BY id
            LIMIT @limit
            """;
        return (await connection.QueryAsync<MissingClip>(sql, new { after, limit })).ToList();
    }

    /// <summary>
    /// Writes what was probed, only while the clip is still on that version (a trim since has its own worker report)
    /// and leaving values already set alone. Returns whether the row changed.
    /// </summary>
    public async Task<bool> SetMetadata(Guid clipId, int videoVersion, ClipVideoMetadata metadata)
    {
        const string sql = """
            UPDATE clip
            SET video_width = COALESCE(video_width, @width),
                video_height = COALESCE(video_height, @height),
                video_fps = COALESCE(video_fps, @fps)
            WHERE id = @clipId
              AND video_version = @videoVersion
              AND (video_width IS NULL OR video_fps IS NULL)
            """;
        return await connection.ExecuteAsync(sql, new
        {
            clipId, videoVersion, width = metadata.Width, height = metadata.Height, fps = metadata.Fps
        }) > 0;
    }
}

/// <summary>One batch of the metadata backfill: probe each clip's current AV1 file over the media domain and save it.</summary>
public sealed class ClipMetadataBackfill(
    ClipMetadataBackfillStatements statements,
    IClipMetadataProbe probe,
    R2Options r2,
    ILogger<ClipMetadataBackfill> logger)
{
    /// <summary>
    /// Probes up to <paramref name="batchSize"/> clips after <paramref name="after"/>. Returns the last clip looked at,
    /// for the next batch, and how many were updated; a null cursor means none were left.
    /// </summary>
    public async Task<(Guid? Cursor, int Updated)> RunBatchAsync(Guid? after, int batchSize, CancellationToken cancellationToken)
    {
        List<ClipMetadataBackfillStatements.MissingClip> clips = await statements.NextMissing(after, Math.Max(1, batchSize));
        int updated = 0;
        foreach (ClipMetadataBackfillStatements.MissingClip clip in clips)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Uri video = new($"{r2.MediaBaseUrl.TrimEnd('/')}/{R2ObjectKeys.Output(clip.Id, clip.VideoVersion, R2ObjectKeys.Av1)}");
            try
            {
                if (await probe.ProbeAsync(video, cancellationToken) is { } metadata &&
                    await statements.SetMetadata(clip.Id, clip.VideoVersion, metadata))
                {
                    updated++;
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(error, "Could not read the size and frame rate of clip {ClipId} v{Version}",
                    clip.Id, clip.VideoVersion);
            }
        }

        return (clips.Count == 0 ? null : clips[^1].Id, updated);
    }
}

/// <summary>
/// Fills <c>video_width</c> and <c>video_fps</c> (V73) for clips encoded before workers reported them, while
/// <see cref="TranscodingOptions.MetadataBackfill"/> is on: one pass through every ready clip missing either, a batch of
/// <see cref="TranscodingOptions.MetadataBackfillBatchSize"/> every <see cref="TranscodingOptions.MetadataBackfillInterval"/>,
/// probing over the media domain (CloudFront), never the bucket. It stops once a pass has met every such clip; a clip
/// whose probe failed waits for the next start. Never in <c>OpenApi</c>.
/// </summary>
public sealed class ClipMetadataBackfillService(
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<TranscodingOptions> options,
    ILogger<ClipMetadataBackfillService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // A minute after startup, as for the AAC backfill.
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        Guid? cursor = null;
        int total = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            TranscodingOptions current = options.CurrentValue;
            if (current.MetadataBackfill)
            {
                try
                {
                    await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                    if (scope.ServiceProvider.GetService<ClipMetadataBackfill>() is not { } backfill)
                    {
                        logger.LogWarning("The metadata backfill needs the media store (Storage:*); stopping");
                        return;
                    }

                    (Guid? next, int updated) = await backfill.RunBatchAsync(cursor,
                        current.MetadataBackfillBatchSize, stoppingToken);
                    total += updated;
                    if (next is null)
                    {
                        logger.LogInformation("The metadata backfill is done: {Count} clips updated", total);
                        return;
                    }

                    cursor = next;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception error)
                {
                    logger.LogError(error, "The metadata backfill failed");
                }
            }

            TimeSpan interval = current.MetadataBackfillInterval > TimeSpan.Zero
                ? current.MetadataBackfillInterval
                : TimeSpan.FromSeconds(10);
            await Task.Delay(interval, stoppingToken);
        }
    }
}

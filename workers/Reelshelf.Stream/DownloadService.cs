namespace Reelshelf.Stream;

/// <summary>
/// The whole clip version as a faststart H.264 MP4, kept in its cache folder once made: joined from the cached segments
/// without re-encoding when every one is there, else encoded from the source in one go under
/// <see cref="StreamSettings.MaxConcurrentEncodes"/>.
/// </summary>
public sealed class DownloadService(
    SourceProbes probes,
    StreamCache cache,
    EncodeRegistry encodes,
    Ffmpeg ffmpeg,
    StreamSettings settings,
    StreamMetrics metrics,
    ILogger<DownloadService> logger)
{
    /// <summary>How long a download request waits for another instance's encode of the same file.</summary>
    public static readonly TimeSpan ElsewhereTimeout = TimeSpan.FromMinutes(15);

    public async Task<FileOutcome> GetAsync(ClipVersion key, CancellationToken cancellationToken)
    {
        SourceInfo source = await probes.GetAsync(key);
        int count = HlsPlaylist.SegmentCount(source.DurationSeconds, settings.SegmentDurationSeconds);
        cache.Touch(key);
        string path = cache.DownloadPath(key);
        if (File.Exists(path))
        {
            metrics.CacheHit("download");
            return FileOutcome.At(path);
        }

        metrics.CacheMiss("download");
        bool remux = Enumerable.Range(0, count).All(index => File.Exists(cache.SegmentPath(key, index)));
        ChunkKey downloadKey = new(key, ChunkKey.Download);
        DateTime deadline = DateTime.UtcNow + ElsewhereTimeout;
        while (!File.Exists(path))
        {
            Task? running = encodes.Active(downloadKey);
            if (running is null)
            {
                StartResult started = await encodes.TryStartAsync(downloadKey, remux ? "remux" : "download",
                    token => remux ? RemuxAsync(key, count, token) : EncodeAsync(key, source, token),
                    needsSlot: !remux);
                if (started.Status == StartStatus.Busy)
                {
                    return new FileOutcome(OutcomeStatus.Busy);
                }

                running = started.Task;
            }

            if (running is not null)
            {
                try
                {
                    await running.WaitAsync(cancellationToken);
                }
                catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning(error, "The download of {Clip} failed", key);
                    return new FileOutcome(OutcomeStatus.Failed);
                }

                return File.Exists(path) ? FileOutcome.At(path) : new FileOutcome(OutcomeStatus.Failed);
            }

            await Task.Delay(SegmentService.PollInterval * 5, cancellationToken);
            if (DateTime.UtcNow > deadline)
            {
                return new FileOutcome(OutcomeStatus.TimedOut);
            }
        }

        return FileOutcome.At(path);
    }

    private async Task RemuxAsync(ClipVersion key, int count, CancellationToken cancellationToken)
    {
        string temp = cache.NewTempFolder($"{key.ClipId:N}-v{key.Version}-remux");
        try
        {
            string[] segments = Enumerable.Range(0, count).Select(HlsPlaylist.SegmentName).ToArray();
            string output = Path.Combine(temp, StreamCache.DownloadFile);
            await ffmpeg.RunAsync(EncodeArguments.Remux(segments, output), cancellationToken, cache.VersionFolder(key));
            cache.MoveIn(output, cache.DownloadPath(key));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    private async Task EncodeAsync(ClipVersion key, SourceInfo source, CancellationToken cancellationToken)
    {
        string temp = cache.NewTempFolder($"{key.ClipId:N}-v{key.Version}-download");
        try
        {
            string output = Path.Combine(temp, StreamCache.DownloadFile);
            await ffmpeg.RunAsync(EncodeArguments.Mp4(settings.MediaUrl(key.ClipId, key.Version), output, source,
                settings.SegmentDurationSeconds), cancellationToken);
            cache.MoveIn(output, cache.DownloadPath(key));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}

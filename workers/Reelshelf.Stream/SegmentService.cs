namespace Reelshelf.Stream;

public enum OutcomeStatus
{
    Ready,
    NotFound,

    /// <summary>Every encode slot is taken; try again shortly (503 with <c>Retry-After</c>).</summary>
    Busy,

    /// <summary>The file didn't appear in time; try again (503 with <c>Retry-After</c>).</summary>
    TimedOut,

    /// <summary>The encode failed or didn't make the file (502).</summary>
    Failed
}

public readonly record struct FileOutcome(OutcomeStatus Status, string? Path = null)
{
    public static FileOutcome At(string path) => new(OutcomeStatus.Ready, path);
}

/// <summary>
/// Answers segment requests: from the cache when the segment is there, else by encoding the 60 s chunk it is in (one
/// encode per chunk, shared by everyone waiting) and answering as soon as that segment is written, typically a second or
/// two after the chunk starts. A request well into a chunk (<see cref="StreamSettings.PrewarmPercent"/>) starts the next
/// chunk in the background, so continuous playback never waits.
/// </summary>
public sealed class SegmentService(
    SourceProbes probes,
    StreamCache cache,
    EncodeRegistry encodes,
    Ffmpeg ffmpeg,
    StreamSettings settings,
    StreamMetrics metrics,
    TimeProvider timeProvider,
    ILogger<SegmentService> logger)
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    public async Task<FileOutcome> GetAsync(ClipVersion key, int index, CancellationToken cancellationToken)
    {
        SourceInfo source = await probes.GetAsync(key);
        int count = HlsPlaylist.SegmentCount(source.DurationSeconds, settings.SegmentDurationSeconds);
        if (index < 0 || index >= count)
        {
            return new FileOutcome(OutcomeStatus.NotFound);
        }

        cache.Touch(key);
        string path = cache.SegmentPath(key, index);
        bool hit = File.Exists(path);
        if (hit)
        {
            metrics.CacheHit("segment");
        }
        else
        {
            metrics.CacheMiss("segment");
        }

        await PrewarmAsync(key, source, index, count);
        if (hit)
        {
            return FileOutcome.At(path);
        }

        int chunk = index / settings.SegmentsPerChunk;
        ChunkKey chunkKey = new(key, chunk);
        DateTimeOffset deadline = timeProvider.GetUtcNow() + settings.SegmentWaitTimeout;
        while (true)
        {
            if (File.Exists(path))
            {
                return FileOutcome.At(path);
            }

            Task? running = encodes.Active(chunkKey);
            if (running is null)
            {
                StartResult started = await encodes.TryStartAsync(chunkKey, "chunk",
                    token => EncodeChunkAsync(key, source, chunk, count, token));
                if (started.Status == StartStatus.Busy)
                {
                    return new FileOutcome(OutcomeStatus.Busy);
                }

                running = started.Task;
            }

            if (running is not null)
            {
                await Task.WhenAny(running, Task.Delay(PollInterval, cancellationToken));
                cancellationToken.ThrowIfCancellationRequested();
                if (running.IsCompleted && !File.Exists(path))
                {
                    logger.LogWarning("Encode of {Chunk} finished without segment {Index}", chunkKey, index);
                    return new FileOutcome(OutcomeStatus.Failed);
                }
            }
            else
            {
                // Another instance is encoding it into the shared cache.
                await Task.Delay(PollInterval, cancellationToken);
            }

            if (timeProvider.GetUtcNow() > deadline && !File.Exists(path))
            {
                return new FileOutcome(OutcomeStatus.TimedOut);
            }
        }
    }

    /// <summary>The chunk after <paramref name="index"/>'s, once the request is far enough into its own; best effort.</summary>
    internal async Task PrewarmAsync(ClipVersion key, SourceInfo source, int index, int count)
    {
        int perChunk = settings.SegmentsPerChunk;
        int next = index / perChunk + 1;
        if ((index % perChunk) * 100 < perChunk * settings.PrewarmPercent || next * perChunk >= count)
        {
            return;
        }

        ChunkKey nextKey = new(key, next);
        if (File.Exists(cache.SegmentPath(key, next * perChunk)) || encodes.Active(nextKey) is not null)
        {
            return;
        }

        try
        {
            StartResult started = await encodes.TryStartAsync(nextKey, "prewarm",
                token => EncodeChunkAsync(key, source, next, count, token), countWait: false);
            if (started.Task is { } task)
            {
                // Observed here so a failed pre-warm is logged (by the registry) rather than unobserved.
                _ = task.ContinueWith(static finished => _ = finished.Exception, TaskScheduler.Default);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(error, "Could not pre-warm {Chunk}", nextKey);
        }
    }

    /// <summary>
    /// Encodes one chunk into a temp folder and moves each segment into the version folder as soon as ffmpeg finishes
    /// it, so waiting requests can be answered while the rest of the chunk is still being made.
    /// </summary>
    internal async Task EncodeChunkAsync(ClipVersion key, SourceInfo source, int chunk, int count,
        CancellationToken cancellationToken)
    {
        int perChunk = settings.SegmentsPerChunk;
        int first = chunk * perChunk;
        int end = Math.Min(first + perChunk, count);
        double start = (double)chunk * settings.ChunkDurationSeconds;
        double? length = end < count ? settings.ChunkDurationSeconds : null;
        string temp = cache.NewTempFolder($"{key.ClipId:N}-v{key.Version}-c{chunk}");
        try
        {
            Task encode = ffmpeg.RunAsync(EncodeArguments.Chunk(settings.MediaUrl(key.ClipId, key.Version), temp,
                source, start, length, first, settings.SegmentDurationSeconds), cancellationToken);
            while (!encode.IsCompleted)
            {
                MoveFinishedSegments(key, temp, first, end, cancellationToken);
                await Task.WhenAny(encode, Task.Delay(PollInterval, CancellationToken.None));
            }

            await encode;
            MoveFinishedSegments(key, temp, first, end, cancellationToken);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private void MoveFinishedSegments(ClipVersion key, string temp, int first, int end, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        // temp_file names a segment *.ts.tmp until it is complete.
        foreach (string file in Directory.EnumerateFiles(temp, "seg_*.ts"))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (!int.TryParse(name.AsSpan(4), out int index))
            {
                continue;
            }

            if (index >= first && index < end)
            {
                cache.MoveIn(file, cache.SegmentPath(key, index));
            }
            else
            {
                // A sliver past the chunk's end (a frame or two); the next chunk makes that segment.
                File.Delete(file);
            }
        }
    }

    private void TryDelete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Could not delete {Folder}; the sweep will", folder);
        }
    }
}

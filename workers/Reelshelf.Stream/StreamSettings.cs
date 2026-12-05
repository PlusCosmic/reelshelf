using System.Globalization;

namespace Reelshelf.Stream;

/// <summary>The stream service's settings, under <c>Stream:*</c>.</summary>
public sealed class StreamSettings
{
    public const string SectionName = "Stream";
    public const int MinSecretLength = 32;

    /// <summary>
    /// The media domain the clips are read from (CloudFront, e.g. <c>https://media.reelshelf.app</c>), as
    /// <c>clips/{clipId}/v{n}/av1.mp4</c>. Never the bucket itself: reads from the CDN's origin are free, the bucket's
    /// internet egress is not.
    /// </summary>
    public string MediaBaseUrl { get; set; } = "";

    /// <summary>The HMAC-SHA256 key shared with the API, which signs every URL the service answers.</summary>
    public string SigningKey { get; set; } = "";

    /// <summary>The bearer secret for <c>DELETE /internal/clips/{clipId}</c>; <c>Worker:Secret</c> when unset.</summary>
    public string? InternalSecret { get; set; }

    /// <summary>Where finished segments and downloads are kept, a folder per clip version.</summary>
    public string CacheDirectory { get; set; } = "/cache";

    /// <summary>The most the cache keeps; the sweep deletes the least recently played versions past it.</summary>
    public long CacheMaxBytes { get; set; } = 50L * 1024 * 1024 * 1024;

    /// <summary>How long a version stays cached after it was last played.</summary>
    public TimeSpan CacheTtl { get; set; } = TimeSpan.FromDays(7);

    /// <summary>How often the cache is swept.</summary>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Encodes at once on this instance; a request beyond it gets 503 with <c>Retry-After</c>.</summary>
    public int MaxConcurrentEncodes { get; set; } = 2;

    /// <summary>The HLS segment length, also the keyframe interval.</summary>
    public int SegmentDurationSeconds { get; set; } = 2;

    /// <summary>How much of a clip one encode makes; a whole number of segments.</summary>
    public int ChunkDurationSeconds { get; set; } = 60;

    /// <summary>How long a request for a segment not written yet waits for it.</summary>
    public TimeSpan SegmentWaitTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How far into a chunk (percent) a request pre-warms the next chunk.</summary>
    public int PrewarmPercent { get; set; } = 70;

    /// <summary>
    /// Redis for the per-chunk encode lock (StackExchange.Redis's format), shared by every instance; without it the
    /// lock is this process's alone. Falls back to the top-level <c>RedisConnectionString</c>.
    /// </summary>
    public string? RedisConnectionString { get; set; }

    /// <summary>The environment in the Redis key prefix (<c>reelshelf:&lt;environment&gt;:stream:v1:</c>); the host's when unset.</summary>
    public string? Environment { get; set; }

    public string FfmpegPath { get; set; } = "ffmpeg";

    public string FfprobePath { get; set; } = "ffprobe";

    public StreamMetricsSettings Metrics { get; set; } = new();

    public int SegmentsPerChunk => Math.Max(1, ChunkDurationSeconds / Math.Max(1, SegmentDurationSeconds));

    public int EffectiveMaxConcurrentEncodes => Math.Max(1, MaxConcurrentEncodes);

    public string MediaUrl(Guid clipId, int version) =>
        string.Create(CultureInfo.InvariantCulture, $"{MediaBaseUrl.TrimEnd('/')}/clips/{clipId:D}/v{version}/av1.mp4");

    public IReadOnlyList<string> Problems()
    {
        List<string> problems = [];
        if (!Uri.TryCreate(MediaBaseUrl, UriKind.Absolute, out Uri? media) || media.Scheme is not ("http" or "https"))
        {
            problems.Add("Stream:MediaBaseUrl must be an absolute http(s) URL (the media domain, not the bucket)");
        }

        if (SigningKey.Length < MinSecretLength)
        {
            problems.Add($"Stream:SigningKey must be at least {MinSecretLength} characters");
        }

        if ((InternalSecret ?? "").Length < MinSecretLength)
        {
            problems.Add($"Stream:InternalSecret (or Worker:Secret) must be at least {MinSecretLength} characters");
        }

        if (string.IsNullOrWhiteSpace(CacheDirectory))
        {
            problems.Add("Stream:CacheDirectory is required");
        }

        if (SegmentDurationSeconds < 1 || ChunkDurationSeconds < SegmentDurationSeconds ||
            ChunkDurationSeconds % SegmentDurationSeconds != 0)
        {
            problems.Add("Stream:ChunkDurationSeconds must be a whole number of Stream:SegmentDurationSeconds (at least 1)");
        }

        if (CacheMaxBytes <= 0 || CacheTtl <= TimeSpan.Zero)
        {
            problems.Add("Stream:CacheMaxBytes and Stream:CacheTtl must be positive");
        }

        return problems;
    }
}

public sealed class StreamMetricsSettings
{
    /// <summary><c>none</c> (the default) or <c>otlp</c>.</summary>
    public string Exporter { get; set; } = "none";

    /// <summary>The collector's URL; empty falls back to <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>.</summary>
    public string Endpoint { get; set; } = "";

    /// <summary><c>grpc</c> or <c>http/protobuf</c>; empty falls back to <c>OTEL_EXPORTER_OTLP_PROTOCOL</c>.</summary>
    public string Protocol { get; set; } = "";

    /// <summary><c>name=value</c> pairs, comma-separated; empty falls back to <c>OTEL_EXPORTER_OTLP_HEADERS</c>.</summary>
    public string Headers { get; set; } = "";

    public TimeSpan ExportInterval { get; set; } = TimeSpan.FromSeconds(60);
}

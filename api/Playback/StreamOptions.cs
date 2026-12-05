namespace Reelshelf.Playback;

/// <summary>
/// The on-demand H.264 stream service (<c>workers/Reelshelf.Stream</c>), which plays clips on devices that can't decode
/// AV1. All optional: without <see cref="BaseUrl"/> and <see cref="SigningKey"/> clips hand out the AV1 file alone, and
/// without <see cref="InternalUrl"/> and <see cref="InternalSecret"/> deleting a clip doesn't purge the service's cache
/// (its TTL and the signatures' lifetime bound what stays).
/// </summary>
public sealed class StreamOptions
{
    public const string SectionName = "Stream";

    /// <summary>The shortest signing key and internal secret accepted, as for the worker secret.</summary>
    public const int MinSecretLength = 32;

    /// <summary>The service's public origin, e.g. <c>https://stream.reelshelf.app</c>.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>The HMAC-SHA256 key the API signs playlist and download URLs with, shared with the service.</summary>
    public string? SigningKey { get; set; }

    /// <summary>Where the API reaches the service for <c>DELETE /internal/clips/{clipId}</c>, e.g. <c>http://reelshelf-stream:8080</c>.</summary>
    public string? InternalUrl { get; set; }

    /// <summary>The bearer secret for the service's internal endpoints.</summary>
    public string? InternalSecret { get; set; }

    public bool IsPlaybackConfigured => !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(SigningKey);

    public bool IsPurgeConfigured => !string.IsNullOrWhiteSpace(InternalUrl) && !string.IsNullOrWhiteSpace(InternalSecret);

    /// <summary>What is wrong with the settings, for startup; empty when they are usable (or simply unset).</summary>
    public IReadOnlyList<string> Problems()
    {
        List<string> problems = [];
        if (!string.IsNullOrWhiteSpace(BaseUrl) && !IsHttpUrl(BaseUrl))
        {
            problems.Add("Stream:BaseUrl must be an absolute http(s) URL");
        }

        if (!string.IsNullOrWhiteSpace(InternalUrl) && !IsHttpUrl(InternalUrl))
        {
            problems.Add("Stream:InternalUrl must be an absolute http(s) URL");
        }

        if (!string.IsNullOrEmpty(SigningKey) && SigningKey.Length < MinSecretLength)
        {
            problems.Add($"Stream:SigningKey must be at least {MinSecretLength} characters");
        }

        if (!string.IsNullOrEmpty(InternalSecret) && InternalSecret.Length < MinSecretLength)
        {
            problems.Add($"Stream:InternalSecret must be at least {MinSecretLength} characters");
        }

        return problems;
    }

    private static bool IsHttpUrl(string value) =>
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https";
}

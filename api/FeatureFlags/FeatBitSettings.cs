using FeatBit.Sdk.Server.Options;

namespace Reelshelf.FeatureFlags;

/// <summary>
/// Self-hosted FeatBit's settings (<c>FeatBit:*</c>). Null without an environment secret; a secret without usable
/// addresses fails startup. <see cref="SnapshotPath"/> is where the last flags synced are kept for a start while FeatBit
/// is down; without it nothing is saved.
/// </summary>
public sealed record FeatBitSettings(
    string EnvSecret,
    Uri StreamingUri,
    Uri EventUri,
    TimeSpan StartWaitTime,
    string? SnapshotPath)
{
    public const string SectionName = "FeatBit";

    /// <summary>How long startup waits for the first sync before carrying on and connecting in the background.</summary>
    public static readonly TimeSpan DefaultStartWaitTime = TimeSpan.FromSeconds(5);

    /// <summary>Catches a bare number, which .NET reads as days, before it holds startup up for that long.</summary>
    public static readonly TimeSpan MaxStartWaitTime = TimeSpan.FromMinutes(1);

    /// <summary>The SDK's own connect timeout, which may not be longer than the start wait.</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);

    public static FeatBitSettings? FromConfiguration(IConfigurationSection section)
    {
        string? secret = Optional(section, "EnvSecret");
        if (secret is null)
        {
            return null;
        }

        TimeSpan startWaitTime = section.GetValue<TimeSpan?>("StartWaitTime") ?? DefaultStartWaitTime;
        if (startWaitTime <= TimeSpan.Zero || startWaitTime > MaxStartWaitTime)
        {
            throw new InvalidOperationException(
                $"FeatBit:StartWaitTime must be positive and at most {MaxStartWaitTime}, such as 00:00:05.");
        }

        return new FeatBitSettings(
            secret,
            RequireUri(section, "StreamingUri", "ws", "wss"),
            RequireUri(section, "EventUri", "http", "https"),
            startWaitTime,
            Optional(section, "SnapshotPath"));
    }

    /// <summary>Where the evaluation server answers with every flag and segment, in the SDK's bootstrap format.</summary>
    public Uri LatestAllUri => new($"{EventUri.AbsoluteUri.TrimEnd('/')}/api/public/sdk/server/latest-all");

    /// <summary>
    /// Events stay off, so FeatBit never stores accounts or what they were shown. The SDK's reconnect delays grow to 55
    /// seconds; these stop at 5, so flags are current again soon after FeatBit is back.
    /// </summary>
    public FbOptions ToOptions()
    {
        return new FbOptionsBuilder(EnvSecret)
            .Streaming(StreamingUri)
            .Event(EventUri)
            .ConnectTimeout(StartWaitTime < ConnectTimeout ? StartWaitTime : ConnectTimeout)
            .StartWaitTime(StartWaitTime)
            .ReconnectRetryDelays(
                [TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)])
            .DisableEvents(true)
            .Build();
    }

    private static string? Optional(IConfigurationSection section, string key)
    {
        string? value = section[key];
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static Uri RequireUri(IConfigurationSection section, string key, params string[] schemes)
    {
        string? value = Optional(section, key);
        if (value is null)
        {
            throw new InvalidOperationException($"FeatBit:EnvSecret is set without FeatBit:{key}.");
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || !schemes.Contains(uri.Scheme))
        {
            throw new InvalidOperationException(
                $"FeatBit:{key} must be an absolute {string.Join(" or ", schemes)} address.");
        }

        return uri;
    }
}

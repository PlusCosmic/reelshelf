using System.Diagnostics.Metrics;

namespace Reelshelf.Playback;

/// <summary>
/// A player fell back from the AV1 file to the stream service. Every field is one of a few fixed values, so the
/// counter's labels stay few.
/// </summary>
/// <param name="Platform">One of <see cref="PlaybackFallbackValues.Platforms"/>.</param>
/// <param name="DeviceFamily">One of <see cref="PlaybackFallbackValues.DeviceFamilies"/>.</param>
/// <param name="FpsBucket">One of <see cref="PlaybackFallbackValues.FpsBuckets"/>.</param>
/// <param name="Reason">One of <see cref="PlaybackFallbackValues.Reasons"/>.</param>
public sealed record PlaybackFallbackRequest(string? Platform, string? DeviceFamily, string? FpsBucket, string? Reason);

/// <summary>The values <see cref="PlaybackFallbackRequest"/> accepts, each a closed list.</summary>
public static class PlaybackFallbackValues
{
    public static readonly IReadOnlySet<string> Platforms = new HashSet<string>(StringComparer.Ordinal)
    {
        "web", "ios", "android"
    };

    /// <summary>
    /// Coarse buckets: iPhones before the 15 Pro and Macs before M3 have no AV1 hardware; <c>android_sw</c> is an
    /// Android phone whose software decoder can't keep up.
    /// </summary>
    public static readonly IReadOnlySet<string> DeviceFamilies = new HashSet<string>(StringComparer.Ordinal)
    {
        "iphone_pre_15pro", "ipad", "mac_pre_m3", "android_sw", "desktop_other", "mobile_other", "other"
    };

    public static readonly IReadOnlySet<string> FpsBuckets = new HashSet<string>(StringComparer.Ordinal)
    {
        "<=30", ">30", "unknown"
    };

    public static readonly IReadOnlySet<string> Reasons = new HashSet<string>(StringComparer.Ordinal)
    {
        "no_decoder", "decoder_too_slow", "fell_behind"
    };

    /// <summary>The fields that aren't one of their allowed values, by their JSON names; empty when all are.</summary>
    public static Dictionary<string, string[]> Problems(PlaybackFallbackRequest request)
    {
        Dictionary<string, string[]> problems = [];
        Check(problems, "platform", request.Platform, Platforms);
        Check(problems, "device_family", request.DeviceFamily, DeviceFamilies);
        Check(problems, "fps_bucket", request.FpsBucket, FpsBuckets);
        Check(problems, "reason", request.Reason, Reasons);
        return problems;
    }

    private static void Check(Dictionary<string, string[]> problems, string name, string? value, IReadOnlySet<string> allowed)
    {
        if (value is null || !allowed.Contains(value))
        {
            problems[name] = [$"Must be one of: {string.Join(", ", allowed)}"];
        }
    }
}

/// <summary>
/// The <see cref="MeterName"/> meter: <c>reelshelf.playback.fallback</c>, counting plays that fell back to the stream
/// service, tagged with the request's validated fields. Exported with the queue gauges when
/// <c>QueueMetrics:Exporter=otlp</c>.
/// </summary>
public sealed class PlaybackMetrics
{
    public const string MeterName = "Reelshelf.Playback";
    public const string FallbackInstrument = "reelshelf.playback.fallback";

    private readonly Counter<long> _fallbacks;

    public PlaybackMetrics(IMeterFactory meterFactory)
    {
        Meter meter = meterFactory.Create(MeterName);
        _fallbacks = meter.CreateCounter<long>(FallbackInstrument, "{play}",
            "Plays that fell back from the AV1 file to the H.264 stream service.");
    }

    public void RecordFallback(PlaybackFallbackRequest request) =>
        _fallbacks.Add(1,
            new KeyValuePair<string, object?>("platform", request.Platform),
            new KeyValuePair<string, object?>("device_family", request.DeviceFamily),
            new KeyValuePair<string, object?>("fps_bucket", request.FpsBucket),
            new KeyValuePair<string, object?>("reason", request.Reason));
}

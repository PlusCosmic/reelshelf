using System.Collections.Concurrent;

namespace Reelshelf.Stream;

/// <summary>
/// Each clip version's source as ffprobe sees it over the media domain, probed once and kept in memory and in the
/// version's cache folder (<c>probe.json</c>), so a playlist is answered at once after the first.
/// </summary>
public sealed class SourceProbes(Ffmpeg ffmpeg, StreamCache cache, StreamSettings settings)
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<ClipVersion, Lazy<Task<SourceInfo>>> _probes = new();

    public async Task<SourceInfo> GetAsync(ClipVersion key)
    {
        Lazy<Task<SourceInfo>> probe = _probes.GetOrAdd(key, version => new Lazy<Task<SourceInfo>>(() => ProbeAsync(version)));
        try
        {
            return await probe.Value;
        }
        catch
        {
            // Not kept, so the next request tries again.
            _probes.TryRemove(new KeyValuePair<ClipVersion, Lazy<Task<SourceInfo>>>(key, probe));
            throw;
        }
    }

    public void Forget(Guid clipId)
    {
        foreach (ClipVersion key in _probes.Keys.Where(key => key.ClipId == clipId))
        {
            _probes.TryRemove(key, out _);
        }
    }

    private async Task<SourceInfo> ProbeAsync(ClipVersion key)
    {
        if (cache.ReadProbe(key) is { } cached)
        {
            return cached;
        }

        using CancellationTokenSource timeout = new(Timeout);
        SourceInfo info = SourceInfo.Parse(
            await ffmpeg.ProbeJsonAsync(settings.MediaUrl(key.ClipId, key.Version), timeout.Token));
        cache.WriteProbe(key, info);
        return info;
    }
}

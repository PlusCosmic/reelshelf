using System.Diagnostics.Metrics;

namespace Reelshelf.Stream;

/// <summary>
/// The <see cref="MeterName"/> meter, exported over OTLP like the API's: encodes running, encodes refused because the
/// semaphore was full, cache hits and misses, and the bytes cached at the last sweep.
/// </summary>
public sealed class StreamMetrics
{
    public const string MeterName = "Reelshelf.Stream";

    private readonly Counter<long> _semaphoreWaits;
    private readonly Counter<long> _cacheHits;
    private readonly Counter<long> _cacheMisses;
    private readonly Counter<long> _encodes;
    private long _activeEncodes;
    private long _cachedBytes = -1;

    public StreamMetrics(IMeterFactory meterFactory)
    {
        Meter meter = meterFactory.Create(MeterName);
        meter.CreateObservableGauge("reelshelf.stream.encodes_active", () => Interlocked.Read(ref _activeEncodes),
            "{encode}", "Encodes running on this instance.");
        _semaphoreWaits = meter.CreateCounter<long>("reelshelf.stream.semaphore_waits", "{request}",
            "Requests that needed an encode while every encode slot was taken (answered 503 with Retry-After).");
        _cacheHits = meter.CreateCounter<long>("reelshelf.stream.cache_hits", "{request}",
            "Segment and download requests answered from the cache.");
        _cacheMisses = meter.CreateCounter<long>("reelshelf.stream.cache_misses", "{request}",
            "Segment and download requests that needed an encode.");
        _encodes = meter.CreateCounter<long>("reelshelf.stream.encodes_started", "{encode}",
            "Encodes started, by kind (chunk, prewarm, download, remux).");
        meter.CreateObservableGauge("reelshelf.stream.cache_bytes", ObserveCachedBytes, "By",
            "Bytes in the cache at the last sweep.");
    }

    public long ActiveEncodes => Interlocked.Read(ref _activeEncodes);

    public void EncodeStarted(string kind)
    {
        Interlocked.Increment(ref _activeEncodes);
        _encodes.Add(1, new KeyValuePair<string, object?>("kind", kind));
    }

    public void EncodeFinished() => Interlocked.Decrement(ref _activeEncodes);

    public void SemaphoreWait() => _semaphoreWaits.Add(1);

    public void CacheHit(string kind) => _cacheHits.Add(1, new KeyValuePair<string, object?>("kind", kind));

    public void CacheMiss(string kind) => _cacheMisses.Add(1, new KeyValuePair<string, object?>("kind", kind));

    public void SetCachedBytes(long bytes) => Interlocked.Exchange(ref _cachedBytes, bytes);

    private IEnumerable<Measurement<long>> ObserveCachedBytes()
    {
        long bytes = Interlocked.Read(ref _cachedBytes);
        return bytes < 0 ? [] : [new Measurement<long>(bytes)];
    }
}

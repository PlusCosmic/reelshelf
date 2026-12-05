using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using Xunit;

namespace Reelshelf.Stream.Test;

public sealed class CacheAndEncodeTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"reelshelf-stream-sweep-{Guid.NewGuid():N}");
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();

    [Fact]
    public void Sweep_DeletesExpiredVersions_ThenTheLeastRecentlyPlayed_UntilUnderTheCap_SkippingActiveEncodes()
    {
        StreamSettings settings = Settings(cacheMaxBytes: 2_500);
        ManualTimeProvider clock = new(Now);
        StreamCache cache = new(settings, clock, NullLogger<StreamCache>.Instance);
        EncodeRegistry encodes = Registry(settings);
        ClipVersion expired = Version(cache, clock, Now.AddDays(-8), 1_000);
        ClipVersion oldest = Version(cache, clock, Now.AddDays(-1), 1_000);
        ClipVersion recent = Version(cache, clock, Now.AddHours(-2), 1_000);
        ClipVersion newest = Version(cache, clock, Now.AddHours(-1), 1_000);
        CacheSweeper sweeper = new(cache, encodes, settings, Metrics(), clock, NullLogger<CacheSweeper>.Instance);

        (int deleted, long left) = sweeper.Sweep();

        Assert.Equal((2, 2_000L), (deleted, left));
        Assert.False(Directory.Exists(cache.VersionFolder(expired)));
        Assert.False(Directory.Exists(cache.VersionFolder(oldest)));
        Assert.True(Directory.Exists(cache.VersionFolder(recent)));
        Assert.True(Directory.Exists(cache.VersionFolder(newest)));
        // An emptied clip folder goes with its last version.
        Assert.False(Directory.Exists(cache.ClipFolder(expired.ClipId)));

        // A week on, everything has expired, except a version being encoded right now.
        TaskCompletionSource hold = new();
        Assert.Equal(StartStatus.Running, encodes.TryStartAsync(new ChunkKey(recent, 0), "test", _ => hold.Task).Result.Status);
        clock.Now = Now.AddDays(8);
        Assert.Equal((1, 1_000L), sweeper.Sweep());
        Assert.True(Directory.Exists(cache.VersionFolder(recent)));
        hold.SetResult();
    }

    [Fact]
    public async Task Registry_SharesOneEncodePerChunk_RefusesBeyondItsSlots_AndCancelsByClip()
    {
        StreamSettings settings = Settings(maxConcurrentEncodes: 1);
        LocalChunkLock locks = new();
        EncodeRegistry encodes = Registry(settings, locks);
        ClipVersion clip = new(Guid.NewGuid(), 1);
        ChunkKey first = new(clip, 0);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        StartResult running = await encodes.TryStartAsync(first, "chunk", async token =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
        });
        await started.Task;

        Assert.Equal(StartStatus.Running, running.Status);
        Assert.Same(running.Task, (await encodes.TryStartAsync(first, "chunk", _ => Task.CompletedTask)).Task);
        Assert.Equal(StartStatus.Busy, (await encodes.TryStartAsync(new ChunkKey(clip, 1), "chunk", _ => Task.CompletedTask)).Status);
        Assert.True(encodes.IsActive(clip));

        await encodes.CancelClipAsync(clip.ClipId, TimeSpan.FromSeconds(5));

        Assert.True(running.Task!.IsCanceled);
        Assert.Null(encodes.Active(first));
        Assert.Equal(1, encodes.FreeSlots);

        // A chunk locked by another instance is left to it, and the slot isn't kept.
        await using IChunkLockHandle elsewhere = (await locks.TryAcquireAsync(new ChunkKey(clip, 2)))!;
        Assert.Equal(StartStatus.RunningElsewhere,
            (await encodes.TryStartAsync(new ChunkKey(clip, 2), "chunk", _ => Task.CompletedTask)).Status);
        Assert.Equal(1, encodes.FreeSlots);
    }

    [Fact]
    public void Settings_RefuseWhatCantWork()
    {
        Assert.Empty(Settings().Problems());
        StreamSettings bad = new()
        {
            MediaBaseUrl = "s3://bucket", SigningKey = "short", InternalSecret = null, ChunkDurationSeconds = 61
        };
        string problems = string.Join("\n", bad.Problems());
        Assert.Contains("Stream:MediaBaseUrl", problems);
        Assert.Contains("Stream:SigningKey", problems);
        Assert.Contains("Stream:InternalSecret", problems);
        Assert.Contains("Stream:ChunkDurationSeconds", problems);
        Assert.Equal("https://media.example/clips/6f1d8a52-3c1b-4c55-9a1f-2a2b3c4d5e6f/v3/av1.mp4",
            Settings().MediaUrl(Guid.Parse("6f1d8a52-3c1b-4c55-9a1f-2a2b3c4d5e6f"), 3));
    }

    [RedisFact]
    public async Task RedisLock_IsHeldByOneInstance_UntilReleased()
    {
        await using ConnectionMultiplexer redis = await ConnectionMultiplexer.ConnectAsync(RedisFactAttribute.ConnectionString!);
        string prefix = $"reelshelf:test-{Guid.NewGuid():N}:stream:v1:";
        RedisChunkLock first = new(redis, prefix, NullLogger<RedisChunkLock>.Instance);
        RedisChunkLock second = new(redis, prefix, NullLogger<RedisChunkLock>.Instance);
        ChunkKey key = new(new ClipVersion(Guid.Parse("6f1d8a52-3c1b-4c55-9a1f-2a2b3c4d5e6f"), 2), 4);
        Assert.Equal($"{prefix}lock:6f1d8a52-3c1b-4c55-9a1f-2a2b3c4d5e6f:v2:c4", first.KeyFor(key));

        IChunkLockHandle? held = await first.TryAcquireAsync(key);
        Assert.NotNull(held);
        Assert.Null(await second.TryAcquireAsync(key));
        TimeSpan? ttl = await redis.GetDatabase().KeyTimeToLiveAsync(first.KeyFor(key));
        Assert.InRange(ttl!.Value, TimeSpan.FromSeconds(1), RedisChunkLock.Ttl);

        await held.DisposeAsync();
        await using IChunkLockHandle? again = await second.TryAcquireAsync(key);
        Assert.NotNull(again);
    }

    public void Dispose()
    {
        _services.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private StreamSettings Settings(long cacheMaxBytes = 1_000_000, int maxConcurrentEncodes = 2) => new()
    {
        MediaBaseUrl = "https://media.example",
        SigningKey = MediaFixture.SigningKey,
        InternalSecret = MediaFixture.InternalSecret,
        CacheDirectory = _root,
        CacheMaxBytes = cacheMaxBytes,
        MaxConcurrentEncodes = maxConcurrentEncodes
    };

    private StreamMetrics Metrics() => new(_services.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>());

    private EncodeRegistry Registry(StreamSettings settings, IChunkLock? locks = null) =>
        new(settings, locks ?? new LocalChunkLock(), Metrics(), new StubLifetime(), NullLogger<EncodeRegistry>.Instance);

    /// <summary>A cached version of <paramref name="bytes"/> bytes, last played at <paramref name="played"/>.</summary>
    private static ClipVersion Version(StreamCache cache, ManualTimeProvider clock, DateTimeOffset played, int bytes)
    {
        ClipVersion key = new(Guid.NewGuid(), 1);
        DateTimeOffset now = clock.Now;
        clock.Now = played;
        cache.Touch(key);
        clock.Now = now;
        File.WriteAllBytes(cache.SegmentPath(key, 0), new byte[bytes]);
        return key;
    }
}

/// <summary>A test that needs Redis; it runs when <c>REELSHELF_TEST_REDIS</c> is set, as it is in CI.</summary>
public sealed class RedisFactAttribute : FactAttribute
{
    public const string ConnectionStringVariable = "REELSHELF_TEST_REDIS";

    public RedisFactAttribute()
    {
        if (ConnectionString is null)
        {
            Skip = $"Set {ConnectionStringVariable} to a Redis connection string to run this test";
        }
    }

    public static string? ConnectionString =>
        Environment.GetEnvironmentVariable(ConnectionStringVariable) is { Length: > 0 } value ? value : null;
}

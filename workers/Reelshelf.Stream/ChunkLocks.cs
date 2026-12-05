using System.Collections.Concurrent;
using System.Globalization;
using StackExchange.Redis;

namespace Reelshelf.Stream;

/// <summary>One chunk of a clip version: <see cref="Index"/> -1 is the whole-clip MP4 download.</summary>
public readonly record struct ChunkKey(ClipVersion Version, int Index)
{
    public const int Download = -1;

    public override string ToString() => Index == Download
        ? $"{Version}/download"
        : string.Create(CultureInfo.InvariantCulture, $"{Version}/c{Index}");
}

/// <summary>A held lock; disposing it releases it.</summary>
public interface IChunkLockHandle : IAsyncDisposable;

/// <summary>
/// The lock that makes one encode per chunk, so viewers asking at once share it, across every instance (a deploy runs
/// two side by side).
/// </summary>
public interface IChunkLock
{
    /// <summary>The lock, or null while someone else holds it.</summary>
    Task<IChunkLockHandle?> TryAcquireAsync(ChunkKey key);
}

/// <summary>
/// <c>SET NX</c> with a TTL under <c>reelshelf:&lt;environment&gt;:stream:v1:lock:{clipId}:v{n}:c{chunk}</c>, renewed
/// while the encode runs, so an instance that dies frees its chunks within <see cref="Ttl"/>. Redis holds only the key.
/// </summary>
public sealed class RedisChunkLock(IConnectionMultiplexer redis, string prefix, ILogger<RedisChunkLock> logger) : IChunkLock
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RenewEvery = TimeSpan.FromSeconds(10);

    private const string RenewScript =
        "if redis.call('get', KEYS[1]) == ARGV[1] then return redis.call('pexpire', KEYS[1], ARGV[2]) else return 0 end";

    private const string ReleaseScript =
        "if redis.call('get', KEYS[1]) == ARGV[1] then return redis.call('del', KEYS[1]) else return 0 end";

    public string KeyFor(ChunkKey key) => string.Create(CultureInfo.InvariantCulture,
        $"{prefix}lock:{key.Version.ClipId:D}:v{key.Version.Version}:{(key.Index == ChunkKey.Download ? "download" : $"c{key.Index}")}");

    public async Task<IChunkLockHandle?> TryAcquireAsync(ChunkKey key)
    {
        string redisKey = KeyFor(key);
        string token = Guid.NewGuid().ToString("N");
        IDatabase database = redis.GetDatabase();
        bool acquired = await database.StringSetAsync(redisKey, token, Ttl, When.NotExists);
        return acquired ? new Handle(database, redisKey, token, logger) : null;
    }

    private sealed class Handle : IChunkLockHandle
    {
        private readonly IDatabase _database;
        private readonly string _key;
        private readonly string _token;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _renewal;

        public Handle(IDatabase database, string key, string token, ILogger logger)
        {
            _database = database;
            _key = key;
            _token = token;
            _renewal = RenewAsync(logger);
        }

        private async Task RenewAsync(ILogger logger)
        {
            using PeriodicTimer timer = new(RenewEvery);
            try
            {
                while (await timer.WaitForNextTickAsync(_stop.Token))
                {
                    try
                    {
                        await _database.ScriptEvaluateAsync(RenewScript, [_key],
                            [_token, (long)Ttl.TotalMilliseconds]);
                    }
                    catch (RedisException error)
                    {
                        logger.LogWarning(error, "Could not renew the encode lock {Key}", _key);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Released.
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _renewal;
            _stop.Dispose();
            try
            {
                await _database.ScriptEvaluateAsync(ReleaseScript, [_key], [_token]);
            }
            catch (RedisException)
            {
                // It expires on its own.
            }
        }
    }
}

/// <summary>The lock within this process alone, for a single instance without Redis (and tests).</summary>
public sealed class LocalChunkLock : IChunkLock
{
    private readonly ConcurrentDictionary<ChunkKey, byte> _held = new();

    public Task<IChunkLockHandle?> TryAcquireAsync(ChunkKey key) =>
        Task.FromResult<IChunkLockHandle?>(_held.TryAdd(key, 0) ? new Handle(this, key) : null);

    private sealed class Handle(LocalChunkLock owner, ChunkKey key) : IChunkLockHandle
    {
        public ValueTask DisposeAsync()
        {
            owner._held.TryRemove(key, out _);
            return ValueTask.CompletedTask;
        }
    }
}

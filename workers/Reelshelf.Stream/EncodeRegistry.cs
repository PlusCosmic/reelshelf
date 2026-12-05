using System.Collections.Concurrent;

namespace Reelshelf.Stream;

public enum StartStatus
{
    /// <summary>This instance is encoding it (just started, or already was).</summary>
    Running,

    /// <summary>Another instance holds its lock; its files will appear in the shared cache.</summary>
    RunningElsewhere,

    /// <summary>Every encode slot is taken.</summary>
    Busy
}

public readonly record struct StartResult(StartStatus Status, Task? Task = null);

/// <summary>
/// The encodes running on this instance: at most one per chunk (and per clip version's download), at most
/// <see cref="StreamSettings.MaxConcurrentEncodes"/> at once, each under its chunk's <see cref="IChunkLock"/>, and each
/// cancellable by clip when the clip is purged. An encode runs on its own, not under the request that started it, so a
/// viewer leaving doesn't waste the work others are waiting for.
/// </summary>
public sealed class EncodeRegistry : IDisposable
{
    private readonly ConcurrentDictionary<ChunkKey, Task> _active = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _clips = new();
    private readonly SemaphoreSlim _slots;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly IChunkLock _locks;
    private readonly StreamMetrics _metrics;
    private readonly CancellationToken _stopping;
    private readonly ILogger<EncodeRegistry> _logger;

    public EncodeRegistry(StreamSettings settings, IChunkLock locks, StreamMetrics metrics,
        IHostApplicationLifetime lifetime, ILogger<EncodeRegistry> logger)
    {
        _slots = new SemaphoreSlim(settings.EffectiveMaxConcurrentEncodes, settings.EffectiveMaxConcurrentEncodes);
        _locks = locks;
        _metrics = metrics;
        _stopping = lifetime.ApplicationStopping;
        _logger = logger;
    }

    public int FreeSlots => _slots.CurrentCount;

    public Task? Active(ChunkKey key) => _active.TryGetValue(key, out Task? task) ? task : null;

    public bool IsActive(ClipVersion version) => _active.Keys.Any(key => key.Version == version);

    /// <summary>
    /// Starts <paramref name="work"/> for <paramref name="key"/> unless this instance or another is already on it, or
    /// (with <paramref name="needsSlot"/>) every slot is taken.
    /// </summary>
    public async Task<StartResult> TryStartAsync(ChunkKey key, string kind, Func<CancellationToken, Task> work,
        bool needsSlot = true, bool countWait = true)
    {
        await _startGate.WaitAsync(_stopping);
        try
        {
            if (_active.TryGetValue(key, out Task? running))
            {
                return new StartResult(StartStatus.Running, running);
            }

            if (needsSlot && !_slots.Wait(0))
            {
                if (countWait)
                {
                    _metrics.SemaphoreWait();
                }

                return new StartResult(StartStatus.Busy);
            }

            IChunkLockHandle? handle;
            try
            {
                handle = await _locks.TryAcquireAsync(key);
            }
            catch
            {
                if (needsSlot)
                {
                    _slots.Release();
                }

                throw;
            }

            if (handle is null)
            {
                if (needsSlot)
                {
                    _slots.Release();
                }

                return new StartResult(StartStatus.RunningElsewhere);
            }

            TaskCompletionSource registered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task task = RunAsync(key, kind, work, handle, needsSlot, registered.Task);
            _active[key] = task;
            registered.SetResult();
            return new StartResult(StartStatus.Running, task);
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <summary>Cancels every encode of the clip and waits (up to <paramref name="wait"/>) for them to stop.</summary>
    public async Task CancelClipAsync(Guid clipId, TimeSpan wait)
    {
        if (_clips.TryRemove(clipId, out CancellationTokenSource? source))
        {
            await source.CancelAsync();
        }

        Task[] running = _active.Where(entry => entry.Key.Version.ClipId == clipId).Select(entry => entry.Value).ToArray();
        try
        {
            await Task.WhenAll(running).WaitAsync(wait);
        }
        catch (Exception)
        {
            // Cancelled encodes end this way (and a failed one was logged); the caller deletes their files next.
        }
    }

    private async Task RunAsync(ChunkKey key, string kind, Func<CancellationToken, Task> work, IChunkLockHandle handle,
        bool holdsSlot, Task registered)
    {
        await registered;
        CancellationToken clipToken = _clips.GetOrAdd(key.Version.ClipId, _ => new CancellationTokenSource()).Token;
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(clipToken, _stopping);
        _metrics.EncodeStarted(kind);
        try
        {
            await work(linked.Token);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            _logger.LogInformation("Encode {Key} was cancelled", key);
            throw;
        }
        catch (Exception error)
        {
            _logger.LogError(error, "Encode {Key} ({Kind}) failed", key, kind);
            throw;
        }
        finally
        {
            _metrics.EncodeFinished();
            _active.TryRemove(key, out _);
            await handle.DisposeAsync();
            if (holdsSlot)
            {
                _slots.Release();
            }
        }
    }

    public void Dispose()
    {
        foreach (CancellationTokenSource source in _clips.Values)
        {
            source.Dispose();
        }

        _slots.Dispose();
        _startGate.Dispose();
    }
}

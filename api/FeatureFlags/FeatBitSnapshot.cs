using System.Text;
using FeatBit.Sdk.Server;
using FeatBit.Sdk.Server.DataSynchronizer;
using FeatBit.Sdk.Server.Model;
using FeatBit.Sdk.Server.Options;

namespace Reelshelf.FeatureFlags;

/// <summary>
/// The last flags synced from FeatBit, kept in <c>FeatBit:SnapshotPath</c>. The SDK can only start from saved flags when
/// it is offline, so they are served by an offline client of their own, read once at startup and used until the online
/// client's first sync.
/// </summary>
public sealed class FeatBitSnapshotStore
{
    private readonly string? _path;
    private readonly ILogger<FeatBitSnapshotStore> _logger;

    public FeatBitSnapshotStore(FeatBitSettings settings, ILogger<FeatBitSnapshotStore> logger)
    {
        _path = settings.SnapshotPath is { } path ? Path.GetFullPath(path) : null;
        _logger = logger;
        Client = Load();
    }

    /// <summary>Serves the flags saved before this start; null when there were none usable.</summary>
    public IFbClient? Client { get; }

    public bool IsEnabled => _path is not null;

    /// <summary>
    /// Replaces the saved flags in one step, so a crash leaves the old file or the new one. False, leaving the file
    /// alone, when <paramref name="json"/> has no flags; throws when it can't be read as flags or can't be written.
    /// </summary>
    public async Task<bool> SaveAsync(string json, CancellationToken cancellationToken)
    {
        // The evaluation server answers an empty environment with an empty body.
        if (_path is null || string.IsNullOrWhiteSpace(json) || Parse(json) is null)
        {
            return false;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        // Its own name each time: the old and new containers of a deploy can save at once.
        string temporary = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (FileStream file = new(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                await file.WriteAsync(Encoding.UTF8.GetBytes(json), cancellationToken);
                // On disk before the rename, or a host that loses power could keep the name and lose the contents.
                file.Flush(flushToDisk: true);
            }

            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }

        return true;
    }

    private IFbClient? Load()
    {
        if (_path is null || !File.Exists(_path))
        {
            return null;
        }

        try
        {
            IFbClient? client = Parse(File.ReadAllText(_path));
            if (client is null)
            {
                _logger.LogWarning("The FeatBit snapshot {Path} has no flags; ignoring it", _path);
            }

            return client;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "The FeatBit snapshot {Path} couldn't be read; ignoring it", _path);
            return null;
        }
    }

    /// <summary>An offline client serving the flags in <paramref name="json"/>, or null when the SDK finds none.</summary>
    private static IFbClient? Parse(string json)
    {
        FbClient client = new(new FbOptionsBuilder().Offline(true).UseJsonBootstrapProvider(json).Build());
        return FeatBitFlags.Keys(client).Count > 0 ? client : null;
    }
}

internal static class FeatBitFlags
{
    private static readonly FbUser Nobody = FbUser.Builder("nobody").Build();

    /// <summary>The keys of the flags the client holds, leaving out archived ones.</summary>
    public static HashSet<string> Keys(IFbClient client) =>
        client.GetAllVariations(Nobody).Select(flag => flag.Key).ToHashSet(StringComparer.Ordinal);
}

/// <summary>
/// After each change FeatBit sends, says which flags the code checks are missing there and saves a snapshot of them all
/// (<see cref="FeatBitSnapshotStore"/>). The SDK doesn't expose what it received, so the snapshot is fetched from the
/// evaluation server.
/// </summary>
public sealed class FeatBitSnapshotSyncService(
    IFbClient online,
    FeatBitSettings settings,
    FeatBitSnapshotStore snapshots,
    IHttpClientFactory httpClients,
    ILogger<FeatBitSnapshotSyncService> logger) : BackgroundService
{
    public const string HttpClientName = "FeatBitSnapshot";

    /// <summary>How long after a failed save to try again, unless a change comes first.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _changed = new(0, 1);
    private string? _missingLogged;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        online.DataChanged += OnDataChanged;
        try
        {
            // The first sync usually finishes before this subscribes, and isn't announced again.
            if (online.Initialized)
            {
                Wake();
            }

            TimeSpan wait = Timeout.InfiniteTimeSpan;
            while (true)
            {
                await _changed.WaitAsync(wait, stoppingToken);
                try
                {
                    LogMissingFlags();
                    await SaveSnapshotAsync(stoppingToken);
                    wait = Timeout.InfiniteTimeSpan;
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(exception, "The FeatBit snapshot couldn't be saved; retrying in {RetryDelay}",
                        RetryDelay);
                    wait = RetryDelay;
                }
            }
        }
        finally
        {
            online.DataChanged -= OnDataChanged;
        }
    }

    private void LogMissingFlags()
    {
        HashSet<string> synced = FeatBitFlags.Keys(online);
        string missing = string.Join(", ", FeatureFlagKeys.All.Where(key => !synced.Contains(key)));
        if (missing == _missingLogged)
        {
            return;
        }

        _missingLogged = missing;
        if (synced.Count == 0)
        {
            logger.LogError("FeatBit's environment has no flags, so every flag is off; check FeatBit:EnvSecret");
        }
        else if (missing.Length > 0)
        {
            logger.LogWarning("FeatBit has no flags for {Keys}, so they are off", missing);
        }
    }

    private async Task SaveSnapshotAsync(CancellationToken cancellationToken)
    {
        if (!snapshots.IsEnabled)
        {
            return;
        }

        using HttpRequestMessage request = new(HttpMethod.Get, settings.LatestAllUri);
        // The bare secret, with no scheme.
        request.Headers.TryAddWithoutValidation("Authorization", settings.EnvSecret);
        using HttpClient http = httpClients.CreateClient(HttpClientName);
        using HttpResponseMessage response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        if (!await snapshots.SaveAsync(await response.Content.ReadAsStringAsync(cancellationToken), cancellationToken))
        {
            logger.LogError("FeatBit answered with no flags; keeping the snapshot already saved");
        }
    }

    private void OnDataChanged(object? sender, DataChangeEventArgs change) => Wake();

    private void Wake()
    {
        try
        {
            _changed.Release();
        }
        catch (SemaphoreFullException)
        {
            // A save is already pending.
        }
    }
}

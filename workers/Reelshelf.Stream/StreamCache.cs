using System.Globalization;
using System.Text.Json;

namespace Reelshelf.Stream;

/// <summary>A clip version's place in the cache.</summary>
public readonly record struct ClipVersion(Guid ClipId, int Version)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{ClipId:D}/v{Version}");
}

/// <summary>One cached version folder, as the sweep sees it.</summary>
public sealed record CachedVersion(ClipVersion Key, string Path, DateTimeOffset LastPlayed, long Bytes);

/// <summary>
/// The disk cache under <see cref="StreamSettings.CacheDirectory"/>: a folder per clip version
/// (<c>{clipId}/v{n}/</c>) holding its finished segments (<c>seg_00000.ts</c>…), its probe (<c>probe.json</c>), a
/// download once made (<c>download.mp4</c>), and a marker touched on every play (<c>.played</c>) that the sweep reads.
/// Encodes write under <c>.tmp/</c> and move each finished file in, so a file in a version folder is always whole.
/// Losing the cache only means the next play encodes again.
/// </summary>
public sealed class StreamCache(StreamSettings settings, TimeProvider timeProvider, ILogger<StreamCache> logger)
{
    public const string TempFolderName = ".tmp";
    private const string PlayedMarker = ".played";
    private const string ProbeFile = "probe.json";
    public const string DownloadFile = "download.mp4";

    public string Root => Path.GetFullPath(settings.CacheDirectory);

    public string TempRoot => Path.Combine(Root, TempFolderName);

    public string ClipFolder(Guid clipId) => Path.Combine(Root, clipId.ToString("D"));

    public string VersionFolder(ClipVersion key) =>
        Path.Combine(ClipFolder(key.ClipId), string.Create(CultureInfo.InvariantCulture, $"v{key.Version}"));

    public string SegmentPath(ClipVersion key, int index) => Path.Combine(VersionFolder(key), HlsPlaylist.SegmentName(index));

    public string DownloadPath(ClipVersion key) => Path.Combine(VersionFolder(key), DownloadFile);

    /// <summary>A new, empty folder under <c>.tmp/</c> for one encode.</summary>
    public string NewTempFolder(string label)
    {
        string path = Path.Combine(TempRoot, $"{label}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Records a play, for the TTL and the least-recently-played order.</summary>
    public void Touch(ClipVersion key)
    {
        string folder = VersionFolder(key);
        Directory.CreateDirectory(folder);
        string marker = Path.Combine(folder, PlayedMarker);
        try
        {
            if (!File.Exists(marker))
            {
                File.WriteAllBytes(marker, []);
            }

            File.SetLastWriteTimeUtc(marker, timeProvider.GetUtcNow().UtcDateTime);
        }
        catch (IOException error)
        {
            logger.LogDebug(error, "Could not touch {Marker}", marker);
        }
    }

    /// <summary>Moves a finished file into the version folder, replacing nothing that is already there.</summary>
    public bool MoveIn(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        try
        {
            File.Move(source, destination, overwrite: false);
            return true;
        }
        catch (IOException) when (File.Exists(destination))
        {
            // Another encode got there first; its copy is as good.
            File.Delete(source);
            return false;
        }
    }

    public SourceInfo? ReadProbe(ClipVersion key)
    {
        string path = Path.Combine(VersionFolder(key), ProbeFile);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<SourceInfo>(File.ReadAllText(path)) : null;
        }
        catch (Exception error) when (error is IOException or JsonException)
        {
            return null;
        }
    }

    public void WriteProbe(ClipVersion key, SourceInfo info)
    {
        string folder = VersionFolder(key);
        Directory.CreateDirectory(folder);
        string temp = Path.Combine(folder, $"{ProbeFile}.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(temp, JsonSerializer.Serialize(info));
        File.Move(temp, Path.Combine(folder, ProbeFile), overwrite: true);
    }

    /// <summary>
    /// Deletes partial encodes left under <c>.tmp/</c> by a process that stopped mid-way: every folder nothing has been
    /// written to for <paramref name="idleFor"/>. Called on startup and by the sweep. Another instance's encode in
    /// progress (a deploy runs two side by side over the same cache) writes every second or so, so it is left alone.
    /// </summary>
    public int DeletePartials(TimeSpan idleFor)
    {
        Directory.CreateDirectory(TempRoot);
        DateTime cutoff = timeProvider.GetUtcNow().UtcDateTime - idleFor;
        int deleted = 0;
        foreach (string folder in Directory.EnumerateDirectories(TempRoot))
        {
            DateTime written = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Select(File.GetLastWriteTimeUtc)
                .Append(Directory.GetLastWriteTimeUtc(folder))
                .Max();
            if (written <= cutoff)
            {
                DeleteFolder(folder);
                deleted++;
            }
        }

        return deleted;
    }

    /// <summary>Deletes every cached version of a clip.</summary>
    public void DeleteClip(Guid clipId) => DeleteFolder(ClipFolder(clipId));

    /// <summary>Every cached version folder, with when it was last played and its size.</summary>
    public List<CachedVersion> List()
    {
        List<CachedVersion> versions = [];
        if (!Directory.Exists(Root))
        {
            return versions;
        }

        foreach (string clipFolder in Directory.EnumerateDirectories(Root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(clipFolder), "D", out Guid clipId))
            {
                continue;
            }

            foreach (string versionFolder in Directory.EnumerateDirectories(clipFolder))
            {
                string name = Path.GetFileName(versionFolder);
                if (!name.StartsWith('v') ||
                    !int.TryParse(name[1..], NumberStyles.None, CultureInfo.InvariantCulture, out int version))
                {
                    continue;
                }

                string marker = Path.Combine(versionFolder, PlayedMarker);
                DateTime played = File.Exists(marker)
                    ? File.GetLastWriteTimeUtc(marker)
                    : Directory.GetLastWriteTimeUtc(versionFolder);
                long bytes = Directory.EnumerateFiles(versionFolder, "*", SearchOption.AllDirectories)
                    .Sum(file => new FileInfo(file).Length);
                versions.Add(new CachedVersion(new ClipVersion(clipId, version), versionFolder,
                    new DateTimeOffset(played, TimeSpan.Zero), bytes));
            }
        }

        return versions;
    }

    public void DeleteVersion(CachedVersion version)
    {
        DeleteFolder(version.Path);
        string clipFolder = Path.GetDirectoryName(version.Path)!;
        try
        {
            if (Directory.Exists(clipFolder) && !Directory.EnumerateFileSystemEntries(clipFolder).Any())
            {
                Directory.Delete(clipFolder);
            }
        }
        catch (IOException)
        {
            // A new version arrived meanwhile.
        }
    }

    private void DeleteFolder(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException && attempt < 3)
            {
                // A file moved in while the folder was being deleted; go again.
                logger.LogDebug(error, "Retrying the delete of {Folder}", path);
            }
        }
    }
}

/// <summary>
/// Keeps the cache within <see cref="StreamSettings.CacheTtl"/> and <see cref="StreamSettings.CacheMaxBytes"/>: folders
/// not played within the TTL go first, then the least recently played until the rest fits. A version being encoded is
/// left alone.
/// </summary>
public sealed class CacheSweeper(
    StreamCache cache,
    EncodeRegistry encodes,
    StreamSettings settings,
    StreamMetrics metrics,
    TimeProvider timeProvider,
    ILogger<CacheSweeper> logger)
{
    /// <summary>A partial encode untouched this long belongs to a process that stopped.</summary>
    public static readonly TimeSpan PartialIdleTimeout = TimeSpan.FromMinutes(2);

    public (int Deleted, long BytesLeft) Sweep()
    {
        cache.DeletePartials(PartialIdleTimeout);
        DateTimeOffset now = timeProvider.GetUtcNow();
        List<CachedVersion> versions = cache.List();
        long total = versions.Sum(version => version.Bytes);
        int deleted = 0;
        foreach (CachedVersion version in versions.Where(version => !encodes.IsActive(version.Key))
                     .OrderBy(version => version.LastPlayed))
        {
            bool expired = now - version.LastPlayed > settings.CacheTtl;
            if (!expired && total <= settings.CacheMaxBytes)
            {
                continue;
            }

            cache.DeleteVersion(version);
            total -= version.Bytes;
            deleted++;
        }

        metrics.SetCachedBytes(total);
        if (deleted > 0)
        {
            logger.LogInformation("Cache sweep deleted {Count} clip versions; {Bytes} bytes remain", deleted, total);
        }

        return (deleted, total);
    }
}

public sealed class CacheSweepService(CacheSweeper sweeper, StreamSettings settings, ILogger<CacheSweepService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                sweeper.Sweep();
            }
            catch (Exception error)
            {
                logger.LogError(error, "The cache sweep failed");
            }

            await Task.Delay(settings.SweepInterval > TimeSpan.Zero ? settings.SweepInterval : TimeSpan.FromMinutes(10),
                stoppingToken);
        }
    }
}

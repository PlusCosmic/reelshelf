using System.Collections.Concurrent;
using System.Globalization;
using FFMpegCore;
using Reelshelf.ApexLegends.LegendDetection;

namespace Reelshelf.LegendEvalCli;

/// <summary>
/// Caches downloaded clip thumbnails and lightweight 1 fps 480p H.264 proxy videos under <c>.eval-cache/</c>
/// so repeated eval iterations spend zero time re-downloading or re-encoding clips.
/// </summary>
public sealed class MediaCache(string cacheDir, HttpClient httpClient)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new();

    public async Task<List<LegendFrame>> GetFramesAsync(DatasetClip clip, CancellationToken cancellationToken)
    {
        if (clip.FrameUrls.Count == 0)
        {
            return [];
        }

        string clipFramesDir = Path.Combine(cacheDir, "frames", clip.ClipId.ToString("D"));
        Directory.CreateDirectory(clipFramesDir);

        LegendFrame?[] frames = await Task.WhenAll(clip.FrameUrls.Select(async (url, index) =>
        {
            string cachedPath = Path.Combine(clipFramesDir, $"{index}.jpg");
            SemaphoreSlim gate = locks.GetOrAdd(cachedPath, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            try
            {
                if (File.Exists(cachedPath))
                {
                    return new LegendFrame(await File.ReadAllBytesAsync(cachedPath, cancellationToken), "image/jpeg");
                }

                using HttpResponseMessage response = await httpClient.GetAsync(url, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    return null;
                }

                byte[] data = await response.Content.ReadAsByteArrayAsync(cancellationToken);
                string temp = $"{cachedPath}.{Guid.NewGuid():N}.tmp";
                await File.WriteAllBytesAsync(temp, data, cancellationToken);
                File.Move(temp, cachedPath, overwrite: true);
                return new LegendFrame(data, response.Content.Headers.ContentType?.MediaType ?? "image/jpeg");
            }
            catch (HttpRequestException)
            {
                return null;
            }
            finally
            {
                gate.Release();
            }
        }));

        return frames.OfType<LegendFrame>().ToList();
    }

    /// <summary>
    /// Builds and caches a lightweight proxy MP4 (480p max height, <paramref name="fps"/> fps H.264 + 32 kbps mono AAC)
    /// small enough to send inline as base64 without touching Google's Files API.
    /// </summary>
    public async Task<LegendFrame> GetProxyVideoAsync(
        DatasetClip clip,
        double fps,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(clip.VideoUrl))
        {
            throw new InvalidOperationException($"Clip {clip.ClipId} has no playable video URL");
        }

        string proxiesDir = Path.Combine(cacheDir, "proxies");
        Directory.CreateDirectory(proxiesDir);
        string fpsTag = fps.ToString("0.##", CultureInfo.InvariantCulture).Replace('.', 'p');
        string cachedPath = Path.Combine(proxiesDir, $"{clip.ClipId:D}_{fpsTag}fps_480p.mp4");

        SemaphoreSlim gate = locks.GetOrAdd(cachedPath, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (File.Exists(cachedPath))
            {
                return new LegendFrame(await File.ReadAllBytesAsync(cachedPath, cancellationToken), "video/mp4");
            }

            string tempPath = Path.Combine(proxiesDir, $"{clip.ClipId:D}_{Guid.NewGuid():N}.tmp.mp4");
            try
            {
                string filter = FormattableString.Invariant($"fps={fps:0.###},scale=-2:'min(480,ih)'");
                await FFMpegArguments
                    .FromUrlInput(new Uri(clip.VideoUrl))
                    .OutputToFile(tempPath, overwrite: true, options => options
                        .WithCustomArgument("-map 0:v:0 -map 0:a?")
                        .WithCustomArgument($"-vf \"{filter}\"")
                        .WithCustomArgument("-c:v libx264 -preset fast -crf 28 -pix_fmt yuv420p -movflags +faststart")
                        .WithCustomArgument("-c:a aac -b:a 32k -ac 1 -ar 16000")
                        .ForceFormat("mp4"))
                    .CancellableThrough(cancellationToken)
                    .ProcessAsynchronously();

                File.Move(tempPath, cachedPath, overwrite: true);
                return new LegendFrame(await File.ReadAllBytesAsync(cachedPath, cancellationToken), "video/mp4");
            }
            catch
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }

                throw;
            }
        }
        finally
        {
            gate.Release();
        }
    }
}

using System.Collections.Concurrent;
using System.Globalization;
using Reelshelf.ApexLegends.LegendDetection;

namespace Reelshelf.LegendEvalCli;

/// <summary>
/// Caches downloaded clip thumbnails and <see cref="LegendVideoProxy"/> videos under <c>.eval-cache/</c>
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
    /// Builds and caches the clip's <see cref="LegendVideoProxy"/> at <paramref name="fps"/>, exactly as the recognizer
    /// builds it in production, so repeated runs skip the download and encode.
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
        string cachedPath = Path.Combine(
            proxiesDir, $"{clip.ClipId:D}_{fpsTag}fps_{LegendVideoProxy.MaxHeight}p_keyframes.mp4");

        SemaphoreSlim gate = locks.GetOrAdd(cachedPath, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (File.Exists(cachedPath))
            {
                return new LegendFrame(await File.ReadAllBytesAsync(cachedPath, cancellationToken), LegendVideoProxy.MediaType);
            }

            string sourcePath = Path.Combine(proxiesDir, $"{clip.ClipId:D}_{Guid.NewGuid():N}.source.mp4");
            string tempPath = Path.Combine(proxiesDir, $"{clip.ClipId:D}_{Guid.NewGuid():N}.tmp.mp4");
            try
            {
                using (HttpResponseMessage response = await httpClient.GetAsync(
                           clip.VideoUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
                {
                    response.EnsureSuccessStatusCode();
                    await using FileStream source = File.Create(sourcePath);
                    await response.Content.CopyToAsync(source, cancellationToken);
                }

                await LegendVideoProxy.WriteAsync(sourcePath, tempPath, fps, cancellationToken);
                File.Move(tempPath, cachedPath, overwrite: true);
                return new LegendFrame(await File.ReadAllBytesAsync(cachedPath, cancellationToken), LegendVideoProxy.MediaType);
            }
            finally
            {
                File.Delete(sourcePath);
                File.Delete(tempPath);
            }
        }
        finally
        {
            gate.Release();
        }
    }
}

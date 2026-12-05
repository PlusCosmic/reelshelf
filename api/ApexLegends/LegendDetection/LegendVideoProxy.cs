using System.Globalization;
using FFMpegCore;

namespace Reelshelf.ApexLegends.LegendDetection;

/// <summary>
/// Shrinks a clip into the small video Gemini Decisions is sent inline: frames sampled at the requested rate, at most
/// 480 pixels tall, as H.264, with the audio kept as 32 kbps mono AAC. Only keyframes are decoded, because clips are
/// encoded with a keyframe every second and the model samples at most one frame a second; decoding every frame of a
/// 1080p60 AV1 clip took about 20 seconds, decoding only keyframes about one. A proxy is a few megabytes, so it goes
/// in the request itself instead of being staged through the Files API and waiting for it to process.
/// </summary>
public static class LegendVideoProxy
{
    public const int MaxHeight = 480;
    public const string MediaType = "video/mp4";

    /// <summary>
    /// The proxy of the video at <paramref name="inputPath"/>, sampled at <paramref name="fps"/>. Throws when ffmpeg
    /// cannot read the input.
    /// </summary>
    public static async Task<LegendFrame> CreateAsync(string inputPath, double fps, CancellationToken cancellationToken)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("legend-proxy-");
        try
        {
            string output = Path.Combine(directory.FullName, "proxy.mp4");
            await WriteAsync(inputPath, output, fps, cancellationToken);
            return new LegendFrame(await File.ReadAllBytesAsync(output, cancellationToken), MediaType);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Writes the proxy of <paramref name="inputPath"/> to <paramref name="outputPath"/>.</summary>
    public static Task WriteAsync(string inputPath, string outputPath, double fps, CancellationToken cancellationToken)
    {
        string filter = string.Create(
            CultureInfo.InvariantCulture,
            $"fps={fps:0.###},scale=-2:'min({MaxHeight},ih)'");
        return FFMpegArguments
            .FromFileInput(inputPath, verifyExists: true, options => options.WithCustomArgument("-skip_frame nokey"))
            .OutputToFile(outputPath, overwrite: true, options => options
                .WithCustomArgument("-map 0:v:0 -map 0:a?")
                .WithCustomArgument($"-vf \"{filter}\"")
                .WithCustomArgument("-c:v libx264 -preset fast -crf 28 -pix_fmt yuv420p -movflags +faststart")
                .WithCustomArgument("-c:a aac -b:a 32k -ac 1 -ar 16000")
                .ForceFormat("mp4"))
            .CancellableThrough(cancellationToken)
            .ProcessAsynchronously();
    }
}

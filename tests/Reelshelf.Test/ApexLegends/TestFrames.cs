using FFMpegCore;
using Reelshelf.ApexLegends.LegendDetection;

namespace Reelshelf.Test.ApexLegends;

/// <summary>Generated test frames, made with the real ffmpeg, which CI installs.</summary>
internal static class TestFrames
{
    /// <summary>
    /// One <c>testsrc2</c> frame of the given size as a JPEG. It is written to a temp file rather than to
    /// FFMpegCore's output pipe, which now and then hands back the image cut short (see <see cref="LegendHudCropper"/>).
    /// </summary>
    public static async Task<LegendFrame> JpegAsync(int width, int height)
    {
        string output = Path.Combine(Path.GetTempPath(), $"legend-test-{Guid.NewGuid():N}.jpg");
        try
        {
            await FFMpegArguments
                .FromFileInput($"testsrc2=size={width}x{height}", verifyExists: false, options => options.ForceFormat("lavfi"))
                .OutputToFile(output, overwrite: true, options => options
                    .WithCustomArgument("-frames:v 1")
                    .WithVideoCodec("mjpeg")
                    .ForceFormat("image2pipe"))
                .ProcessAsynchronously();
            return new LegendFrame(await File.ReadAllBytesAsync(output), "image/jpeg");
        }
        finally
        {
            File.Delete(output);
        }
    }

    /// <summary>
    /// A <c>testsrc2</c> H.264 MP4 with a sine-tone AAC track, a keyframe every <paramref name="keyframeInterval"/>
    /// frames, written to a temp file for the same reason as <see cref="JpegAsync"/>.
    /// </summary>
    public static async Task<byte[]> Mp4Async(int width, int height, int seconds, int frameRate, int keyframeInterval)
    {
        string output = Path.Combine(Path.GetTempPath(), $"legend-test-{Guid.NewGuid():N}.mp4");
        try
        {
            await FFMpegArguments
                .FromFileInput($"testsrc2=size={width}x{height}:rate={frameRate}:duration={seconds}", verifyExists: false,
                    options => options.ForceFormat("lavfi"))
                .AddFileInput($"sine=frequency=440:duration={seconds}", verifyExists: false,
                    options => options.ForceFormat("lavfi"))
                .OutputToFile(output, overwrite: true, options => options
                    .WithCustomArgument($"-c:v libx264 -preset ultrafast -g {keyframeInterval} -pix_fmt yuv420p")
                    .WithCustomArgument("-c:a aac -shortest")
                    .ForceFormat("mp4"))
                .ProcessAsynchronously();
            return await File.ReadAllBytesAsync(output);
        }
        finally
        {
            File.Delete(output);
        }
    }
}

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Reelshelf.Stream;

/// <summary>ffmpeg or ffprobe failed; the message carries the end of its error output.</summary>
public sealed class FfmpegException(string message) : Exception(message);

/// <summary>Runs ffmpeg and ffprobe with argument lists (never a shell string), killing them on cancellation.</summary>
public sealed class Ffmpeg(StreamSettings settings)
{
    private const int ErrorTailLength = 2000;

    public Task RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken,
        string? workingDirectory = null) =>
        RunAsync(settings.FfmpegPath, arguments, cancellationToken, workingDirectory);

    public Task<string> ProbeJsonAsync(string input, CancellationToken cancellationToken) =>
        RunAsync(settings.FfprobePath,
            ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", input], cancellationToken);

    private static async Task<string> RunAsync(string fileName, IReadOnlyList<string> arguments,
        CancellationToken cancellationToken, string? workingDirectory = null)
    {
        ProcessStartInfo start = new(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = workingDirectory ?? ""
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start) ?? throw new FfmpegException($"{fileName} didn't start");
        Task<string> output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        Task<string> error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // It had already exited.
            }

            throw;
        }

        string stdout = await output;
        string stderr = await error;
        if (process.ExitCode != 0)
        {
            string tail = stderr.Length > ErrorTailLength ? stderr[^ErrorTailLength..] : stderr;
            throw new FfmpegException($"{Path.GetFileName(fileName)} exited with {process.ExitCode}: {tail.Trim()}");
        }

        return stdout;
    }
}

/// <summary>What the stream service needs to know about a clip version's source.</summary>
public sealed record SourceInfo(double DurationSeconds, string? FrameRate, bool HasAudio)
{
    /// <summary>The highest frame rate the H.264 copies keep.</summary>
    public const int MaxFrameRate = 30;

    /// <summary>
    /// The output's rate: the source's <c>avg_frame_rate</c> as ffprobe gives it (<c>30000/1001</c> stays exact) when it
    /// is at most 30, else 30.
    /// </summary>
    public string OutputFrameRate => FrameRateValue is > 0 and <= MaxFrameRate && FrameRate is not null
        ? FrameRate
        : MaxFrameRate.ToString(CultureInfo.InvariantCulture);

    public double OutputFrameRateValue => FrameRateValue is > 0 and <= MaxFrameRate ? FrameRateValue.Value : MaxFrameRate;

    public double? FrameRateValue
    {
        get
        {
            if (FrameRate is null)
            {
                return null;
            }

            string[] parts = FrameRate.Split('/');
            if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double numerator))
            {
                return null;
            }

            double denominator = 1;
            if (parts.Length == 2 &&
                !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out denominator))
            {
                return null;
            }

            return denominator > 0 && numerator > 0 ? numerator / denominator : null;
        }
    }

    public static SourceInfo Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        string? frameRate = null;
        bool hasVideo = false;
        bool hasAudio = false;
        double streamDuration = 0;
        if (root.TryGetProperty("streams", out JsonElement streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement stream in streams.EnumerateArray())
            {
                string? type = Text(stream, "codec_type");
                streamDuration = Math.Max(streamDuration, Number(Text(stream, "duration")) ?? 0);
                if (type == "video" && !hasVideo)
                {
                    hasVideo = true;
                    frameRate = Text(stream, "avg_frame_rate") is { } average && average != "0/0"
                        ? average
                        : Text(stream, "r_frame_rate");
                }
                else if (type == "audio")
                {
                    hasAudio = true;
                }
            }
        }

        double? formatDuration = root.TryGetProperty("format", out JsonElement format)
            ? Number(Text(format, "duration"))
            : null;
        double duration = formatDuration is > 0 ? formatDuration.Value : streamDuration;
        if (!hasVideo || !double.IsFinite(duration) || duration <= 0)
        {
            throw new FfmpegException("The source has no video with a length");
        }

        return new SourceInfo(duration, frameRate, hasAudio);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : null;
}

/// <summary>The ffmpeg command lines, without the binary.</summary>
public static class EncodeArguments
{
    public const int MaxLongSide = 1280;
    public const int MaxShortSide = 720;

    /// <summary>
    /// Fits the picture inside 1280×720 (720×1280 when portrait), keeping its shape, never enlarging it, with even sides,
    /// as the worker's own scale filter does at 1080p.
    /// </summary>
    public static string ScaleFilter(int longSide = MaxLongSide, int shortSide = MaxShortSide) =>
        string.Create(CultureInfo.InvariantCulture,
            $"scale=w='if(gte(iw,ih),min({longSide},iw),min({shortSide},iw))':h='if(gte(iw,ih),min({shortSide},ih),min({longSide},ih))':force_original_aspect_ratio=decrease:force_divisible_by=2");

    /// <summary>
    /// x264 <c>veryfast</c> with a quality target and a cap, the source's rate capped at 30, a keyframe exactly every
    /// <paramref name="keyframeSeconds"/>, and stereo AAC re-encoded so chunks join cleanly.
    /// </summary>
    private static void AddH264(List<string> args, SourceInfo source, int keyframeSeconds)
    {
        int gop = Math.Max(1, (int)Math.Round(source.OutputFrameRateValue * keyframeSeconds, MidpointRounding.AwayFromZero));
        string keyframes = string.Create(CultureInfo.InvariantCulture, $"expr:gte(t,n_forced*{keyframeSeconds})");
        args.AddRange(["-map", "0:v:0", "-map", "0:a:0?", "-map_metadata", "-1", "-map_chapters", "-1", "-sn", "-dn"]);
        args.AddRange(["-vf", $"fps={source.OutputFrameRate},{ScaleFilter()},format=yuv420p"]);
        args.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-maxrate", "3M", "-bufsize", "6M",
            "-profile:v", "high", "-g", Invariant(gop), "-keyint_min", Invariant(gop), "-sc_threshold", "0",
            "-force_key_frames", keyframes]);
        args.AddRange(["-c:a", "aac", "-b:a", "128k", "-ac", "2", "-ar", "48000"]);
    }

    /// <summary>
    /// One chunk as MPEG-TS segments numbered from <paramref name="firstSegment"/>: seeks straight to the chunk's start
    /// (the AV1 file is <c>+faststart</c> with a keyframe every second, so this is a few range reads) and offsets the
    /// output timestamps by it, so chunks encoded apart play as one timeline. <c>temp_file</c> writes each segment under
    /// a <c>.tmp</c> name and renames it once it is complete. A last chunk (<paramref name="lengthSeconds"/> null) runs
    /// to the end of the source.
    /// </summary>
    public static IReadOnlyList<string> Chunk(string input, string outputDirectory, SourceInfo source,
        double startSeconds, double? lengthSeconds, int firstSegment, int segmentSeconds)
    {
        List<string> args = ["-hide_banner", "-nostdin", "-y", "-loglevel", "error"];
        if (startSeconds > 0)
        {
            args.AddRange(["-ss", Seconds(startSeconds)]);
        }

        if (lengthSeconds is { } length)
        {
            args.AddRange(["-t", Seconds(length)]);
        }

        args.AddRange(["-i", input]);
        AddH264(args, source, segmentSeconds);
        args.AddRange(["-output_ts_offset", Seconds(startSeconds)]);
        args.AddRange(["-f", "hls", "-hls_time", Invariant(segmentSeconds), "-hls_segment_type", "mpegts",
            "-hls_playlist_type", "vod", "-hls_flags", "temp_file", "-start_number", Invariant(firstSegment),
            "-hls_segment_filename", Path.Combine(outputDirectory, "seg_%05d.ts"),
            Path.Combine(outputDirectory, "chunk.m3u8")]);
        return args;
    }

    /// <summary>The whole clip as a faststart H.264 MP4.</summary>
    public static IReadOnlyList<string> Mp4(string input, string output, SourceInfo source, int keyframeSeconds)
    {
        List<string> args = ["-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-i", input];
        AddH264(args, source, keyframeSeconds);
        args.AddRange(["-movflags", "+faststart", "-f", "mp4", output]);
        return args;
    }

    /// <summary>
    /// Cached segments joined into a faststart MP4 without re-encoding: the concat protocol joins the MPEG-TS bytes, so
    /// the segments keep the one timeline they were encoded on (the concat demuxer would re-time each file and open gaps),
    /// and the ADTS audio is repacked for MP4. The segment names are relative, run from the version folder, which keeps
    /// even an hour's 1,800 segments well inside one argument's length limit.
    /// </summary>
    public static IReadOnlyList<string> Remux(IReadOnlyList<string> segmentNames, string output) =>
    [
        "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
        "-i", "concat:" + string.Join('|', segmentNames),
        "-map", "0:v:0", "-map", "0:a:0?", "-c", "copy", "-bsf:a", "aac_adtstoasc",
        "-movflags", "+faststart", "-f", "mp4", output
    ];

    public static string Seconds(double seconds) => seconds.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);
}

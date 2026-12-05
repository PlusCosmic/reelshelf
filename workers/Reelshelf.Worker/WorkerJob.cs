using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reelshelf.Worker;

/// <summary>
/// A claimed job, as <c>POST /api/worker/claim</c> returns it (the API's <c>WorkerJobResponse</c>).
/// <see cref="SourceUrl"/> is a presigned GET for the input and <see cref="UploadUrls"/> a presigned PUT per output
/// file name; see reelshelf-docs/video-pipeline/workers-and-jobs.md.
/// </summary>
public sealed record WorkerJob(
    Guid RunId,
    Guid LeaseId,
    Guid ClipId,
    string Type,
    int VideoVersion,
    int Attempt,
    JsonElement Input,
    string? SourceUrl,
    IReadOnlyDictionary<string, string>? UploadUrls);

/// <summary>The job types the queue hands out (the API's <c>TranscodeRunTypes</c>).</summary>
public static class JobTypes
{
    public const string Transcode = "transcode";
    public const string StreamTranscode = "stream_transcode";
    public const string Thumbnails = "thumbnails";
    public const string Trim = "trim";

    /// <summary>The current output with its video copied and its audio re-encoded as AAC-LC.</summary>
    public const string Audio = "audio";

    public const string Fallback = "fallback";
}

/// <summary>The output file names, which are the keys of <see cref="WorkerJob.UploadUrls"/>.</summary>
public static class OutputFiles
{
    public const string Video = "av1.mp4";
    public const string Thumbnail = "thumbnail.jpg";
    public const string Preview = "preview.mp4";

    /// <summary><c>thumbnail.jpg</c> then <c>thumbnail_1.jpg</c> … <c>thumbnail_5.jpg</c>, the frames legend detection reads.</summary>
    public static readonly IReadOnlyList<string> Frames =
        [Thumbnail, .. Enumerable.Range(1, FrameTimings.ExtraFrames).Select(index => $"thumbnail_{index}.jpg")];

    public static string ContentType(string fileName) =>
        fileName.EndsWith(".jpg", StringComparison.Ordinal) ? "image/jpeg" : "video/mp4";
}

/// <summary>
/// What a job's <c>input</c> asks for. Trim points are seconds into the job's source; streaming fields describe the
/// in-progress S3 multipart upload for <see cref="JobTypes.StreamTranscode"/>; unknown keys are ignored.
/// </summary>
public sealed record JobInput(
    double? TrimStartSeconds,
    double? TrimEndSeconds,
    bool FrameAccurate,
    string? UploadId = null,
    long? PartSize = null,
    int? PartCount = null,
    long? DeclaredSize = null,
    int? MaxDurationSeconds = null)
{
    public bool HasTrim => TrimStartSeconds is not null || TrimEndSeconds is not null;

    public bool HasStreamingSource =>
        !string.IsNullOrWhiteSpace(UploadId) && PartSize > 0 && PartCount > 0 && DeclaredSize > 0;

    public static JobInput Parse(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return new JobInput(null, null, false);
        }

        return new JobInput(
            Number(input, "trim_start_seconds"),
            Number(input, "trim_end_seconds"),
            input.TryGetProperty("frame_accurate", out JsonElement accurate) && accurate.ValueKind == JsonValueKind.True,
            String(input, "upload_id"),
            Int64(input, "part_size"),
            Int32(input, "part_count"),
            Int64(input, "declared_size"),
            Int32(input, "max_duration_seconds"));
    }

    /// <summary>
    /// The part of a source of <paramref name="durationSeconds"/> the job keeps: the trim clamped to the source,
    /// or all of it. Throws <see cref="JobFailedException"/> (not retryable) for a trim that keeps nothing.
    /// </summary>
    public TrimRange Resolve(double durationSeconds)
    {
        double start = Math.Max(0, TrimStartSeconds ?? 0);
        double end = Math.Min(durationSeconds, TrimEndSeconds ?? durationSeconds);
        if (!double.IsFinite(start) || !double.IsFinite(end) || end - start < TrimRange.MinimumSeconds)
        {
            throw new JobFailedException(FormattableString.Invariant(
                $"The trim {TrimStartSeconds}–{TrimEndSeconds}s keeps nothing of a {durationSeconds:0.###}s source"),
                retryable: false);
        }

        return new TrimRange(start, end - start, HasTrim && (start > 0 || end < durationSeconds));
    }

    private static double? Number(JsonElement input, string name) =>
        input.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;

    private static long? Int64(JsonElement input, string name) =>
        input.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long parsed)
            ? parsed
            : null;

    private static int? Int32(JsonElement input, string name) =>
        input.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int parsed)
            ? parsed
            : null;

    private static string? String(JsonElement input, string name) =>
        input.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

/// <summary>One presigned S3 <c>GetPart</c> URL returned by <c>POST /api/worker/{runId}/source-parts</c>.</summary>
public sealed record PresignedSourcePart(int PartNumber, string Url);

public sealed record PresignedSourcePartsResponse(List<PresignedSourcePart> Parts, DateTimeOffset ExpiresAt);

/// <summary>The kept part of a source. <see cref="IsCut"/> is false when it is the whole source.</summary>
public sealed record TrimRange(double StartSeconds, double LengthSeconds, bool IsCut)
{
    /// <summary>A trim shorter than this is refused: one frame at 30 fps.</summary>
    public const double MinimumSeconds = 1.0 / 30;

    public static string Seconds(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>A job that could not finish. <see cref="Retryable"/> is false for bad input that will never work.</summary>
public sealed class JobFailedException(string message, bool retryable, Exception? inner = null)
    : Exception(message, inner)
{
    public bool Retryable { get; } = retryable;
}

/// <summary>The API answered 409 (or 404): the job is no longer this worker's, so it is dropped without a report.</summary>
public sealed class LeaseLostException(Guid runId) : Exception($"Job {runId} is no longer running under this worker's lease");

/// <summary>The API could not be reached or answered with an unexpected status.</summary>
public sealed class WorkerApiException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What a finished job reports on <c>/complete</c>.</summary>
public sealed record JobResult(double LengthSeconds, long SizeBytes, JobOutputs Outputs);

/// <summary>
/// The <c>outputs</c> object of a completion: the RFC 6381 codecs of <c>av1.mp4</c>, its size in pixels, its frame
/// rate rounded to whole frames a second (<see cref="FrameRate.KeyframeInterval"/> of its <c>avg_frame_rate</c>), and
/// the files uploaded. The API builds the clip's playback source from <see cref="Codecs"/>, <see cref="Width"/>,
/// <see cref="Height"/> and <see cref="Fps"/>.
/// </summary>
public sealed record JobOutputs(
    string Codecs,
    int Width,
    int Height,
    int Fps,
    IReadOnlyList<string> Files,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? ToneMapped = null);

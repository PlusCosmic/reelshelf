namespace Reelshelf.Video.Transcoding;

/// <summary>
/// The storage transcode jobs read from and write to: R2 (<see cref="R2.R2Storage"/>) when it is configured, else
/// <see cref="UnconfiguredTranscodeStorage"/>. The queue asks it for a claimed job's presigned URLs and for the
/// clean-up a finished job leaves (the uploaded source, a replaced version).
/// </summary>
public interface ITranscodeStorage
{
    /// <summary>
    /// Whether this is real storage. Without it the overflow pool starts no workers, since they would have nowhere
    /// to put their results.
    /// </summary>
    bool IsConfigured => true;

    /// <summary>
    /// The presigned URLs a worker needs for a job, valid for <paramref name="lifetime"/>: a GET for its input and a
    /// PUT for each file it writes under <c>clips/{clipId}/v{videoVersion}/</c>.
    /// </summary>
    /// <param name="videoVersion">The version the job writes (or, for a thumbnails job, reads and rewrites).</param>
    /// <param name="currentVersion">The clip's current version, which a trim reads from.</param>
    TranscodeJobUrls UrlsFor(Guid clipId, string jobType, int videoVersion, int currentVersion, TimeSpan lifetime);

    /// <summary>
    /// A presigned S3 <c>GetPart</c> URL for reading one part of an in-progress (or completed) multipart upload of
    /// <paramref name="clipId"/>'s source, valid for <paramref name="lifetime"/>; null when storage is not configured.
    /// </summary>
    string? PresignGetPart(Guid clipId, string uploadId, int partNumber, TimeSpan lifetime) => null;

    /// <summary>Aborts any open multipart uploads of the clip's source. Idempotent.</summary>
    Task AbortSourceUploadAsync(Guid clipId) => Task.CompletedTask;

    /// <summary>Deletes the clip's uploaded source. Idempotent.</summary>
    Task DeleteSourceAsync(Guid clipId);

    /// <summary>Deletes one version's outputs. Idempotent.</summary>
    Task DeleteVersionAsync(Guid clipId, int videoVersion);

    /// <summary>Deletes every version's outputs under <c>clips/{clipId}/</c>, but not the uploaded source. Idempotent.</summary>
    Task DeleteAllVersionsAsync(Guid clipId);
}

/// <summary>A claimed job's URLs, as the claim response carries them (both null when there is no storage).</summary>
public sealed record TranscodeJobUrls(string? SourceUrl, IReadOnlyDictionary<string, string>? UploadUrls)
{
    public static readonly TranscodeJobUrls None = new(null, null);
}

/// <summary>
/// Stands in while R2 is not configured: nothing can be uploaded to R2 then, so no job should exist, and any that
/// does is handed out without URLs (the worker fails it) and leaves nothing to clean up.
/// </summary>
public sealed class UnconfiguredTranscodeStorage(ILogger<UnconfiguredTranscodeStorage> logger) : ITranscodeStorage
{
    public bool IsConfigured => false;

    public TranscodeJobUrls UrlsFor(Guid clipId, string jobType, int videoVersion, int currentVersion, TimeSpan lifetime)
    {
        logger.LogWarning("Handing out {Type} job for clip {ClipId} without URLs: R2 is not configured", jobType, clipId);
        return TranscodeJobUrls.None;
    }

    public Task DeleteSourceAsync(Guid clipId) => Task.CompletedTask;

    public Task DeleteVersionAsync(Guid clipId, int videoVersion) => Task.CompletedTask;

    public Task DeleteAllVersionsAsync(Guid clipId) => Task.CompletedTask;
}

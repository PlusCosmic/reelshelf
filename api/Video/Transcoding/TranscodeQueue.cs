using System.Text.Json;
using Microsoft.Extensions.Options;
using Reelshelf.Plans;
using Reelshelf.Video.R2;

namespace Reelshelf.Video.Transcoding;

/// <summary>How the queue took a worker's report.</summary>
public enum TranscodeReportOutcome
{
    /// <summary>Recorded, or already recorded by an earlier copy of the same report.</summary>
    Applied,

    /// <summary>There is no such job.</summary>
    NotFound,

    /// <summary>The job is no longer running under the worker's lease: it was reclaimed, or it has finished.</summary>
    LeaseLost
}

/// <summary>
/// A job handed to a worker, with the presigned URLs it reads its input from and writes its outputs to (see
/// <see cref="ITranscodeStorage.UrlsFor"/>).
/// </summary>
public sealed record ClaimedTranscodeRun(
    Guid RunId,
    Guid LeaseId,
    Guid ClipId,
    string Type,
    int VideoVersion,
    int Attempt,
    JsonElement Input,
    string? SourceUrl = null,
    IReadOnlyDictionary<string, string>? UploadUrls = null);

/// <summary>Result of a worker asking for presigned S3 <c>GetPart</c> URLs for a running <c>stream_transcode</c>.</summary>
public sealed record PresignedSourcePartsResult(
    TranscodeReportOutcome Outcome,
    List<PresignedUploadPart>? Parts = null,
    DateTimeOffset? ExpiresAt = null,
    string? BadRequest = null);

/// <summary>
/// The transcode job queue (<c>transcode_run</c>). The video host enqueues jobs; workers claim them and report
/// back through <see cref="WorkerEndpoints"/>, never touching Postgres themselves, and results reach the clip
/// through <see cref="ClipVideoUpdateHandler"/>. A <c>transcode</c> drives the clip's status; a finished
/// <c>transcode</c>, <c>trim</c> or <c>audio</c> moves the clip to its new video version, after which the storage deletes the
/// uploaded source and any version it replaced. The other types
/// record their output on the run until the features that use them land.
/// </summary>
public class TranscodeQueue(
    TranscodeStatements statements,
    ClipVideoUpdateHandler updateHandler,
    ITranscodeStorage storage,
    IOptionsMonitor<TranscodingOptions> options,
    ILogger<TranscodeQueue> logger)
{
    /// <summary>The longest error a worker's failure keeps.</summary>
    public const int MaxErrorLength = 4000;

    /// <summary>
    /// How long a claimed job's presigned URLs live: <see cref="TranscodingOptions.PresignLifetime"/>, and never less
    /// than <see cref="TranscodingOptions.StaleAfter"/> plus an hour, so a job still counted as running has working URLs.
    /// </summary>
    public static TimeSpan PresignLifetime(TranscodingOptions options)
    {
        TimeSpan floor = (options.StaleAfter < TimeSpan.Zero ? TimeSpan.Zero : options.StaleAfter) + TimeSpan.FromHours(1);
        return options.PresignLifetime > floor ? options.PresignLifetime : floor;
    }

    /// <summary>
    /// Queues a job for a clip, as the video host does when an upload completes. Returns its id, or null when the
    /// job is a <c>transcode</c> and the clip already has one pending or running (one active transcode per clip).
    /// </summary>
    public async Task<Guid?> EnqueueAsync(
        Guid clipId,
        string type,
        TranscodeRunInput input,
        int videoVersion = 1,
        int? priority = null)
    {
        if (!TranscodeRunTypes.All.Contains(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown transcode job type");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(videoVersion, 1);

        Guid? runId = await statements.EnqueueAsync(clipId, type, input.ToJson(), videoVersion,
            priority ?? TranscodeRunTypes.DefaultPriority(type));
        if (runId is { } id)
        {
            logger.LogInformation("Queued {Type} job {RunId} for clip {ClipId}", type, id, clipId);
        }

        return runId;
    }

    /// <summary>
    /// Hands the next job to a worker, or null when there is none. Jobs that ran out of attempts are failed
    /// first, so a clip whose transcode keeps dying ends <c>encode_failed</c> rather than waiting for ever; a
    /// timed-out <c>stream_transcode</c> falls back to a normal <c>transcode</c> if the upload already finished.
    /// <paramref name="worker"/> is the name of the worker's secret: a pool limited to some job types
    /// (<see cref="TranscodingOptions.WorkerJobTypes"/>) is handed only those, and gets null while only others wait.
    /// <paramref name="supportsStreaming"/> must be true to claim <c>stream_transcode</c> jobs.
    /// </summary>
    public async Task<ClaimedTranscodeRun?> ClaimAsync(string? worker = null, bool supportsStreaming = false)
    {
        TranscodingOptions current = options.CurrentValue;
        int maxAttempts = current.EffectiveMaxAttempts;

        List<TranscodeStatements.FinishedRunRow> exhausted = await statements.InTransactionAsync(async () =>
        {
            List<TranscodeStatements.FinishedRunRow> runs =
                await statements.FailExhaustedRunsAsync(maxAttempts, current.StaleAfter);
            foreach (TranscodeStatements.FinishedRunRow run in runs)
            {
                if (run.Type == TranscodeRunTypes.Transcode)
                {
                    await updateHandler.ApplyTranscodeFailedAsync(run.ClipId);
                }
                else if (run.Type == TranscodeRunTypes.StreamTranscode)
                {
                    await FallbackStreamTranscodeAsync(run.ClipId);
                }
            }

            return runs;
        });
        foreach (TranscodeStatements.FinishedRunRow run in exhausted)
        {
            logger.LogWarning("Gave up on {Type} job {RunId} for clip {ClipId} after {MaxAttempts} attempts",
                run.Type, run.Id, run.ClipId, run.Type == TranscodeRunTypes.StreamTranscode ? 1 : maxAttempts);
        }

        TranscodeStatements.ClaimedRunRow? claimed = await statements.ClaimNextRunAsync(maxAttempts, current.StaleAfter,
            current.JobTypesFor(worker), allowStreaming: supportsStreaming);
        if (claimed is null)
        {
            return null;
        }

        logger.LogInformation("Worker {Worker} claimed {Type} job {RunId} for clip {ClipId} (attempt {Attempt})",
            worker, claimed.Type, claimed.Id, claimed.ClipId, claimed.Attempts);
        TranscodeJobUrls urls = storage.UrlsFor(claimed.ClipId, claimed.Type, claimed.VideoVersion,
            claimed.CurrentVideoVersion, PresignLifetime(current));
        using JsonDocument input = JsonDocument.Parse(claimed.Input);
        return new ClaimedTranscodeRun(claimed.Id, claimed.LeaseId, claimed.ClipId, claimed.Type,
            claimed.VideoVersion, claimed.Attempts, input.RootElement.Clone(), urls.SourceUrl, urls.UploadUrls);
    }

    /// <summary>
    /// Presigns S3 <c>GetPart</c> URLs for a running <c>stream_transcode</c> job under <paramref name="leaseId"/>.
    /// </summary>
    public async Task<PresignedSourcePartsResult> PresignSourcePartsAsync(
        Guid runId,
        Guid leaseId,
        IReadOnlyList<int> partNumbers)
    {
        TranscodeStatements.RunStateRow? state = await statements.GetRunAsync(runId);
        if (state is null)
        {
            return new PresignedSourcePartsResult(TranscodeReportOutcome.NotFound);
        }

        if (state.Status != "running" || state.LeaseId != leaseId)
        {
            return new PresignedSourcePartsResult(TranscodeReportOutcome.LeaseLost);
        }

        if (state.Type != TranscodeRunTypes.StreamTranscode)
        {
            return new PresignedSourcePartsResult(TranscodeReportOutcome.Applied,
                BadRequest: "Only streaming transcode jobs have source parts");
        }

        TranscodeRunInput? input = JsonSerializer.Deserialize<TranscodeRunInput>(state.Input, TranscodeRunInput.JsonOptions);
        if (input is null || string.IsNullOrWhiteSpace(input.UploadId) || input.PartCount is not (> 0 and <= MultipartUploadParts.MaxParts))
        {
            return new PresignedSourcePartsResult(TranscodeReportOutcome.Applied,
                BadRequest: "This job has no multipart upload metadata");
        }

        if (partNumbers.Count is 0 or > MultipartUploadEndpoints.MaxPartsPerBatch)
        {
            return new PresignedSourcePartsResult(TranscodeReportOutcome.Applied,
                BadRequest: $"Ask for between 1 and {MultipartUploadEndpoints.MaxPartsPerBatch} parts at a time");
        }

        int partCount = input.PartCount.Value;
        if (partNumbers.Any(number => number < 1 || number > partCount) || partNumbers.Distinct().Count() != partNumbers.Count)
        {
            return new PresignedSourcePartsResult(TranscodeReportOutcome.Applied,
                BadRequest: $"Part numbers must be distinct, from 1 to {partCount}");
        }

        TimeSpan lifetime = PresignLifetime(options.CurrentValue);
        DateTimeOffset expiresAt = DateTimeOffset.UtcNow + lifetime;
        List<PresignedUploadPart> parts = [];
        foreach (int number in partNumbers)
        {
            string? url = storage.PresignGetPart(state.ClipId, input.UploadId, number, lifetime);
            if (url is null)
            {
                return new PresignedSourcePartsResult(TranscodeReportOutcome.Applied,
                    BadRequest: "Storage is not configured for GetPart presigning");
            }

            parts.Add(new PresignedUploadPart(number, url));
        }

        return new PresignedSourcePartsResult(TranscodeReportOutcome.Applied, parts, expiresAt);
    }

    /// <summary>
    /// Records a worker's progress, which also tells the queue the worker is alive. A transcode's clip shows as
    /// processing at that percentage (once uploaded); <paramref name="coverReady"/> exposes <c>thumbnail.jpg</c> early
    /// for library cards, and the first report with <paramref name="thumbnailsReady"/> can queue legend detection.
    /// </summary>
    public async Task<TranscodeReportOutcome> ReportProgressAsync(Guid runId, Guid leaseId, int percent,
        bool thumbnailsReady, bool coverReady = false)
    {
        TranscodeStatements.ProgressRunRow? run = await statements.InTransactionAsync(async () =>
        {
            TranscodeStatements.ProgressRunRow? updated =
                await statements.ReportProgressAsync(runId, leaseId, percent, thumbnailsReady, coverReady);
            if (updated is not null && TranscodeRunTypes.IsInitialTranscode(updated.Type))
            {
                await updateHandler.ApplyTranscodeProgressAsync(updated.ClipId, updated.Progress);
            }

            return updated;
        });
        if (run is null)
        {
            // Progress is not retried after the job ends, so there is nothing to be idempotent about.
            return await statements.GetRunAsync(runId) is null
                ? TranscodeReportOutcome.NotFound
                : TranscodeReportOutcome.LeaseLost;
        }

        if (run.ThumbnailsNewlyReady && TranscodeRunTypes.IsInitialTranscode(run.Type) &&
            options.CurrentValue.QueueDetectionOnThumbnails)
        {
            await updateHandler.QueueDetectionOnThumbnailsAsync(run.ClipId);
        }

        return TranscodeReportOutcome.Applied;
    }

    /// <summary>
    /// Records a finished job. A transcode's or trim's clip becomes ready on the job's video version, with the
    /// output's length, size, codecs and height (<see cref="TranscodeOutputs"/>), in the same transaction. After it
    /// commits, a transcode's uploaded source is deleted, as is any version the clip moved off, and a transcode's
    /// clip gets its legend detection and transcription queued. A repeat of the report (the worker retrying after a
    /// lost response) is accepted and changes nothing, beyond retrying the source delete and re-queueing the
    /// follow-ups, which are idempotent. A transcode or trim
    /// whose clip is no longer on R2, or is already on a later version, is superseded: the run succeeds,
    /// the clip is left alone, nothing is queued, the source stays, and the job's version is deleted unless the clip
    /// plays from it. A repeated report on a clip that isn't on R2 on the job's version or later does nothing.
    /// </summary>
    public async Task<TranscodeReportOutcome> CompleteAsync(
        Guid runId,
        Guid leaseId,
        JsonElement? outputs,
        double lengthSeconds,
        long sizeBytes,
        string? worker = null)
    {
        string outputJson = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["outputs"] = outputs,
            ["length_seconds"] = lengthSeconds,
            ["size_bytes"] = sizeBytes
        });
        int clipLength = (int)Math.Round(lengthSeconds, MidpointRounding.AwayFromZero);
        TranscodeOutputs reported = TranscodeOutputs.From(outputs);

        int? replacedVersion = null;
        bool superseded = false;
        TranscodeStatements.FinishedRunRow? run = await statements.InTransactionAsync(async () =>
        {
            // For streaming transcodes that finish before CompleteUpload, enforce the captured plan length cap here
            // too so a clip over its tier's limit can never become ready.
            TranscodeStatements.RunStateRow? existing = await statements.GetRunAsync(runId);
            if (existing is { Type: TranscodeRunTypes.StreamTranscode, Status: "running" } && existing.LeaseId == leaseId)
            {
                TranscodeRunInput? streamInput =
                    JsonSerializer.Deserialize<TranscodeRunInput>(existing.Input, TranscodeRunInput.JsonOptions);
                if (streamInput?.MaxDurationSeconds is { } maxSeconds &&
                    lengthSeconds > maxSeconds + TierLimits.LengthToleranceSeconds)
                {
                    await statements.FailRunAsync(runId, leaseId,
                        $"Clip length {lengthSeconds:0.##}s exceeds plan limit of {maxSeconds}s",
                        retryable: false, maxAttempts: 1, retryAfter: TimeSpan.Zero);
                    superseded = true;
                    return new TranscodeStatements.FinishedRunRow
                    {
                        Id = existing.Id, ClipId = existing.ClipId, Type = existing.Type, Status = "failed",
                        VideoVersion = existing.VideoVersion
                    };
                }
            }

            TranscodeStatements.FinishedRunRow? completed = await statements.CompleteRunAsync(runId, leaseId, outputJson);
            if (completed is not null && TranscodeRunTypes.MovesClip(completed.Type))
            {
                int? previousVersion = await updateHandler.ApplyTranscodeCompletedAsync(completed.ClipId,
                    completed.VideoVersion, clipLength, sizeBytes, reported.Codecs, reported.Height,
                    isInitialTranscode: TranscodeRunTypes.IsInitialTranscode(completed.Type));
                superseded = previousVersion is null;
                replacedVersion = previousVersion is { } previous && previous != completed.VideoVersion ? previous : null;
            }

            return completed;
        });

        if (run is null)
        {
            TranscodeStatements.RunStateRow? state = await statements.GetRunAsync(runId);
            if (state is null)
            {
                return TranscodeReportOutcome.NotFound;
            }

            if (state.Status != "succeeded" || state.LeaseId != leaseId)
            {
                return TranscodeReportOutcome.LeaseLost;
            }

            run = new TranscodeStatements.FinishedRunRow
            {
                Id = state.Id, ClipId = state.ClipId, Type = state.Type, Status = state.Status,
                VideoVersion = state.VideoVersion
            };

            // A repeat can't tell whether the first report moved the clip. One whose clip is no longer on R2 on the
            // job's version or a later one was superseded (or the clip moved since), so it retries nothing.
            if (TranscodeRunTypes.MovesClip(run.Type))
            {
                TranscodeStatements.ClipVersionRow? clip = await statements.GetClipVersionAsync(run.ClipId);
                if (clip is not { VideoHost: VideoHostNames.R2 } || clip.VideoVersion < run.VideoVersion)
                {
                    return TranscodeReportOutcome.Applied;
                }
            }
        }
        else
        {
            logger.LogInformation("{Type} job {RunId} for clip {ClipId} succeeded on worker {Worker} ({Length}s, {Size} bytes)",
                run.Type, run.Id, run.ClipId, worker, lengthSeconds, sizeBytes);
        }

        if (superseded)
        {
            logger.LogWarning(
                "{Type} job {RunId} for clip {ClipId} was superseded: the clip is no longer on R2 or is past version {Version}",
                run.Type, run.Id, run.ClipId, run.VideoVersion);
            await DeleteSupersededOutputsAsync(run);
            return TranscodeReportOutcome.Applied;
        }

        await CleanUpAfterCompletionAsync(run, replacedVersion);
        if (TranscodeRunTypes.IsInitialTranscode(run.Type))
        {
            await updateHandler.QueueEncodedFollowUpsAsync(run.ClipId);
        }
        else if (run.Type == TranscodeRunTypes.Trim)
        {
            await updateHandler.ReevaluatePlanWarningForClipAsync(run.ClipId);
        }

        return TranscodeReportOutcome.Applied;
    }

    /// <summary>
    /// Deletes what a finished job leaves behind: a transcode's source upload (plus any open multipart upload for a
    /// streaming transcode that finished before completion), and the version a transcode or trim replaced. The clip
    /// already plays from its new version, so a failure here is logged rather than failing the worker's report; the
    /// objects then stay until the clip is deleted.
    /// </summary>
    private async Task CleanUpAfterCompletionAsync(TranscodeStatements.FinishedRunRow run, int? replacedVersion)
    {
        try
        {
            if (run.Type == TranscodeRunTypes.StreamTranscode)
            {
                await storage.AbortSourceUploadAsync(run.ClipId);
                await storage.DeleteSourceAsync(run.ClipId);
            }
            else if (run.Type == TranscodeRunTypes.Transcode)
            {
                await storage.DeleteSourceAsync(run.ClipId);
            }

            if (replacedVersion is { } version)
            {
                await storage.DeleteVersionAsync(run.ClipId, version);
                logger.LogInformation("Deleted version {Version} of clip {ClipId}, replaced by version {NewVersion}",
                    version, run.ClipId, run.VideoVersion);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not clean up after {Type} job {RunId} for clip {ClipId}", run.Type, run.Id,
                run.ClipId);
        }
    }

    /// <summary>
    /// Deletes the outputs of a job that finished without moving its clip: a transcode or trim whose clip left R2 or reached a later version first. A clip that is on R2 on the job's
    /// version by then plays from those very keys, so they stay. The clip's current version and the uploaded source
    /// are never touched. Failures are logged, as in <see cref="CleanUpAfterCompletionAsync"/>.
    /// </summary>
    private async Task DeleteSupersededOutputsAsync(TranscodeStatements.FinishedRunRow run)
    {
        try
        {
            TranscodeStatements.ClipVersionRow? clip = await statements.GetClipVersionAsync(run.ClipId);
            if (clip is { VideoHost: VideoHostNames.R2 } && clip.VideoVersion == run.VideoVersion)
            {
                logger.LogWarning(
                    "{Type} job {RunId} finished after clip {ClipId} was already on R2 version {Version}; kept its files",
                    run.Type, run.Id, run.ClipId, run.VideoVersion);
                return;
            }

            await storage.DeleteVersionAsync(run.ClipId, run.VideoVersion);
            logger.LogInformation(
                "{Type} job {RunId} for clip {ClipId} was superseded; deleted its version {Version} outputs",
                run.Type, run.Id, run.ClipId, run.VideoVersion);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not delete the outputs of {Type} job {RunId} for clip {ClipId}", run.Type,
                run.Id, run.ClipId);
        }
    }

    /// <summary>
    /// Records a failed attempt. A retryable failure with attempts left goes back in the queue after the retry
    /// delay; otherwise the job fails, and a failed transcode sets its clip to <c>encode_failed</c>. A repeat of
    /// the report is accepted and changes nothing.
    /// </summary>
    public async Task<TranscodeReportOutcome> FailAsync(Guid runId, Guid leaseId, string error, bool retryable,
        string? worker = null)
    {
        TranscodingOptions current = options.CurrentValue;
        string trimmed = error.Length > MaxErrorLength ? error[..MaxErrorLength] : error;

        TranscodeStatements.FinishedRunRow? run = await statements.InTransactionAsync(async () =>
        {
            TranscodeStatements.FinishedRunRow? failed = await statements.FailRunAsync(
                runId, leaseId, trimmed, retryable, current.EffectiveMaxAttempts, current.RetryAfter);
            if (failed is { Type: TranscodeRunTypes.Transcode, Status: "failed" })
            {
                await updateHandler.ApplyTranscodeFailedAsync(failed.ClipId);
            }
            else if (failed is { Type: TranscodeRunTypes.StreamTranscode, Status: "failed" })
            {
                await FallbackStreamTranscodeAsync(failed.ClipId);
            }

            return failed;
        });

        if (run is null)
        {
            TranscodeStatements.RunStateRow? state = await statements.GetRunAsync(runId);
            if (state is null)
            {
                return TranscodeReportOutcome.NotFound;
            }

            // The same worker repeating its report finds the job pending (retrying) or failed under its lease.
            return state.LeaseId == leaseId && state.Status is "pending" or "failed"
                ? TranscodeReportOutcome.Applied
                : TranscodeReportOutcome.LeaseLost;
        }

        logger.LogWarning("{Type} job {RunId} for clip {ClipId} failed on worker {Worker} ({Outcome}): {Error}",
            run.Type, run.Id, run.ClipId, worker, run.Status == "pending" ? "will retry" : "giving up", trimmed);
        return TranscodeReportOutcome.Applied;
    }

    /// <summary>
    /// Takes a job back from a worker that is shutting down (a deploy or restart), not one that failed: it is
    /// pending again and claimable at once, and the attempt its claim counted is refunded, up to
    /// <see cref="TranscodingOptions.MaxReleases"/> releases per job. A transcode's processing clip goes back to
    /// <c>uploaded</c> in the same transaction. A repeat of the report under the same lease is accepted and changes
    /// nothing.
    /// </summary>
    public async Task<TranscodeReportOutcome> ReleaseAsync(Guid runId, Guid leaseId, string? worker = null)
    {
        int maxReleases = options.CurrentValue.EffectiveMaxReleases;
        TranscodeStatements.ReleasedRunRow? run = await statements.InTransactionAsync(async () =>
        {
            TranscodeStatements.ReleasedRunRow? released = await statements.ReleaseRunAsync(runId, leaseId, maxReleases);
            if (released is not null && TranscodeRunTypes.IsInitialTranscode(released.Type))
            {
                await updateHandler.ApplyTranscodeReleasedAsync(released.ClipId);
            }

            return released;
        });

        if (run is null)
        {
            TranscodeStatements.RunStateRow? state = await statements.GetRunAsync(runId);
            if (state is null)
            {
                return TranscodeReportOutcome.NotFound;
            }

            // The same worker repeating its release finds it recorded under its lease.
            return state.ReleasedLeaseId == leaseId ? TranscodeReportOutcome.Applied : TranscodeReportOutcome.LeaseLost;
        }

        if (run.Refunded)
        {
            logger.LogInformation(
                "{Type} job {RunId} for clip {ClipId} was handed back by worker {Worker} shutting down (release {Releases}); attempt refunded",
                run.Type, run.Id, run.ClipId, worker, run.ReleaseCount);
        }
        else
        {
            logger.LogWarning(
                "{Type} job {RunId} for clip {ClipId} was handed back by worker {Worker} shutting down {Releases} times, more than {MaxReleases}; the attempt counts ({Attempts} used)",
                run.Type, run.Id, run.ClipId, worker, run.ReleaseCount, maxReleases, run.Attempts);
        }

        return TranscodeReportOutcome.Applied;
    }

    /// <summary>
    /// When a <c>stream_transcode</c> fails or times out after <c>CompleteUpload</c> has already stored the full
    /// source (<c>uploaded</c> or <c>processing</c>), moves the clip back to <c>uploaded</c> and queues a normal
    /// <c>transcode</c> so it recovers automatically. While the clip is still <c>awaiting_upload</c>, nothing changes
    /// and <c>CompleteUpload</c> will queue the normal <c>transcode</c> when the upload finishes.
    /// </summary>
    private async Task FallbackStreamTranscodeAsync(Guid clipId)
    {
        TranscodeStatements.ClipVersionRow? clip = await statements.GetClipVersionAsync(clipId);
        if (clip is null || clip.VideoStatus is not (ClipVideoStatus.Uploaded or ClipVideoStatus.Processing))
        {
            return;
        }

        if (clip.VideoStatus == ClipVideoStatus.Processing)
        {
            await updateHandler.ApplyTranscodeReleasedAsync(clipId);
        }

        Guid? fallbackId = await statements.EnqueueAsync(
            clipId,
            TranscodeRunTypes.Transcode,
            new TranscodeRunInput(SourceKey: R2ObjectKeys.Upload(clipId)).ToJson(),
            videoVersion: 1,
            priority: TranscodeRunTypes.DefaultPriority(TranscodeRunTypes.Transcode));
        if (fallbackId is { } id)
        {
            logger.LogInformation("Queued fallback transcode job {RunId} for clip {ClipId} after streaming transcode ended",
                id, clipId);
        }
    }
}

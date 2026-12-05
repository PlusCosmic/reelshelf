using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Reelshelf.ApexLegends.LegendDetection;
using Reelshelf.Billing;
using Reelshelf.ClipTranscription;
using Reelshelf.Core;
using Reelshelf.Exceptions;
using Reelshelf.Plans;
using Reelshelf.Video;
using Reelshelf.Video.R2;
using Reelshelf.Video.Transcoding;
using Xunit;

namespace Reelshelf.Test.Video;

/// <summary>
/// Browser uploads to R2: the API starts a multipart upload, presigns parts, lists them for resuming and completes
/// it, checking the file before its transcode is queued. R2 is <see cref="FakeR2Client"/> and ffprobe a stand-in,
/// so the <see cref="PostgresFactAttribute"/> tests check what reaches the clip row and the queue.
/// </summary>
public class R2MultipartUploadTests
{
    private const long MiB = 1024 * 1024;

    // 20 MiB is three parts: 8, 8 and 4 MiB.
    private const long FileSize = 20 * MiB;

    private static readonly UploadProbeResult Video = new(HasVideo: true, DurationSeconds: 31.5, Width: 1920, Height: 1080);
    private static readonly TierLimits NoLimits = TierLimits.For(AccountTier.Unlimited);

    [Theory]
    [InlineData(1, 8 * MiB, 1)]
    // The largest file that fits 10,000 parts of 8 MiB, one byte more, and the largest declarable file.
    [InlineData(10_000 * 8 * MiB, 8 * MiB, 10_000)]
    [InlineData(10_000 * 8 * MiB + 1, 9 * MiB, 8_889)]
    [InlineData(AccountPlanService.MaxDeclaredFileSizeBytes, 105 * MiB, 9_987)]
    public void Parts_AreSizedSoTheFileFitsInTenThousand(long fileSize, long partSize, int partCount)
    {
        long actualPartSize = MultipartUploadParts.PartSizeFor(fileSize);
        int actualPartCount = MultipartUploadParts.PartCountFor(fileSize);

        Assert.Equal(partSize, actualPartSize);
        Assert.Equal(partCount, actualPartCount);
        Assert.True(actualPartCount <= MultipartUploadParts.MaxParts);
        Assert.Equal(0, actualPartSize % MiB);
        Assert.True(actualPartSize < 5L * 1024 * MiB);
    }

    [Fact]
    public void Validation_RefusesUnusableProbeResults_AndSizeMismatches()
    {
        Assert.Equal("The file has no video in it.",
            UploadValidation.Problem(new UploadProbeResult(false, 30, 1920, 1080)));
        Assert.Equal("The video has no picture size.",
            UploadValidation.Problem(new UploadProbeResult(true, 30, 0, 0)));
        Assert.Equal("The video has no length.",
            UploadValidation.Problem(new UploadProbeResult(true, 0, 1920, 1080)));
        Assert.Equal("The video has no length.",
            UploadValidation.Problem(new UploadProbeResult(true, double.NaN, 1920, 1080)));
        Assert.Null(UploadValidation.Problem(new UploadProbeResult(true, 30, 1920, 1080)));
        // HDR, variable frame rate, odd sizes and long clips are the worker's to handle, not reasons to refuse.
        Assert.Null(UploadValidation.Problem(new UploadProbeResult(true, 7200, 3840, 2160)));

        Assert.Null(UploadValidation.SizeProblem(FileSize, FileSize));
        Assert.NotNull(UploadValidation.SizeProblem(FileSize, FileSize + 1));
        Assert.NotNull(UploadValidation.SizeProblem(FileSize, FileSize - 1));
    }

    [Fact]
    public async Task Probe_ReadsARealVideo_AndRefusesAFileThatIsNot()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"upload-probe-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            string video = Path.Combine(directory, "clip.mp4");
            await RunFfmpegAsync($"-f lavfi -i testsrc=size=320x240:rate=30 -t 2 -pix_fmt yuv420p \"{video}\"");
            string text = Path.Combine(directory, "notes.mp4");
            await File.WriteAllTextAsync(text, "not a video");

            FfprobeUploadProbe probe = new();
            UploadProbeResult result = await probe.ProbeAsync(new Uri(video), CancellationToken.None);

            Assert.True(result.HasVideo);
            Assert.Equal((320, 240), (result.Width, result.Height));
            Assert.InRange(result.DurationSeconds, 1.9, 2.1);
            await Assert.ThrowsAsync<UnreadableUploadException>(() =>
                probe.ProbeAsync(new Uri(text), CancellationToken.None));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [PostgresFact]
    public async Task UploadTarget_AndEndpoints_StartSizedUpload_AndFindOnlyTheOwnersR2Clip()
    {
        await using TestUploads test = await TestUploads.CreateAsync();
        Guid targetClipId = Guid.NewGuid();

        UploadTarget target = await test.Host.CreateUploadTargetAsync(
            new HostedVideo(targetClipId, null!), "Clip", FileSize);

        Assert.Equal(UploadTarget.S3Multipart, target.Protocol);
        Assert.Equal($"/api/clips/videos/{targetClipId}/upload", target.Endpoint);
        Assert.NotNull(target.Multipart);
        Assert.Equal((8 * MiB, 3), (target.Multipart.PartSize, target.Multipart.PartCount));
        Assert.Equal(R2ObjectKeys.Upload(targetClipId), test.R2.Uploads[target.Multipart.UploadId].Key);

        ClipsStatements.ClipRow clip = await test.AddClipAsync();
        ClipsStatements clips = new(test.DataSource.CreateConnection());
        ClipVideoHosts hosts = test.Hosts();

        (ClipsStatements.ClipRow found, IMultipartUploadHost host) =
            await MultipartUploadEndpoints.FindAsync(clips, hosts, clip.Id, clip.OwnerId);

        Assert.Equal(clip.Id, found.Id);
        Assert.IsType<R2VideoHost>(host);
        await Assert.ThrowsAsync<NotFoundException>(() =>
            MultipartUploadEndpoints.FindAsync(clips, hosts, clip.Id, Guid.NewGuid()));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            MultipartUploadEndpoints.FindAsync(clips, hosts, Guid.NewGuid(), clip.OwnerId));
    }

    [PostgresFact]
    public async Task Complete_QueuesOneTranscode_AndRepeatingItIsAccepted()
    {
        await using TestUploads test = await TestUploads.CreateAsync();
        (ClipsStatements.ClipRow clip, string uploadId) = await test.AddUploadedPartsAsync(8 * MiB, 8 * MiB, 4 * MiB);

        CompletedUpload completed = await test.Host.CompleteUploadAsync(clip, uploadId, Parts(3), NoLimits, CancellationToken.None);
        CompletedUpload again = await test.Host.CompleteUploadAsync(await test.ClipAsync(clip.Id), uploadId, Parts(3),
            NoLimits, CancellationToken.None);
        // A completion repeated before the clip row moved on finds the joined object rather than the upload.
        CompletedUpload raced = await test.Host.CompleteUploadAsync(clip, uploadId, Parts(3), NoLimits, CancellationToken.None);

        Assert.Equal(ClipVideoStatus.Uploaded, completed.Status);
        Assert.Equal(ClipVideoStatus.Uploaded, again.Status);
        Assert.Equal(ClipVideoStatus.Uploaded, raced.Status);
        Assert.Equal("uploaded", (await test.ClipAsync(clip.Id)).VideoState);
        Assert.Equal([("transcode", "pending", $"uploads/{clip.Id}")], await test.RunsAsync(clip.Id));
        Assert.Equal(FileSize, test.R2.Objects[R2ObjectKeys.Upload(clip.Id)]);
        // The probe read the joined object through a presigned GET: once for the first completion and once for the
        // raced one, which queued nothing more. The second, which saw the clip uploaded, didn't probe.
        Assert.Equal(2, test.Probe.Probed.Count);
        Assert.Equal($"/bucket/uploads/{clip.Id}", test.Probe.Probed[0].AbsolutePath);
    }

    [PostgresFact]
    public async Task Complete_RejectsInvalidUploads_MarksUploadFailed_DeletesObject_AndCancelsActiveStreamTranscode()
    {
        await using TestUploads test = await TestUploads.CreateAsync();

        // Larger than the reserved size is rejected without probing.
        (ClipsStatements.ClipRow oversized, string oversizedUploadId) =
            await test.AddUploadedPartsAsync(8 * MiB, 8 * MiB, 4 * MiB + 1);
        await Assert.ThrowsAsync<UnprocessableContentException>(() =>
            test.Host.CompleteUploadAsync(oversized, oversizedUploadId, Parts(3), NoLimits, CancellationToken.None));
        Assert.Equal("upload_failed", (await test.ClipAsync(oversized.Id)).VideoState);
        Assert.Empty(test.Probe.Probed);
        Assert.Empty(await test.RunsAsync(oversized.Id));
        Assert.Empty(test.R2.Objects);

        // File with no video stream.
        (ClipsStatements.ClipRow notAVideo, string notAVideoUploadId) =
            await test.AddUploadedPartsAsync(8 * MiB, 8 * MiB, 4 * MiB);
        test.Probe.Next = Video with { HasVideo = false };
        UnprocessableContentException noVideoError = await Assert.ThrowsAsync<UnprocessableContentException>(() =>
            test.Host.CompleteUploadAsync(notAVideo, notAVideoUploadId, Parts(3), NoLimits, CancellationToken.None));
        Assert.Equal("The file has no video in it.", noVideoError.Message);
        Assert.Equal("upload_failed", (await test.ClipAsync(notAVideo.Id)).VideoState);
        Assert.Empty(await test.RunsAsync(notAVideo.Id));
        Assert.Empty(test.R2.Objects);

        // Unreadable file.
        (ClipsStatements.ClipRow unreadable, string unreadableUploadId) =
            await test.AddUploadedPartsAsync(8 * MiB, 8 * MiB, 4 * MiB);
        test.Probe.Next = Video;
        test.Probe.Throw = new UnreadableUploadException("moov atom not found");
        await Assert.ThrowsAsync<UnprocessableContentException>(() =>
            test.Host.CompleteUploadAsync(unreadable, unreadableUploadId, Parts(3), NoLimits, CancellationToken.None));
        Assert.Equal("upload_failed", (await test.ClipAsync(unreadable.Id)).VideoState);
        Assert.Empty(await test.RunsAsync(unreadable.Id));
        Assert.Empty(test.R2.Objects);
        test.Probe.Throw = null;

        // Clip longer than the plan keeps, with a running stream_transcode that RejectUploadAsync must cancel in the
        // same transaction so the worker loses its lease.
        long partSize = MultipartUploadParts.MinPartSize;
        ClipsStatements.ClipRow tooLong = await test.AddClipAsync(fileSize: partSize * 4);
        string tooLongUploadId = test.R2.Open(R2ObjectKeys.Upload(tooLong.Id));
        for (int part = 1; part <= 4; part++)
        {
            test.R2.PutPart(tooLongUploadId, part, partSize);
        }

        TierLimits free = TierLimits.For(AccountTier.Free);
        Assert.True((await test.Host.StartStreamingAsync(tooLong, tooLongUploadId, free, CancellationToken.None)).Started);
        ClaimedTranscodeRun claimed = Assert.IsType<ClaimedTranscodeRun>(
            await test.Queue.ClaimAsync(supportsStreaming: true));
        Assert.Equal((tooLong.Id, TranscodeRunTypes.StreamTranscode), (claimed.ClipId, claimed.Type));

        test.Probe.Next = Video with { DurationSeconds = 950 };
        UnprocessableContentException lengthError = await Assert.ThrowsAsync<UnprocessableContentException>(() =>
            test.Host.CompleteUploadAsync(tooLong, tooLongUploadId, Parts(4), free, CancellationToken.None));
        Assert.StartsWith("This clip is 15 min 50 s, and clips can be up to 15 min.", lengthError.Message);
        Assert.Equal("upload_failed", (await test.ClipAsync(tooLong.Id)).VideoState);
        Assert.Equal([(TranscodeRunTypes.StreamTranscode, "failed", R2ObjectKeys.Upload(tooLong.Id))],
            await test.RunsAsync(tooLong.Id));
        Assert.Equal(TranscodeReportOutcome.LeaseLost,
            await test.Queue.ReportProgressAsync(claimed.RunId, claimed.LeaseId, 50, false));
        Assert.Empty(test.R2.Objects);

        // Under-declared upload whose real probed length pushes the owner over their plan's minute limit is rejected
        // under lock, marked upload_failed, removed from clip_creation and deleted from R2.
        Guid quotaOwner = Guid.NewGuid();
        await test.AddExistingClipAsync(quotaOwner, lengthSeconds: 5_700); // 95 min already used on 100 min Free
        ClipsStatements.ClipRow overQuota = await test.AddClipAsync(ownerId: quotaOwner, lengthSeconds: 60);
        string overQuotaUploadId = test.R2.Open(R2ObjectKeys.Upload(overQuota.Id));
        test.R2.PutPart(overQuotaUploadId, 1, 8 * MiB);
        test.R2.PutPart(overQuotaUploadId, 2, 8 * MiB);
        test.R2.PutPart(overQuotaUploadId, 3, 4 * MiB);
        test.Probe.Next = Video with { DurationSeconds = 420 }; // 7 min -> 102 min > 100 min
        UnprocessableContentException quotaError = await Assert.ThrowsAsync<UnprocessableContentException>(() =>
            test.Host.CompleteUploadAsync(overQuota, overQuotaUploadId, Parts(3), free, CancellationToken.None));
        Assert.Contains("100 min limit", quotaError.Message);
        Assert.Equal("upload_failed", (await test.ClipAsync(overQuota.Id)).VideoState);
        Assert.Empty(test.R2.Objects);
        Assert.Equal(0, await test.CreationCountAsync(overQuota.Id));
    }

    [PostgresFact]
    public async Task Complete_WhenTheProbeCantFinish_LeavesTheClipWaiting_AndCanBeRetried()
    {
        await using TestUploads test = await TestUploads.CreateAsync();
        (ClipsStatements.ClipRow clip, string uploadId) = await test.AddUploadedPartsAsync(8 * MiB, 8 * MiB, 4 * MiB);
        test.Probe.Throw = new TimeoutException("slow");

        await Assert.ThrowsAsync<ServiceUnavailableException>(() =>
            test.Host.CompleteUploadAsync(clip, uploadId, Parts(3), NoLimits, CancellationToken.None));
        Assert.Equal("awaiting_upload", (await test.ClipAsync(clip.Id)).VideoState);

        test.Probe.Throw = null;
        CompletedUpload completed = await test.Host.CompleteUploadAsync(await test.ClipAsync(clip.Id), uploadId,
            Parts(3), NoLimits, CancellationToken.None);

        Assert.Equal(ClipVideoStatus.Uploaded, completed.Status);
        Assert.Single(await test.RunsAsync(clip.Id));
    }

    [PostgresFact]
    public async Task Complete_NeedsEveryPartWithItsETag()
    {
        await using TestUploads test = await TestUploads.CreateAsync();
        (ClipsStatements.ClipRow clip, string uploadId) = await test.AddUploadedPartsAsync(8 * MiB, 8 * MiB);

        // Part 3 was never uploaded: naming only two parts is refused before R2 is asked, and naming the third makes
        // R2 refuse it. Neither fails the clip, which can still be finished.
        await Assert.ThrowsAsync<BadRequestException>(() =>
            test.Host.CompleteUploadAsync(clip, uploadId, Parts(2), NoLimits, CancellationToken.None));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            test.Host.CompleteUploadAsync(clip, uploadId, Parts(3), NoLimits, CancellationToken.None));
        await Assert.ThrowsAsync<BadRequestException>(() => test.Host.CompleteUploadAsync(clip, uploadId,
            [new(1, "\"etag-1\""), new(1, "\"etag-1\""), new(3, "\"etag-3\"")], NoLimits, CancellationToken.None));

        Assert.Equal("awaiting_upload", (await test.ClipAsync(clip.Id)).VideoState);
        Assert.Equal(2, test.R2.Uploads[uploadId].Parts.Count);
    }

    [PostgresFact]
    public async Task UploadEndpoints_RefuseGoneUploads_AndClipsNoLongerWaiting()
    {
        await using TestUploads test = await TestUploads.CreateAsync();

        ClipsStatements.ClipRow waiting = await test.AddClipAsync();
        await Assert.ThrowsAsync<NotFoundException>(() =>
            test.Host.CompleteUploadAsync(waiting, "upload-gone", Parts(3), NoLimits, CancellationToken.None));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            test.Host.ListPartsAsync(waiting, "upload-gone", CancellationToken.None));

        ClipsStatements.ClipRow failed = await test.AddClipAsync("upload_failed");
        await Assert.ThrowsAsync<ConflictException>(() =>
            test.Host.CompleteUploadAsync(failed, "upload-1", Parts(3), NoLimits, CancellationToken.None));
        Assert.Throws<ConflictException>(() => test.Host.PresignParts(failed, "upload-1", [1]));
        await Assert.ThrowsAsync<ConflictException>(() =>
            test.Host.ListPartsAsync(failed, "upload-1", CancellationToken.None));
    }

    [PostgresFact]
    public async Task ListParts_AndPresignParts_ReportUploadedParts_AndValidatePartNumbers()
    {
        await using TestUploads test = await TestUploads.CreateAsync();
        (ClipsStatements.ClipRow clip, string uploadId) = await test.AddUploadedPartsAsync(8 * MiB);
        test.R2.PutPart(uploadId, 3, 4 * MiB);

        List<UploadedPart> parts = await test.Host.ListPartsAsync(clip, uploadId, CancellationToken.None);
        Assert.Equal([new UploadedPart(1, "\"etag-1\"", 8 * MiB), new UploadedPart(3, "\"etag-3\"", 4 * MiB)], parts);

        PresignedUploadParts presigned = test.Host.PresignParts(clip, uploadId, [1, 2, 3]);
        Assert.Equal([1, 2, 3], presigned.Parts.Select(part => part.PartNumber));
        Assert.All(presigned.Parts, part => Assert.Contains($"uploadId={uploadId}", part.Url));
        Assert.Throws<BadRequestException>(() => test.Host.PresignParts(clip, uploadId, [0]));
        Assert.Throws<BadRequestException>(() => test.Host.PresignParts(clip, uploadId, [4]));
        Assert.Throws<BadRequestException>(() => test.Host.PresignParts(clip, uploadId, [1, 1]));
        Assert.Throws<BadRequestException>(() => test.Host.PresignParts(clip, uploadId, []));
        Assert.Throws<BadRequestException>(() => test.Host.PresignParts(clip, "", [1]));
        Assert.Throws<BadRequestException>(() =>
            test.Host.PresignParts(clip, uploadId, Enumerable.Range(1, 101).ToList()));
    }

    [PostgresFact]
    public async Task Delete_AbortsTheOpenUpload_AndPurgesTheStreamCache_EvenWhenThatFails()
    {
        await using TestUploads test = await TestUploads.CreateAsync();
        (ClipsStatements.ClipRow clip, string uploadId) = await test.AddUploadedPartsAsync(8 * MiB);

        await test.Host.DeleteVideoAsync(clip.Id);

        Assert.Equal([uploadId], test.R2.Aborted);
        Assert.Empty(test.R2.Uploads);
        Assert.Equal([clip.Id], test.StreamCache.Purged);

        // A stream service that is down doesn't stop the delete; its cache expires on its own.
        test.StreamCache.Fail = true;
        await test.Host.DeleteVideoAsync(clip.Id);
        Assert.Equal([clip.Id, clip.Id], test.StreamCache.Purged);
    }

    [PostgresFact]
    public async Task StartStreaming_AndComplete_GuardEligibility_AndReconcilePendingRunningAndFinishedJobs()
    {
        await using TestUploads test = await TestUploads.CreateAsync();
        long partSize = MultipartUploadParts.MinPartSize;
        long largeSize = partSize * 4;
        TierLimits free = TierLimits.For(AccountTier.Free);

        // StartStreamingAsync guards: not awaiting_upload, fewer than MinStreamingParts, or 0 uploaded parts.
        ClipsStatements.ClipRow alreadyUploaded = await test.AddClipAsync("uploaded", fileSize: largeSize);
        Assert.False((await test.Host.StartStreamingAsync(alreadyUploaded, "up-1", free, CancellationToken.None)).Started);

        (ClipsStatements.ClipRow tooSmall, string smallUploadId) =
            await test.AddUploadedPartsAsync(8 * MiB, 8 * MiB, 4 * MiB);
        Assert.False((await test.Host.StartStreamingAsync(tooSmall, smallUploadId, free, CancellationToken.None)).Started);

        ClipsStatements.ClipRow noParts = await test.AddClipAsync(fileSize: largeSize);
        string emptyUploadId = test.R2.Open(R2ObjectKeys.Upload(noParts.Id));
        Assert.False((await test.Host.StartStreamingAsync(noParts, emptyUploadId, free, CancellationToken.None)).Started);
        Assert.False((await test.Host.StartStreamingAsync(noParts, "upload-gone", free, CancellationToken.None)).Started);
        Assert.Empty(await test.RunsAsync(alreadyUploaded.Id));
        Assert.Empty(await test.RunsAsync(tooSmall.Id));
        Assert.Empty(await test.RunsAsync(noParts.Id));

        // Running streaming job continues without queueing a duplicate normal transcode, preserving its 55% progress.
        ClipsStatements.ClipRow runningClip = await test.AddClipAsync(fileSize: largeSize);
        string runningUploadId = test.R2.Open(R2ObjectKeys.Upload(runningClip.Id));
        test.R2.PutPart(runningUploadId, 1, partSize);
        test.R2.PutPart(runningUploadId, 4, partSize);

        Assert.True((await test.Host.StartStreamingAsync(runningClip, runningUploadId, free, CancellationToken.None)).Started);
        ClaimedTranscodeRun claimed = Assert.IsType<ClaimedTranscodeRun>(
            await test.Queue.ClaimAsync(supportsStreaming: true));
        Assert.Equal((runningClip.Id, TranscodeRunTypes.StreamTranscode), (claimed.ClipId, claimed.Type));
        await test.Queue.ReportProgressAsync(claimed.RunId, claimed.LeaseId, 55, thumbnailsReady: false, coverReady: true);

        test.R2.PutPart(runningUploadId, 2, partSize);
        test.R2.PutPart(runningUploadId, 3, partSize);
        CompletedUpload runningCompleted = await test.Host.CompleteUploadAsync(
            runningClip, runningUploadId, Parts(4), free, CancellationToken.None);

        Assert.Equal(ClipVideoStatus.Processing, runningCompleted.Status);
        ClipsStatements.ClipRow runningAfter = await test.ClipAsync(runningClip.Id);
        Assert.Equal(("processing", 55), (runningAfter.VideoState, runningAfter.EncodeProgress));
        List<(string Type, string Status, string? SourceKey)> runningRuns = await test.RunsAsync(runningClip.Id);
        Assert.Single(runningRuns);
        Assert.Equal((TranscodeRunTypes.StreamTranscode, "running"), (runningRuns[0].Type, runningRuns[0].Status));

        // Streaming transcode that already finished and deleted the source makes a late CompleteUpload return Ready.
        ClipsStatements.ClipRow finishedClip = await test.AddClipAsync(fileSize: largeSize);
        string finishedUploadId = test.R2.Open(R2ObjectKeys.Upload(finishedClip.Id));
        for (int part = 1; part <= 4; part++)
        {
            test.R2.PutPart(finishedUploadId, part, partSize);
        }

        Assert.True((await test.Host.StartStreamingAsync(finishedClip, finishedUploadId, free, CancellationToken.None)).Started);
        ClaimedTranscodeRun finishedJob = Assert.IsType<ClaimedTranscodeRun>(
            await test.Queue.ClaimAsync(supportsStreaming: true));
        Assert.Equal(finishedClip.Id, finishedJob.ClipId);
        Assert.Equal(TranscodeReportOutcome.Applied,
            await test.Queue.CompleteAsync(finishedJob.RunId, finishedJob.LeaseId, null, 20, 4_000_000));
        Assert.False(test.R2.Objects.ContainsKey(R2ObjectKeys.Upload(finishedClip.Id)));
        Assert.False(test.R2.Uploads.ContainsKey(finishedUploadId));

        // Pass the stale awaiting_upload snapshot so CompleteUpload hits the GetObjectSizeAsync == null recovery path.
        CompletedUpload alreadyReady = await test.Host.CompleteUploadAsync(
            finishedClip, finishedUploadId, Parts(4), free, CancellationToken.None);
        Assert.Equal(ClipVideoStatus.Ready, alreadyReady.Status);

        // Unclaimed pending streaming job is cancelled and replaced by a normal transcode on CompleteUpload.
        ClipsStatements.ClipRow pendingClip = await test.AddClipAsync(fileSize: largeSize);
        string pendingUploadId = test.R2.Open(R2ObjectKeys.Upload(pendingClip.Id));
        for (int part = 1; part <= 4; part++)
        {
            test.R2.PutPart(pendingUploadId, part, partSize);
        }

        Assert.True((await test.Host.StartStreamingAsync(pendingClip, pendingUploadId, free, CancellationToken.None)).Started);
        CompletedUpload pendingCompleted = await test.Host.CompleteUploadAsync(
            pendingClip, pendingUploadId, Parts(4), free, CancellationToken.None);

        Assert.Equal(ClipVideoStatus.Uploaded, pendingCompleted.Status);
        Assert.Equal("uploaded", (await test.ClipAsync(pendingClip.Id)).VideoState);
        List<(string Type, string Status, string? SourceKey)> pendingRuns = await test.RunsAsync(pendingClip.Id);
        Assert.Equal(2, pendingRuns.Count);
        Assert.Contains((TranscodeRunTypes.StreamTranscode, "failed", R2ObjectKeys.Upload(pendingClip.Id)), pendingRuns);
        Assert.Contains((TranscodeRunTypes.Transcode, "pending", R2ObjectKeys.Upload(pendingClip.Id)), pendingRuns);
    }

    [PostgresFact]
    public async Task ServerUpload_QueuesTranscode_AndMarksUploadFailedOnError()
    {
        await using TestUploads test = await TestUploads.CreateAsync();

        ClipsStatements.ClipRow uploaded = await test.AddClipAsync();
        using MemoryStream content = new(new byte[1024]);
        await test.Host.UploadAsync(uploaded.Id, content, content.Length, CancellationToken.None);

        Assert.Equal(1024, test.R2.Objects[R2ObjectKeys.Upload(uploaded.Id)]);
        Assert.Equal("uploaded", (await test.ClipAsync(uploaded.Id)).VideoState);
        Assert.Equal([(TranscodeRunTypes.Transcode, "pending", R2ObjectKeys.Upload(uploaded.Id))],
            await test.RunsAsync(uploaded.Id));

        ClipsStatements.ClipRow failed = await test.AddClipAsync();
        await Assert.ThrowsAsync<IOException>(() =>
            test.Host.UploadAsync(failed.Id, new FailingStream(), null, CancellationToken.None));

        Assert.Equal("upload_failed", (await test.ClipAsync(failed.Id)).VideoState);
        Assert.Empty(await test.RunsAsync(failed.Id));
        Assert.False(test.R2.Objects.ContainsKey(R2ObjectKeys.Upload(failed.Id)));
    }

    private static List<CompletedUploadPart> Parts(int count) =>
        Enumerable.Range(1, count).Select(number => new CompletedUploadPart(number, $"\"etag-{number}\"")).ToList();

    private static async Task RunFfmpegAsync(string arguments)
    {
        using System.Diagnostics.Process process = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo("ffmpeg", $"-hide_banner -loglevel error -y {arguments}")
            {
                RedirectStandardError = true
            })!;
        string error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, error);
    }

    private sealed class FailingStream : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("upload stream failed");

        public override int Read(Span<byte> buffer) => throw new IOException("upload stream failed");

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromException<int>(new IOException("upload stream failed"));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("upload stream failed"));
    }

    private sealed class FakeProbe : IUploadProbe
    {
        public UploadProbeResult Next { get; set; } = Video;
        public Exception? Throw { get; set; }
        public List<Uri> Probed { get; } = [];

        public Task<UploadProbeResult> ProbeAsync(Uri source, CancellationToken cancellationToken)
        {
            Probed.Add(source);
            return Throw is null ? Task.FromResult(Next) : Task.FromException<UploadProbeResult>(Throw);
        }
    }

    private sealed class TestUploads : IAsyncDisposable
    {
        private readonly NpgsqlConnection _connection;
        private readonly string _schema;
        private readonly R2Storage _storage;

        private TestUploads(NpgsqlDataSource dataSource, NpgsqlConnection connection, string schema)
        {
            DataSource = dataSource;
            _connection = connection;
            _schema = schema;
            _storage = R2.Storage();

            // One closed connection shared by the statements, as the request scope shares one in the API.
            NpgsqlConnection scoped = dataSource.CreateConnection();
            ClipsStatements clipsStatements = new(scoped);
            TranscodeStatements transcodeStatements = new(scoped);
            ClipVideoUpdateHandler updateHandler = new(
                clipsStatements,
                new LegendDetectionService(null!, null!, null!, null!, null!,
                    new FixedOptions<LegendDetectionOptions>(new LegendDetectionOptions { AutoDetect = false }),
                    null!, NullLogger<LegendDetectionService>.Instance),
                new ClipTranscriptionService(null!, null!, null!, null!, null!,
                    new FixedOptions<ClipTranscriptionOptions>(new ClipTranscriptionOptions { AutoQueue = false }),
                    null!, NullLogger<ClipTranscriptionService>.Instance),
                NullLogger<ClipVideoUpdateHandler>.Instance);
            Queue = new TranscodeQueue(transcodeStatements, updateHandler, _storage,
                new FixedOptions<TranscodingOptions>(new TranscodingOptions()), NullLogger<TranscodeQueue>.Instance);
            Host = new R2VideoHost(_storage, clipsStatements, transcodeStatements, Queue, Probe,
                TimeProvider.System, NullLogger<R2VideoHost>.Instance, StreamCache);
        }

        public Playback.RecordingStreamCachePurger StreamCache { get; } = new();

        public NpgsqlDataSource DataSource { get; }
        public FakeR2Client R2 { get; } = new();
        public FakeProbe Probe { get; } = new();
        public TranscodeQueue Queue { get; }
        public R2VideoHost Host { get; }

        public static async Task<TestUploads> CreateAsync()
        {
            DefaultTypeMap.MatchNamesWithUnderscores = true;
            string schema = $"r2_upload_test_{Guid.NewGuid():N}";
            await using (NpgsqlConnection admin = new(PostgresFactAttribute.ConnectionString))
            {
                await admin.OpenAsync();
                await admin.ExecuteAsync($"CREATE SCHEMA {schema}");
            }

            NpgsqlDataSource dataSource = ReelshelfDataSource.Create(
                $"{PostgresFactAttribute.ConnectionString};Search Path={schema}");
            NpgsqlConnection connection = await dataSource.OpenConnectionAsync();
            await connection.ExecuteAsync("CREATE TABLE app_user (id uuid PRIMARY KEY)");
            await TestClipSchema.CreateAsync(connection);
            await connection.ExecuteAsync(
                await File.ReadAllTextAsync(TestClipSchema.MigrationPath("V46__clip_creation.sql")));
            await connection.ExecuteAsync(
                await File.ReadAllTextAsync(TestClipSchema.MigrationPath("V71__clip_creation_length_seconds.sql")));
            return new TestUploads(dataSource, connection, schema);
        }

        /// <summary>The routing the endpoints use, with this R2 host.</summary>
        public ClipVideoHosts Hosts()
        {
            ServiceCollection services = new();
            services.AddKeyedSingleton<IClipVideoHost>(VideoHostNames.R2, Host);
            return new ClipVideoHosts(services.BuildServiceProvider());
        }

        public async Task<ClipsStatements.ClipRow> AddClipAsync(string videoState = "awaiting_upload",
            string videoHost = VideoHostNames.R2, long? fileSize = null, Guid? ownerId = null, int lengthSeconds = 60)
        {
            Guid clipId = Guid.NewGuid();
            Guid owner = ownerId ?? Guid.NewGuid();
            await _connection.ExecuteAsync(
                "INSERT INTO app_user (id) VALUES (@OwnerId) ON CONFLICT (id) DO NOTHING",
                new { OwnerId = owner });
            await _connection.ExecuteAsync("""
                INSERT INTO clip (id, owner_id, video_id, game_category_id, title, video_state, video_host, file_size, length)
                VALUES (@ClipId, @OwnerId, @ClipId, @GameCategoryId, 'Clip', @VideoState, @VideoHost, @FileSize, @Length)
                """, new
            {
                ClipId = clipId, OwnerId = owner, GameCategoryId = Guid.NewGuid(), VideoState = videoState,
                VideoHost = videoHost, FileSize = fileSize ?? FileSize, Length = lengthSeconds
            });
            await _connection.ExecuteAsync("""
                INSERT INTO clip_creation (owner_id, clip_id, length_seconds)
                VALUES (@OwnerId, @ClipId, @Length)
                """, new { OwnerId = owner, ClipId = clipId, Length = lengthSeconds });
            return await ClipAsync(clipId);
        }

        public async Task AddExistingClipAsync(Guid ownerId, int lengthSeconds)
        {
            await _connection.ExecuteAsync(
                "INSERT INTO app_user (id) VALUES (@OwnerId) ON CONFLICT (id) DO NOTHING",
                new { OwnerId = ownerId });
            Guid clipId = Guid.NewGuid();
            await _connection.ExecuteAsync("""
                INSERT INTO clip (id, owner_id, video_id, game_category_id, title, video_state, video_host, length)
                VALUES (@ClipId, @OwnerId, @ClipId, @GameCategoryId, 'Existing', 'ready', 'r2', @Length)
                """, new { ClipId = clipId, OwnerId = ownerId, GameCategoryId = Guid.NewGuid(), Length = lengthSeconds });
        }

        public Task<int> CreationCountAsync(Guid clipId) =>
            _connection.QuerySingleAsync<int>("SELECT COUNT(*)::int FROM clip_creation WHERE clip_id = @clipId",
                new { clipId });

        /// <summary>A clip waiting for its upload, with an open upload holding parts of these sizes from 1 up.</summary>
        public async Task<(ClipsStatements.ClipRow Clip, string UploadId)> AddUploadedPartsAsync(params long[] sizes)
        {
            ClipsStatements.ClipRow clip = await AddClipAsync();
            string uploadId = R2.Open(R2ObjectKeys.Upload(clip.Id));
            for (int index = 0; index < sizes.Length; index++)
            {
                R2.PutPart(uploadId, index + 1, sizes[index]);
            }

            return (clip, uploadId);
        }

        public async Task<ClipsStatements.ClipRow> ClipAsync(Guid clipId) =>
            (await new ClipsStatements(DataSource.CreateConnection()).GetClipById(clipId))!;

        public async Task<List<(string Type, string Status, string? SourceKey)>> RunsAsync(Guid clipId) =>
            (await _connection.QueryAsync<(string, string, string?)>(
                "SELECT type, status, input->>'source_key' FROM transcode_run WHERE clip_id = @ClipId",
                new { ClipId = clipId })).ToList();

        public async ValueTask DisposeAsync()
        {
            try
            {
                await _connection.ExecuteAsync($"DROP SCHEMA {_schema} CASCADE");
            }
            finally
            {
                _storage.Dispose();
                await _connection.DisposeAsync();
                await DataSource.DisposeAsync();
            }
        }
    }

    private sealed class FixedOptions<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}

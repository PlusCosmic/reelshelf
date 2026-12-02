using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Reelshelf.Plans;
using Xunit;

namespace Reelshelf.Test.Plans;

public class ClipExportProcessorTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    private static (ClipExportProcessor Processor, FakeExportQueue Queue, ClipExportBuilderTests.FakeStorage Storage,
        ClipExportBuilderTests.FakeVideos Videos, OverLimitSweeperTests.FakeSender Sender) Build(string reason)
    {
        FakeExportQueue queue = new(reason);
        ClipExportBuilderTests.FakeStorage storage = new();
        ClipExportBuilderTests.FakeVideos videos = new();
        OverLimitSweeperTests.FakeSender sender = new();
        OverLimitSweeperTests.FakeAccounts accounts = new(new OverLimitSweeperTests.Clock());
        ClipExportProcessor processor = new(queue,
            new ClipExportBuilder(videos, storage, NullLogger<ClipExportBuilder>.Instance), storage, accounts, sender,
            new OverLimitSweeperTests.FixedOptions(new PlanOptions()),
            new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["FrontendOrigin"] = "https://reelshelf.test" }).Build(),
            TimeProvider.System, NullLogger<ClipExportProcessor>.Instance);
        return (processor, queue, storage, videos, sender);
    }

    [Fact]
    public async Task AGraceExport_IsMadeUnderItsLeaseMarkedReadyAndMailed()
    {
        var (processor, queue, storage, videos, sender) = Build(ClipExportReasons.GraceEnded);
        videos.Bytes[queue.Clip.Id] = new byte[2_000];

        Assert.True(await processor.ProcessNextAsync(CancellationToken.None));

        ClipExportPart part = Assert.Single(queue.CompletedParts!);
        Assert.Equal(1, part.ClipCount);
        Assert.Equal([$"exports/{UserId}/{queue.Current.Id}/{queue.Current.LeaseId}/reelshelf-clips-1.zip"],
            storage.Objects.Keys);
        Assert.True(queue.ExpiresAt > DateTimeOffset.UtcNow.AddDays(27));
        Assert.Contains("deleted from Reelshelf", Assert.Single(sender.Sent).Text);
        Assert.False(await processor.ProcessNextAsync(CancellationToken.None));
    }

    [Fact]
    public async Task AFailedAttempt_IsRetried_UntilItRunsOutOfAttempts()
    {
        var (processor, queue, storage, videos, sender) = Build(ClipExportReasons.Requested);
        videos.Bytes[queue.Clip.Id] = new byte[200_000];
        storage.FailAfterBytes = 10;

        await processor.ProcessNextAsync(CancellationToken.None);
        Assert.Equal(TimeSpan.FromMinutes(10), queue.RetryAfter);
        Assert.Empty(storage.Objects);

        queue.Attempts = new PlanOptions().ExportMaxAttempts;
        await processor.ProcessNextAsync(CancellationToken.None);
        Assert.True(queue.FailedForGood);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task LeaseLossDuringHeartbeatOrComplete_DropsOnlyOwnParts_AndMailFailureLeavesReadyExportIntact()
    {
        // Lease lost on heartbeat: stops, drops only this run's prefix, leaves other run's objects alone.
        var (hbProcessor, hbQueue, hbStorage, hbVideos, hbSender) = Build(ClipExportReasons.GraceEnded);
        hbVideos.Bytes[hbQueue.Clip.Id] = new byte[2_000];
        string otherHeartbeatRun = ExportParts.Key(hbQueue.Current with { LeaseId = Guid.NewGuid() }, 1);
        hbStorage.Objects[otherHeartbeatRun] = [1, 2, 3];
        hbQueue.LoseLeaseOnHeartbeat = true;

        Assert.True(await hbProcessor.ProcessNextAsync(CancellationToken.None));
        Assert.Null(hbQueue.CompletedParts);
        Assert.False(hbQueue.FailedForGood);
        Assert.Null(hbQueue.RetryAfter);
        Assert.Empty(hbSender.Sent);
        Assert.Equal([otherHeartbeatRun], hbStorage.Objects.Keys);

        // Lease lost at Complete(): uploads finished, Complete() returns false, only this run's parts are deleted.
        var (completeProcessor, completeQueue, completeStorage, completeVideos, completeSender) =
            Build(ClipExportReasons.GraceEnded);
        completeVideos.Bytes[completeQueue.Clip.Id] = new byte[2_000];
        string otherCompleteRun = ExportParts.Key(completeQueue.Current with { LeaseId = Guid.NewGuid() }, 1);
        completeStorage.Objects[otherCompleteRun] = [4, 5, 6];
        completeQueue.LoseLeaseOnComplete = true;

        Assert.True(await completeProcessor.ProcessNextAsync(CancellationToken.None));
        Assert.Null(completeQueue.CompletedParts);
        Assert.False(completeQueue.FailedForGood);
        Assert.Null(completeQueue.RetryAfter);
        Assert.Empty(completeSender.Sent);
        Assert.Equal([otherCompleteRun], completeStorage.Objects.Keys);

        // Mail failure AFTER Complete(): export stays ready and its uploaded parts are NOT deleted or failed.
        var (mailProcessor, mailQueue, mailStorage, mailVideos, mailSender) = Build(ClipExportReasons.GraceEnded);
        mailVideos.Bytes[mailQueue.Clip.Id] = new byte[2_000];
        mailSender.ThrowOnSend = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => mailProcessor.ProcessNextAsync(CancellationToken.None));
        Assert.NotNull(mailQueue.CompletedParts);
        Assert.False(mailQueue.FailedForGood);
        Assert.Single(mailStorage.Objects);
    }

    [Fact]
    public async Task ExpireAsync_DeletesOnlyExpiredExportPrefixes()
    {
        var (processor, queue, storage, _, _) = Build(ClipExportReasons.Requested);
        Guid expiredAId = Guid.NewGuid();
        Guid expiredBId = Guid.NewGuid();
        Guid liveId = Guid.NewGuid();

        ClipExport expiredA = new(expiredAId, UserId, ClipExportReasons.Requested, ClipExportStatuses.Expired, [], [],
            1, null, DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-30),
            DateTimeOffset.UtcNow.AddDays(-1), Guid.NewGuid());
        ClipExport expiredB = new(expiredBId, UserId, ClipExportReasons.GraceEnded, ClipExportStatuses.Expired, [], [],
            1, null, DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-30),
            DateTimeOffset.UtcNow.AddDays(-2), null);
        ClipExport live = new(liveId, UserId, ClipExportReasons.Requested, ClipExportStatuses.Ready, [], [], 1, null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(27), Guid.NewGuid());

        string expiredAKey = ExportParts.Key(expiredA, 1);
        string expiredBKey = ExportParts.Key(expiredB, 1);
        string liveKey = ExportParts.Key(live, 1);
        storage.Objects[expiredAKey] = [1];
        storage.Objects[expiredBKey] = [2];
        storage.Objects[liveKey] = [3];
        queue.ExpiredExports.AddRange([expiredA, expiredB]);

        await processor.ExpireAsync();

        Assert.Equal([liveKey], storage.Objects.Keys);
    }

    internal sealed class FakeExportQueue(string reason) : IClipExportStore
    {
        public ExportClipRow Clip { get; } = new()
        {
            Id = Guid.NewGuid(), Title = "Triple", GameName = "Apex", CreatedAt = DateTimeOffset.UtcNow, StorageSize = 2_000,
            VideoState = "ready"
        };

        public int Attempts { get; set; } = 1;
        public bool Waiting { get; private set; } = true;
        public IReadOnlyList<ClipExportPart>? CompletedParts { get; private set; }
        public DateTimeOffset? ExpiresAt { get; private set; }
        public TimeSpan? RetryAfter { get; private set; }
        public bool FailedForGood { get; private set; }
        public bool LoseLeaseOnHeartbeat { get; set; }
        public bool LoseLeaseOnComplete { get; set; }
        public List<ClipExport> ExpiredExports { get; } = [];

        public ClipExport Current { get; private set; } = new(Guid.NewGuid(), UserId, reason,
            ClipExportStatuses.Running, [], [], 1, null, DateTimeOffset.UtcNow, null, null, Guid.NewGuid());

        public Task<ClipExport?> Claim(TimeSpan staleAfter, int maxAttempts)
        {
            Current = Current with { ClipIds = [Clip.Id], Attempts = Attempts, LeaseId = Guid.NewGuid() };
            return Task.FromResult(Waiting ? Current : null);
        }

        public Task<List<ExportClipRow>> GetExportClips(Guid userId, IReadOnlyCollection<Guid> clipIds) =>
            Task.FromResult(new List<ExportClipRow> { Clip });

        public Task<bool> Heartbeat(Guid exportId, Guid leaseId) =>
            Task.FromResult(!LoseLeaseOnHeartbeat && leaseId == Current.LeaseId);

        public Task<bool> Complete(Guid exportId, Guid leaseId, IReadOnlyList<ClipExportPart> parts,
            DateTimeOffset expiresAt)
        {
            if (LoseLeaseOnHeartbeat || LoseLeaseOnComplete || leaseId != Current.LeaseId)
            {
                return Task.FromResult(false);
            }

            (CompletedParts, ExpiresAt, Waiting) = (parts, expiresAt, false);
            return Task.FromResult(true);
        }

        public Task<bool> Fail(Guid exportId, Guid leaseId, string error, TimeSpan? retryAfter)
        {
            if (LoseLeaseOnHeartbeat || LoseLeaseOnComplete || leaseId != Current.LeaseId)
            {
                return Task.FromResult(false);
            }

            RetryAfter = retryAfter;
            FailedForGood = retryAfter is null;
            Waiting = !FailedForGood;
            return Task.FromResult(true);
        }

        public Task<Guid?> Create(Guid userId, string reason, IReadOnlyCollection<Guid> clipIds) =>
            throw new NotSupportedException();
        public Task<List<ClipExport>> GetForUser(Guid userId) => throw new NotSupportedException();
        public Task<ClipExport?> Get(Guid exportId) => throw new NotSupportedException();
        public Task<List<ClipExport>> ExpireDue() => Task.FromResult(ExpiredExports.ToList());
    }
}

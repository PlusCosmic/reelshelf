using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Reelshelf.Billing;
using Reelshelf.Email;
using Reelshelf.FeatureFlags;
using Reelshelf.Games;
using Reelshelf.Plans;
using Reelshelf.Users;
using Reelshelf.Video;
using Xunit;

namespace Reelshelf.Test.Users;

public class AccountDeletionServiceTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    private static (AccountDeletionService Service, FakeStore Store, FakeVideoHost Host, FakeSender Sender,
        AccountDeletionSignal Signal, FakeSubscriptions Subscriptions, FakeExportStorage Exports,
        FakePostHogPeople PostHog, List<string> Order) Build(string? email = "harry@example.com")
    {
        List<string> order = [];
        FakeStore store = new(order) { Email = email };
        FakeVideoHost host = new(order);
        ServiceCollection services = new();
        services.AddKeyedSingleton<IClipVideoHost>(VideoHostNames.R2, host);
        ClipVideoHosts hosts = new(services.BuildServiceProvider());
        FakeSender sender = new();
        AccountDeletionSignal signal = new();
        FakeSubscriptions subscriptions = new(order);
        FakeExportStorage exports = new(order);
        FakePostHogPeople posthog = new(order);
        AccountDeletionService service = new(store, hosts, sender, signal, subscriptions, exports, posthog,
            NullLogger<AccountDeletionService>.Instance);
        return (service, store, host, sender, signal, subscriptions, exports, posthog, order);
    }

    [Fact]
    public void IsConfirmed_RequiresExactPhraseIgnoringCaseAndWhitespace()
    {
        Assert.True(AccountDeletionService.IsConfirmed("delete my account"));
        Assert.True(AccountDeletionService.IsConfirmed("  Delete My Account "));
        Assert.False(AccountDeletionService.IsConfirmed("delete"));
        Assert.False(AccountDeletionService.IsConfirmed(""));
        Assert.False(AccountDeletionService.IsConfirmed(null));
    }

    [Fact]
    public async Task Request_MarksEmailsWakesOnce_AndHandlesMissingEmail()
    {
        var (service, store, _, sender, signal, _, _, _, _) = Build();

        await service.Request(UserId);
        Assert.True(store.Marked);
        EmailMessage message = Assert.Single(sender.Sent);
        Assert.Equal("harry@example.com", message.To);
        Assert.Contains("being deleted", message.Subject);
        Assert.True(await signal.WaitAsync(TimeSpan.Zero, CancellationToken.None));

        // Second request for an already-marked account is a no-op.
        await service.Request(UserId);
        Assert.Single(sender.Sent);
        Assert.False(await signal.WaitAsync(TimeSpan.Zero, CancellationToken.None));

        // An account without an email is still marked and wakes the worker.
        var (noEmailService, noEmailStore, _, noEmailSender, noEmailSignal, _, _, _, _) = Build(email: null);
        await noEmailService.Request(UserId);
        Assert.True(noEmailStore.Marked);
        Assert.Empty(noEmailSender.Sent);
        Assert.True(await noEmailSignal.WaitAsync(TimeSpan.Zero, CancellationToken.None));
    }

    [Fact]
    public async Task Request_AfterAppleAccountDeleted_SkipsMailToTheDeadRelayAddressOnly()
    {
        var (relayService, relayStore, _, relaySender, relaySignal, _, _, _, _) =
            Build(email: "abc123@PrivateRelay.AppleID.com");
        await relayService.Request(UserId, AccountDeletionReason.AppleAccountDeleted);
        Assert.True(relayStore.Marked);
        Assert.Empty(relaySender.Sent);
        Assert.True(await relaySignal.WaitAsync(TimeSpan.Zero, CancellationToken.None));

        // A real address still hears about it, as does a relay address when the owner asked.
        var (service, _, _, sender, _, _, _, _, _) = Build(email: "harry@example.com");
        await service.Request(UserId, AccountDeletionReason.AppleAccountDeleted);
        Assert.Equal("harry@example.com", Assert.Single(sender.Sent).To);

        var (ownerService, _, _, ownerSender, _, _, _, _, _) = Build(email: "abc123@privaterelay.appleid.com");
        await ownerService.Request(UserId);
        Assert.Single(ownerSender.Sent);
    }

    [Fact]
    public async Task Request_WakesTokenRevocationOnlyWhenATokenWasQueued()
    {
        TokenRevocationSignal revocation = new();
        ServiceCollection services = new();
        ClipVideoHosts hosts = new(services.BuildServiceProvider());
        AccountDeletionService Service(FakeStore store) => new(store, hosts, new FakeSender(), new AccountDeletionSignal(),
            new FakeSubscriptions([]), new FakeExportStorage([]), new FakePostHogPeople([]),
            NullLogger<AccountDeletionService>.Instance, revocation);

        await Service(new FakeStore([]) { QueuesRevocation = false }).Request(UserId);
        Assert.False(await revocation.WaitAsync(TimeSpan.Zero, CancellationToken.None));

        await Service(new FakeStore([]) { QueuesRevocation = true }).Request(UserId);
        Assert.True(await revocation.WaitAsync(TimeSpan.Zero, CancellationToken.None));
    }

    [Fact]
    public async Task Process_ExecutesFullDeletionInStrictOrder()
    {
        var (service, store, host, _, _, subscriptions, exports, posthog, order) = Build();
        store.AddClips(3);
        string ownExport = ExportParts.Key(UserId, Guid.NewGuid(), 1);
        string otherExport = ExportParts.Key(Guid.NewGuid(), Guid.NewGuid(), 1);
        exports.Objects[ownExport] = [1];
        exports.Objects[otherExport] = [2];
        await service.Request(UserId);

        Assert.True(await service.Process(UserId, CancellationToken.None));

        Assert.Equal([UserId], subscriptions.Cancelled);
        Assert.Equal(3, host.DeletedVideos.Count);
        Assert.Empty(store.Clips);
        Assert.Equal([otherExport], exports.Objects.Keys);
        Assert.Equal([UserId], posthog.Deleted);
        Assert.True(store.AccountDeleted);

        // Strict execution order: subscriptions -> videos -> clip rows -> exports -> PostHog -> account row.
        Assert.Equal(["subscriptions", "video", "video", "video", "clips", "exports", "posthog", "account"], order);
    }

    [Fact]
    public async Task Process_WhenCancellingSubscriptionsFails_DeletesNothingAndRecoversNextPass()
    {
        var (service, store, host, _, _, subscriptions, _, _, _) = Build();
        subscriptions.Fail = true;
        store.AddClips(2);
        await service.Request(UserId);

        Assert.False(await service.Process(UserId, CancellationToken.None));
        Assert.Equal(2, store.Clips.Count);
        Assert.Empty(host.DeletedVideos);
        Assert.False(store.AccountDeleted);

        subscriptions.Fail = false;
        Assert.True(await service.Process(UserId, CancellationToken.None));
        Assert.True(store.AccountDeleted);
    }

    [Fact]
    public async Task Process_WhenAVideoDeleteFails_KeepsThatClipAndRecoversNextPass()
    {
        var (service, store, host, _, _, _, _, _, _) = Build();
        store.AddClips(3);
        OwnedClipVideo failing = store.Clips[1];
        host.FailingVideos.Add(failing.VideoId);
        await service.Request(UserId);

        Assert.False(await service.Process(UserId, CancellationToken.None));
        Assert.Equal(failing, Assert.Single(store.Clips));
        Assert.False(store.AccountDeleted);

        host.FailingVideos.Clear();
        Assert.True(await service.Process(UserId, CancellationToken.None));
        Assert.Empty(store.Clips);
        Assert.True(store.AccountDeleted);
    }

    [Fact]
    public async Task Process_WhenExportOrPostHogDeleteFails_KeepsAccount_AndPropagatesCancellation()
    {
        // Export deletion failure stops before PostHog and keeps the account.
        var (service, store, _, _, _, _, exports, posthog, _) = Build();
        exports.Fail = true;
        await service.Request(UserId);
        Assert.False(await service.Process(UserId, CancellationToken.None));
        Assert.Empty(posthog.Deleted);
        Assert.False(store.AccountDeleted);

        // PostHog deletion failure keeps the account for the next pass.
        exports.Fail = false;
        posthog.Fail = true;
        Assert.False(await service.Process(UserId, CancellationToken.None));
        Assert.False(store.AccountDeleted);

        // Cancellation propagates instead of being swallowed as a retryable false.
        posthog.Fail = false;
        posthog.ThrowCanceled = true;
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            service.Process(UserId, CancellationToken.None));
        Assert.False(store.AccountDeleted);
    }

    [Fact]
    public async Task Process_WhenAClipAppearsMidPass_LeavesTheAccountForTheNextPass()
    {
        var (service, store, host, _, _, _, _, _, _) = Build();
        store.AddClips(2);
        await service.Request(UserId);

        // An upload already in flight reserves a clip after the clip list was read.
        OwnedClipVideo late = new(Guid.NewGuid(), Guid.NewGuid(), VideoHostNames.R2);
        store.OnClipsDeleted = () => store.Clips.Add(late);

        Assert.False(await service.Process(UserId, CancellationToken.None));
        Assert.False(store.AccountDeleted);

        store.OnClipsDeleted = null;
        Assert.True(await service.Process(UserId, CancellationToken.None));
        Assert.Contains(late.VideoId, host.DeletedVideos);
        Assert.True(store.AccountDeleted);
    }

    [Fact]
    public async Task Process_WhileHeldForReviewOrEvidencePending_CancelsSubscriptionsAndWaitsUntilCleared()
    {
        var (service, store, host, _, _, subscriptions, exports, _, _) = Build();
        exports.Objects[ExportParts.Key(UserId, Guid.NewGuid(), 1)] = [1];
        store.AddClips(3);
        await service.Request(UserId);
        OwnedClipVideo reported = store.Clips[0];
        store.HeldClips.Add(reported.ClipId);

        // Held by open report: cancels subscriptions but deletes no videos, clips, exports, or account.
        Assert.False(await service.Process(UserId, CancellationToken.None));
        Assert.False(await service.Process(UserId, CancellationToken.None));
        Assert.Equal([UserId, UserId], subscriptions.Cancelled);
        Assert.Equal(3, store.Clips.Count);
        Assert.Empty(host.DeletedVideos);
        Assert.Single(exports.Objects);
        Assert.False(store.AccountDeleted);

        // Admin removes the reported clip; evidence copy is still pending -> still deletes nothing.
        store.Clips.Remove(reported);
        store.HeldClips.Clear();
        store.EvidencePending = true;
        Assert.False(await service.Process(UserId, CancellationToken.None));
        Assert.Equal(2, store.Clips.Count);
        Assert.Empty(host.DeletedVideos);

        // Evidence copy finishes -> remaining clips, exports, and account are deleted (reported video untouched).
        store.EvidencePending = false;
        Assert.True(await service.Process(UserId, CancellationToken.None));
        Assert.DoesNotContain(reported.VideoId, host.DeletedVideos);
        Assert.Equal(2, host.DeletedVideos.Count);
        Assert.Empty(exports.Objects);
        Assert.True(store.AccountDeleted);
    }

    [Fact]
    public async Task Process_WhenAReportIsFiledMidPass_StopsBeforeTheNextBatchAndKeepsTheHeldClip()
    {
        var (service, store, host, _, _, _, _, _, _) = Build();
        store.AddClips(50);
        await service.Request(UserId);
        OwnedClipVideo late = store.Clips[^1];
        // Filed while the first batch of videos goes, just after the check at the start of the pass.
        store.AfterHoldCheck = checks =>
        {
            if (checks == 0)
            {
                store.HeldClips.Add(late.ClipId);
            }
        };

        Assert.False(await service.Process(UserId, CancellationToken.None));

        Assert.Equal(20, host.DeletedVideos.Count);
        Assert.Equal(30, store.Clips.Count);
        Assert.Contains(late, store.Clips);
        Assert.DoesNotContain(late.VideoId, host.DeletedVideos);
        Assert.False(store.AccountDeleted);
    }

    private sealed class FakePostHogPeople(List<string> order) : IPostHogPeople
    {
        public bool Fail { get; set; }
        public bool ThrowCanceled { get; set; }
        public List<Guid> Deleted { get; } = [];

        public Task IdentifyAsync(IReadOnlyList<FeatureFlagSubject> subjects, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task DeleteAsync(Guid accountId, CancellationToken cancellationToken)
        {
            if (ThrowCanceled)
            {
                throw new OperationCanceledException();
            }

            if (Fail)
            {
                throw new HttpRequestException("PostHog is down");
            }

            order.Add("posthog");
            Deleted.Add(accountId);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSubscriptions(List<string> order) : IAccountSubscriptions
    {
        public bool Fail { get; set; }
        public List<Guid> Cancelled { get; } = [];

        public Task CancelAllAsync(Guid userId, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new InvalidOperationException("Stripe is down");
            }

            order.Add("subscriptions");
            Cancelled.Add(userId);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeExportStorage(List<string> order) : IExportStorage
    {
        public Dictionary<string, byte[]> Objects { get; } = [];
        public bool Fail { get; set; }
        public bool IsConfigured => true;

        public Task UploadAsync(string key, Stream content, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task DeletePrefixAsync(string prefix)
        {
            if (Fail)
            {
                throw new IOException("R2 is down");
            }

            order.Add("exports");
            foreach (string key in Objects.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            {
                Objects.Remove(key);
            }

            return Task.CompletedTask;
        }

        public string DownloadUrl(string key, string fileName) => $"https://r2.test/{key}";
    }

    private sealed class FakeStore(List<string> order) : IAccountDeletionStore
    {
        public string? Email { get; init; }
        public bool QueuesRevocation { get; init; }
        public bool Marked { get; private set; }
        public bool AccountDeleted { get; private set; }
        public List<OwnedClipVideo> Clips { get; } = [];
        public Action? OnClipsDeleted { get; set; }
        public HashSet<Guid> HeldClips { get; } = [];
        public bool EvidencePending { get; set; }
        public Action<int>? AfterHoldCheck { get; set; }

        private int _holdChecks;

        public void AddClips(int count, string videoHost = VideoHostNames.R2)
        {
            for (int i = 0; i < count; i++)
            {
                Clips.Add(new OwnedClipVideo(Guid.NewGuid(), Guid.NewGuid(), videoHost));
            }
        }

        public Task<AccountDeletionRequest?> MarkForDeletion(Guid userId)
        {
            if (Marked)
            {
                return Task.FromResult<AccountDeletionRequest?>(null);
            }

            Marked = true;
            return Task.FromResult<AccountDeletionRequest?>(new AccountDeletionRequest(Email, QueuesRevocation));
        }

        public Task<List<Guid>> GetAccountsPendingDeletion() =>
            Task.FromResult(Marked && !AccountDeleted ? new List<Guid> { UserId } : []);

        public Task<List<OwnedClipVideo>> GetClipVideos(Guid userId) => Task.FromResult(Clips.ToList());

        public Task<bool> IsHeldForReview(Guid userId)
        {
            bool held = EvidencePending || Clips.Any(clip => HeldClips.Contains(clip.ClipId));
            AfterHoldCheck?.Invoke(_holdChecks++);
            return Task.FromResult(held);
        }

        public Task DeleteClips(Guid userId, IReadOnlyCollection<Guid> clipIds)
        {
            order.Add("clips");
            Clips.RemoveAll(clip => clipIds.Contains(clip.ClipId) && !HeldClips.Contains(clip.ClipId));
            OnClipsDeleted?.Invoke();
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAccountIfEmpty(Guid userId)
        {
            if (!Marked || Clips.Count > 0 || EvidencePending)
            {
                return Task.FromResult(false);
            }

            order.Add("account");
            AccountDeleted = true;
            return Task.FromResult(true);
        }
    }

    private sealed class FakeVideoHost(List<string> order) : IClipVideoHost
    {
        private readonly Lock _lock = new();
        public List<Guid> DeletedVideos { get; } = [];
        public HashSet<Guid> FailingVideos { get; } = [];

        public Task DeleteVideoAsync(Guid videoId)
        {
            if (FailingVideos.Contains(videoId))
            {
                throw new HttpRequestException("Storage is down");
            }

            lock (_lock)
            {
                order.Add("video");
                DeletedVideos.Add(videoId);
            }

            return Task.CompletedTask;
        }

        public Task<HostedVideo> CreateVideoAsync(Guid clipId, Guid ownerId, GameCategory gameCategory, string title) =>
            throw new NotSupportedException();

        public Task<UploadTarget> CreateUploadTargetAsync(HostedVideo video, string title, long fileSize) =>
            throw new NotSupportedException();

        public Task UploadAsync(Guid videoId, Stream content, long? contentLength, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<HostedVideoInfo?> GetVideoAsync(Guid videoId) => throw new NotSupportedException();
    }

    private sealed class FakeSender : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }
}

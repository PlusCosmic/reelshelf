using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Reelshelf.Billing;
using Reelshelf.Email;
using Reelshelf.Plans;
using Xunit;

namespace Reelshelf.Test.Plans;

public class OverLimitSweeperTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-11-01T09:00:00Z");

    private sealed class World
    {
        public Clock Time { get; } = new();
        public FakeAccounts Accounts { get; }
        public FakePlans Plans { get; } = new();
        public FakeExports Exports { get; } = new();
        public FakeDeleter Deleter { get; } = new();
        public FakeSender Sender { get; } = new();

        public World()
        {
            Accounts = new FakeAccounts(Time);
            Deleter.Accounts = Accounts;
        }

        public OverLimitSweeper Sweeper => new(Accounts, Plans, Exports, Deleter, Sender,
            new FixedOptions(new PlanOptions()),
            new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["FrontendOrigin"] = "https://reelshelf.test" }).Build(),
            Time, NullLogger<OverLimitSweeper>.Instance);

        /// <summary>A Free account with <paramref name="count"/> 60-second clips, a day apart, the newest last.</summary>
        public void HasClips(int count, AccountTier tier = AccountTier.Free, int lengthSeconds = 60)
        {
            Accounts.Clips = Enumerable.Range(0, count)
                .Select(day => new OwnedClip(Guid.NewGuid(), $"clip {day}", Start.AddDays(-count + day), null, "Apex",
                    LengthSeconds: lengthSeconds))
                .ToList();
            Plans.Tier = tier;
            Plans.Count = () => Accounts.Clips.Count;
            Plans.UsedSeconds = () => Accounts.Clips.Sum(clip => clip.BillableSeconds);
        }

        public Task SweepAsync() => Sweeper.SweepAccountAsync(UserId, CancellationToken.None);
    }

    [Fact]
    public async Task GraceTimeline_NoOpsWithinLimit_StartsWarnsExportsAndDeletesOnceReady()
    {
        World withinLimit = new();
        withinLimit.HasClips(100);
        await withinLimit.SweepAsync();
        Assert.Null(withinLimit.Accounts.Since);
        Assert.Empty(withinLimit.Sender.Sent);

        World world = new();
        world.HasClips(103);
        List<Guid> oldest = world.Accounts.Clips.Take(3).Select(clip => clip.Id).ToList();

        // Day 0: starts grace and mails once.
        await world.SweepAsync();
        await world.SweepAsync();
        Assert.Equal(Start, world.Accounts.Since);
        EmailMessage started = Assert.Single(world.Sender.Sent);
        Assert.Contains("3 clips (3 min) are over its limit", started.Text);
        Assert.Contains("15 November 2026", started.Text);
        Assert.Contains("https://reelshelf.test/plan", started.Text);

        // Day 10: still too early for warning; Day 11 (3 days before end): warns once.
        world.Time.Advance(TimeSpan.FromDays(10));
        await world.SweepAsync();
        Assert.Single(world.Sender.Sent);

        world.Time.Advance(TimeSpan.FromDays(1));
        await world.SweepAsync();
        await world.SweepAsync();
        Assert.Equal(2, world.Sender.Sent.Count);
        Assert.Contains("will be deleted on 15 November 2026", world.Sender.Sent[1].Subject);

        // Day 14: grace ended -> creates export, waits while pending, deletes only once ready, then ends grace.
        world.Time.Advance(TimeSpan.FromDays(3));
        await world.SweepAsync();
        ClipExport export = Assert.Single(world.Exports.All);
        Assert.Equal(ClipExportReasons.GraceEnded, export.Reason);
        Assert.Equal(oldest.Order(), export.ClipIds.Order());
        Assert.Empty(world.Deleter.Deleted);

        await world.SweepAsync();
        Assert.Single(world.Exports.All);
        Assert.Empty(world.Deleter.Deleted);

        world.Exports.SetStatus(export.Id, ClipExportStatuses.Ready);
        await world.SweepAsync();
        Assert.Equal(oldest.Order(), world.Deleter.Deleted.Order());
        Assert.Null(world.Accounts.Since);
    }

    [Fact]
    public async Task UpgradingDuringTheGrace_EndsIt_AndNothingIsDeleted()
    {
        World world = new();
        world.HasClips(130);
        await world.SweepAsync();

        world.Plans.Tier = AccountTier.Plus;
        world.Time.Advance(TimeSpan.FromDays(20));
        await world.SweepAsync();

        Assert.Null(world.Accounts.Since);
        Assert.Empty(world.Exports.All);
        Assert.Empty(world.Deleter.Deleted);
    }

    [Fact]
    public async Task FailedExport_DeletesNothing_WhileExpiredExportStartsAFreshOne()
    {
        World world = new();
        world.HasClips(101);
        await world.SweepAsync();
        world.Time.Advance(TimeSpan.FromDays(15));
        await world.SweepAsync();
        world.Exports.SetStatus(world.Exports.All[0].Id, ClipExportStatuses.Failed);

        await world.SweepAsync();
        Assert.Empty(world.Deleter.Deleted);
        Assert.Single(world.Exports.All);
        Assert.NotNull(world.Accounts.Since);

        // Once the latest grace export is expired, the next pass creates a new pending export instead of deleting.
        world.Exports.SetStatus(world.Exports.All[0].Id, ClipExportStatuses.Expired);
        await world.SweepAsync();
        Assert.Equal(2, world.Exports.All.Count);
        Assert.Equal(ClipExportStatuses.Pending, world.Exports.All[^1].Status);
        Assert.Empty(world.Deleter.Deleted);
    }

    [Fact]
    public async Task ClipsPickedAfterExport_AreKept_BothForFullSwapAndPartialSwap()
    {
        // Full swap: the one exported clip is picked, so nothing is deleted and the displaced clip is exported next.
        World fullSwap = new();
        fullSwap.HasClips(101);
        OwnedClip oldest = fullSwap.Accounts.Clips[0];
        OwnedClip secondOldest = fullSwap.Accounts.Clips[1];
        await fullSwap.SweepAsync();
        fullSwap.Time.Advance(TimeSpan.FromDays(14));
        await fullSwap.SweepAsync();
        fullSwap.Exports.SetStatus(fullSwap.Exports.All[0].Id, ClipExportStatuses.Ready);

        fullSwap.Accounts.Clips[0] = oldest with { KeptAt = fullSwap.Time.GetUtcNow() };
        await fullSwap.SweepAsync();
        Assert.Empty(fullSwap.Deleter.Deleted);
        Assert.Equal([secondOldest.Id], fullSwap.Exports.All[^1].ClipIds);

        fullSwap.Exports.SetStatus(fullSwap.Exports.All[^1].Id, ClipExportStatuses.Ready);
        await fullSwap.SweepAsync();
        Assert.Equal([secondOldest.Id], fullSwap.Deleter.Deleted);

        // Partial swap: 2 clips over, 1 of them is picked after export -> only the unpicked one is deleted, grace stays open.
        World partial = new();
        partial.HasClips(102);
        OwnedClip first = partial.Accounts.Clips[0];
        OwnedClip second = partial.Accounts.Clips[1];
        await partial.SweepAsync();
        partial.Time.Advance(TimeSpan.FromDays(14));
        await partial.SweepAsync();
        partial.Exports.SetStatus(partial.Exports.All[0].Id, ClipExportStatuses.Ready);

        partial.Accounts.Clips[0] = first with { KeptAt = partial.Time.GetUtcNow() };
        await partial.SweepAsync();
        Assert.Equal([second.Id], partial.Deleter.Deleted);
        Assert.NotNull(partial.Accounts.Since);
    }

    [Fact]
    public async Task SweepAsync_IsolatesAccountFailures_AndPropagatesCancellation()
    {
        World world = new();
        world.HasClips(105);
        Guid brokenUser = Guid.NewGuid();
        Guid healthyUser = UserId;
        world.Accounts.AccountsToCheck = [brokenUser, healthyUser];
        world.Plans.FailForUser = brokenUser;

        await world.Sweeper.SweepAsync(CancellationToken.None);

        Assert.Equal(Start, world.Accounts.Since);
        Assert.Single(world.Sender.Sent);

        using CancellationTokenSource cts = new();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => world.Sweeper.SweepAsync(cts.Token));
    }

    internal sealed class FakeAccounts(Clock time) : IPlanEnforcementStore
    {
        public string? Email { get; set; } = "harry@example.com";
        public List<Guid> AccountsToCheck { get; set; } = [UserId];
        public List<OwnedClip> Clips { get; set; } = [];
        public DateTimeOffset? Since { get; private set; }
        public DateTimeOffset? WarnedAt { get; private set; }

        public Task<List<Guid>> GetAccountsToCheck(int smallestLimitSeconds) => Task.FromResult(AccountsToCheck.ToList());

        public Task<OverLimitState> GetState(Guid userId) =>
            Task.FromResult(new OverLimitState(Email, Since, WarnedAt));

        public Task<bool> StartGrace(Guid userId)
        {
            if (Since is not null)
            {
                return Task.FromResult(false);
            }

            Since = Now;
            WarnedAt = null;
            return Task.FromResult(true);
        }

        public Task EndGrace(Guid userId)
        {
            Since = null;
            WarnedAt = null;
            return Task.CompletedTask;
        }

        public Task<bool> MarkGraceWarned(Guid userId)
        {
            if (WarnedAt is not null)
            {
                return Task.FromResult(false);
            }

            WarnedAt = Now;
            return Task.FromResult(true);
        }

        public Task<List<OwnedClip>> GetOwnedClips(Guid userId) => Task.FromResult(Clips.ToList());

        public Task<bool> SetKept(Guid userId, Guid clipId, bool keep) => throw new NotSupportedException();

        private DateTimeOffset Now => time.GetUtcNow();
    }

    internal sealed class FakePlans : IAccountPlans
    {
        public AccountTier Tier { get; set; } = AccountTier.Free;
        public Func<int> Count { get; set; } = () => 0;
        public Func<int> UsedSeconds { get; set; } = () => 0;
        public Guid? FailForUser { get; set; }

        public Task<AccountPlan> GetPlan(Guid userId)
        {
            if (userId == FailForUser)
            {
                throw new InvalidOperationException("plan lookup failed");
            }

            return Task.FromResult(new AccountPlan(Tier, TierLimits.For(Tier), Count(), 0, UsedSeconds(), 0, 0));
        }
    }

    internal sealed class FakeExports : IClipExportStore
    {
        public List<ClipExport> All { get; } = [];
        public void SetStatus(Guid id, string status)
        {
            int index = All.FindIndex(export => export.Id == id);
            All[index] = All[index] with { Status = status };
        }

        public Task<Guid?> Create(Guid userId, string reason, IReadOnlyCollection<Guid> clipIds)
        {
            if (All.Any(other => other.UserId == userId && other.Reason == reason &&
                    ClipExportStatuses.IsActive(other.Status)))
            {
                return Task.FromResult<Guid?>(null);
            }

            ClipExport export = new(Guid.NewGuid(), userId, reason, ClipExportStatuses.Pending, clipIds.ToList(), [], 0,
                null, Start.AddDays(14).AddSeconds(All.Count), null, null);
            All.Add(export);
            return Task.FromResult<Guid?>(export.Id);
        }

        public Task<List<ClipExport>> GetForUser(Guid userId) =>
            Task.FromResult(All.Where(export => export.UserId == userId).ToList());

        public Task<ClipExport?> Get(Guid exportId) => Task.FromResult(All.FirstOrDefault(export => export.Id == exportId));
        public Task<ClipExport?> Claim(TimeSpan staleAfter, int maxAttempts) => throw new NotSupportedException();
        public Task<bool> Heartbeat(Guid exportId, Guid leaseId) => throw new NotSupportedException();
        public Task<bool> Complete(Guid exportId, Guid leaseId, IReadOnlyList<ClipExportPart> parts,
            DateTimeOffset expiresAt) => throw new NotSupportedException();
        public Task<bool> Fail(Guid exportId, Guid leaseId, string error, TimeSpan? retryAfter) =>
            throw new NotSupportedException();
        public Task<List<ClipExport>> ExpireDue() => throw new NotSupportedException();
        public Task<List<ExportClipRow>> GetExportClips(Guid userId, IReadOnlyCollection<Guid> clipIds) =>
            throw new NotSupportedException();
    }

    internal sealed class FakeDeleter : IOwnedClipDeleter
    {
        public List<Guid> Deleted { get; } = [];
        public FakeAccounts? Accounts { get; set; }

        public Task<bool> DeleteAsync(Guid clipId, Guid ownerId)
        {
            Deleted.Add(clipId);
            Accounts?.Clips.RemoveAll(clip => clip.Id == clipId);
            return Task.FromResult(true);
        }
    }

    internal sealed class FakeSender : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];
        public bool ThrowOnSend { get; set; }

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
        {
            if (ThrowOnSend)
            {
                throw new InvalidOperationException("mail down");
            }

            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    internal sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = Start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    internal sealed class FixedOptions(PlanOptions value) : Microsoft.Extensions.Options.IOptionsMonitor<PlanOptions>
    {
        public PlanOptions CurrentValue => value;
        public PlanOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<PlanOptions, string?> listener) => null;
    }
}

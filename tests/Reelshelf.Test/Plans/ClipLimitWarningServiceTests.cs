using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Reelshelf.Billing;
using Reelshelf.Email;
using Reelshelf.Plans;
using Xunit;

namespace Reelshelf.Test.Plans;

public class ClipLimitWarningServiceTests
{
    private const int LimitSeconds = 120_000; // Plus: 2,000 min
    private static readonly Guid UserId = Guid.NewGuid();

    private static AccountPlan Plan(int usedSeconds, AccountTier tier = AccountTier.Plus) =>
        new(tier, TierLimits.For(tier), 100, 0, usedSeconds, 0, 0);

    private static Task Evaluate(ClipLimitWarningService service, FakeStore store, AccountPlan plan)
    {
        store.LiveUsedSeconds = plan.UsedSeconds;
        return service.Evaluate(UserId, plan);
    }

    private static (ClipLimitWarningService Service, FakeStore Store, FakeSender Sender) Build(
        string? email = "harry@example.com", int? warnAtPercent = null)
    {
        FakeStore store = new(email);
        FakeSender sender = new();
        Dictionary<string, string?> values = new() { ["FrontendOrigin"] = "https://clips.example" };
        if (warnAtPercent is { } pct)
        {
            values["Storage:WarnAtPercent"] = pct.ToString();
        }

        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        ClipLimitWarningService service = new(store, sender, configuration, NullLogger<ClipLimitWarningService>.Instance);
        return (service, store, sender);
    }

    [Fact]
    public async Task WarnsOnceOnCrossing_AndWarnsAgainAfterDroppingBelowAndRecrossing()
    {
        var (service, store, sender) = Build();

        await Evaluate(service, store, Plan(107_999));
        Assert.Empty(sender.Sent);
        Assert.Null(store.WarnedAt);

        await Evaluate(service, store, Plan(108_000));
        EmailMessage message = Assert.Single(sender.Sent);
        Assert.Equal("harry@example.com", message.To);
        Assert.Contains("nearly full", message.Subject);
        Assert.Contains("1,800 min of the 2,000 min", message.Text);
        Assert.NotNull(store.WarnedAt);

        await Evaluate(service, store, Plan(114_000));
        Assert.Single(sender.Sent);

        await Evaluate(service, store, Plan(LimitSeconds / 2));
        Assert.Null(store.WarnedAt);

        await Evaluate(service, store, Plan(109_200));
        Assert.Equal(2, sender.Sent.Count);
    }

    [Fact]
    public async Task ConcurrentCrossingsAndStaleSnapshots_DoNotDoubleWarnOrMisMark()
    {
        // Concurrent requests crossing together send only for the one that wins MarkWarned.
        var (concurrent, concurrentStore, concurrentSender) = Build();
        AccountPlan over = Plan(110_400);
        concurrentStore.LiveUsedSeconds = over.UsedSeconds;
        await Task.WhenAll(concurrent.Evaluate(UserId, over), concurrent.Evaluate(UserId, over));
        Assert.Single(concurrentSender.Sent);

        // Stale snapshot (114,000 s) when live usage has already dropped to half does not mark or send.
        var (stale, staleStore, staleSender) = Build();
        staleStore.LiveUsedSeconds = LimitSeconds / 2;
        await stale.Evaluate(UserId, Plan(114_000));
        Assert.Empty(staleSender.Sent);
        Assert.Null(staleStore.WarnedAt);

        await Evaluate(stale, staleStore, Plan(114_000));
        Assert.Single(staleSender.Sent);
    }

    [Fact]
    public async Task SkipsUnlimited_MarksWithoutEmail_AndHonorsCustomWarnAtPercent()
    {
        var (unlimited, unlimitedStore, unlimitedSender) = Build();
        await Evaluate(unlimited, unlimitedStore, Plan(5_000_000, AccountTier.Unlimited));
        Assert.Empty(unlimitedSender.Sent);
        Assert.Null(unlimitedStore.WarnedAt);

        var (noEmail, noEmailStore, noEmailSender) = Build(email: null);
        await Evaluate(noEmail, noEmailStore, Plan(LimitSeconds));
        Assert.Empty(noEmailSender.Sent);
        Assert.NotNull(noEmailStore.WarnedAt);

        var (custom, customStore, customSender) = Build(warnAtPercent: 50);
        await Evaluate(custom, customStore, Plan(2_999, AccountTier.Free));
        Assert.Empty(customSender.Sent);
        await Evaluate(custom, customStore, Plan(3_000, AccountTier.Free));
        Assert.Single(customSender.Sent);
    }

    [Fact]
    public async Task Evaluate_SwallowsStoreAndEmailFailures()
    {
        var (service, store, sender) = Build();
        store.ThrowOnGetState = true;
        await Evaluate(service, store, Plan(114_000));
        Assert.Empty(sender.Sent);

        store.ThrowOnGetState = false;
        sender.ThrowOnSend = true;
        await Evaluate(service, store, Plan(114_000));
        Assert.NotNull(store.WarnedAt);
    }

    private sealed class FakeStore(string? email) : IClipLimitWarningStore
    {
        public DateTimeOffset? WarnedAt { get; private set; }
        public bool ThrowOnGetState { get; set; }

        public Task<ClipLimitWarningState> GetState(Guid userId)
        {
            if (ThrowOnGetState)
            {
                throw new InvalidOperationException("database down");
            }

            return Task.FromResult(new ClipLimitWarningState(email, WarnedAt));
        }

        /// <summary>What the database would see at the moment the marker statement runs.</summary>
        public int LiveUsedSeconds { get; set; }

        public Task<bool> MarkWarned(Guid userId, int thresholdSeconds)
        {
            if (WarnedAt is not null || LiveUsedSeconds < thresholdSeconds)
            {
                return Task.FromResult(false);
            }

            WarnedAt = DateTimeOffset.UtcNow;
            return Task.FromResult(true);
        }

        public Task ClearWarned(Guid userId, int thresholdSeconds)
        {
            if (LiveUsedSeconds < thresholdSeconds)
            {
                WarnedAt = null;
            }

            return Task.CompletedTask;
        }
    }

    private sealed class FakeSender : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];
        public bool ThrowOnSend { get; set; }

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
        {
            if (ThrowOnSend)
            {
                throw new InvalidOperationException("smtp down");
            }

            Sent.Add(message);
            return Task.CompletedTask;
        }
    }
}

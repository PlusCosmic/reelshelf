using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Reelshelf.Billing;
using Reelshelf.Email;
using Reelshelf.Plans;
using Xunit;

namespace Reelshelf.Test.Plans;

public class ClipLimitWarningServiceTests
{
    private const int Limit = 1_000;
    private static readonly Guid UserId = Guid.NewGuid();

    private static AccountPlan Plan(int clipCount, AccountTier tier = AccountTier.Plus) =>
        new(tier, TierLimits.For(tier), clipCount, 0, 0);

    private static Task Evaluate(ClipLimitWarningService service, FakeStore store, AccountPlan plan)
    {
        store.LiveClipCount = plan.ClipCount;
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

        await Evaluate(service, store, Plan(899));
        Assert.Empty(sender.Sent);
        Assert.Null(store.WarnedAt);

        await Evaluate(service, store, Plan(900));
        EmailMessage message = Assert.Single(sender.Sent);
        Assert.Equal("harry@example.com", message.To);
        Assert.Contains("nearly full", message.Subject);
        Assert.Contains("900 of the 1,000 clips", message.Text);
        Assert.NotNull(store.WarnedAt);

        await Evaluate(service, store, Plan(950));
        Assert.Single(sender.Sent);

        await Evaluate(service, store, Plan(Limit / 2));
        Assert.Null(store.WarnedAt);

        await Evaluate(service, store, Plan(910));
        Assert.Equal(2, sender.Sent.Count);
    }

    [Fact]
    public async Task ConcurrentCrossingsAndStaleSnapshots_DoNotDoubleWarnOrMisMark()
    {
        // Concurrent requests crossing together send only for the one that wins MarkWarned.
        var (concurrent, concurrentStore, concurrentSender) = Build();
        AccountPlan over = Plan(920);
        concurrentStore.LiveClipCount = over.ClipCount;
        await Task.WhenAll(concurrent.Evaluate(UserId, over), concurrent.Evaluate(UserId, over));
        Assert.Single(concurrentSender.Sent);

        // Stale snapshot (950) when live count has already dropped to 500 does not mark or send.
        var (stale, staleStore, staleSender) = Build();
        staleStore.LiveClipCount = Limit / 2;
        await stale.Evaluate(UserId, Plan(950));
        Assert.Empty(staleSender.Sent);
        Assert.Null(staleStore.WarnedAt);

        await Evaluate(stale, staleStore, Plan(950));
        Assert.Single(staleSender.Sent);
    }

    [Fact]
    public async Task SkipsUnlimited_MarksWithoutEmail_AndHonorsCustomWarnAtPercent()
    {
        var (unlimited, unlimitedStore, unlimitedSender) = Build();
        await Evaluate(unlimited, unlimitedStore, Plan(50_000, AccountTier.Unlimited));
        Assert.Empty(unlimitedSender.Sent);
        Assert.Null(unlimitedStore.WarnedAt);

        var (noEmail, noEmailStore, noEmailSender) = Build(email: null);
        await Evaluate(noEmail, noEmailStore, Plan(Limit));
        Assert.Empty(noEmailSender.Sent);
        Assert.NotNull(noEmailStore.WarnedAt);

        var (custom, customStore, customSender) = Build(warnAtPercent: 50);
        await Evaluate(custom, customStore, Plan(49, AccountTier.Free));
        Assert.Empty(customSender.Sent);
        await Evaluate(custom, customStore, Plan(50, AccountTier.Free));
        Assert.Single(customSender.Sent);
    }

    [Fact]
    public async Task Evaluate_SwallowsStoreAndEmailFailures()
    {
        var (service, store, sender) = Build();
        store.ThrowOnGetState = true;
        await Evaluate(service, store, Plan(950));
        Assert.Empty(sender.Sent);

        store.ThrowOnGetState = false;
        sender.ThrowOnSend = true;
        await Evaluate(service, store, Plan(950));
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
        public int LiveClipCount { get; set; }

        public Task<bool> MarkWarned(Guid userId, int thresholdClips)
        {
            if (WarnedAt is not null || LiveClipCount < thresholdClips)
            {
                return Task.FromResult(false);
            }

            WarnedAt = DateTimeOffset.UtcNow;
            return Task.FromResult(true);
        }

        public Task ClearWarned(Guid userId, int thresholdClips)
        {
            if (LiveClipCount < thresholdClips)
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

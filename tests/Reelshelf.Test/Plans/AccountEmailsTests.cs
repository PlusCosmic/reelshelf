using Microsoft.Extensions.Configuration;
using Reelshelf.Billing;
using Reelshelf.Email;
using Reelshelf.Plans;
using Xunit;

namespace Reelshelf.Test.Plans;

public class AccountEmailsTests
{
    private static readonly DateTimeOffset DeletesAt = new(2026, 11, 17, 0, 0, 0, TimeSpan.Zero);

    private static AccountPlan Plan(AccountTier tier, int clipCount) =>
        new(tier, TierLimits.For(tier), clipCount, 0, 0);

    [Fact]
    public void LimitAndOverLimitEmails_OfferUpgradeOnlyBelowPro_AndUseExpectedCopy()
    {
        Assert.False(Plan(AccountTier.Unlimited, 10_000).CanBuyMoreClips);
        Assert.True(Plan(AccountTier.Free, 0).CanBuyMoreClips);

        foreach ((AccountTier tier, int clipCount, bool upgrade) in new[]
                 {
                     (AccountTier.Free, 95, true),
                     (AccountTier.Plus, 950, true),
                     (AccountTier.Pro, 4_750, false)
                 })
        {
            EmailMessage nearlyFull = AccountEmails.ClipLimitNearlyReached("harry@example.com", Plan(tier, clipCount),
                "https://clips.example/");
            Assert.Equal(upgrade, nearlyFull.Text.Contains("upgrade"));
            Assert.Equal(upgrade, nearlyFull.Html.Contains("upgrade"));
            Assert.Contains("you'll need to delete some clips", nearlyFull.Text);
        }

        EmailMessage freeOver = AccountEmails.OverLimitStarted("harry@example.com", 40, DeletesAt, true,
            "https://clips.example/plan");
        EmailMessage proOver = AccountEmails.OverLimitStarted("harry@example.com", 40, DeletesAt, false,
            "https://clips.example/plan");
        Assert.Equal("40 of your Reelshelf clips are over your plan's limit", freeOver.Subject);
        Assert.Contains("permanently deleted on 17 November 2026", freeOver.Text);
        Assert.Contains("or upgrade to keep them all", freeOver.Text);
        Assert.DoesNotContain("upgrade", proOver.Text);
        Assert.DoesNotContain("upgrade", proOver.Html);

        EmailMessage endingSoon = AccountEmails.OverLimitEndingSoon("harry@example.com", 1, DeletesAt, false,
            "https://clips.example/plan");
        Assert.Equal("1 of your Reelshelf clips will be deleted on 17 November 2026", endingSoon.Subject);
        Assert.Contains("To keep them here, pick other clips to let go:", endingSoon.Text);
        Assert.DoesNotContain("upgrade", endingSoon.Text);
    }

    [Fact]
    public void PlanEndingAndExportReadyEmails_CarryDatesCountsAndDeletionCopy()
    {
        EmailMessage ending = AccountEmails.PlanEnding("harry@example.com", "Pro", DeletesAt, 50,
            TimeSpan.FromDays(14), "https://clips.example/plan");
        Assert.Equal("Your Reelshelf Pro plan ends on 17 November 2026", ending.Subject);
        Assert.Contains("50 clips will be over the limit", ending.Text);
        Assert.Contains("14 more days, then permanently deleted", ending.Text);
        Assert.Contains("https://clips.example/plan", ending.Html);

        EmailMessage deletedOne = AccountEmails.ExportReady("harry@example.com", 1, clipsDeleted: true, DeletesAt,
            "https://clips.example/plan");
        Assert.Equal("Your deleted Reelshelf clips are ready to download", deletedOne.Subject);
        Assert.Contains("1 clip over your plan's limit has been permanently deleted from Reelshelf.", deletedOne.Text);
        Assert.Contains("Download it by 17 November 2026.", deletedOne.Text);

        EmailMessage deletedMany = AccountEmails.ExportReady("harry@example.com", 3, clipsDeleted: true, DeletesAt,
            "https://clips.example/plan");
        Assert.Contains("3 clips over your plan's limit have been permanently deleted from Reelshelf.", deletedMany.Text);

        EmailMessage requested = AccountEmails.ExportReady("harry@example.com", 3, clipsDeleted: false, DeletesAt,
            "https://clips.example/plan");
        Assert.Equal("Your Reelshelf download is ready", requested.Subject);
        Assert.Contains("Your download of 3 clips is ready.", requested.Text);
        Assert.DoesNotContain("permanently deleted", requested.Text);
    }

    [Fact]
    public async Task PlanEndingNotifier_SendsOnlyWhenNonUnlimitedOverFreeLimitAndHasEmail()
    {
        OverLimitSweeperTests.FakePlans plans = new();
        OverLimitSweeperTests.FakeAccounts accounts = new(new OverLimitSweeperTests.Clock());
        OverLimitSweeperTests.FakeSender sender = new();
        PlanEndingNotifier notifier = new(plans, accounts, sender,
            new OverLimitSweeperTests.FixedOptions(new PlanOptions { GracePeriod = TimeSpan.FromDays(14) }),
            new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["FrontendOrigin"] = "https://reelshelf.test" }).Build());

        Guid userId = Guid.NewGuid();
        BillingSubscription proSub = new("sub_1", userId, "active", "pro_monthly", AccountTier.Pro, DeletesAt, true,
            null, null);

        // Unlimited is skipped even with many clips.
        plans.Tier = AccountTier.Unlimited;
        plans.Count = () => 500;
        await notifier.SubscriptionEndingAsync(userId, proSub, DeletesAt, CancellationToken.None);
        Assert.Empty(sender.Sent);

        // At or under Free's 100-clip limit is skipped.
        plans.Tier = AccountTier.Pro;
        plans.Count = () => 100;
        await notifier.SubscriptionEndingAsync(userId, proSub, DeletesAt, CancellationToken.None);
        Assert.Empty(sender.Sent);

        // Subscription with no tier or account with no email is skipped.
        plans.Count = () => 150;
        await notifier.SubscriptionEndingAsync(userId, proSub with { Tier = null }, DeletesAt, CancellationToken.None);
        accounts.Email = null;
        await notifier.SubscriptionEndingAsync(userId, proSub, DeletesAt, CancellationToken.None);
        Assert.Empty(sender.Sent);

        // Over Free's limit with an email sends the PlanEnding notice for the excess clips.
        accounts.Email = "harry@example.com";
        await notifier.SubscriptionEndingAsync(userId, proSub, DeletesAt, CancellationToken.None);

        EmailMessage sent = Assert.Single(sender.Sent);
        Assert.Equal("harry@example.com", sent.To);
        Assert.Equal("Your Reelshelf Pro plan ends on 17 November 2026", sent.Subject);
        Assert.Contains("50 clips will be over the limit", sent.Text);
        Assert.Contains("https://reelshelf.test/plan", sent.Text);
    }
}

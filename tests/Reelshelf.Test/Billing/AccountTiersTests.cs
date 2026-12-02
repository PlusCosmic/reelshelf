using Reelshelf.Billing;
using Xunit;

namespace Reelshelf.Test.Billing;

public class AccountTiersTests
{
    private static BillingSubscription Subscription(string status, AccountTier? tier) =>
        new($"sub_{Guid.NewGuid():N}", Guid.NewGuid(), status, null, tier, null, false, null, null);

    [Fact]
    public void Resolve_PicksBestTierAcrossGrantedAndLiveSubscriptions()
    {
        Assert.Equal(AccountTier.Free, AccountTiers.Resolve(null, []));
        Assert.Equal(AccountTier.Free, AccountTiers.Resolve(null, [Subscription("active", null)]));
        Assert.Equal(AccountTier.Unlimited,
            AccountTiers.Resolve(AccountTier.Unlimited, [Subscription("active", AccountTier.Plus)]));
        Assert.Equal(AccountTier.Pro,
            AccountTiers.Resolve(AccountTier.Plus, [Subscription("active", AccountTier.Pro)]));
        Assert.Equal(AccountTier.Plus,
            AccountTiers.Resolve(AccountTier.Plus, [Subscription("canceled", AccountTier.Pro)]));
        Assert.Equal(AccountTier.Pro, AccountTiers.Resolve(null,
        [
            Subscription("active", AccountTier.Plus),
            Subscription("canceled", AccountTier.Pro),
            Subscription("past_due", AccountTier.Pro)
        ]));
    }

    [Fact]
    public void Resolve_GrantsTierOnlyForActiveTrialingAndPastDueStatuses()
    {
        (string Status, AccountTier Expected)[] cases =
        [
            ("active", AccountTier.Pro),
            ("trialing", AccountTier.Pro),
            ("past_due", AccountTier.Pro),
            ("unpaid", AccountTier.Free),
            ("paused", AccountTier.Free),
            ("canceled", AccountTier.Free),
            ("incomplete", AccountTier.Free),
            ("incomplete_expired", AccountTier.Free),
            ("some_new_status", AccountTier.Free)
        ];

        foreach ((string status, AccountTier expected) in cases)
        {
            Assert.Equal(expected, AccountTiers.Resolve(null, [Subscription(status, AccountTier.Pro)]));
        }
    }

    [Fact]
    public void BillingPlans_Find_MatchesExactLookupKeysWithTierAndInterval()
    {
        (string LookupKey, AccountTier Tier, string Interval)[] expected =
        [
            ("plus_monthly", AccountTier.Plus, BillingPlans.Monthly),
            ("plus_yearly", AccountTier.Plus, BillingPlans.Yearly),
            ("pro_monthly", AccountTier.Pro, BillingPlans.Monthly),
            ("pro_yearly", AccountTier.Pro, BillingPlans.Yearly)
        ];

        Assert.Equal(expected.Length, BillingPlans.All.Count);
        Assert.Equal(AccountTier.Pro, BillingPlans.HighestTier);

        foreach ((string lookupKey, AccountTier tier, string interval) in expected)
        {
            BillingPlan? plan = BillingPlans.Find(lookupKey);
            Assert.NotNull(plan);
            Assert.Equal(tier, plan.Tier);
            Assert.Equal(interval, plan.Interval);
        }

        foreach (string? unknown in new string?[] { "PRO_MONTHLY", "free", "", null })
        {
            Assert.Null(BillingPlans.Find(unknown));
        }
    }

    [Fact]
    public void SubscriptionStatuses_ClassifiesEveryStripeStatusAndUnknownFallback()
    {
        (string Status, bool GrantsTier, bool IsOpen)[] known =
        [
            ("incomplete", false, false),
            ("incomplete_expired", false, false),
            ("trialing", true, true),
            ("active", true, true),
            ("past_due", true, true),
            ("canceled", false, false),
            ("unpaid", false, true),
            ("paused", false, true)
        ];

        Assert.Equal(known.Length, SubscriptionStatuses.Known.Count);
        foreach ((string status, bool grantsTier, bool isOpen) in known)
        {
            Assert.True(SubscriptionStatuses.IsKnown(status), status);
            Assert.Equal(grantsTier, SubscriptionStatuses.GrantsTier(status));
            Assert.Equal(isOpen, SubscriptionStatuses.IsOpen(status));
        }

        Assert.False(SubscriptionStatuses.IsKnown("some_new_status"));
        Assert.False(SubscriptionStatuses.GrantsTier("some_new_status"));
        Assert.True(SubscriptionStatuses.IsOpen("some_new_status"));
    }
}

using Reelshelf.Billing;
using Reelshelf.Plans;
using Xunit;

namespace Reelshelf.Test.Plans;

public class AccountPlanResponseTests
{
    // Plus has 120,000 s (2,000 min); this account uses 122,400 s (2,040 min -> 2,400 s / 40 min over).
    private static readonly AccountPlan Plus =
        new(AccountTier.Plus, TierLimits.For(AccountTier.Plus), 1_040, 5, 122_400, 600, 12_345);
    private static readonly DateTimeOffset PeriodEnd = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void From_MapsFlagsGrantedTierAndSubscriptionSelection()
    {
        // Full capability truth table.
        AccountPlanResponse allOn = AccountPlanResponse.From(Plus, [], billingEnabled: true, paidPlansOffered: true,
            hasCustomer: true, canChangePlan: true);
        Assert.True(allOn.BillingEnabled);
        Assert.True(allOn.CanChangePlan);
        Assert.True(allOn.CanManageBilling);
        Assert.Equal(122_400, allOn.UsedSeconds);
        Assert.Equal(120_000, allOn.LimitSeconds);
        Assert.Equal(2_400, allOn.SecondsOverLimit);
        Assert.Equal(6_000, allOn.FreeLimitSeconds);
        Assert.Equal(10, allOn.MinBillableClipSeconds);
        Assert.Equal(900, allOn.MaxClipSeconds);
        // Backwards-compatible clip-count fields stay present and unset for limits.
        Assert.Equal(1_040, allOn.ClipCount);
        Assert.Null(allOn.ClipLimit);
        Assert.Null(allOn.NewClipLimit);
        Assert.Null(allOn.FreeClipLimit);

        AccountPlanResponse flagOff = AccountPlanResponse.From(Plus, [], billingEnabled: true, paidPlansOffered: false,
            hasCustomer: true, canChangePlan: true);
        Assert.False(flagOff.BillingEnabled);
        Assert.False(flagOff.CanChangePlan);
        Assert.True(flagOff.CanManageBilling);

        AccountPlanResponse noCustomer = AccountPlanResponse.From(Plus, [], billingEnabled: true,
            paidPlansOffered: true, hasCustomer: false, canChangePlan: true);
        Assert.True(noCustomer.BillingEnabled);
        Assert.True(noCustomer.CanChangePlan);
        Assert.False(noCustomer.CanManageBilling);

        AccountPlanResponse billingOff = AccountPlanResponse.From(Plus, [], billingEnabled: false,
            paidPlansOffered: true, hasCustomer: true, canChangePlan: true);
        Assert.False(billingOff.BillingEnabled);
        Assert.False(billingOff.CanChangePlan);
        Assert.False(billingOff.CanManageBilling);

        // GrantedTier, grace metadata, and subscription precedence + scheduled downgrade mapping.
        Guid userId = Guid.NewGuid();
        BillingSubscription canceled = new("sub_old", userId, "canceled", "pro_yearly", AccountTier.Pro, PeriodEnd,
            false, null, PeriodEnd);
        BillingSubscription paused = new("sub_paused", userId, "paused", "plus_monthly", AccountTier.Plus, PeriodEnd,
            false, null, null);
        BillingSubscription activePlus = new("sub_plus", userId, "active", "plus_monthly", AccountTier.Plus, PeriodEnd,
            false, null, null);
        BillingSubscription pastDuePro = new("sub_pro", userId, "past_due", "pro_yearly", AccountTier.Pro, PeriodEnd,
            false, null, null, "plus_monthly", PeriodEnd);

        AccountPlanResponse bestLive = AccountPlanResponse.From(Plus, [canceled, paused, activePlus, pastDuePro],
            billingEnabled: true, paidPlansOffered: true, hasCustomer: true, overLimitDeletesAt: PeriodEnd,
            overLimitGrace: TimeSpan.FromDays(14), canChangePlan: false, grantedTier: AccountTier.Pro);
        Assert.Equal("pro", bestLive.GrantedTier);
        Assert.Equal(14, bestLive.OverLimitGraceDays);
        Assert.Equal(PeriodEnd, bestLive.OverLimitDeletesAt);
        Assert.False(bestLive.CanChangePlan);
        Assert.NotNull(bestLive.Subscription);
        Assert.Equal("past_due", bestLive.Subscription.Status);
        Assert.Equal("pro", bestLive.Subscription.Tier);
        Assert.Equal("year", bestLive.Subscription.Interval);
        Assert.Equal("pro_yearly", bestLive.Subscription.LookupKey);
        Assert.Equal("plus", bestLive.Subscription.ScheduledTier);
        Assert.Equal("month", bestLive.Subscription.ScheduledInterval);
        Assert.Equal(PeriodEnd, bestLive.Subscription.ScheduledAt);

        // Open non-granting beats canceled; canceled is shown when it is the only one.
        AccountPlanResponse openFallback = AccountPlanResponse.From(Plus, [canceled, paused], true, true, true);
        Assert.Equal("paused", openFallback.Subscription?.Status);

        AccountPlanResponse lapsedFallback = AccountPlanResponse.From(Plus, [canceled], true, true, true);
        Assert.Equal("canceled", lapsedFallback.Subscription?.Status);
        Assert.Null(lapsedFallback.GrantedTier);
    }
}

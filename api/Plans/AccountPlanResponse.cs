using Reelshelf.Billing;

namespace Reelshelf.Plans;

/// <summary>
/// The signed-in account's plan (<c>GET /api/me/plan</c>): its tier, minute limits and usage, and its subscription.
/// Null limits are no limit. Legacy clip-count fields (<see cref="ClipLimit"/>, <see cref="NewClipLimit"/>,
/// <see cref="ClipsOverLimit"/>, <see cref="FreeClipLimit"/>) stay in the payload for backwards compatibility with
/// older Windows uploaders; minute limits live in <see cref="UsedSeconds"/>, <see cref="LimitSeconds"/>,
/// <see cref="NewSecondsLast30Days"/>, <see cref="NewSecondsLimit"/>, <see cref="SecondsOverLimit"/>,
/// <see cref="FreeLimitSeconds"/> and <see cref="MinBillableClipSeconds"/>.
/// <see cref="GrantedTier"/> is the tier an admin granted, if any (ADR-0008).
/// <see cref="FreeLimitSeconds"/> and <see cref="OverLimitGraceDays"/> let the page say what ending a plan would cost:
/// the minutes over Free's limit, deleted that many days after it ends (null while <c>Plans:Enforce</c> is off, when
/// nothing is deleted). <see cref="BillingEnabled"/> is whether this account can buy or change a paid plan: billing is
/// on and the <c>paid-plans</c> flag is on for it. <see cref="CanManageBilling"/> needs billing alone, so a subscriber
/// the flag is off for can still open the Customer Portal.
/// </summary>
public sealed record AccountPlanResponse(
    string Tier,
    int ClipCount,
    int? ClipLimit,
    int NewClipsLast30Days,
    int? NewClipLimit,
    int? MaxClipSeconds,
    long StorageUsedBytes,
    bool HasTranscripts,
    bool BillingEnabled,
    bool CanManageBilling,
    PlanSubscription? Subscription,
    int ClipsOverLimit,
    DateTimeOffset? OverLimitDeletesAt,
    int? FreeClipLimit,
    int? OverLimitGraceDays,
    bool CanChangePlan,
    string? GrantedTier,
    int UsedSeconds,
    int? LimitSeconds,
    int NewSecondsLast30Days,
    int? NewSecondsLimit,
    int MinBillableClipSeconds,
    int SecondsOverLimit,
    int? FreeLimitSeconds)
{
    public static AccountPlanResponse From(AccountPlan plan, IReadOnlyList<BillingSubscription> subscriptions,
        bool billingEnabled, bool paidPlansOffered, bool hasCustomer, DateTimeOffset? overLimitDeletesAt = null,
        TimeSpan? overLimitGrace = null, bool canChangePlan = false, AccountTier? grantedTier = null)
    {
        // The subscription that grants the tier, else the latest one that could still bill (unpaid, paused), else
        // the latest of any kind, so a lapsed plan still shows when it ended.
        BillingSubscription? shown =
            subscriptions.Where(subscription => SubscriptionStatuses.GrantsTier(subscription.Status))
                .OrderByDescending(subscription => subscription.Tier)
                .FirstOrDefault()
            ?? subscriptions.FirstOrDefault(subscription => SubscriptionStatuses.IsOpen(subscription.Status))
            ?? subscriptions.FirstOrDefault();

        int secondsOver = plan.Limits.MaxTotalSeconds is { } limit ? Math.Max(0, plan.UsedSeconds - limit) : 0;

        return new AccountPlanResponse(
            BillingStatements.TierName(plan.Tier),
            plan.ClipCount,
            ClipLimit: null,
            plan.NewClipsLast30Days,
            NewClipLimit: null,
            plan.Limits.MaxClipSeconds,
            plan.StorageUsedBytes,
            TierLimits.HasTranscripts(plan.Tier),
            billingEnabled && paidPlansOffered,
            billingEnabled && hasCustomer,
            shown is null ? null : PlanSubscription.From(shown),
            ClipsOverLimit: 0,
            overLimitDeletesAt,
            FreeClipLimit: null,
            overLimitGrace is { } grace ? (int)Math.Ceiling(grace.TotalDays) : null,
            billingEnabled && paidPlansOffered && canChangePlan,
            grantedTier is { } granted ? BillingStatements.TierName(granted) : null,
            plan.UsedSeconds,
            plan.Limits.MaxTotalSeconds,
            plan.NewSecondsLast30Days,
            plan.Limits.MaxNewSecondsPer30Days,
            TierLimits.MinBillableClipSeconds,
            secondsOver,
            TierLimits.For(AccountTier.Free).MaxTotalSeconds);
    }
}

/// <summary>
/// A Stripe subscription as the account sees it. <see cref="ScheduledTier"/> and <see cref="ScheduledInterval"/>
/// are the plan a downgrade moves it to at <see cref="ScheduledAt"/>.
/// </summary>
public sealed record PlanSubscription(
    string Status,
    string? Tier,
    string? Interval,
    DateTimeOffset? CurrentPeriodEnd,
    bool CancelAtPeriodEnd,
    DateTimeOffset? CancelAt,
    DateTimeOffset? EndedAt,
    string? LookupKey,
    string? ScheduledTier,
    string? ScheduledInterval,
    DateTimeOffset? ScheduledAt)
{
    public static PlanSubscription From(BillingSubscription subscription)
    {
        BillingPlan? plan = BillingPlans.Find(subscription.LookupKey);
        BillingPlan? scheduled = BillingPlans.Find(subscription.ScheduledLookupKey);
        return new PlanSubscription(
            subscription.Status,
            subscription.Tier is { } tier ? BillingStatements.TierName(tier) : null,
            plan?.Interval,
            subscription.CurrentPeriodEnd,
            subscription.CancelAtPeriodEnd,
            subscription.CancelAt,
            subscription.EndedAt,
            plan?.LookupKey,
            scheduled is null ? null : BillingStatements.TierName(scheduled.Tier),
            scheduled?.Interval,
            scheduled is null ? null : subscription.ScheduledAt);
    }
}

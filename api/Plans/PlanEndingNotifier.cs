using Microsoft.Extensions.Options;
using Reelshelf.Billing;
using Reelshelf.Email;

namespace Reelshelf.Plans;

/// <summary>
/// Mails the owner as soon as a paid plan is set to end, when they have more minutes of video than Free keeps: those
/// clips get the grace after the plan ends, and this gives them the paid period too to download or pick them.
/// </summary>
public sealed class PlanEndingNotifier(
    IAccountPlans plans,
    IPlanEnforcementStore accounts,
    IEmailSender emailSender,
    IOptionsMonitor<PlanOptions> options,
    IConfiguration configuration) : IPlanEndingNotifier
{
    private readonly string _planUrl = ClipExportProcessor.PlanUrl(configuration);

    public async Task SubscriptionEndingAsync(Guid userId, BillingSubscription subscription, DateTimeOffset endsAt,
        CancellationToken cancellationToken)
    {
        AccountPlan plan = await plans.GetPlan(userId);
        int freeLimitSeconds = TierLimits.For(AccountTier.Free).MaxTotalSeconds!.Value;
        if (plan.Tier == AccountTier.Unlimited || plan.UsedSeconds <= freeLimitSeconds || subscription.Tier is not { } tier)
        {
            return;
        }

        OverLimitState state = await accounts.GetState(userId);
        if (string.IsNullOrEmpty(state.Email))
        {
            return;
        }

        string tierName = tier.ToString();
        await emailSender.SendAsync(AccountEmails.PlanEnding(state.Email, tierName, endsAt,
            plan.UsedSeconds - freeLimitSeconds, options.CurrentValue.GracePeriod, _planUrl), cancellationToken);
    }
}

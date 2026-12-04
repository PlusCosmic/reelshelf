using Reelshelf.Billing;

namespace Reelshelf.Plans;

/// <summary>An account's tier, its limits and how much of them it uses.</summary>
public sealed record AccountPlan(
    AccountTier Tier,
    TierLimits Limits,
    int ClipCount,
    int NewClipsLast30Days,
    int UsedSeconds,
    int NewSecondsLast30Days,
    long StorageUsedBytes)
{
    /// <summary>
    /// True when a plan that can be bought keeps more minutes than this one, so offering an upgrade for room would help.
    /// </summary>
    public bool CanBuyMoreMinutes =>
        Limits.MaxTotalSeconds is { } maxSeconds && TierLimits.Exceeds(TierLimits.BestToBuy.MaxTotalSeconds, maxSeconds);

    /// <summary>
    /// Why a new clip of <paramref name="incomingBillableSeconds"/> can't be added, or null when it can. Clips over
    /// the limit (after a downgrade) are kept, but nothing is added until the account is back under it.
    /// </summary>
    public string? NewClipProblem(int incomingBillableSeconds = TierLimits.MinBillableClipSeconds) =>
        LimitProblem(Limits, UsedSeconds, NewSecondsLast30Days, incomingBillableSeconds);

    /// <summary>
    /// Checks whether adding <paramref name="incomingBillableSeconds"/> to <paramref name="usedSeconds"/> and
    /// <paramref name="newSecondsLast30Days"/> exceeds <paramref name="limits"/>. Shared by clip creation and upload
    /// completion reconciliation.
    /// </summary>
    public static string? LimitProblem(TierLimits limits, int usedSeconds, int newSecondsLast30Days,
        int incomingBillableSeconds = TierLimits.MinBillableClipSeconds)
    {
        if (limits.MaxTotalSeconds is { } maxSeconds && usedSeconds + incomingBillableSeconds > maxSeconds)
        {
            bool canUpgrade = TierLimits.Exceeds(TierLimits.BestToBuy.MaxTotalSeconds, maxSeconds);
            string action = canUpgrade ? "Delete some, or upgrade to keep more." : "Delete some to add more.";
            if (usedSeconds >= maxSeconds)
            {
                return $"Your plan keeps up to {TierLimits.FormatMinutes(maxSeconds)} of clips and you've used " +
                       $"{TierLimits.FormatUsedMinutes(usedSeconds)}. {action}";
            }

            return $"This clip ({TierLimits.FormatSeconds(incomingBillableSeconds)}) would put you over your plan's " +
                   $"{TierLimits.FormatMinutes(maxSeconds)} limit ({TierLimits.FormatUsedMinutes(usedSeconds)} used). " +
                   action;
        }

        if (limits.MaxNewSecondsPer30Days is { } maxNewSeconds &&
            newSecondsLast30Days + incomingBillableSeconds > maxNewSeconds)
        {
            return $"You've added {TierLimits.FormatUsedMinutes(newSecondsLast30Days)} of clips in the last 30 days, " +
                   $"the most your plan allows ({TierLimits.FormatMinutes(maxNewSeconds)}). " +
                   (TierLimits.Exceeds(TierLimits.BestToBuy.MaxNewSecondsPer30Days, maxNewSeconds)
                       ? "Try again later, or upgrade."
                       : "Try again later.");
        }

        return null;
    }
}

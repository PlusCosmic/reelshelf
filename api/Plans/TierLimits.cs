using Reelshelf.Billing;

namespace Reelshelf.Plans;

/// <summary>
/// What a tier may keep and add, in seconds of video. A null limit is no limit. Every tier's worst case at its limits
/// stays well inside its price: a minute of encoded video is at most about 46 MB (60 s at 60 fps), stored in R2 for
/// about $0.0007 a month.
/// </summary>
public sealed record TierLimits(int? MaxTotalSeconds, int? MaxClipSeconds, int? MaxNewSecondsPer30Days)
{
    /// <summary>
    /// Minimum seconds each clip counts for toward a plan's total and 30-day budgets, so very short clips are still
    /// accepted without letting thousands of sub-second clips bypass per-clip processing costs.
    /// </summary>
    public const int MinBillableClipSeconds = 10;

    /// <summary>
    /// Reserved duration when a client could not read container metadata before uploading; reconciled to the real
    /// probed duration on upload completion.
    /// </summary>
    public const int DefaultReservedClipSeconds = 60;

    /// <summary>
    /// How far past the per-clip length cap a clip may run, since containers round: a replay buffer set to 15 min
    /// saves a clip a few hundredths of a second longer.
    /// </summary>
    public const double LengthToleranceSeconds = 1;

    public static readonly TimeSpan NewClipWindow = TimeSpan.FromDays(30);

    /// <summary>
    /// New video seconds per 30 days is twice the tier's total minute limit, so filling a library and replacing it
    /// in the same month is fine; it only stops deleting and re-uploading for ever, since every upload costs an encode.
    /// </summary>
    public static TierLimits For(AccountTier tier) => tier switch
    {
        AccountTier.Free => new TierLimits(6_000, 900, 12_000),        // 100 min, 15 min max/clip, 200 min/30d
        AccountTier.Plus => new TierLimits(120_000, 900, 240_000),     // 2,000 min, 15 min max/clip, 4,000 min/30d
        AccountTier.Pro => new TierLimits(600_000, 900, 1_200_000),    // 10,000 min, 15 min max/clip, 20,000 min/30d
        _ => new TierLimits(null, null, null)
    };

    /// <summary>
    /// The limits of the best plan that can be bought. Refusals offer an upgrade only when these go further than the
    /// account's own, so nobody already on the best paid plan is told to upgrade.
    /// </summary>
    public static TierLimits BestToBuy => For(BillingPlans.HighestTier);

    /// <summary>True when a plan that can be bought allows more than <paramref name="limit"/>; null is no limit.</summary>
    internal static bool Exceeds(int? better, int limit) => better is not { } value || value > limit;

    /// <summary>Transcripts (and the summaries made from them) are for Pro and Unlimited.</summary>
    public static bool HasTranscripts(AccountTier tier) => tier >= AccountTier.Pro;

    /// <summary>Seconds a stored clip counts for against a plan's minute budget (at least <see cref="MinBillableClipSeconds"/>).</summary>
    public static int BillableSeconds(int lengthSeconds) =>
        Math.Max(lengthSeconds, MinBillableClipSeconds);

    /// <summary>Seconds a stored clip counts for against a plan's minute budget (at least <see cref="MinBillableClipSeconds"/>).</summary>
    public static int BillableSeconds(int? lengthSeconds) =>
        Math.Max(lengthSeconds ?? 0, MinBillableClipSeconds);

    /// <summary>Seconds a measured clip duration counts for against a plan's minute budget.</summary>
    public static int BillableSeconds(double durationSeconds) =>
        Math.Max((int)Math.Round(durationSeconds, MidpointRounding.AwayFromZero), MinBillableClipSeconds);

    /// <summary>Seconds to reserve when preparing a clip upload (declared duration if known, else <see cref="DefaultReservedClipSeconds"/>).</summary>
    public static int ReservedSeconds(double? durationSeconds) =>
        durationSeconds is { } d && double.IsFinite(d) && d > 0
            ? BillableSeconds(d)
            : DefaultReservedClipSeconds;

    /// <summary>Why a clip of this length can't be added, or null when it can (or the length isn't known).</summary>
    public string? LengthProblem(double? durationSeconds)
    {
        if (MaxClipSeconds is not { } max || durationSeconds is not { } duration ||
            duration <= max + LengthToleranceSeconds)
        {
            return null;
        }

        if (BestToBuy.MaxClipSeconds is { } longer && longer > max)
        {
            return $"This clip is {FormatSeconds(duration)}. Your plan keeps clips up to {FormatSeconds(max)}, so " +
                   $"trim it or upgrade for clips up to {FormatSeconds(longer)}.";
        }

        return $"This clip is {FormatSeconds(duration)}, and clips can be up to {FormatSeconds(max)}. " +
               "Trim it, then add it again.";
    }

    /// <summary>Formats a plan limit in whole minutes, e.g. "100 min", "2,000 min".</summary>
    public static string FormatMinutes(int seconds) => $"{seconds / 60:N0} min";

    /// <summary>Formats used duration in minutes for user-facing messages (never says "100 min" when under 100 min).</summary>
    public static string FormatUsedMinutes(int seconds)
    {
        if (seconds <= 0)
        {
            return "0 min";
        }

        if (seconds < 60)
        {
            return "under 1 min";
        }

        return $"{seconds / 60:N0} min";
    }

    /// <summary>Formats an over-limit excess in minutes, rounding up so any positive excess reads at least "1 min".</summary>
    public static string FormatOverMinutes(int overSeconds)
    {
        int minutes = Math.Max(1, (int)Math.Ceiling(overSeconds / 60.0));
        return $"{minutes:N0} min";
    }

    internal static string FormatSeconds(double seconds)
    {
        int whole = (int)Math.Round(seconds, MidpointRounding.AwayFromZero);
        if (whole < 60)
        {
            return $"{whole} s";
        }

        int minutes = whole / 60;
        int remainder = whole % 60;
        return remainder == 0 ? $"{minutes} min" : $"{minutes} min {remainder} s";
    }
}

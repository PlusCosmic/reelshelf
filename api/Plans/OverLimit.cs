namespace Reelshelf.Plans;

/// <summary>A clip as going over the limit sees it: the owner's picks first, then the newest.</summary>
/// <param name="BinnedAt">When the owner put it in the bin; a binned clip is the first to go.</param>
/// <param name="LengthSeconds">Stored clip length in seconds, or null if not yet recorded.</param>
public sealed record OwnedClip(Guid Id, string? Title, DateTimeOffset CreatedAt, DateTimeOffset? KeptAt, string? GameName,
    DateTimeOffset? BinnedAt = null, int? LengthSeconds = null)
{
    /// <summary>Seconds this clip uses against the plan's budget (at least <see cref="TierLimits.MinBillableClipSeconds"/>).</summary>
    public int BillableSeconds => TierLimits.BillableSeconds(LengthSeconds);
}

/// <summary>Which of an account's clips its tier keeps, and which are over the limit.</summary>
public static class OverLimit
{
    /// <summary>
    /// The clips kept and the clips over <paramref name="limitSeconds"/>. Clips the owner picked come first (the most
    /// recently picked first, should there be more picks than room), then the rest newest first, and binned clips last
    /// whatever else, since their owner already meant them to go. Stops at the first clip that would exceed the
    /// remaining budget; every clip from there on is over. No limit keeps everything.
    /// </summary>
    public static (List<OwnedClip> Kept, List<OwnedClip> Over) Split(IEnumerable<OwnedClip> clips, int? limitSeconds)
    {
        List<OwnedClip> ordered = clips
            .OrderBy(clip => clip.BinnedAt is not null)
            .ThenByDescending(clip => clip.KeptAt is not null)
            .ThenByDescending(clip => clip.KeptAt)
            .ThenByDescending(clip => clip.CreatedAt)
            .ThenBy(clip => clip.Id)
            .ToList();
        if (limitSeconds is not { } max)
        {
            return (ordered, []);
        }

        List<OwnedClip> kept = [];
        List<OwnedClip> over = [];
        int used = 0;
        bool overflowed = false;
        foreach (OwnedClip clip in ordered)
        {
            int billable = clip.BillableSeconds;
            if (!overflowed && used + billable <= max)
            {
                kept.Add(clip);
                used += billable;
            }
            else
            {
                overflowed = true;
                over.Add(clip);
            }
        }

        return (kept, over);
    }
}

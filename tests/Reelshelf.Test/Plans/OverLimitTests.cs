using Reelshelf.Plans;
using Xunit;

namespace Reelshelf.Test.Plans;

public class OverLimitTests
{
    private static readonly DateTimeOffset Day = DateTimeOffset.Parse("2026-10-01T00:00:00Z");

    private static OwnedClip Clip(int day, int? pickedDay = null) =>
        new(Guid.NewGuid(), $"clip {day}", Day.AddDays(day), pickedDay is { } picked ? Day.AddDays(picked) : null, "Apex");

    [Fact]
    public void Split_KeepsPickedLatestFirstThenNewest_AndLeavesNothingOverWithinLimit()
    {
        OwnedClip old = Clip(1), middle = Clip(2), newest = Clip(3);
        Assert.Empty(OverLimit.Split([old, middle], 2).Over);
        Assert.Empty(OverLimit.Split([old, middle], null).Over);

        (List<OwnedClip> keptByAge, List<OwnedClip> overByAge) = OverLimit.Split([old, newest, middle], 2);
        Assert.Equal([newest, middle], keptByAge);
        Assert.Equal([old], overByAge);

        // When more clips are picked than the limit allows, the most recently picked are kept first.
        OwnedClip pickedFirst = Clip(1, pickedDay: 10);
        OwnedClip pickedSecond = Clip(2, pickedDay: 11);
        OwnedClip pickedLatest = Clip(3, pickedDay: 12);
        OwnedClip unpickedNewest = Clip(9);

        (List<OwnedClip> keptPicked, List<OwnedClip> overPicked) =
            OverLimit.Split([unpickedNewest, pickedFirst, pickedLatest, pickedSecond], 2);
        Assert.Equal([pickedLatest, pickedSecond], keptPicked);
        Assert.Equal([pickedFirst, unpickedNewest], overPicked);
    }

    [Fact]
    public void BinnedClipsGoFirst_EvenPickedOrNewest()
    {
        OwnedClip old = Clip(1), binnedNewest = Clip(9) with { BinnedAt = Day.AddDays(10) },
            binnedPicked = Clip(8, pickedDay: 12) with { BinnedAt = Day.AddDays(13) };

        (List<OwnedClip> kept, List<OwnedClip> over) = OverLimit.Split([binnedNewest, binnedPicked, old], 1);

        Assert.Equal([old], kept);
        Assert.Equal([binnedPicked, binnedNewest], over);
    }
}

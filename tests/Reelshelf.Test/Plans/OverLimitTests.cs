using Reelshelf.Plans;
using Xunit;

namespace Reelshelf.Test.Plans;

public class OverLimitTests
{
    private static readonly DateTimeOffset Day = DateTimeOffset.Parse("2026-10-01T00:00:00Z");

    private static OwnedClip Clip(int day, int? lengthSeconds = 60, int? pickedDay = null) =>
        new(Guid.NewGuid(), $"clip {day}", Day.AddDays(day), pickedDay is { } picked ? Day.AddDays(picked) : null,
            "Apex", LengthSeconds: lengthSeconds);

    [Fact]
    public void Split_KeepsPickedLatestFirstThenNewest_AndLeavesNothingOverWithinLimit()
    {
        OwnedClip old = Clip(1, 60), middle = Clip(2, 60), newest = Clip(3, 60);
        Assert.Empty(OverLimit.Split([old, middle], 120).Over);
        Assert.Empty(OverLimit.Split([old, middle], null).Over);

        (List<OwnedClip> keptByAge, List<OwnedClip> overByAge) = OverLimit.Split([old, newest, middle], 120);
        Assert.Equal([newest, middle], keptByAge);
        Assert.Equal([old], overByAge);

        // When more clips are picked than the minute limit allows, the most recently picked are kept first.
        OwnedClip pickedFirst = Clip(1, 60, pickedDay: 10);
        OwnedClip pickedSecond = Clip(2, 60, pickedDay: 11);
        OwnedClip pickedLatest = Clip(3, 60, pickedDay: 12);
        OwnedClip unpickedNewest = Clip(9, 60);

        (List<OwnedClip> keptPicked, List<OwnedClip> overPicked) =
            OverLimit.Split([unpickedNewest, pickedFirst, pickedLatest, pickedSecond], 120);
        Assert.Equal([pickedLatest, pickedSecond], keptPicked);
        Assert.Equal([pickedFirst, unpickedNewest], overPicked);
    }

    [Fact]
    public void Split_StopsAtFirstOverflow_AndAppliesTenSecondFloor()
    {
        // Limit is 100 s. Newest is 60 s (fits), middle is 50 s (overflows -> stop), oldest is 10 s (also over).
        OwnedClip oldestSmall = Clip(1, 10);
        OwnedClip middleLarge = Clip(2, 50);
        OwnedClip newestMedium = Clip(3, 60);

        (List<OwnedClip> kept, List<OwnedClip> over) = OverLimit.Split([oldestSmall, middleLarge, newestMedium], 100);
        Assert.Equal([newestMedium], kept);
        Assert.Equal([middleLarge, oldestSmall], over);

        // Very short clips (< 10 s) count as 10 s each.
        OwnedClip tiny1 = Clip(1, 3);
        OwnedClip tiny2 = Clip(2, 4);
        OwnedClip tiny3 = Clip(3, 2);
        (List<OwnedClip> keptTiny, List<OwnedClip> overTiny) = OverLimit.Split([tiny1, tiny2, tiny3], 20);
        Assert.Equal([tiny3, tiny2], keptTiny);
        Assert.Equal([tiny1], overTiny);
    }

    [Fact]
    public void BinnedClipsGoFirst_EvenPickedOrNewest()
    {
        OwnedClip old = Clip(1, 60), binnedNewest = Clip(9, 60) with { BinnedAt = Day.AddDays(10) },
            binnedPicked = Clip(8, 60, pickedDay: 12) with { BinnedAt = Day.AddDays(13) };

        (List<OwnedClip> kept, List<OwnedClip> over) = OverLimit.Split([binnedNewest, binnedPicked, old], 60);

        Assert.Equal([old], kept);
        Assert.Equal([binnedPicked, binnedNewest], over);
    }
}

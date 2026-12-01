using Reelshelf.Plans;
using Xunit;

namespace Reelshelf.Test.Plans;

public class ExportPartsTests
{
    private static ExportClipRow Clip(long? size, string? title = "Triple", string? game = "Apex Legends") => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        GameName = game,
        CreatedAt = DateTimeOffset.Parse("2026-10-23T18:00:00Z"),
        StorageSize = size
    };

    [Fact]
    public void Plan_SplitsInOrder_HandlesOversizedUnknownAndEmptyInput()
    {
        Assert.Empty(ExportParts.Plan([], maxPartBytes: 100));

        ExportClipRow a = Clip(40), b = Clip(40), c = Clip(40), d = Clip(10);
        Assert.Equal([[a, b], [c, d]], ExportParts.Plan([a, b, c, d], maxPartBytes: 100));

        ExportClipRow small = Clip(10), huge = Clip(500), after = Clip(10);
        Assert.Equal([[small], [huge], [after]], ExportParts.Plan([small, huge, after], maxPartBytes: 100));

        List<List<ExportClipRow>> unknownSized =
            ExportParts.Plan([Clip(null), Clip(null)], maxPartBytes: ExportParts.UnknownClipBytes + 1);
        Assert.Equal(2, unknownSized.Count);
    }

    [Fact]
    public void EntryNameAndKeys_DeduplicateNamesAndBuildLeaseOrLegacyPaths()
    {
        HashSet<string> taken = [];
        Assert.Equal("2026-10-23 Apex Legends - Triple.mp4", ExportParts.EntryName(Clip(1), taken));
        Assert.Equal("2026-10-23 Apex Legends - Triple (2).mp4", ExportParts.EntryName(Clip(1), taken));
        Assert.Equal("2026-10-23 Apex Legends - TRIPLE (3).mp4", ExportParts.EntryName(Clip(1, "TRIPLE"), taken));
        Assert.Equal("2026-10-23 Clip.mp4", ExportParts.EntryName(Clip(1, null, null), taken));
        Assert.Equal("2026-10-23 a b.mp4", ExportParts.EntryName(Clip(1, "a/b.mp4", ""), taken));

        Guid user = Guid.Parse("11111111-1111-1111-1111-111111111111");
        Guid exportId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        Guid leaseId = Guid.Parse("33333333-3333-3333-3333-333333333333");

        Assert.Equal($"exports/{user}/{exportId}/reelshelf-clips-3.zip", ExportParts.Key(user, exportId, 3));

        ClipExport leased = new(exportId, user, ClipExportReasons.Requested, ClipExportStatuses.Running, [], [], 1,
            null, DateTimeOffset.UtcNow, null, null, leaseId);
        Assert.Equal($"exports/{user}/{exportId}/{leaseId}/reelshelf-clips-1.zip", ExportParts.Key(leased, 1));

        ClipExport legacy = leased with { LeaseId = null };
        Assert.Equal($"exports/{user}/{exportId}/reelshelf-clips-1.zip", ExportParts.Key(legacy, 1));
    }
}

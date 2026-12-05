using FFMpegCore;
using Reelshelf.ApexLegends.LegendDetection;
using Xunit;

namespace Reelshelf.Test.ApexLegends;

/// <summary>Runs the real ffmpeg, which CI installs, against a generated 1080p frame.</summary>
public class LegendHudCropperTests
{
    [Fact]
    public async Task CropOwnerPanelAndOverview_Transform1080p_AndLeaveSmallerFramesAlone()
    {
        LegendFrame frame1080p = await TestFrames.JpegAsync(1920, 1080);

        LegendFrame panel = await LegendHudCropper.CropOwnerPanelAsync(frame1080p, CancellationToken.None);
        Assert.Equal("image/jpeg", panel.MediaType);
        Assert.Equal([0xFF, 0xD8], panel.Data[..2]);
        IMediaAnalysis panelAnalysis = await FFProbe.AnalyseAsync(new MemoryStream(panel.Data));
        // 23.4% by 17% of 1080p is about 449×184, rounded to even for JPEG, then 3×.
        Assert.InRange(panelAnalysis.PrimaryVideoStream!.Width, 1340, 1350);
        Assert.InRange(panelAnalysis.PrimaryVideoStream.Height, 548, 556);

        LegendFrame overview = await LegendHudCropper.OverviewAsync(frame1080p, CancellationToken.None);
        IMediaAnalysis overviewAnalysis = await FFProbe.AnalyseAsync(new MemoryStream(overview.Data));
        Assert.Equal(960, overviewAnalysis.PrimaryVideoStream!.Width);
        Assert.Equal(540, overviewAnalysis.PrimaryVideoStream.Height);

        LegendFrame small = await LegendHudCropper.OverviewAsync(await TestFrames.JpegAsync(640, 360), CancellationToken.None);
        Assert.Equal(640, (await FFProbe.AnalyseAsync(new MemoryStream(small.Data))).PrimaryVideoStream!.Width);
    }

    [Fact]
    public async Task ReferenceSheetHalves_FitJevsImageLimits()
    {
        IReadOnlyList<LegendFrame> halves =
            await new LegendDetectionResources().ReferenceSheetHalvesAsync(CancellationToken.None);

        Assert.Equal(2, halves.Count);
        foreach (LegendFrame half in halves)
        {
            Assert.Equal("image/png", half.MediaType);
            IMediaAnalysis analysis = await FFProbe.AnalyseAsync(new MemoryStream(half.Data));
            // Jev takes 256 to 1,568 pixels a side.
            Assert.Equal(1525, analysis.PrimaryVideoStream!.Width);
            Assert.Equal(450, analysis.PrimaryVideoStream.Height);
        }
    }

    [Fact]
    public async Task ReferenceCards_CoverEveryLegendInNeighbouringPairs()
    {
        LegendDetectionResources resources = new();
        IReadOnlyList<LegendFrame> pairs = await resources.ReferenceCardsAsync(CancellationToken.None);

        Assert.Equal(2, LegendDetectionResources.ReferenceCardsPerImage);
        Assert.Equal(ApexLegendNames.All.Count / 2, pairs.Count);
        Assert.Equal(pairs.Count, pairs.Select(p => Convert.ToBase64String(p.Data)).Distinct().Count());
        foreach (LegendFrame pair in pairs)
        {
            Assert.Equal("image/png", pair.MediaType);
            IMediaAnalysis analysis = await FFProbe.AnalyseAsync(new MemoryStream(pair.Data));
            // Two 210-pixel cards and the 6-pixel gutter between them.
            Assert.Equal(426, analysis.PrimaryVideoStream!.Width);
            Assert.Equal(LegendHudCropper.SheetCardHeight, analysis.PrimaryVideoStream.Height);
        }

        Assert.Same(pairs, await resources.ReferenceCardsAsync(CancellationToken.None));

        // One card per image works too; a grouping that would straddle the sheet's two rows is refused.
        IReadOnlyList<LegendFrame> singles =
            await LegendHudCropper.SplitReferenceCardsAsync(resources.ReferenceSheet, 1, CancellationToken.None);
        Assert.Equal(ApexLegendNames.All.Count, singles.Count);
        IMediaAnalysis single = await FFProbe.AnalyseAsync(new MemoryStream(singles[^1].Data));
        Assert.Equal(LegendHudCropper.SheetCardWidth, single.PrimaryVideoStream!.Width);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            LegendHudCropper.SplitReferenceCardsAsync(resources.ReferenceSheet, 3, CancellationToken.None));
    }

    [Fact]
    public async Task CropOwnerPanel_Throws_WhenTheFrameIsNotAnImage()
    {
        await Assert.ThrowsAnyAsync<Exception>(() =>
            LegendHudCropper.CropOwnerPanelAsync(new LegendFrame([1, 2, 3], "image/jpeg"), CancellationToken.None));
    }
}

using Reelshelf.ApexLegends.LegendDetection;
using Reelshelf.LegendEvalCli;
using Xunit;

namespace Reelshelf.Test.ApexLegends;

public class LegendEvalHarnessTests
{
    [Fact]
    public void EvalToken_RequiresMinimumLength_AndMatchesExactTokenOnly()
    {
        string shortToken = new('a', LegendEvalAuthentication.MinimumTokenLength - 1);
        string validToken = new('k', LegendEvalAuthentication.MinimumTokenLength);

        Assert.False(LegendEvalAuthentication.Matches(shortToken, shortToken));
        Assert.False(LegendEvalAuthentication.Matches(validToken, ""));
        Assert.False(LegendEvalAuthentication.Matches(validToken, validToken[..^1] + "x"));
        Assert.True(LegendEvalAuthentication.Matches(validToken, validToken));
    }

    [Fact]
    public void DatasetStore_ParsesBothExportShapes_AndSplitsDeterministicallyWithoutHoldoutLeakage()
    {
        Guid evalClipId = Guid.NewGuid();
        Guid reviewClipId = Guid.NewGuid();
        Guid unlabelledClipId = Guid.NewGuid();

        string evalDatasetJson = $$"""
            [
              {
                "clip_id": "{{evalClipId}}",
                "title": "Clutch on KC",
                "length_seconds": 32,
                "video_status": "ready",
                "video_url": "https://media.reelshelf.app/clips/1/av1.mp4",
                "frame_urls": ["https://media.reelshelf.app/clips/1/thumb.jpg"],
                "player_legend": "wraith",
                "teammate_legends": ["ash"],
                "labelled_at": "2026-12-01T00:00:00Z"
              }
            ]
            """;

        List<DatasetStore.RawClip> parsedEval = DatasetStore.ParseExportJson(evalDatasetJson);
        DatasetStore.RawClip first = Assert.Single(parsedEval);
        Assert.Equal(evalClipId, first.ClipId);
        Assert.Equal("Wraith", first.PlayerLegend);
        Assert.Equal(["Ash"], first.TeammateLegends);
        Assert.Equal("https://media.reelshelf.app/clips/1/av1.mp4", first.VideoUrl);

        string reviewClipsJson = $$"""
            [
              {
                "clip_id": "{{reviewClipId}}",
                "title": "Review Clip",
                "length_seconds": 18,
                "sources": [{ "src": "https://media.reelshelf.app/clips/2/av1.mp4", "type": "video/mp4" }],
                "frame_urls": ["https://media.reelshelf.app/clips/2/thumb.jpg"],
                "label": { "player_legend": null, "teammate_legends": [] }
              },
              {
                "clip_id": "{{unlabelledClipId}}",
                "title": "Unlabelled",
                "sources": [],
                "frame_urls": [],
                "label": null
              }
            ]
            """;

        List<DatasetStore.RawClip> parsedReview = DatasetStore.ParseExportJson(reviewClipsJson);
        DatasetStore.RawClip second = Assert.Single(parsedReview);
        Assert.Equal(reviewClipId, second.ClipId);
        Assert.Null(second.PlayerLegend);
        Assert.Equal("https://media.reelshelf.app/clips/2/av1.mp4", second.VideoUrl);

        // Build a synthetic dataset of 60 clips across 3 classes and verify stability + holdout isolation.
        List<DatasetStore.RawClip> synthetic = [];
        for (int i = 0; i < 60; i++)
        {
            string? legend = (i % 3) switch { 0 => "Wraith", 1 => "Horizon", _ => null };
            synthetic.Add(new DatasetStore.RawClip(
                new Guid(i + 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1),
                $"Clip {i}",
                25,
                $"https://media.reelshelf.app/clips/{i}/av1.mp4",
                [$"https://media.reelshelf.app/clips/{i}/t0.jpg"],
                legend,
                []));
        }

        EvalDataset dataset = DatasetStore.BuildDataset(synthetic, "test");
        List<DatasetClip> dev = DatasetStore.SelectSplit(dataset, DatasetStore.DevSplit);
        List<DatasetClip> holdout = DatasetStore.SelectSplit(dataset, DatasetStore.HoldoutSplit);
        List<DatasetClip> quick = DatasetStore.SelectSplit(dataset, DatasetStore.QuickSplit);

        Assert.Equal(60, dev.Count + holdout.Count);
        Assert.NotEmpty(holdout);
        Assert.NotEmpty(quick);
        // Quick clips must come strictly from dev — never from holdout.
        Assert.All(quick, clip => Assert.Equal(DatasetStore.DevSplit, clip.Split));
        Assert.Equal(5, DatasetStore.SelectSplit(dataset, DatasetStore.DevSplit, limit: 5).Count);

        // Adding extra clips never changes an existing clip's dev/holdout split.
        List<DatasetStore.RawClip> expanded =
        [
            .. synthetic,
            new DatasetStore.RawClip(Guid.NewGuid(), "New Clip", 20, null, [], "Wraith", [])
        ];
        EvalDataset expandedDataset = DatasetStore.BuildDataset(expanded, "test");
        Dictionary<Guid, string> before = dataset.Clips.ToDictionary(c => c.ClipId, c => c.Split);
        Dictionary<Guid, string> after = expandedDataset.Clips.ToDictionary(c => c.ClipId, c => c.Split);
        foreach ((Guid id, string split) in before)
        {
            Assert.Equal(split, after[id]);
        }
    }

    [Fact]
    public void EvalRunner_BuildReport_ComputesMetrics_AndWithholdsHoldoutMisses()
    {
        EvalRunConfig config = new(
            CacheDir: ".eval-cache",
            Provider: LegendRecognizerFactory.GeminiDecisionsHybrid,
            Model: GeminiDecisionsLegendRecognizer.DefaultModel,
            ReasoningEffort: null,
            Split: DatasetStore.HoldoutSplit,
            Limit: null,
            Concurrency: 4,
            MaxCostUsd: 1m,
            VideoMode: EvalRunner.ProxyVideoMode,
            VideoResolution: "medium",
            VideoFps: 1.0,
            IncludeContextQuestions: true,
            InputPricePerMtok: 0.10m,
            OutputPricePerMtok: 0m,
            AllowHoldoutMisses: false,
            JsonOutput: false,
            Note: "test");

        List<ClipEvalOutcome> outcomes =
        [
            new(Guid.NewGuid(), "C1", "Wraith", "succeeded", true, "Wraith", 0.95, true, false, 5000, null, 0, 0.0005m, 100, 0, 1200, 1300, null, "{}"),
            new(Guid.NewGuid(), "C2", "Horizon", "succeeded", true, "Ash", 0.90, false, true, 5000, null, 0, 0.0005m, 200, 0, 1800, 2000, null, "{}"),
            new(Guid.NewGuid(), "C3", "Octane", "failed", null, null, null, false, false, null, null, null, null, 50, null, null, 150, "boom", null)
        ];

        EvalSummaryReport holdoutReport = EvalRunner.BuildReport(
            "run-1", DateTimeOffset.UtcNow, "abc123", config, "gemini-decision-1", null, "p1",
            3, false, 4, outcomes, exposeMisses: false);

        Assert.Equal(3, holdoutReport.Scored);
        Assert.Equal(1, holdoutReport.Correct);
        Assert.Equal(1, holdoutReport.ConfidentMistakes);
        Assert.Equal(1, holdoutReport.Failed);
        Assert.Equal(0.0010m, holdoutReport.TotalCostUsd);
        Assert.Equal(0.5m, holdoutReport.CostPerThousandUsd);
        Assert.Null(holdoutReport.Misses);
        Assert.Null(holdoutReport.ConfusionPairs);

        EvalSummaryReport devReport = EvalRunner.BuildReport(
            "run-2", DateTimeOffset.UtcNow, "abc123", config with { Split = DatasetStore.DevSplit },
            "gemini-decision-1", null, "p1", 3, false, 4, outcomes, exposeMisses: true);

        Assert.Equal(2, devReport.Misses!.Count);
        ConfusionPair pair = Assert.Single(devReport.ConfusionPairs!);
        Assert.Equal(("Horizon", "Ash", 1), (pair.Label, pair.Predicted, pair.Count));
    }
}

using Reelshelf.ApexLegends.LegendDetection;
using Reelshelf.ClipTranscription;
using Reelshelf.Video;
using Xunit;

namespace Reelshelf.Test.ClipTranscription;

public class ClipTranscriptionQueueTests
{
    private const string Gemini = "google/gemini-3.5-transcribe";

    private static readonly ClipTranscriptionOptions Enabled = new() { AutoQueue = true, OpenRouterApiKey = "key" };

    [Fact]
    public void ShouldAutoQueue_OnlyReadyClips_WhenConfiguredAndOwnerHasTranscripts()
    {
        foreach (ClipVideoStatus status in Enum.GetValues<ClipVideoStatus>())
        {
            Assert.Equal(status == ClipVideoStatus.Ready,
                ClipTranscriptionService.ShouldAutoQueue(Enabled, status, ownerHasTranscripts: true));
            Assert.False(ClipTranscriptionService.ShouldAutoQueue(Enabled, status, ownerHasTranscripts: false));
        }

        Assert.False(ClipTranscriptionService.ShouldAutoQueue(
            new ClipTranscriptionOptions { AutoQueue = false, OpenRouterApiKey = "key" }, ClipVideoStatus.Ready, true));
        Assert.False(ClipTranscriptionService.ShouldAutoQueue(
            new ClipTranscriptionOptions { AutoQueue = true, OpenRouterApiKey = "" }, ClipVideoStatus.Ready, true));
        Assert.False(ClipTranscriptionService.ShouldAutoQueue(
            new ClipTranscriptionOptions { AutoQueue = true, OpenRouterApiKey = "key", Model = " " }, ClipVideoStatus.Ready, true));
    }

    [Fact]
    public void VocabularyAndPrompt_SanitizeTerms_AndMatchModelCapabilities()
    {
        TranscriptionPrompt apex = TranscriptionPrompt.For("Apex Legends", "apex-legends", Gemini);
        Assert.Equal("Apex Legends", apex.Keywords[0]);
        Assert.Equal(ApexLegendNames.All.Count + 1, apex.Keywords.Count);
        Assert.Contains("Mad Maggie", apex.Keywords);

        TranscriptionPrompt cod = TranscriptionPrompt.For("Call of Duty: Warzone", "call-of-duty-warzone", Gemini);
        Assert.Equal(["Call of Duty: Warzone"], cod.Keywords);

        Assert.Equal(["Game Name"], TranscriptionPrompt.For("<Game\r\nName>", "custom", Gemini).Keywords);
        Assert.Empty(TranscriptionPrompt.For(null, null, Gemini).Keywords);

        (string Model, bool HasPrompt, bool HasKeywords)[] modelCases =
        [
            (Gemini, false, true),
            ("openai/gpt-transcribe", true, true),
            ("openai/gpt-4o-transcribe", true, false),
            ("deepgram/nova-3", false, false)
        ];

        foreach ((string model, bool hasPrompt, bool hasKeywords) in modelCases)
        {
            TranscriptionPrompt prompt = TranscriptionPrompt.For("Apex Legends", "apex-legends", model);
            Assert.Equal(hasPrompt, prompt.Prompt is not null);
            if (hasPrompt)
            {
                Assert.Contains("Apex Legends", prompt.Prompt);
            }

            Assert.Equal(hasKeywords, prompt.Keywords.Count > 0);
        }
    }

    [Fact]
    public void DefaultsAndFallback_PriceDefaults_AndDisableFallbackWhenBlankOrPrimary()
    {
        ClipTranscriptionOptions defaults = new();
        Assert.Equal(Gemini, defaults.Model);
        Assert.Equal("deepgram/nova-3", defaults.EffectiveFallbackModel);
        Assert.True(defaults.CostPerMinuteUsd.ContainsKey(defaults.Model));
        Assert.True(defaults.CostPerMinuteUsd.ContainsKey(defaults.FallbackModel));

        foreach (string fallback in new[] { "", "  ", Gemini, Gemini.ToUpperInvariant() })
        {
            Assert.Null(new ClipTranscriptionOptions { FallbackModel = fallback }.EffectiveFallbackModel);
        }
    }

    [Fact]
    public void EstimateCost_AddsFallbackMinutes_AndHandlesMissingPricesOrNoFallback()
    {
        Dictionary<string, decimal> prices = new ClipTranscriptionOptions().CostPerMinuteUsd;
        ClipTranscriptionStatements.UsageRow row = new()
        {
            Model = Gemini, AudioSeconds = 600, FallbackModel = "deepgram/nova-3", FallbackAudioSeconds = 120
        };

        // 10 minutes of Gemini at $0.003 plus 2 minutes of Deepgram at $0.0043.
        Assert.Equal(0.0386m, ClipTranscriptionService.EstimateCost(prices, row));

        // Zero fallback seconds with no fallback model still prices the primary minutes.
        ClipTranscriptionStatements.UsageRow primaryOnly = new()
        {
            Model = Gemini, AudioSeconds = 600, FallbackModel = null, FallbackAudioSeconds = 0
        };
        Assert.Equal(0.03m, ClipTranscriptionService.EstimateCost(prices, primaryOnly));

        // Missing fallback price (when fallback ran) or missing primary price returns null.
        row.FallbackModel = "unpriced/model";
        Assert.Null(ClipTranscriptionService.EstimateCost(prices, row));

        ClipTranscriptionStatements.UsageRow unpricedPrimary = new()
        {
            Model = "unpriced/primary", AudioSeconds = 600, FallbackModel = null, FallbackAudioSeconds = 0
        };
        Assert.Null(ClipTranscriptionService.EstimateCost(prices, unpricedPrimary));
    }
}

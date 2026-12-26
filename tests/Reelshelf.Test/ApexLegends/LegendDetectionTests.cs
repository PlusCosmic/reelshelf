using System.Text.Json;
using Anthropic;
using Microsoft.Extensions.AI;
using Reelshelf.ApexLegends.LegendDetection;
using Xunit;

namespace Reelshelf.Test.ApexLegends;

public class LegendDetectionTests
{
    private const string PlayerOnlyResponse = """
        { "hud_detected": true, "player": { "legend": "wraith", "legend_confidence": 0.93 } }
        """;

    /// <summary>The shape earlier prompts asked for, with names and teammates.</summary>
    private const string ValidResponse = """
        {
          "hud_detected": true,
          "player": { "name": "PlusCosmic", "legend": "mad_maggie", "name_confidence": 0.95, "legend_confidence": 0.92 },
          "teammates": [
            { "slot": 1, "name": "[TAG] Mate", "legend": "Wraith", "name_confidence": 0.8, "legend_confidence": 0.9 },
            { "slot": 2, "name": null, "legend": "Not A Legend", "name_confidence": 0, "legend_confidence": 0.7 }
          ]
        }
        """;

    [Fact]
    public void Parse_NormalizesLegends_HandlesPlayerOnly_AndRoundTripsTeammates()
    {
        LegendDetectionResult full = LegendDetectionResult.Parse(ValidResponse);
        Assert.True(full.HudDetected);
        Assert.Equal("PlusCosmic", full.Player.Name);
        Assert.Equal("Mad Maggie", full.Player.Legend);
        Assert.Equal(0.92, full.Player.LegendConfidence);
        Assert.Equal("[TAG] Mate", full.Teammates![0].Name);
        Assert.Equal("Wraith", full.Teammates[0].Legend);
        Assert.Null(full.Teammates[1].Legend);
        Assert.Equal(0, full.Teammates[1].LegendConfidence);
        Assert.Equal(full.Teammates, LegendDetectionResult.ParseTeammates(full.TeammatesJson()!));

        LegendDetectionResult playerOnly = LegendDetectionResult.Parse(PlayerOnlyResponse);
        Assert.Equal("Wraith", playerOnly.Player.Legend);
        Assert.Equal(0.93, playerOnly.Player.LegendConfidence);
        Assert.Null(playerOnly.Player.Name);
        Assert.Null(playerOnly.Player.NameConfidence);
        Assert.Null(playerOnly.Teammates);
        Assert.Null(playerOnly.TeammatesJson());
    }

    [Fact]
    public async Task ParseAndRecognizer_RejectMalformedResponses_AndKeepRawResponse()
    {
        foreach (string json in new[] { "not json", "null", """{ "hud_detected": false }""" })
        {
            Assert.ThrowsAny<JsonException>(() => LegendDetectionResult.Parse(json));
        }

        ChatClientLegendRecognizer recognizer = new(new RecordingChatClient("oops"), new LegendDetectionResources());
        JsonException ex = await Assert.ThrowsAnyAsync<JsonException>(() =>
            recognizer.RecognizeAsync(Images(new LegendFrame([1], "image/jpeg")), CancellationToken.None));
        Assert.Equal("oops", ex.Data["RawResponse"]);
    }

    [Fact]
    public void ShouldEscalate_OnlyUnsureAutomaticRunsThatSawTheHud_WhenConfigured()
    {
        LegendDetectionOptions options = new() { EscalationModel = "gpt-6-sol", EscalateBelow = 0.9 };
        (string Trigger, string Model, bool Hud, string? Legend, double Confidence, bool Expected)[] cases =
        [
            ("auto", "gpt-6-luna", true, "Horizon", 0.86, true),
            ("auto", "gpt-6-luna", true, null, 0.0, true),
            ("auto", "gpt-6-luna", true, "Horizon", 0.9, false),
            ("auto", "gpt-6-luna", false, null, 0.0, false),
            ("manual", "gpt-6-luna", true, "Horizon", 0.5, false),
            ("escalation", "gpt-6-sol", true, "Horizon", 0.5, false),
            ("auto", "GPT-6-SOL", true, "Horizon", 0.5, false)
        ];

        foreach ((string trigger, string model, bool hud, string? legend, double confidence, bool expected) in cases)
        {
            LegendDetectionResult result = new(hud, new DetectedPlayer(legend, confidence));
            Assert.Equal(expected, LegendDetectionService.ShouldEscalate(trigger, model, result, options));
        }

        LegendDetectionResult unsure = new(true, new DetectedPlayer(null, 0));
        Assert.False(LegendDetectionService.ShouldEscalate("auto", "gpt-6-luna", unsure, new LegendDetectionOptions()));
    }

    [Fact]
    public void CanonicalizeAndReasoningEffort_NormalizeAndRejectUnknown()
    {
        (string? Input, string? Expected)[] legendCases =
        [
            ("wraith", "Wraith"),
            ("MAD MAGGIE", "Mad Maggie"),
            ("Mad-Maggie", "Mad Maggie"),
            ("Axle", "Axle"),
            ("Revenant Reborn", null),
            ("", null),
            (null, null)
        ];

        foreach ((string? input, string? expected) in legendCases)
        {
            Assert.Equal(expected, ApexLegendNames.Canonicalize(input));
        }

        Assert.Equal("worlds_edge", ApexMapNames.Canonicalize(" Worlds_Edge "));
        Assert.Equal("unknown", ApexMapNames.Canonicalize("UNKNOWN"));
        Assert.Null(ApexMapNames.Canonicalize("not_a_map"));
        Assert.Null(ApexMapNames.Canonicalize(""));

        Assert.Equal("battle_royale_ranked", ApexModeNames.Canonicalize(" BATTLE_ROYALE_RANKED "));
        Assert.Equal("unknown", ApexModeNames.Canonicalize("unknown"));
        Assert.Null(ApexModeNames.Canonicalize("arenas_old"));
        Assert.Null(ApexModeNames.Canonicalize(null));

        (string? Effort, string? Expected)[] effortCases =
        [
            (null, null),
            ("", null),
            ("   ", null),
            (" High ", "high"),
            ("xhigh", "xhigh")
        ];

        foreach ((string? effort, string? expected) in effortCases)
        {
            Assert.Equal(expected, LegendReasoningEffort.Normalize(effort));
        }

        Assert.Throws<ArgumentException>(() => LegendReasoningEffort.Normalize("extreme"));
    }

    [Fact]
    public void Resources_AreEmbedded_AndRecognizerPromptVersionsAreStableAndDistinct()
    {
        LegendDetectionResources resources = new();
        LegendDetectionResources reloaded = new();

        Assert.False(string.IsNullOrWhiteSpace(resources.Prompt));
        Assert.False(string.IsNullOrWhiteSpace(resources.DecisionsPrompt));
        Assert.False(string.IsNullOrWhiteSpace(resources.GeminiVideoDecisionsPrompt));
        Assert.False(string.IsNullOrWhiteSpace(resources.GeminiHybridDecisionsPrompt));
        Assert.Equal(JsonValueKind.Object, resources.ResponseSchema.ValueKind);
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], resources.ReferenceSheet[..4]);

        ILegendRecognizer chat = new ChatClientLegendRecognizer(new RecordingChatClient("{}"), resources);
        ILegendRecognizer decisions = new DecisionsLegendRecognizer(new HttpClient(), "key", "gpt-6-luna", resources);
        ILegendRecognizer anthropic = new AnthropicLegendRecognizer(
            new AnthropicClient { ApiKey = "key" }, "claude-sonnet-5-5", null, resources);
        ILegendRecognizer openRouter = new OpenRouterDecisionsLegendRecognizer(
            new HttpClient(), "key", "typesafe/jev-1.14", resources);
        ILegendRecognizer geminiVideo = new GeminiDecisionsLegendRecognizer(
            new HttpClient(), new HttpClient(), "key", "gemini-decision-2", resources, includeHudPanels: false);
        ILegendRecognizer geminiHybrid = new GeminiDecisionsLegendRecognizer(
            new HttpClient(), new HttpClient(), "key", "gemini-decision-2", resources, includeHudPanels: true);
        ILegendRecognizer geminiVideoHighRes = new GeminiDecisionsLegendRecognizer(
            new HttpClient(), new HttpClient(), "key", "gemini-decision-2", resources, includeHudPanels: false,
            videoResolution: "high");
        ILegendRecognizer geminiHybridWithoutProxy = new GeminiDecisionsLegendRecognizer(
            new HttpClient(), new HttpClient(), "key", "gemini-decision-2", resources, includeHudPanels: true,
            useVideoProxy: false);

        Assert.Equal(resources.PromptVersion, chat.PromptVersion);
        Assert.Equal(resources.DecisionsPromptVersion, decisions.PromptVersion);
        Assert.Equal(resources.AnthropicPromptVersion, anthropic.PromptVersion);
        Assert.Equal(resources.OpenRouterDecisionsPromptVersion, openRouter.PromptVersion);

        Assert.Equal(resources.PromptVersion, reloaded.PromptVersion);
        Assert.Equal(resources.DecisionsPromptVersion, reloaded.DecisionsPromptVersion);
        Assert.Equal(resources.AnthropicPromptVersion, reloaded.AnthropicPromptVersion);
        Assert.Equal(resources.OpenRouterDecisionsPromptVersion, reloaded.OpenRouterDecisionsPromptVersion);
        Assert.Equal(
            reloaded.GeminiDecisionsPromptVersion(false, "medium", 0.5, true, true),
            geminiVideo.PromptVersion);
        Assert.Equal(
            reloaded.GeminiDecisionsPromptVersion(true, "medium", 0.5, true, true),
            geminiHybrid.PromptVersion);

        string[] versions =
        [
            chat.PromptVersion, decisions.PromptVersion, anthropic.PromptVersion, openRouter.PromptVersion,
            geminiVideo.PromptVersion, geminiHybrid.PromptVersion, geminiVideoHighRes.PromptVersion,
            geminiHybridWithoutProxy.PromptVersion
        ];
        Assert.All(versions, version => Assert.Matches("^[0-9a-f]{12}$", version));
        Assert.Equal(8, versions.Distinct().Count());
    }

    [Fact]
    public async Task Recognizer_SendsPromptThenReferenceSheetThenEachOverviewAndPanel_WithTheSchema()
    {
        LegendDetectionResources resources = new();
        RecordingChatClient chatClient = new(ValidResponse);
        ChatClientLegendRecognizer recognizer = new(chatClient, resources);
        LegendScreenshot[] screenshots =
        [
            new(new LegendFrame([1, 1], "image/jpeg"), new LegendFrame([1, 2], "image/jpeg")),
            new(new LegendFrame([2, 1], "image/jpeg"), new LegendFrame([2, 2], "image/jpeg"))
        ];

        LegendRecognition recognition = await recognizer.RecognizeAsync(screenshots, CancellationToken.None);

        Assert.Equal("Mad Maggie", recognition.Result.Player.Legend);
        Assert.Equal(ValidResponse, recognition.RawResponse);
        Assert.Equal(1200, recognition.InputTokens);
        Assert.Equal(900, recognition.CachedInputTokens);
        Assert.Equal(150, recognition.OutputTokens);

        List<ChatMessage> messages = chatClient.Messages!;
        Assert.Equal(ChatRole.System, messages[0].Role);
        Assert.Equal(resources.Prompt, messages[0].Text);

        List<DataContent> sent = messages[1].Contents.OfType<DataContent>().ToList();
        Assert.Equal(5, sent.Count);
        Assert.Equal("image/png", sent[0].MediaType);
        Assert.Equal(resources.ReferenceSheet, sent[0].Data.ToArray());
        Assert.Equal(
            [[1, 1], [1, 2], [2, 1], [2, 2]],
            sent.Skip(1).Select(image => image.Data.ToArray()).ToList());
        List<string> labels = messages[1].Contents.OfType<TextContent>().Select(text => text.Text).ToList();
        Assert.Contains("Screenshot 2 of 2, full screen:", labels);
        Assert.Contains("Screenshot 2 of 2, close-up of the bottom-left HUD panel:", labels);

        ChatResponseFormatJson format = Assert.IsType<ChatResponseFormatJson>(chatClient.Options!.ResponseFormat);
        Assert.Equal(resources.ResponseSchema.GetRawText(), format.Schema!.Value.GetRawText());
    }

    private static List<LegendScreenshot> Images(params LegendFrame[] panels)
    {
        return panels.Select(panel => new LegendScreenshot(new LegendFrame([0], "image/jpeg"), panel)).ToList();
    }

    private sealed class RecordingChatClient(string responseText) : IChatClient
    {
        public List<ChatMessage>? Messages { get; private set; }
        public ChatOptions? Options { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Messages = messages.ToList();
            Options = options;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, responseText))
            {
                Usage = new UsageDetails { InputTokenCount = 1200, CachedInputTokenCount = 900, OutputTokenCount = 150 }
            });
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public object? GetService(Type serviceType, object? serviceKey = null)
        {
            return null;
        }

        public void Dispose()
        {
        }
    }
}

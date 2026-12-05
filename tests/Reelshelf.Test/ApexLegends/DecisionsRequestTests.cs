using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Reelshelf.ApexLegends.LegendDetection;
using Xunit;

namespace Reelshelf.Test.ApexLegends;

/// <summary>
/// Runs the Decisions API recognizer against canned replies, pinning the request it sends (prompt, every image,
/// both questions with every legend as a choice) and how answers become a result.
/// </summary>
public class DecisionsRequestTests
{
    private static string Response(
        double hudProbability,
        string choice,
        double choiceProbability,
        string usage = "")
    {
        return $$"""
            {
              "answers": [
                { "type": "predicate", "name": "hud_detected", "probability": {{hudProbability}} },
                {
                  "type": "choice",
                  "name": "legend",
                  "choice": "{{choice}}",
                  "probabilities": [
                    { "value": "{{choice}}", "probability": {{choiceProbability}} },
                    { "value": "unidentifiable", "probability": 0.01 }
                  ],
                  "confidence": 0.5
                }
              ]{{usage}}
            }
            """;
    }

    [Fact]
    public async Task SendsPromptImagesAndQuestions()
    {
        RecordingHandler handler = new(Response(0.97, "Horizon", 0.93));
        LegendDetectionResources resources = new();

        LegendRecognition recognition = await Recognizer(handler, resources).RecognizeAsync(
            Images(new LegendFrame([1, 2, 3], "image/jpeg"), new LegendFrame([4, 5, 6], "image/jpeg")),
            CancellationToken.None);

        Assert.Equal("https://api.openai.com/v1/decisions", handler.RequestUri!.ToString());
        Assert.Equal("Bearer test-key", handler.Authorization);
        JsonElement request = handler.RequestBody!.Value;
        Assert.Equal("gpt-6-luna", request.GetProperty("model").GetString());

        List<JsonElement> parts = request.GetProperty("input")[0].GetProperty("content").EnumerateArray().ToList();
        Assert.Equal(resources.DecisionsPrompt, parts[0].GetProperty("text").GetString());
        List<string> images = parts
            .Where(part => part.GetProperty("type").GetString() == "input_image")
            .Select(part => part.GetProperty("image_url").GetString()!)
            .ToList();
        Assert.Equal(5, images.Count);
        Assert.StartsWith("data:image/png;base64,", images[0]);
        Assert.Equal("data:image/jpeg;base64," + Convert.ToBase64String([4, 5, 6]), images[4]);
        Assert.Contains(parts, part => part.TryGetProperty("text", out JsonElement text)
                                       && text.GetString() == "Screenshot 2 of 2, close-up of the bottom-left HUD panel:");

        JsonElement[] questions = request.GetProperty("questions").EnumerateArray().ToArray();
        Assert.Equal("predicate", questions[0].GetProperty("type").GetString());
        Assert.Equal("hud_detected", questions[0].GetProperty("name").GetString());
        Assert.Equal("choice", questions[1].GetProperty("type").GetString());
        List<string?> choices = questions[1].GetProperty("choices").EnumerateArray()
            .Select(choice => choice.GetProperty("value").GetString())
            .ToList();
        Assert.Equal([.. ApexLegendNames.All, "unidentifiable"], choices);

        Assert.True(recognition.Result.HudDetected);
        Assert.Equal("Horizon", recognition.Result.Player.Legend);
        Assert.Equal(0.93, recognition.Result.Player.LegendConfidence);
        Assert.Null(recognition.InputTokens);
        Assert.Contains("\"answers\"", recognition.RawResponse);
    }

    [Fact]
    public async Task Read_HandlesUnidentifiableOffSheetBoundaryFallbackUsageAndWrongType()
    {
        LegendRecognition unidentifiable = DecisionsLegendRecognizer.Read(Response(0.2, "unidentifiable", 0.88));
        Assert.False(unidentifiable.Result.HudDetected);
        Assert.Null(unidentifiable.Result.Player.Legend);
        Assert.Equal(0, unidentifiable.Result.Player.LegendConfidence);

        LegendRecognition offSheet = DecisionsLegendRecognizer.Read(Response(0.9, "Kraber", 0.9));
        Assert.Null(offSheet.Result.Player.Legend);
        Assert.Equal(0, offSheet.Result.Player.LegendConfidence);

        // hud_detected >= 0.5 boundary.
        Assert.True(DecisionsLegendRecognizer.Read(Response(0.5, "Wraith", 0.8)).Result.HudDetected);
        Assert.False(DecisionsLegendRecognizer.Read(Response(0.499, "Wraith", 0.8)).Result.HudDetected);

        // Missing probabilities falls back to confidence.
        const string noProbabilities = """
            {
              "answers": [
                { "type": "predicate", "name": "hud_detected", "probability": 0.9 },
                { "type": "choice", "name": "legend", "choice": "Ash", "confidence": 0.73 }
              ]
            }
            """;
        LegendRecognition fallback = DecisionsLegendRecognizer.Read(noProbabilities);
        Assert.Equal("Ash", fallback.Result.Player.Legend);
        Assert.Equal(0.73, fallback.Result.Player.LegendConfidence);

        LegendRecognition withUsage = DecisionsLegendRecognizer.Read(Response(0.9, "Mad Maggie", 0.9,
            """, "usage": { "input_tokens": 12000, "input_tokens_details": { "cached_tokens": 9000 } }"""));
        Assert.Equal("Mad Maggie", withUsage.Result.Player.Legend);
        Assert.Equal(12000, withUsage.InputTokens);
        Assert.Equal(9000, withUsage.CachedInputTokens);
        Assert.Null(withUsage.OutputTokens);

        const string wrongType = """
            {
              "answers": [
                { "type": "choice", "name": "hud_detected", "probability": 0.9 },
                { "type": "choice", "name": "legend", "choice": "Ash", "confidence": 0.9 }
              ]
            }
            """;
        JsonException wrongTypeEx = await Assert.ThrowsAsync<JsonException>(() =>
            Recognizer(new RecordingHandler(wrongType), new LegendDetectionResources())
                .RecognizeAsync(Images(new LegendFrame([1], "image/jpeg")), CancellationToken.None));
        Assert.Equal(wrongType, wrongTypeEx.Data["RawResponse"]);
    }

    [Fact]
    public async Task RefusalAndErrorStatus_ThrowWithDetails()
    {
        LegendDetectionResources resources = new();
        List<LegendScreenshot> screenshots = Images(new LegendFrame([1], "image/jpeg"));

        const string refusal = """
            { "answers": [
                { "type": "predicate", "name": "hud_detected", "probability": 0.9 },
                { "type": "refusal", "name": "legend" }
            ] }
            """;
        InvalidOperationException refusalEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Recognizer(new RecordingHandler(refusal), resources).RecognizeAsync(screenshots, CancellationToken.None));
        Assert.Contains("refused legend", refusalEx.Message);
        Assert.Equal(refusal, refusalEx.Data["RawResponse"]);

        RecordingHandler errorHandler = new("""{ "error": { "message": "too many images" } }""", HttpStatusCode.BadRequest);
        HttpRequestException httpEx = await Assert.ThrowsAsync<HttpRequestException>(() =>
            Recognizer(errorHandler, resources).RecognizeAsync(screenshots, CancellationToken.None));
        Assert.Equal(HttpStatusCode.BadRequest, httpEx.StatusCode);
        Assert.Contains("too many images", httpEx.Message);
    }

    [Fact]
    public void Factory_ConfiguresProviders_BuildsRecognizers_AndRejectsUnconfigured()
    {
        LegendRecognizerFactory empty = Factory(new LegendDetectionOptions());
        Assert.Empty(empty.ConfiguredProviders());
        Assert.Throws<InvalidOperationException>(() => empty.Create("openai", "gpt-6-luna", null));
        Assert.Throws<InvalidOperationException>(() => empty.Create("unknown", "model", null));

        LegendRecognizerFactory openAi = Factory(new LegendDetectionOptions
        {
            Providers = { ["openai"] = new LegendDetectionProviderOptions { ApiKey = "key" } }
        });
        Assert.Equal(["openai", "openai-decisions"], openAi.ConfiguredProviders());
        Assert.IsType<DecisionsLegendRecognizer>(openAi.Create("OpenAI-Decisions", "gpt-6-luna", null));
        Assert.IsType<ChatClientLegendRecognizer>(openAi.Create("openai", "gpt-6-luna", "low"));
        Assert.False(openAi.SupportsReasoningEffort("openai-decisions"));
        Assert.True(openAi.SupportsReasoningEffort("openai"));
        Assert.Equal("gpt-6-luna", openAi.DefaultModel("openai-decisions"));
        Assert.Null(openAi.DefaultModel("openai"));

        LegendRecognizerFactory others = Factory(new LegendDetectionOptions
        {
            Providers =
            {
                ["openrouter"] = new LegendDetectionProviderOptions { ApiKey = "or-key" },
                ["gemini"] = new LegendDetectionProviderOptions { ApiKey = "gem-key" },
                ["anthropic"] = new LegendDetectionProviderOptions { ApiKey = "ant-key" }
            }
        });
        Assert.Equal(["openrouter-decisions", "gemini-decisions-video", "gemini-decisions-hybrid", "anthropic"],
            others.ConfiguredProviders());
        Assert.IsType<OpenRouterDecisionsLegendRecognizer>(others.Create("openrouter-decisions", "typesafe/jev-1.14", null));
        ILegendRecognizer geminiVideo = Assert.IsType<GeminiDecisionsLegendRecognizer>(
            others.Create("gemini-decisions-video", "gemini-decision-1", null));
        ILegendRecognizer geminiHybrid = Assert.IsType<GeminiDecisionsLegendRecognizer>(
            others.Create("Gemini-Decisions-Hybrid", "gemini-decision-1", null));
        Assert.Equal(LegendInputKind.Video, geminiVideo.InputKind);
        Assert.Equal(LegendInputKind.VideoAndPanels, geminiHybrid.InputKind);
        Assert.IsType<AnthropicLegendRecognizer>(others.Create("Anthropic", "claude-haiku-5-5", "low"));
        Assert.False(others.SupportsReasoningEffort("openrouter-decisions"));
        Assert.False(others.SupportsReasoningEffort("gemini-decisions-video"));
        Assert.False(others.SupportsReasoningEffort("gemini-decisions-hybrid"));
        Assert.True(others.SupportsReasoningEffort("anthropic"));
        Assert.Equal("typesafe/jev-1.14", others.DefaultModel("openrouter-decisions"));
        Assert.Equal("gemini-decision-1", others.DefaultModel("gemini-decisions-video"));
        Assert.Equal("gemini-decision-1", others.DefaultModel("gemini-decisions-hybrid"));
        Assert.Null(others.DefaultModel("anthropic"));
        Assert.False(others.IsConfigured("openrouter"));
        Assert.False(others.IsConfigured("gemini"));
    }

    private static LegendRecognizerFactory Factory(LegendDetectionOptions options)
    {
        return new LegendRecognizerFactory(new FixedOptions(options), new LegendDetectionResources(),
            new NewHttpClients());
    }

    private sealed class FixedOptions(LegendDetectionOptions value) : IOptionsMonitor<LegendDetectionOptions>
    {
        public LegendDetectionOptions CurrentValue => value;

        public LegendDetectionOptions Get(string? name)
        {
            return value;
        }

        public IDisposable? OnChange(Action<LegendDetectionOptions, string?> listener)
        {
            return null;
        }
    }

    private sealed class NewHttpClients : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            return new HttpClient();
        }
    }

    private static DecisionsLegendRecognizer Recognizer(RecordingHandler handler, LegendDetectionResources resources)
    {
        return new DecisionsLegendRecognizer(new HttpClient(handler), "test-key", "gpt-6-luna", resources);
    }

    private static List<LegendScreenshot> Images(params LegendFrame[] panels)
    {
        return panels.Select(panel => new LegendScreenshot(new LegendFrame([0], "image/jpeg"), panel)).ToList();
    }

    private sealed class RecordingHandler(string responseJson, HttpStatusCode status = HttpStatusCode.OK)
        : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public string? Authorization { get; private set; }
        public JsonElement? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization?.ToString();
            string body = await request.Content!.ReadAsStringAsync(cancellationToken);
            RequestBody = JsonDocument.Parse(body).RootElement.Clone();
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        }
    }
}

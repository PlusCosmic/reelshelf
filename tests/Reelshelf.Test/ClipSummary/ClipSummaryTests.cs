using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Reelshelf.ClipSummary;
using Xunit;

namespace Reelshelf.Test.ClipSummary;

public class ClipSummaryTests
{
    private const string Transcript = "No way. NO WAY, did you see that?! Jonno, get the banner... I'm out of ammo";

    [Fact]
    public void Parse_NormalizesMoodTagsQuotesAndPeople()
    {
        ClipSummaryResult result = ClipSummaryResult.Parse(
            Response(
                moodTags: ["Hype", "spicy", "funny", "hype"],
                quotes: ["no way, did you see that", "NO WAY, did you see that", "Jonno get the banner", "I'm out of bullets", "  "],
                people: [" Jonno ", "jonno", ""]),
            Transcript);

        Assert.Equal(["funny", "hype"], result.MoodTags);
        Assert.Equal(["no way, did you see that", "Jonno get the banner"], result.Quotes);
        Assert.Equal(["Jonno"], result.People);

        // An empty transcript drops every quote.
        ClipSummaryResult emptyTranscript = ClipSummaryResult.Parse(Response(quotes: ["gg"]), "");
        Assert.Empty(emptyTranscript.Quotes);
    }

    [Fact]
    public void Parse_RejectsMalformedOrEmptyDescriptionResponses()
    {
        Assert.ThrowsAny<JsonException>(() => ClipSummaryResult.Parse(Response(description: " "), Transcript));
        Assert.ThrowsAny<JsonException>(() => ClipSummaryResult.Parse("not json", Transcript));
        Assert.ThrowsAny<JsonException>(() => ClipSummaryResult.Parse("null", Transcript));
    }

    [Fact]
    public void EmbeddingTextAndQuotes_FormatAndRoundTrip()
    {
        ClipSummaryResult tagged = new("A late win.", ["clutch", "hype"], ["\"quoted\" line", "two"], []);
        ClipSummaryResult untagged = tagged with { MoodTags = [] };

        Assert.Equal("A late win.\nMood: clutch, hype", tagged.EmbeddingText());
        Assert.Equal("A late win.", untagged.EmbeddingText());
        Assert.Equal(tagged.Quotes, ClipSummaryResult.ParseQuotes(tagged.QuotesJson()));
    }

    [Fact]
    public void Message_FormatsMetadataLegendAndSpeechStates()
    {
        string full = Input(Transcript, playerLegend: "Wraith").ToMessage();
        Assert.Contains("Game: Apex Legends", full);
        Assert.Contains("Title: Final ring", full);
        Assert.Contains("Date: 14 March 2026", full);
        Assert.Contains("Legend the owner was playing (detected from the HUD): Wraith", full);
        Assert.Contains($"Transcript:\n\"\"\"\n{Transcript}\n\"\"\"", full.ReplaceLineEndings("\n"));

        string noLegend = new ClipSummaryInput("  ", null, new DateTimeOffset(2026, 3, 14, 20, 0, 0, TimeSpan.Zero),
            null, true, "  ").ToMessage();
        Assert.Contains("Game: unknown", noLegend);
        Assert.Contains("Title: untitled", noLegend);
        Assert.DoesNotContain("Legend the owner", noLegend);
        Assert.Contains("Transcript: empty.", noLegend);

        Assert.Contains("Transcript: none. The clip has no audio track", Input("", hasAudio: false).ToMessage());
        Assert.Contains("Transcript (only 1 word, so there is little speech to go on):", Input("nice").ToMessage());
        Assert.Contains("Transcript (only 2 words, so there is little speech to go on):", Input("oh no").ToMessage());
    }

    [Fact]
    public void ResourcesSchemaAndPrompt_AreEmbeddedVersionedAndMatchMoodTags()
    {
        ClipSummaryResources resources = new();

        Assert.Contains("mood_tags", resources.Prompt);
        Assert.Matches("^[0-9a-f]{12}$", resources.PromptVersion);
        Assert.Equal(resources.PromptVersion, new ClipSummaryResources().PromptVersion);

        JsonElement tags = resources.ResponseSchema
            .GetProperty("properties").GetProperty("mood_tags").GetProperty("items").GetProperty("enum");
        Assert.Equal(ClipMoodTags.All, tags.EnumerateArray().Select(tag => tag.GetString()!).ToList());
        Assert.All(ClipMoodTags.All, tag => Assert.Contains($"`{tag}`", resources.Prompt));
    }

    [Fact]
    public async Task Summarizer_SendsThePromptAndClip_AndValidatesTheAnswer()
    {
        ClipSummaryResources resources = new();
        RecordingChatClient chatClient = new(Response(moodTags: ["hype", "made-up"], quotes: ["NO WAY", "nope"]));
        ChatClientClipSummarizer summarizer = new(chatClient, resources);

        ClipSummarization summarization = await summarizer.SummarizeAsync(Input(Transcript), CancellationToken.None);

        Assert.Equal(resources.Prompt, chatClient.Messages![0].Text);
        Assert.Equal(Input(Transcript).ToMessage(), chatClient.Messages[1].Text);
        ChatResponseFormatJson format = Assert.IsType<ChatResponseFormatJson>(chatClient.Options!.ResponseFormat);
        Assert.Equal(resources.ResponseSchema.GetRawText(), format.Schema!.Value.GetRawText());

        Assert.Equal(["hype"], summarization.Result.MoodTags);
        Assert.Equal(["NO WAY"], summarization.Result.Quotes);
        Assert.Equal(1200, summarization.InputTokens);
        Assert.Equal(900, summarization.CachedInputTokens);
        Assert.Equal(150, summarization.OutputTokens);
    }

    [Fact]
    public async Task Summarizer_KeepsTheRawResponse_WhenItCannotBeParsed()
    {
        ChatClientClipSummarizer summarizer = new(new RecordingChatClient("oops"), new ClipSummaryResources());

        JsonException ex = await Assert.ThrowsAnyAsync<JsonException>(() =>
            summarizer.SummarizeAsync(Input(Transcript), CancellationToken.None));

        Assert.Equal("oops", ex.Data["RawResponse"]);
    }

    [Fact]
    public void TranscriptionTrigger_DecidesTheSummaryTrigger()
    {
        (string Transcription, bool HeardSpeech, string? Expected)[] cases =
        [
            ("auto", true, "auto"),
            ("auto", false, "auto"),
            ("retry", true, "retry"),
            ("retry", false, null),
            ("manual", true, null)
        ];

        foreach ((string transcription, bool heardSpeech, string? expected) in cases)
        {
            Assert.Equal(expected, ClipSummaryService.TriggerForTranscription(transcription, heardSpeech));
        }
    }

    [Fact]
    public async Task EmbedderAndFactory_EnforceDimensionsAndConfiguration()
    {
        RecordingEmbeddingGenerator validGen = new(new float[ClipSummarizerFactory.EmbeddingDimensions], inputTokens: 42);
        ChatClientClipEmbedder embedder = new(validGen);

        ClipEmbedding result = await embedder.EmbedAsync("A late win.", CancellationToken.None);
        Assert.Equal(ClipSummarizerFactory.EmbeddingDimensions, validGen.Options?.Dimensions);
        Assert.Equal(["A late win."], validGen.Inputs);
        Assert.Equal(ClipSummarizerFactory.EmbeddingDimensions, result.Vector.Length);
        Assert.Equal(42, result.InputTokens);

        ChatClientClipEmbedder wrongDims = new(new RecordingEmbeddingGenerator(new float[512], inputTokens: 10));
        await Assert.ThrowsAsync<InvalidOperationException>(() => wrongDims.EmbedAsync("test", CancellationToken.None));

        ClipSummaryResources resources = new();
        ClipSummarizerFactory unconfigured = new(new FixedOptions(new ClipSummaryOptions()), resources);
        Assert.False(unconfigured.IsConfigured("openai"));
        Assert.False(unconfigured.IsEmbeddingConfigured);
        Assert.Throws<InvalidOperationException>(() => unconfigured.Create("openai", "gpt-5", null));
        Assert.Throws<InvalidOperationException>(() => unconfigured.CreateEmbedder("text-embedding-3-small"));

        ClipSummarizerFactory noEmbeddingModel = new(new FixedOptions(new ClipSummaryOptions
        {
            EmbeddingModel = "  ",
            Providers = { ["openai"] = new ClipSummaryProviderOptions { ApiKey = "key" } }
        }), resources);
        Assert.True(noEmbeddingModel.IsConfigured("OpenAI"));
        Assert.False(noEmbeddingModel.IsConfigured("anthropic"));
        Assert.False(noEmbeddingModel.IsEmbeddingConfigured);
        Assert.Throws<InvalidOperationException>(() => noEmbeddingModel.Create("anthropic", "claude", null));

        ClipSummarizerFactory configured = new(new FixedOptions(new ClipSummaryOptions
        {
            EmbeddingModel = "text-embedding-3-small",
            Providers = { ["openai"] = new ClipSummaryProviderOptions { ApiKey = "key" } }
        }), resources);
        Assert.True(configured.IsEmbeddingConfigured);
        Assert.IsType<ChatClientClipSummarizer>(configured.Create("openai", "gpt-5", "low"));
        Assert.IsType<ChatClientClipEmbedder>(configured.CreateEmbedder("text-embedding-3-small"));
    }

    private static ClipSummaryInput Input(string transcript, string? playerLegend = null, bool? hasAudio = true)
    {
        return new ClipSummaryInput("Apex Legends", "Final ring", new DateTimeOffset(2026, 3, 14, 20, 0, 0, TimeSpan.Zero),
            playerLegend, hasAudio, transcript);
    }

    private static string Response(
        string description = "A squad wins the final fight.",
        string[]? moodTags = null,
        string[]? quotes = null,
        string[]? people = null)
    {
        return JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["description"] = description,
            ["mood_tags"] = moodTags ?? [],
            ["quotes"] = quotes ?? [],
            ["people"] = people ?? []
        });
    }

    private sealed class FixedOptions(ClipSummaryOptions value) : IOptionsMonitor<ClipSummaryOptions>
    {
        public ClipSummaryOptions CurrentValue => value;
        public ClipSummaryOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<ClipSummaryOptions, string?> listener) => null;
    }

    private sealed class RecordingEmbeddingGenerator(float[] vector, long? inputTokens)
        : IEmbeddingGenerator<string, Embedding<float>>
    {
        public List<string>? Inputs { get; private set; }
        public EmbeddingGenerationOptions? Options { get; private set; }

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Inputs = values.ToList();
            Options = options;
            GeneratedEmbeddings<Embedding<float>> result = new([new Embedding<float>(vector)])
            {
                Usage = inputTokens is null ? null : new UsageDetails { InputTokenCount = inputTokens }
            };
            return Task.FromResult(result);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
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

using System.Text.Json;
using Anthropic;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OpenAI;
using OpenAI.Responses;

namespace Reelshelf.ApexLegends.LegendDetection;

/// <summary>
/// <c>LegendDetection</c> configuration. <see cref="Provider"/> and <see cref="Model"/> are the defaults for
/// automatic runs; an admin can queue a run against any configured provider and model to compare them.
/// </summary>
public sealed class LegendDetectionOptions
{
    public const string SectionName = "LegendDetection";

    /// <summary>Queue a run when an Apex Legends clip finishes encoding.</summary>
    public bool AutoDetect { get; set; }

    public string Provider { get; set; } = LegendRecognizerFactory.OpenAI;
    public string Model { get; set; } = "";

    /// <summary>
    /// Reasoning effort for automatic runs, one of <see cref="LegendReasoningEffort.All"/>. Empty leaves it to the
    /// model's default.
    /// </summary>
    public string ReasoningEffort { get; set; } = "";

    public int MaxAttempts { get; set; } = 3;

    /// <summary>
    /// A stronger model to fall back on, on the same provider, when an automatic run sees the clip owner's panel
    /// but returns no legend or one below <see cref="EscalateBelow"/>. Empty turns the fallback off.
    /// </summary>
    public string EscalationModel { get; set; } = "";

    /// <summary>Reasoning effort for fallback runs, like <see cref="ReasoningEffort"/>.</summary>
    public string EscalationReasoningEffort { get; set; } = "";

    public double EscalateBelow { get; set; } = 0.9;

    /// <summary>
    /// The provider for fallback runs. Empty uses the automatic run's own provider; set it to escalate from the
    /// Decisions API to a chat model, for example.
    /// </summary>
    public string EscalationProvider { get; set; } = "";

    /// <summary>How many runs each API instance sends to the model at once. Read when the API starts.</summary>
    public int Concurrency { get; set; } = 4;

    /// <summary>
    /// Optional scoped bearer token (at least 32 characters) allowing read-only dataset/eval inspection and
    /// triggering confirmatory evals without full admin credentials. Empty disables token access.
    /// </summary>
    public string EvalApiToken { get; set; } = "";

    /// <summary>
    /// Credentials per provider, e.g. <c>LegendDetection:Providers:openai:ApiKey</c>. The Decisions providers use
    /// the key of the API they call: <c>openai</c>, <c>openrouter</c>, or <c>gemini</c>.
    /// </summary>
    public Dictionary<string, LegendDetectionProviderOptions> Providers { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

public sealed class LegendDetectionProviderOptions
{
    public string ApiKey { get; set; } = "";

    /// <summary>
    /// OpenAI only: <c>prompt_cache_options.mode</c>, which GPT-5.6 and later need before they cache a prompt.
    /// <c>explicit</c> places a breakpoint after the reference sheet, so every clip reuses the prompt and sheet;
    /// <c>implicit</c> lets OpenAI place one at the end of the last user message, after the clip's own frames,
    /// where it is never reused. Empty sends no caching options.
    /// </summary>
    public string PromptCacheMode { get; set; } = "explicit";

    /// <summary>
    /// Gemini Decisions only: video media resolution tier (<c>low</c>, <c>medium</c>, or <c>high</c>).
    /// <c>low</c> and <c>medium</c> use 70 tokens/frame; <c>high</c> uses 280 tokens/frame.
    /// </summary>
    public string VideoResolution { get; set; } = GeminiDecisionsLegendRecognizer.DefaultVideoResolution;

    /// <summary>
    /// Gemini Decisions only: static video frame sampling rate in frames per second (default 0.5).
    /// </summary>
    public double? VideoFps { get; set; }

    /// <summary>
    /// Gemini Decisions only: download each clip and send a small <see cref="LegendVideoProxy"/> inline (the default),
    /// rather than the clip's own URL or a Files API upload of the full clip.
    /// </summary>
    public bool VideoProxy { get; set; } = true;

    /// <summary>
    /// Gemini Decisions only: include experimental clip-context questions (map, mode, outcome, moods, highlight signals)
    /// alongside legend detection so their answers are captured in <c>raw_response</c>.
    /// </summary>
    public bool IncludeContextQuestions { get; set; } = true;
}

/// <summary>
/// The reasoning efforts a run can ask for, as OpenAI names them. Not every model accepts every level; a model that
/// rejects one fails the run with the provider's error.
/// </summary>
public static class LegendReasoningEffort
{
    public static readonly IReadOnlyList<string> All = ["none", "minimal", "low", "medium", "high", "xhigh"];

    /// <summary>
    /// The effort in <see cref="All"/>'s spelling, or null for the model's default when <paramref name="effort"/>
    /// is empty. Throws <see cref="ArgumentException"/> for anything else.
    /// </summary>
    public static string? Normalize(string? effort)
    {
        if (string.IsNullOrWhiteSpace(effort))
        {
            return null;
        }

        string normalized = effort.Trim().ToLowerInvariant();
        return All.Contains(normalized)
            ? normalized
            : throw new ArgumentException($"Unknown reasoning effort '{effort}'; expected one of {string.Join(", ", All)}");
    }
}

/// <summary>One image sent to the model.</summary>
public sealed record LegendFrame(byte[] Data, string MediaType);

/// <summary>
/// What the model is shown of one screenshot: the whole screen at reduced size, and a close-up of the bottom-left
/// HUD panel (see <see cref="LegendHudCropper"/>).
/// </summary>
public sealed record LegendScreenshot(LegendFrame Overview, LegendFrame Panel);

/// <summary>
/// The model's answer, in the shape of <c>Resources/response-schema.json</c>. Earlier prompts also asked for names
/// and teammates; <see cref="Teammates"/> is null when the prompt did not, so old answers still parse.
/// </summary>
public sealed record LegendDetectionResult(
    bool HudDetected,
    DetectedPlayer Player,
    List<DetectedTeammate>? Teammates = null,
    string? ApexMap = null,
    double? ApexMapConfidence = null,
    string? ApexMode = null,
    double? ApexModeConfidence = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    /// <summary>
    /// A result built from a provider's answer rather than parsed from JSON, with the same check that the legend is
    /// on the reference sheet (and any map/mode is in the canonical key list).
    /// </summary>
    public static LegendDetectionResult Create(
        bool hudDetected,
        string? legend,
        double confidence,
        string? apexMap = null,
        double? apexMapConfidence = null,
        string? apexMode = null,
        double? apexModeConfidence = null)
    {
        (string? canonical, double canonicalConfidence) = OnSheet(legend, confidence);
        string? canonicalMap = ApexMapNames.Canonicalize(apexMap);
        string? canonicalMode = ApexModeNames.Canonicalize(apexMode);
        return new LegendDetectionResult(
            hudDetected,
            new DetectedPlayer(canonical, canonicalConfidence),
            ApexMap: canonicalMap,
            ApexMapConfidence: canonicalMap is null ? null : apexMapConfidence,
            ApexMode: canonicalMode,
            ApexModeConfidence: canonicalMode is null ? null : apexModeConfidence);
    }

    /// <summary>
    /// Parses a response and drops any legend that is not on the reference sheet, since the schema cannot stop
    /// the model inventing one. Throws <see cref="JsonException"/> when the response does not match the schema.
    /// </summary>
    public static LegendDetectionResult Parse(string json)
    {
        LegendDetectionResult result = JsonSerializer.Deserialize<LegendDetectionResult>(json, JsonOptions)
                                       ?? throw new JsonException("Response was null");
        if (result.Player is null)
        {
            throw new JsonException("Response is missing the player");
        }

        (string? playerLegend, double playerConfidence) = OnSheet(result.Player.Legend, result.Player.LegendConfidence);
        return result with
        {
            Player = result.Player with { Legend = playerLegend, LegendConfidence = playerConfidence },
            Teammates = result.Teammates?
                .Select(teammate =>
                {
                    (string? legend, double confidence) = OnSheet(teammate.Legend, teammate.LegendConfidence);
                    return teammate with { Legend = legend, LegendConfidence = confidence };
                })
                .ToList()
        };
    }

    private static (string? Legend, double Confidence) OnSheet(string? legend, double confidence)
    {
        string? canonical = ApexLegendNames.Canonicalize(legend);
        return (canonical, canonical is null ? 0 : confidence);
    }

    public string? TeammatesJson()
    {
        return Teammates is null ? null : JsonSerializer.Serialize(Teammates, JsonOptions);
    }

    public static List<DetectedTeammate> ParseTeammates(string json)
    {
        return JsonSerializer.Deserialize<List<DetectedTeammate>>(json, JsonOptions) ?? [];
    }
}

public sealed record DetectedPlayer(
    string? Legend,
    double LegendConfidence,
    string? Name = null,
    double? NameConfidence = null);

public sealed record DetectedTeammate(int Slot, string? Name, string? Legend, double NameConfidence, double LegendConfidence);

/// <remarks>
/// <see cref="CachedInputTokens"/> is the part of <see cref="InputTokens"/> served from the provider's cache, and
/// <see cref="CacheWriteInputTokens"/> the part written to it. <see cref="CostUsd"/> is what the provider billed,
/// for providers that report it.
/// </remarks>
public sealed record LegendRecognition(
    LegendDetectionResult Result,
    string RawResponse,
    long? InputTokens,
    long? CachedInputTokens,
    long? OutputTokens,
    long? CacheWriteInputTokens = null,
    decimal? CostUsd = null,
    int? StageDurationMs = null,
    int? ApiDurationMs = null);

/// <summary>What clip media an <see cref="ILegendRecognizer"/> needs prepared before it runs.</summary>
public enum LegendInputKind
{
    Screenshots,
    Video,
    VideoAndPanels
}

/// <summary>The clip media handed to an <see cref="ILegendRecognizer"/>.</summary>
public sealed record LegendClipInput(
    IReadOnlyList<LegendScreenshot> Screenshots,
    Uri? VideoUri = null,
    IReadOnlyList<LegendFrame>? HudPanels = null,
    LegendFrame? InlineVideo = null);

/// <summary>Identifies the clip owner's legend from a clip's media using one particular model.</summary>
public interface ILegendRecognizer
{
    /// <summary>
    /// Identifies everything this recognizer sends that the model sees, recorded on each run so results from
    /// different prompts or request layouts are never compared as the same.
    /// </summary>
    string PromptVersion { get; }

    /// <summary>What clip media to download and prepare for <see cref="RecognizeAsync"/>.</summary>
    LegendInputKind InputKind => LegendInputKind.Screenshots;

    Task<LegendRecognition> RecognizeAsync(LegendClipInput input, CancellationToken cancellationToken);
}

/// <summary>
/// Works with any provider that has a Microsoft.Extensions.AI <see cref="IChatClient"/>. The prompt and reference
/// sheet come first and never change, then a text part flagged with <see cref="CacheBreakpointKey"/> marks the end
/// of that shared prefix for providers whose caching needs breakpoints; each provider's client translates it.
/// </summary>
public sealed class ChatClientLegendRecognizer(IChatClient chatClient, LegendDetectionResources resources)
    : ILegendRecognizer
{
    public const string CacheBreakpointKey = "reelshelf.cache_breakpoint";

    /// <summary>
    /// Bump whenever the request built here changes in a way the model sees, so runs are told apart by
    /// <see cref="LegendDetectionResources.PromptVersion"/> just as a changed prompt file would be.
    /// </summary>
    public const string RequestLayoutVersion = "4";

    public string PromptVersion => resources.PromptVersion;

    Task<LegendRecognition> ILegendRecognizer.RecognizeAsync(
        LegendClipInput input,
        CancellationToken cancellationToken)
    {
        return RecognizeAsync(input.Screenshots, cancellationToken);
    }

    public async Task<LegendRecognition> RecognizeAsync(
        IReadOnlyList<LegendScreenshot> screenshots,
        CancellationToken cancellationToken)
    {
        List<AIContent> content =
        [
            new TextContent("Reference sheet:"),
            new DataContent(resources.ReferenceSheet, "image/png"),
            new TextContent("Screenshots from the clip follow.")
            {
                AdditionalProperties = new AdditionalPropertiesDictionary { [CacheBreakpointKey] = true }
            }
        ];
        for (int i = 0; i < screenshots.Count; i++)
        {
            LegendScreenshot screenshot = screenshots[i];
            content.Add(new TextContent($"Screenshot {i + 1} of {screenshots.Count}, full screen:"));
            content.Add(new DataContent(screenshot.Overview.Data, screenshot.Overview.MediaType));
            content.Add(new TextContent($"Screenshot {i + 1} of {screenshots.Count}, close-up of the bottom-left HUD panel:"));
            content.Add(new DataContent(screenshot.Panel.Data, screenshot.Panel.MediaType));
        }

        List<ChatMessage> messages =
        [
            new(ChatRole.System, resources.Prompt),
            new(ChatRole.User, content)
        ];
        ChatOptions options = new()
        {
            ResponseFormat = ChatResponseFormat.ForJsonSchema(resources.ResponseSchema, "legend_detection")
        };

        ChatResponse response = await chatClient.GetResponseAsync(messages, options, cancellationToken);
        string raw = response.Text;

        LegendDetectionResult result;
        try
        {
            result = LegendDetectionResult.Parse(raw);
        }
        catch (JsonException ex)
        {
            // Kept on the failed run so a malformed answer can be inspected.
            ex.Data["RawResponse"] = raw;
            throw;
        }

        return new LegendRecognition(result, raw, response.Usage?.InputTokenCount,
            response.Usage?.CachedInputTokenCount, response.Usage?.OutputTokenCount);
    }
}

/// <summary>
/// Builds a recognizer for a provider and model. Adding a provider means adding a case to
/// <see cref="LegendRecognizerFactory.Create"/> and giving it an API key in configuration.
/// </summary>
public interface ILegendRecognizerFactory
{
    bool IsConfigured(string provider);

    /// <summary>The supported providers that have an API key, which a run can be queued against.</summary>
    IReadOnlyList<string> ConfiguredProviders();

    /// <summary>Whether runs on <paramref name="provider"/> take a reasoning effort.</summary>
    bool SupportsReasoningEffort(string provider);

    /// <summary>The model to use on <paramref name="provider"/> when none is given, if it has one of its own.</summary>
    string? DefaultModel(string provider);

    /// <param name="reasoningEffort">One of <see cref="LegendReasoningEffort.All"/>, or null for the model's default.</param>
    ILegendRecognizer Create(string provider, string model, string? reasoningEffort);
}

/// <remarks>
/// <see cref="OpenAIDecisions"/> is OpenAI's Decisions API, which uses the <see cref="OpenAI"/> provider's key.
/// <see cref="OpenRouterDecisions"/> is OpenRouter's Decisions API, for decisions models such as TypeSafe's Jev, with
/// the <see cref="OpenRouter"/> key. <see cref="GeminiDecisionsVideo"/> and <see cref="GeminiDecisionsHybrid"/> call
/// Google's Gemini Decisions API with clip video (alone or alongside cropped HUD panels), using the <see cref="Gemini"/>
/// key. <see cref="Anthropic"/> is Claude on Anthropic's own API.
/// </remarks>
public sealed class LegendRecognizerFactory(
    IOptionsMonitor<LegendDetectionOptions> options,
    LegendDetectionResources resources,
    IHttpClientFactory httpClientFactory) : ILegendRecognizerFactory
{
    public const string OpenAI = "openai";
    public const string OpenAIDecisions = "openai-decisions";
    public const string OpenRouter = "openrouter";
    public const string OpenRouterDecisions = "openrouter-decisions";
    public const string Gemini = "gemini";
    public const string GeminiDecisionsVideo = "gemini-decisions-video";
    public const string GeminiDecisionsHybrid = "gemini-decisions-hybrid";
    public const string Anthropic = "anthropic";

    public const string AnthropicHttpClientName = "LegendDetection.Anthropic";

    private static readonly string[] SupportedProviders =
    [
        OpenAI, OpenAIDecisions, OpenRouterDecisions, GeminiDecisionsVideo, GeminiDecisionsHybrid, Anthropic
    ];

    public bool IsConfigured(string provider)
    {
        return SupportedProviders.Contains(provider, StringComparer.OrdinalIgnoreCase)
               && !string.IsNullOrWhiteSpace(ApiKey(provider));
    }

    public IReadOnlyList<string> ConfiguredProviders()
    {
        return SupportedProviders.Where(IsConfigured).ToList();
    }

    public bool SupportsReasoningEffort(string provider)
    {
        return !IsDecisions(provider) && !IsOpenRouterDecisions(provider) && !IsGeminiDecisions(provider);
    }

    public string? DefaultModel(string provider)
    {
        if (IsDecisions(provider))
        {
            return DecisionsLegendRecognizer.DefaultModel;
        }

        if (IsOpenRouterDecisions(provider))
        {
            return OpenRouterDecisionsLegendRecognizer.DefaultModel;
        }

        return IsGeminiDecisions(provider) ? GeminiDecisionsLegendRecognizer.DefaultModel : null;
    }

    public ILegendRecognizer Create(string provider, string model, string? reasoningEffort)
    {
        if (!IsConfigured(provider))
        {
            throw new InvalidOperationException($"Legend detection provider '{provider}' is not supported or has no API key");
        }

        LegendDetectionProviderOptions providerOptions = ProviderOptions(provider)!;
        if (IsDecisions(provider))
        {
            return new DecisionsLegendRecognizer(
                httpClientFactory.CreateClient(DecisionsLegendRecognizer.HttpClientName),
                providerOptions.ApiKey,
                model,
                resources);
        }

        if (IsOpenRouterDecisions(provider))
        {
            return new OpenRouterDecisionsLegendRecognizer(
                httpClientFactory.CreateClient(OpenRouterDecisionsLegendRecognizer.HttpClientName),
                providerOptions.ApiKey,
                model,
                resources);
        }

        if (IsGeminiDecisions(provider))
        {
            bool includeHudPanels = string.Equals(provider, GeminiDecisionsHybrid, StringComparison.OrdinalIgnoreCase);
            return new GeminiDecisionsLegendRecognizer(
                httpClientFactory.CreateClient(GeminiDecisionsLegendRecognizer.HttpClientName),
                httpClientFactory.CreateClient(GeminiDecisionsLegendRecognizer.MediaHttpClientName),
                providerOptions.ApiKey,
                model,
                resources,
                includeHudPanels,
                providerOptions.VideoResolution,
                providerOptions.VideoFps,
                providerOptions.IncludeContextQuestions,
                providerOptions.VideoProxy);
        }

        if (string.Equals(provider, Anthropic, StringComparison.OrdinalIgnoreCase))
        {
            AnthropicClient client = new()
            {
                ApiKey = providerOptions.ApiKey,
                HttpClient = httpClientFactory.CreateClient(AnthropicHttpClientName),
                Timeout = TimeSpan.FromMinutes(2)
            };
            return new AnthropicLegendRecognizer(client, model, reasoningEffort, resources);
        }

        IChatClient chatClient = provider.ToLowerInvariant() switch
        {
            OpenAI => CreateOpenAIChatClient(
                model,
                providerOptions,
                reasoningEffort,
                new OpenAIClientOptions { NetworkTimeout = TimeSpan.FromMinutes(2) }),
            _ => throw new InvalidOperationException($"Unknown legend detection provider '{provider}'")
        };
        return new ChatClientLegendRecognizer(chatClient, resources);
    }

    /// <summary>
    /// Uses the Responses API, where OpenAI documents prompt caching for current models. Every request carries
    /// the same cache key so they are routed to the same cache, and asks OpenAI not to store the response.
    /// Microsoft.Extensions.AI's own reasoning option has no <c>minimal</c>, so the effort is set on the request.
    /// </summary>
    // OPENAI001: the SDK still marks its Responses API client as evaluation-only.
#pragma warning disable OPENAI001
    internal static IChatClient CreateOpenAIChatClient(
        string model,
        LegendDetectionProviderOptions providerOptions,
        string? reasoningEffort,
        OpenAIClientOptions clientOptions)
    {
        string cacheMode = providerOptions.PromptCacheMode.Trim();
        ChatClientBuilder builder = new OpenAIClient(
                new System.ClientModel.ApiKeyCredential(providerOptions.ApiKey),
                clientOptions)
            .GetResponsesClient()
            .AsIChatClient(model)
            .AsBuilder();
        if (cacheMode == "explicit")
        {
            builder.Use(inner => new OpenAICacheBreakpointChatClient(inner));
        }

        return builder
            .ConfigureOptions(chatOptions => chatOptions.RawRepresentationFactory = _ =>
            {
#pragma warning disable SCME0001 // JsonPatch: the SDK has no property for prompt_cache_options yet.
                CreateResponseOptions request = new()
                {
                    PromptCacheKey = "reelshelf-legend-detection",
                    StoredOutputEnabled = false
                };
                if (reasoningEffort is not null)
                {
                    request.ReasoningOptions = new ResponseReasoningOptions
                    {
                        ReasoningEffortLevel = new ResponseReasoningEffortLevel(reasoningEffort)
                    };
                }

                if (cacheMode.Length > 0)
                {
                    request.Patch.Set("$.prompt_cache_options.mode"u8, cacheMode);
                }
#pragma warning restore SCME0001
                return request;
            })
            .Build();
    }

    /// <summary>
    /// Turns text flagged with <see cref="ChatClientLegendRecognizer.CacheBreakpointKey"/> into an input_text part
    /// carrying <c>prompt_cache_breakpoint: { "mode": "explicit" }</c>, which the SDK can't express yet.
    /// </summary>
    private sealed class OpenAICacheBreakpointChatClient(IChatClient inner) : DelegatingChatClient(inner)
    {
        public override Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            return base.GetResponseAsync(messages.Select(WithBreakpoints), options, cancellationToken);
        }

        private static ChatMessage WithBreakpoints(ChatMessage message)
        {
            if (!message.Contents.Any(IsBreakpoint))
            {
                return message;
            }

            ChatMessage copy = message.Clone();
            copy.Contents = message.Contents
                .Select(content => IsBreakpoint(content) ? Breakpoint((TextContent)content) : content)
                .ToList();
            return copy;
        }

        private static bool IsBreakpoint(AIContent content)
        {
            return content is TextContent
                   && content.AdditionalProperties?.ContainsKey(ChatClientLegendRecognizer.CacheBreakpointKey) == true;
        }

        private static TextContent Breakpoint(TextContent content)
        {
#pragma warning disable SCME0001
            ResponseContentPart part = ResponseContentPart.CreateInputTextPart(content.Text);
            part.Patch.Set("$.prompt_cache_breakpoint.mode"u8, "explicit");
#pragma warning restore SCME0001
            return new TextContent(content.Text) { RawRepresentation = part };
        }
    }
#pragma warning restore OPENAI001

    private string? ApiKey(string provider)
    {
        return ProviderOptions(provider)?.ApiKey;
    }

    private static bool IsDecisions(string provider)
    {
        return string.Equals(provider, OpenAIDecisions, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsOpenRouterDecisions(string provider)
    {
        return string.Equals(provider, OpenRouterDecisions, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsGeminiDecisions(string provider)
    {
        return string.Equals(provider, GeminiDecisionsVideo, StringComparison.OrdinalIgnoreCase)
               || string.Equals(provider, GeminiDecisionsHybrid, StringComparison.OrdinalIgnoreCase);
    }

    private LegendDetectionProviderOptions? ProviderOptions(string provider)
    {
        string credentials = IsDecisions(provider) ? OpenAI
            : IsOpenRouterDecisions(provider) ? OpenRouter
            : IsGeminiDecisions(provider) ? Gemini
            : provider;
        return options.CurrentValue.Providers.TryGetValue(credentials, out LegendDetectionProviderOptions? providerOptions)
            ? providerOptions
            : null;
    }
}

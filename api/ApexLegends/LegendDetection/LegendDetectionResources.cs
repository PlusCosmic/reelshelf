using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Reelshelf.ApexLegends.LegendDetection;

/// <summary>
/// The prompt, response schema and reference sheet embedded from <c>Resources/</c>. They are identical on every
/// request, so they are loaded once. <see cref="PromptVersion"/> is a hash of all three and the recognizer's
/// request layout, recorded on each run so results from different prompts are never compared as the same.
/// <see cref="DecisionsPromptVersion"/> does the same for the Decisions API's prompt, sheet and request layout,
/// <see cref="AnthropicPromptVersion"/> and <see cref="OpenRouterDecisionsPromptVersion"/> for the recognizers that
/// send the sheet in halves, and <see cref="GeminiDecisionsPromptVersion"/> for Gemini Decisions video runs.
/// </summary>
public sealed class LegendDetectionResources
{
    public string Prompt { get; }
    public JsonElement ResponseSchema { get; }
    public byte[] ReferenceSheet { get; }
    public string PromptVersion { get; }
    public string DecisionsPrompt { get; }
    public string DecisionsPromptVersion { get; }
    public string AnthropicPromptVersion { get; }
    public string OpenRouterDecisionsPromptVersion { get; }
    public string GeminiVideoDecisionsPrompt { get; }
    public string GeminiHybridDecisionsPrompt { get; }

    private readonly byte[] geminiVideoDecisionsPromptBytes;
    private readonly byte[] geminiHybridDecisionsPromptBytes;
    private readonly Lock sheetHalvesLock = new();
    private Task<IReadOnlyList<LegendFrame>>? sheetHalves;
    private readonly Lock cardsLock = new();
    private Task<IReadOnlyList<LegendFrame>>? cards;

    public LegendDetectionResources()
    {
        byte[] prompt = Read("LegendDetection.prompt.md");
        byte[] schema = Read("LegendDetection.response-schema.json");
        byte[] decisionsPrompt = Read("LegendDetection.decisions-prompt.md");
        geminiVideoDecisionsPromptBytes = Read("LegendDetection.gemini-video-decisions-prompt.md");
        geminiHybridDecisionsPromptBytes = Read("LegendDetection.gemini-hybrid-decisions-prompt.md");
        ReferenceSheet = Read("LegendDetection.reference-sheet.png");

        Prompt = Encoding.UTF8.GetString(prompt).Trim();
        using (JsonDocument document = JsonDocument.Parse(schema))
        {
            ResponseSchema = document.RootElement.Clone();
        }

        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(prompt);
        hash.AppendData(schema);
        hash.AppendData(ReferenceSheet);
        hash.AppendData(Encoding.UTF8.GetBytes(ChatClientLegendRecognizer.RequestLayoutVersion));
        PromptVersion = Convert.ToHexStringLower(hash.GetHashAndReset())[..12];

        DecisionsPrompt = Encoding.UTF8.GetString(decisionsPrompt).Trim();
        hash.AppendData(decisionsPrompt);
        hash.AppendData(ReferenceSheet);
        hash.AppendData(Encoding.UTF8.GetBytes(DecisionsLegendRecognizer.RequestLayoutVersion));
        DecisionsPromptVersion = Convert.ToHexStringLower(hash.GetHashAndReset())[..12];

        hash.AppendData(prompt);
        hash.AppendData(schema);
        hash.AppendData(ReferenceSheet);
        hash.AppendData(Encoding.UTF8.GetBytes("anthropic:" + AnthropicLegendRecognizer.RequestLayoutVersion));
        AnthropicPromptVersion = Convert.ToHexStringLower(hash.GetHashAndReset())[..12];

        hash.AppendData(decisionsPrompt);
        hash.AppendData(ReferenceSheet);
        hash.AppendData(Encoding.UTF8.GetBytes(
            "openrouter-decisions:" + OpenRouterDecisionsLegendRecognizer.RequestLayoutVersion));
        OpenRouterDecisionsPromptVersion = Convert.ToHexStringLower(hash.GetHashAndReset())[..12];

        GeminiVideoDecisionsPrompt = Encoding.UTF8.GetString(geminiVideoDecisionsPromptBytes).Trim();
        GeminiHybridDecisionsPrompt = Encoding.UTF8.GetString(geminiHybridDecisionsPromptBytes).Trim();
    }

    /// <summary>
    /// Prompt version for a Gemini Decisions video or hybrid configuration, hashing the prompt, reference sheet,
    /// request layout and video sampling settings so runs at different resolutions or frame rates, or with and without
    /// a <see cref="LegendVideoProxy"/>, stay apart.
    /// </summary>
    public string GeminiDecisionsPromptVersion(
        bool includeHudPanels,
        string videoResolution,
        double videoFps,
        bool includeContextQuestions,
        bool videoProxy)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(includeHudPanels ? geminiHybridDecisionsPromptBytes : geminiVideoDecisionsPromptBytes);
        hash.AppendData(ReferenceSheet);
        string descriptor = FormattableString.Invariant(
            $"gemini-decisions:{(includeHudPanels ? "hybrid" : "video")}:{GeminiDecisionsLegendRecognizer.RequestLayoutVersion}:{videoResolution}:{videoFps:0.###}:ctx={(includeContextQuestions ? 1 : 0)}:proxy={(videoProxy ? 1 : 0)}");
        hash.AppendData(Encoding.UTF8.GetBytes(descriptor));
        return Convert.ToHexStringLower(hash.GetHashAndReset())[..12];
    }

    /// <summary>
    /// <see cref="ReferenceSheet"/> cut into halves by <see cref="LegendHudCropper.SplitReferenceSheetAsync"/>, made
    /// once with ffmpeg and kept; a failed attempt is retried on the next call.
    /// </summary>
    public Task<IReadOnlyList<LegendFrame>> ReferenceSheetHalvesAsync(CancellationToken cancellationToken)
    {
        lock (sheetHalvesLock)
        {
            if (sheetHalves is null || sheetHalves.IsFaulted || sheetHalves.IsCanceled)
            {
                sheetHalves = LegendHudCropper.SplitReferenceSheetAsync(ReferenceSheet, CancellationToken.None);
            }

            return sheetHalves.WaitAsync(cancellationToken);
        }
    }

    /// <summary>The number of neighbouring legend cards in each image of <see cref="ReferenceCardsAsync"/>.</summary>
    public const int ReferenceCardsPerImage = 2;

    /// <summary>
    /// <see cref="ReferenceSheet"/> cut by <see cref="LegendHudCropper.SplitReferenceCardsAsync"/> into images of
    /// <see cref="ReferenceCardsPerImage"/> legend cards each, in <see cref="ApexLegendNames.All"/> order, made once
    /// with ffmpeg and kept; a failed attempt is retried on the next call.
    /// </summary>
    public Task<IReadOnlyList<LegendFrame>> ReferenceCardsAsync(CancellationToken cancellationToken)
    {
        lock (cardsLock)
        {
            if (cards is null || cards.IsFaulted || cards.IsCanceled)
            {
                cards = LegendHudCropper.SplitReferenceCardsAsync(
                    ReferenceSheet, ReferenceCardsPerImage, CancellationToken.None);
            }

            return cards.WaitAsync(cancellationToken);
        }
    }

    private static byte[] Read(string name)
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                              ?? throw new InvalidOperationException($"Embedded resource {name} is missing");
        using MemoryStream buffer = new();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}

/// <summary>
/// The legends on <c>Resources/reference-sheet.png</c>, spelled as the sheet labels them. The model is told to
/// answer only with names from the sheet; anything else it returns is discarded rather than stored.
/// Add a legend here and to the sheet together.
/// </summary>
public static class ApexLegendNames
{
    public static readonly IReadOnlyList<string> All =
    [
        "Alter", "Ash", "Axle", "Ballistic", "Bangalore", "Bloodhound", "Catalyst", "Caustic", "Conduit", "Crypto",
        "Fuse", "Gibraltar", "Horizon", "Lifeline", "Loba", "Mad Maggie", "Mirage", "Newcastle", "Octane",
        "Pathfinder", "Rampart", "Revenant", "Seer", "Sparrow", "Valkyrie", "Vantage", "Wattson", "Wraith"
    ];

    /// <summary>The sheet's spelling of <paramref name="name"/>, or null when it is not a legend on the sheet.</summary>
    public static string? Canonicalize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        string normalized = Normalize(name);
        return All.FirstOrDefault(legend => Normalize(legend) == normalized);
    }

    private static string Normalize(string name)
    {
        return new string(name.Where(char.IsLetter).ToArray()).ToLowerInvariant();
    }
}

/// <summary>
/// Canonical Apex Legends map keys matching the <c>apex_map</c> criteria sent to Gemini Decisions.
/// <c>unknown</c> is an explicit value (the map cannot be determined), distinct from <c>null</c> (not detected or
/// not yet labelled).
/// </summary>
public static class ApexMapNames
{
    public const string Unknown = "unknown";

    public static readonly IReadOnlyList<string> All =
    [
        "kings_canyon",
        "worlds_edge",
        "olympus",
        "storm_point",
        "broken_moon",
        "e_district",
        "firing_range",
        "mixtape_or_other",
        Unknown
    ];

    public static string? Canonicalize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        string normalized = name.Trim().ToLowerInvariant();
        return All.FirstOrDefault(map => map == normalized);
    }
}

/// <summary>
/// Canonical Apex Legends mode keys matching the <c>apex_mode</c> criteria sent to Gemini Decisions.
/// <c>unknown</c> is an explicit value (the mode cannot be determined), distinct from <c>null</c> (not detected or
/// not yet labelled).
/// </summary>
public static class ApexModeNames
{
    public const string Unknown = "unknown";

    public static readonly IReadOnlyList<string> All =
    [
        "battle_royale_ranked",
        "battle_royale_pubs",
        "mixtape_or_ltm",
        "firing_range",
        "lobby_or_menu",
        Unknown
    ];

    public static string? Canonicalize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        string normalized = name.Trim().ToLowerInvariant();
        return All.FirstOrDefault(mode => mode == normalized);
    }
}

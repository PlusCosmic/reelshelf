using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Reelshelf.ApexLegends.LegendDetection;

/// <summary>
/// Identifies the clip owner's legend using Google's Gemini Decisions API
/// (<c>POST https://generativelanguage.googleapis.com/v1beta/decisions</c>) with native clip video input.
/// Supports two modes: pure video (one reference portrait per legend plus the clip video) and hybrid (adding enlarged
/// close-ups of the bottom-left HUD panel). By default the clip is downloaded and shrunk into a
/// <see cref="LegendVideoProxy"/> sent inline with the request. With the proxy turned off, public HTTPS clip URLs up to
/// <see cref="MaxDirectUrlBytes"/> are passed directly; larger or non-public clips are staged through Google's
/// resumable Files API, polled until <c>ACTIVE</c>, and deleted afterwards.
/// Optionally appends experimental clip-context questions (map, mode, outcome, mood tags, highlight signals) that
/// share the single video prefill and remain inspectable in <see cref="LegendRecognition.RawResponse"/>.
/// </summary>
public sealed class GeminiDecisionsLegendRecognizer : ILegendRecognizer
{
    public const string HttpClientName = "LegendDetection.GeminiDecisions";
    public const string MediaHttpClientName = "LegendDetection.GeminiMedia";

    public const string DecisionsEndpoint = "https://generativelanguage.googleapis.com/v1beta/decisions";
    public const string FilesUploadEndpoint = "https://generativelanguage.googleapis.com/upload/v1beta/files";
    public const string FilesBaseUrl = "https://generativelanguage.googleapis.com/v1beta/";

    public const string DefaultModel = "gemini-decision-2";
    public const string DefaultVideoResolution = "medium";
    public const double DefaultVideoFps = 0.5;
    public const string MapQuestion = "apex_map";
    public const string ModeQuestion = "apex_mode";

    /// <summary>
    /// Google's external HTTPS URL limit is 15 MB; stay slightly under it and stage anything larger via the Files API.
    /// </summary>
    public const long MaxDirectUrlBytes = 14L * 1024 * 1024;

    /// <summary>
    /// Bump whenever the request built here changes in a way the model sees, including question wording;
    /// it is part of <see cref="LegendDetectionResources.GeminiDecisionsPromptVersion"/>.
    /// </summary>
    public const string RequestLayoutVersion = "10";

    /// <summary>Each reference image is two cards about 200 pixels square, so low resolution keeps their detail.</summary>
    public const string ReferencePortraitResolution = "low";

    /// <summary>Resolution for each enlarged bottom-left HUD close-up.</summary>
    public const string HudPanelResolution = "low";

    /// <summary>The error code the API answers with when its safety filter blocks an input image.</summary>
    internal const string ProhibitedContentCode = "prohibited_content";

    private static readonly string[] ValidVideoResolutions = ["low", "medium", "high"];

    internal const string VideoHudInstructions =
        "Is the clip owner shown playing themselves at any point in the clip, with their own squad panel in the " +
        "bottom-left? Yes when, at some point, their own weapon or abilities are in first person and the bottom-left " +
        "panel shows their own portrait as the largest, bottom entry. No when the whole clip is spectating or menus. " +
        "The game may be in any language. While spectating, the watched player's name sits in a banner at the bottom " +
        "centre, the bottom edge offers prompts to switch player or show their banner (such as Next Teammate or " +
        "Toggle Player Banner), and the first-person view and bottom-left panel belong to the watched player; after " +
        "the owner's squad is eliminated the game may even follow the enemy who eliminated them. Lobby, legend " +
        "select, map, inventory, death recap and match summary screens show no usable panel either.";

    internal const string VideoLegendInstructions =
        "Which legend is the clip owner playing? Match their portrait in active gameplay against the reference " +
        "portraits, using first-person abilities and the owner's legend voice lines in the video to confirm if helpful. " +
        "Choose unidentifiable when the clip owner is never shown playing or their legend cannot be identified reliably.";

    internal const string HybridLegendInstructions =
        "Which legend is the clip owner playing? Match their portrait in the usable HUD close-ups and active " +
        "gameplay against the reference portraits, using the full video and audio to confirm and filter out spectating " +
        "or menu frames. Choose unidentifiable when the clip owner's own panel is never visible while playing or " +
        "cannot be matched reliably.";

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    private readonly HttpClient apiHttpClient;
    private readonly HttpClient mediaHttpClient;
    private readonly string apiKey;
    private readonly string model;
    private readonly LegendDetectionResources resources;
    private readonly bool includeHudPanels;
    private readonly string videoResolution;
    private readonly double videoFps;
    private readonly bool includeContextQuestions;
    private readonly bool useVideoProxy;
    private readonly TimeSpan filePollInterval;
    private readonly TimeSpan fileProcessingTimeout;

    public GeminiDecisionsLegendRecognizer(
        HttpClient apiHttpClient,
        HttpClient mediaHttpClient,
        string apiKey,
        string model,
        LegendDetectionResources resources,
        bool includeHudPanels,
        string? videoResolution = null,
        double? videoFps = null,
        bool includeContextQuestions = true,
        bool useVideoProxy = true,
        TimeSpan? filePollInterval = null,
        TimeSpan? fileProcessingTimeout = null)
    {
        this.apiHttpClient = apiHttpClient;
        this.mediaHttpClient = mediaHttpClient;
        this.apiKey = apiKey;
        this.model = model;
        this.resources = resources;
        this.includeHudPanels = includeHudPanels;
        this.videoResolution = NormalizeVideoResolution(videoResolution);
        this.videoFps = NormalizeVideoFps(videoFps);
        this.includeContextQuestions = includeContextQuestions;
        this.useVideoProxy = useVideoProxy;
        this.filePollInterval = filePollInterval ?? TimeSpan.FromSeconds(2);
        this.fileProcessingTimeout = fileProcessingTimeout ?? TimeSpan.FromMinutes(2);
        PromptVersion = resources.GeminiDecisionsPromptVersion(
            includeHudPanels,
            this.videoResolution,
            this.videoFps,
            this.includeContextQuestions,
            useVideoProxy);
    }

    public string PromptVersion { get; }

    public LegendInputKind InputKind =>
        includeHudPanels ? LegendInputKind.VideoAndPanels : LegendInputKind.Video;

    public async Task<LegendRecognition> RecognizeAsync(
        LegendClipInput input,
        CancellationToken cancellationToken)
    {
        if (input.InlineVideo is null && input.VideoUri is null)
        {
            throw new InvalidOperationException("Gemini Decisions video recognizer requires a clip video URI or inline video");
        }

        Stopwatch stageWatch = Stopwatch.StartNew();
        LegendFrame? inlineVideo = input.InlineVideo;
        StagedVideo? staged = null;
        if (inlineVideo is null && useVideoProxy)
        {
            inlineVideo = await CreateProxyAsync(input.VideoUri!, cancellationToken);
        }
        else if (inlineVideo is null)
        {
            staged = await StageVideoAsync(input.VideoUri!, cancellationToken);
        }

        stageWatch.Stop();
        int stageMs = (int)stageWatch.ElapsedMilliseconds;

        try
        {
            IReadOnlyList<LegendFrame> referenceCards = await resources.ReferenceCardsAsync(cancellationToken);
            IReadOnlyList<LegendFrame>? hudPanels = includeHudPanels ? input.HudPanels : null;
            Stopwatch apiWatch = Stopwatch.StartNew();
            (HttpStatusCode status, string raw) = await SendAsync(
                BuildRequest(referenceCards, staged?.Uri, inlineVideo, hudPanels), cancellationToken);
            if (status == HttpStatusCode.BadRequest && hudPanels is { Count: > 0 }
                                                    && raw.Contains(ProhibitedContentCode, StringComparison.Ordinal))
            {
                // Google's safety filter now and then blocks a blurry, enlarged HUD close-up that shows no HUD at all.
                // The close-ups only add detail to what the video shows, so ask again with the video alone.
                (status, raw) = await SendAsync(
                    BuildRequest(referenceCards, staged?.Uri, inlineVideo, null), cancellationToken);
            }

            apiWatch.Stop();
            int apiMs = (int)apiWatch.ElapsedMilliseconds;
            if (status != HttpStatusCode.OK)
            {
                throw new HttpRequestException(
                    $"Gemini Decisions API returned {(int)status}: {Truncate(raw, 500)}",
                    null,
                    status);
            }

            try
            {
                return Read(raw) with { StageDurationMs = stageMs, ApiDurationMs = apiMs };
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                // Kept on the failed run so a malformed or incomplete answer can be inspected.
                ex.Data["RawResponse"] = raw;
                throw;
            }
        }
        finally
        {
            if (staged?.UploadedFileName is not null)
            {
                await TryDeleteFileAsync(staged.UploadedFileName);
            }
        }
    }

    private async Task<(HttpStatusCode Status, string Raw)> SendAsync(
        JsonObject payload,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, DecisionsEndpoint)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        request.Headers.Add("x-goog-api-key", apiKey);
        using HttpResponseMessage response = await apiHttpClient.SendAsync(request, cancellationToken);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
    }

    /// <summary>The text placed before reference card image <paramref name="index"/>, naming its legends left to right.</summary>
    internal static string ReferenceCardsLabel(int index)
    {
        int perImage = LegendDetectionResources.ReferenceCardsPerImage;
        string[] names = ApexLegendNames.All.Skip(index * perImage).Take(perImage).ToArray();
        return names.Length switch
        {
            1 => $"Reference portrait of {names[0]}:",
            2 => $"Reference portraits of {names[0]} (left) and {names[1]} (right):",
            _ => $"Reference portraits, left to right: {string.Join(", ", names)}:"
        };
    }

    internal static string NormalizeVideoResolution(string? resolution)
    {
        if (string.IsNullOrWhiteSpace(resolution))
        {
            return DefaultVideoResolution;
        }

        string normalized = resolution.Trim().ToLowerInvariant();
        return ValidVideoResolutions.Contains(normalized)
            ? normalized
            : throw new ArgumentException(
                $"Unknown Gemini video resolution '{resolution}'; expected one of {string.Join(", ", ValidVideoResolutions)}");
    }

    internal static double NormalizeVideoFps(double? fps)
    {
        double value = fps ?? DefaultVideoFps;
        if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0 || value > 5)
        {
            throw new ArgumentException($"Gemini video FPS must be between 0 (exclusive) and 5, got {value}");
        }

        return value;
    }

    internal JsonObject BuildRequest(
        IReadOnlyList<LegendFrame> referenceCards,
        string? videoUri,
        LegendFrame? inlineVideo,
        IReadOnlyList<LegendFrame>? hudPanels)
    {
        int perImage = LegendDetectionResources.ReferenceCardsPerImage;
        if (referenceCards.Count * perImage != ApexLegendNames.All.Count)
        {
            throw new ArgumentException(
                $"Expected {ApexLegendNames.All.Count / perImage} reference card images, got {referenceCards.Count}",
                nameof(referenceCards));
        }

        string prompt = includeHudPanels
            ? resources.GeminiHybridDecisionsPrompt
            : resources.GeminiVideoDecisionsPrompt;

        JsonObject videoPart = new()
        {
            ["type"] = "video",
            ["mime_type"] = inlineVideo?.MediaType ?? "video/mp4",
            ["resolution"] = videoResolution,
            ["processing"] = new JsonObject
            {
                ["type"] = "static",
                ["fps"] = videoFps
            }
        };
        if (inlineVideo is not null)
        {
            videoPart["data"] = Convert.ToBase64String(inlineVideo.Data);
        }
        else if (videoUri is not null)
        {
            videoPart["uri"] = videoUri;
        }
        else
        {
            throw new InvalidOperationException("A video URI or inline video payload is required");
        }

        JsonArray input =
        [
            Text(prompt),
            Text("Reference portraits of every legend, each labelled with its name:")
        ];
        for (int i = 0; i < referenceCards.Count; i++)
        {
            input.Add(Text(ReferenceCardsLabel(i)));
            input.Add(Image(referenceCards[i].Data, referenceCards[i].MediaType, ReferencePortraitResolution));
        }

        input.Add(Text("Gameplay clip video:"));
        input.Add(videoPart);

        if (includeHudPanels && hudPanels is { Count: > 0 })
        {
            input.Add(Text("Close-ups of the bottom-left HUD panel from sampled moments in the clip follow."));
            for (int i = 0; i < hudPanels.Count; i++)
            {
                LegendFrame panel = hudPanels[i];
                input.Add(Text($"Close-up {i + 1} of {hudPanels.Count} of the bottom-left HUD panel:"));
                input.Add(Image(panel.Data, panel.MediaType, HudPanelResolution));
            }
        }

        JsonObject legendCriteria = [];
        foreach (string legend in ApexLegendNames.All)
        {
            legendCriteria[legend] = $"The reference portrait of {legend}.";
        }

        legendCriteria[DecisionsLegendRecognizer.Unidentifiable] =
            "The clip owner's own panel is never visible while they play, or their legend cannot be identified reliably.";

        JsonObject questions = new()
        {
            [DecisionsLegendRecognizer.HudQuestion] = new JsonObject
            {
                ["type"] = "noul",
                ["instructions"] = VideoHudInstructions
            },
            [DecisionsLegendRecognizer.LegendQuestion] = new JsonObject
            {
                ["type"] = "choice",
                ["instructions"] = includeHudPanels ? HybridLegendInstructions : VideoLegendInstructions,
                ["criteria"] = legendCriteria
            }
        };

        if (includeContextQuestions)
        {
            AddExperimentalContextQuestions(questions);
        }

        return new JsonObject
        {
            ["model"] = model,
            ["input"] = input,
            ["questions"] = questions
        };
    }

    /// <summary>
    /// Experimental clip-context questions riding on the same video prefill (0 extra output tokens).
    /// Their probabilities are stored verbatim in <see cref="LegendRecognition.RawResponse"/> so we can
    /// evaluate how well Gemini Decisions captures broader clip context before promoting any fields to the schema.
    /// </summary>
    private static void AddExperimentalContextQuestions(JsonObject questions)
    {
        questions["apex_map"] = new JsonObject
        {
            ["type"] = "choice",
            ["instructions"] = "Which Apex Legends map is shown in the gameplay clip?",
            ["criteria"] = new JsonObject
            {
                ["kings_canyon"] = "Kings Canyon (desert canyons, Skull Town/Relic, Airbase, Bunker, Containment).",
                ["worlds_edge"] = "World's Edge (lava fissures, Fragment/Monument, snowy north, Harvester, Thermal Station).",
                ["olympus"] = "Olympus (floating bright sci-fi city above clouds, Estates, Hammond Labs, Energy Depot, Phase Runner).",
                ["storm_point"] = "Storm Point (tropical island, beaches, Jurassic/prowlers, Barometer, Antenna, Lightning Rod).",
                ["broken_moon"] = "Broken Moon (zip rails, shattered moon in sky, Terraformer, Promenade/Quarantine Zone, Perpetual Core).",
                ["e_district"] = "E-District (neon night cyberpunk city, high-rise rooftops, street markets, Electro Dam, Energy Bank).",
                ["firing_range"] = "Firing Range (practice range with weapon racks, red/blue dummies, target panels).",
                ["mixtape_or_other"] = "A smaller Mixtape, Arenas, or limited-time mode map.",
                ["unknown"] = "The map cannot be determined reliably (e.g., lobby, menus, or too brief/unclear)."
            }
        };

        questions["apex_mode"] = new JsonObject
        {
            ["type"] = "choice",
            ["instructions"] = "What Apex Legends mode or state does the clip show?",
            ["criteria"] = new JsonObject
            {
                ["battle_royale_ranked"] = "Ranked Battle Royale (ranked tier badge and RP counter shown in the HUD).",
                ["battle_royale_pubs"] = "Unranked/casual Battle Royale.",
                ["mixtape_or_ltm"] = "Mixtape (Team Deathmatch, Control, Gun Run) or a limited-time mode.",
                ["firing_range"] = "Firing Range practice.",
                ["lobby_or_menu"] = "Lobby, legend select, post-match screen, or menus only.",
                ["unknown"] = "Mode cannot be determined reliably."
            }
        };

        questions["clip_outcome"] = new JsonObject
        {
            ["type"] = "choice",
            ["instructions"] = "What best describes the main moment or outcome of this clip?",
            ["criteria"] = new JsonObject
            {
                ["highlight_play"] = "The clip owner pulls off a strong play: kills, a squad wipe, a clutch, or winning a fight or match.",
                ["fail_or_death"] = "A mistake, missed shots, bad luck, getting knocked, or dying in a notable way.",
                ["funny_or_banter"] = "Primarily comedic, absurd, or funny squad banter rather than a serious fight outcome.",
                ["routine_or_ambient"] = "Ordinary looting, rotating, spectating, or lobby footage with no clear highlight or fail."
            }
        };

        questions["mood_funny"] = Noul("Is this clip funny (players laughing, joking, or something absurd happening)?");
        questions["mood_clutch"] = Noul("Does the clip owner pull off a clutch play, winning a fight or round against the odds?");
        questions["mood_fail"] = Noul("Does this clip feature a fail (a mistake, whiff, bad death, or something going badly wrong)?");
        questions["mood_rage"] = Noul("Is there anger, frustration, shouting, or raging at the game?");
        questions["mood_hype"] = Noul("Is there loud excitement, hype, or celebration?");
        questions["mood_chaotic"] = Noul("Is the clip chaotic (hectic combat, multiple teams fighting at once, or frantic comms)?");
        questions["mood_chill"] = Noul("Is the clip calm, relaxed, or low-key?");
        questions["mood_wholesome"] = Noul("Is there a friendly, kind, or supportive moment between players?");

        questions["has_squad_wipe_or_multikill"] =
            Noul("Does the clip owner get multiple kills or eliminate an enemy squad during the clip?");
        questions["has_match_victory"] =
            Noul("Does the clip show the squad winning the match (Champion or Victory screen)?");
        questions["has_player_speech"] =
            Noul("Are real players talking, laughing, or reacting on voice chat (not just in-game character voice lines or game audio)?");

        questions["highlight_score"] = new JsonObject
        {
            ["type"] = "score",
            ["instructions"] = "Rate how memorable or highlight-worthy this gameplay clip is overall.",
            ["criteria"] = new JsonArray(
                "Lobby, menu, AFK, or nothing notable happens",
                "Routine gameplay with minor action or chatter",
                "Solid fight, decent kill, or mildly amusing moment",
                "Strong multi-kill, clutch, funny fail, or great squad reaction",
                "Standout clip: dramatic clutch, squad wipe, match win, or hilarious moment")
        };
    }

    private static JsonObject Noul(string instructions)
    {
        return new JsonObject
        {
            ["type"] = "noul",
            ["instructions"] = instructions
        };
    }

    /// <summary>
    /// The <c>hud_detected</c> probability at or above which the clip owner's legend is reported. Tuned on the eval
    /// harness's dev split: on Gemini Decision 2 clips where the owner never plays score at most 0.064 while playable
    /// clips score at least 0.499 (0.313 vs 0.418 on Decision 1), so 0.40 separates both cleanly.
    /// </summary>
    public const double HudDetectedThreshold = 0.40;

    /// <summary>
    /// Turns a Gemini Decisions response into a result, reporting no legend when the HUD question says the clip
    /// owner's own panel is never visible while playing. Throws <see cref="InvalidOperationException"/> when a required
    /// question has no answer, and <see cref="JsonException"/> when the response can't be read.
    /// </summary>
    internal static LegendRecognition Read(string raw)
    {
        DecisionsResponse response = JsonSerializer.Deserialize<DecisionsResponse>(raw, ReadOptions)
                                     ?? throw new JsonException("Response was null");
        DecisionAnswer hud = Answer(response, DecisionsLegendRecognizer.HudQuestion, "noul");
        DecisionAnswer legend = Answer(response, DecisionsLegendRecognizer.LegendQuestion, "choice");

        double hudProbability = hud.Noul
                                ?? throw new JsonException($"{DecisionsLegendRecognizer.HudQuestion} has no probability");
        string choice = legend.Choice
                        ?? throw new JsonException($"{DecisionsLegendRecognizer.LegendQuestion} has no choice");
        double? choiceProbability = legend.Probabilities?.TryGetValue(choice, out double probability) == true
            ? probability
            : null;

        // The legend question still picks the most likely portrait when the clip owner never plays on screen
        // (spectating, menus, lobby), often with high confidence. The HUD question separates those clips far more
        // reliably, so a clip without the owner's own panel is unidentifiable whatever the legend answer says.
        // Above the threshold, cap the reported confidence by hud_detected so a borderline spectating clip
        // (e.g. hud_detected 0.45, spectated teammate's portrait 0.96) still escalates instead of looking 96% sure.
        bool hudDetected = hudProbability >= HudDetectedThreshold;
        double legendConfidence = choiceProbability ?? legend.Confidence ?? 0;
        (string? apexMap, double? apexMapConfidence) = OptionalChoice(response, MapQuestion);
        (string? apexMode, double? apexModeConfidence) = OptionalChoice(response, ModeQuestion);
        LegendDetectionResult result = LegendDetectionResult.Create(
            hudDetected,
            !hudDetected || choice == DecisionsLegendRecognizer.Unidentifiable ? null : choice,
            Math.Min(hudProbability, legendConfidence),
            apexMap,
            apexMapConfidence,
            apexMode,
            apexModeConfidence);

        long? inputTokens = response.Usage?.TotalInputTokens ?? response.Usage?.InputTokens;
        long? outputTokens = response.Usage?.TotalOutputTokens ?? response.Usage?.OutputTokens;
        return new LegendRecognition(result, raw, inputTokens, null, outputTokens);
    }

    private static (string? Choice, double? Confidence) OptionalChoice(DecisionsResponse response, string name)
    {
        if (response.Answers is null
            || !response.Answers.TryGetValue(name, out DecisionAnswer? answer)
            || answer.Type != "choice"
            || string.IsNullOrWhiteSpace(answer.Choice))
        {
            return (null, null);
        }

        double? probability = answer.Probabilities?.TryGetValue(answer.Choice, out double p) == true
            ? p
            : answer.Confidence;
        return (answer.Choice, probability);
    }

    private async Task<StagedVideo> StageVideoAsync(Uri videoUri, CancellationToken cancellationToken)
    {
        if (videoUri.Scheme == Uri.UriSchemeHttps && !videoUri.IsLoopback)
        {
            long? size = await TryGetContentLengthAsync(videoUri, cancellationToken);
            if (size is > 0 and <= MaxDirectUrlBytes)
            {
                return new StagedVideo(videoUri.ToString(), null);
            }
        }

        DirectoryInfo tempDirectory = Directory.CreateTempSubdirectory("gemini-video-");
        try
        {
            string localPath = Path.Combine(tempDirectory.FullName, "clip.mp4");
            await DownloadVideoAsync(videoUri, localPath, cancellationToken);
            return await UploadAndWaitForActiveAsync(localPath, cancellationToken);
        }
        finally
        {
            tempDirectory.Delete(recursive: true);
        }
    }

    private async Task<LegendFrame> CreateProxyAsync(Uri videoUri, CancellationToken cancellationToken)
    {
        DirectoryInfo tempDirectory = Directory.CreateTempSubdirectory("gemini-video-");
        try
        {
            string localPath = Path.Combine(tempDirectory.FullName, "clip.mp4");
            await DownloadVideoAsync(videoUri, localPath, cancellationToken);
            return await LegendVideoProxy.CreateAsync(localPath, videoFps, cancellationToken);
        }
        finally
        {
            tempDirectory.Delete(recursive: true);
        }
    }

    private async Task DownloadVideoAsync(Uri videoUri, string localPath, CancellationToken cancellationToken)
    {
        using HttpResponseMessage download = await mediaHttpClient.GetAsync(
            videoUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!download.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Downloading clip video returned {(int)download.StatusCode}",
                null,
                download.StatusCode);
        }

        await using FileStream output = File.Create(localPath);
        await download.Content.CopyToAsync(output, cancellationToken);
    }

    private async Task<long?> TryGetContentLengthAsync(Uri videoUri, CancellationToken cancellationToken)
    {
        try
        {
            using HttpRequestMessage head = new(HttpMethod.Head, videoUri);
            using HttpResponseMessage response = await mediaHttpClient.SendAsync(
                head, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return response.IsSuccessStatusCode ? response.Content.Headers.ContentLength : null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private async Task<StagedVideo> UploadAndWaitForActiveAsync(string localPath, CancellationToken cancellationToken)
    {
        long fileBytes = new FileInfo(localPath).Length;
        string uploadUrl = await StartResumableUploadAsync(fileBytes, cancellationToken);
        GeminiFileResource uploaded = await FinalizeResumableUploadAsync(uploadUrl, localPath, fileBytes, cancellationToken);

        string name = uploaded.Name ?? throw new JsonException("Gemini Files API returned no file name");
        string? uri = uploaded.Uri;
        string state = uploaded.State ?? "";

        try
        {
            DateTimeOffset deadline = DateTimeOffset.UtcNow + fileProcessingTimeout;
            while (string.Equals(state, "PROCESSING", StringComparison.OrdinalIgnoreCase))
            {
                if (DateTimeOffset.UtcNow >= deadline)
                {
                    throw new TimeoutException(
                        $"Gemini Files API file '{name}' was still PROCESSING after {fileProcessingTimeout.TotalSeconds:0}s");
                }

                if (filePollInterval > TimeSpan.Zero)
                {
                    await Task.Delay(filePollInterval, cancellationToken);
                }

                GeminiFileResource polled = await GetFileAsync(name, cancellationToken);
                uri = polled.Uri ?? uri;
                state = polled.State ?? "";
                if (string.Equals(state, "FAILED", StringComparison.OrdinalIgnoreCase))
                {
                    string reason = polled.Error?.Message ?? "processing failed";
                    throw new InvalidOperationException($"Gemini Files API failed to process '{name}': {reason}");
                }
            }

            if (!string.Equals(state, "ACTIVE", StringComparison.OrdinalIgnoreCase) && state.Length > 0)
            {
                throw new InvalidOperationException(
                    $"Gemini Files API file '{name}' entered unexpected state '{state}'");
            }

            if (string.IsNullOrWhiteSpace(uri))
            {
                throw new JsonException($"Gemini Files API returned no URI for '{name}'");
            }

            return new StagedVideo(uri, name);
        }
        catch
        {
            await TryDeleteFileAsync(name);
            throw;
        }
    }

    private async Task<string> StartResumableUploadAsync(long fileBytes, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, FilesUploadEndpoint)
        {
            Content = new StringContent("""{"file":{"display_name":"reelshelf-clip.mp4"}}""", Encoding.UTF8, "application/json")
        };
        request.Headers.Add("x-goog-api-key", apiKey);
        request.Headers.Add("X-Goog-Upload-Protocol", "resumable");
        request.Headers.Add("X-Goog-Upload-Command", "start");
        request.Headers.Add("X-Goog-Upload-Header-Content-Length", fileBytes.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("X-Goog-Upload-Header-Content-Type", "video/mp4");

        using HttpResponseMessage response = await apiHttpClient.SendAsync(request, cancellationToken);
        string raw = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Gemini Files API upload start returned {(int)response.StatusCode}: {Truncate(raw, 500)}",
                null,
                response.StatusCode);
        }

        if (!response.Headers.TryGetValues("X-Goog-Upload-URL", out IEnumerable<string>? values)
            || values.FirstOrDefault() is not { Length: > 0 } uploadUrl)
        {
            throw new InvalidOperationException("Gemini Files API upload start returned no X-Goog-Upload-URL header");
        }

        return uploadUrl;
    }

    private async Task<GeminiFileResource> FinalizeResumableUploadAsync(
        string uploadUrl,
        string localPath,
        long fileBytes,
        CancellationToken cancellationToken)
    {
        await using FileStream stream = File.OpenRead(localPath);
        using StreamContent content = new(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        content.Headers.ContentLength = fileBytes;

        using HttpRequestMessage request = new(HttpMethod.Post, uploadUrl) { Content = content };
        request.Headers.Add("X-Goog-Upload-Offset", "0");
        request.Headers.Add("X-Goog-Upload-Command", "upload, finalize");

        using HttpResponseMessage response = await apiHttpClient.SendAsync(request, cancellationToken);
        string raw = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Gemini Files API upload finalize returned {(int)response.StatusCode}: {Truncate(raw, 500)}",
                null,
                response.StatusCode);
        }

        return ParseFileResource(raw);
    }

    private async Task<GeminiFileResource> GetFileAsync(string fileName, CancellationToken cancellationToken)
    {
        string url = FilesBaseUrl + fileName.TrimStart('/');
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.Add("x-goog-api-key", apiKey);

        using HttpResponseMessage response = await apiHttpClient.SendAsync(request, cancellationToken);
        string raw = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Gemini Files API status check returned {(int)response.StatusCode}: {Truncate(raw, 500)}",
                null,
                response.StatusCode);
        }

        return ParseFileResource(raw);
    }

    private async Task TryDeleteFileAsync(string fileName)
    {
        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
            string url = FilesBaseUrl + fileName.TrimStart('/');
            using HttpRequestMessage request = new(HttpMethod.Delete, url);
            request.Headers.Add("x-goog-api-key", apiKey);
            using HttpResponseMessage _ = await apiHttpClient.SendAsync(request, timeout.Token);
        }
        catch
        {
            // Best-effort cleanup: uploaded files expire automatically after 48 hours and cleanup must not mask results.
        }
    }

    internal static GeminiFileResource ParseFileResource(string raw)
    {
        using JsonDocument doc = JsonDocument.Parse(raw);
        JsonElement target = doc.RootElement.TryGetProperty("file", out JsonElement wrapped)
                             && wrapped.ValueKind == JsonValueKind.Object
            ? wrapped
            : doc.RootElement;
        return target.Deserialize<GeminiFileResource>(ReadOptions)
               ?? throw new JsonException("Gemini Files API response was null");
    }

    private static DecisionAnswer Answer(DecisionsResponse response, string name, string type)
    {
        if (response.Answers is null || !response.Answers.TryGetValue(name, out DecisionAnswer? answer))
        {
            throw new InvalidOperationException($"Gemini Decisions API returned no answer for {name}");
        }

        return answer.Type == type
            ? answer
            : throw new JsonException($"{name} came back as {answer.Type}, expected {type}");
    }

    private static JsonObject Text(string text)
    {
        return new JsonObject { ["type"] = "text", ["text"] = text };
    }

    private static JsonObject Image(byte[] data, string mediaType, string resolution)
    {
        return new JsonObject
        {
            ["type"] = "image",
            ["data"] = Convert.ToBase64String(data),
            ["mime_type"] = mediaType,
            ["resolution"] = resolution
        };
    }

    private static string Truncate(string text, int length)
    {
        return text.Length <= length ? text : text[..length] + "…";
    }

    private sealed record StagedVideo(string Uri, string? UploadedFileName);

    internal sealed record GeminiFileResource(string? Name, string? Uri, string? State, GeminiFileError? Error);

    internal sealed record GeminiFileError(string? Message);

    private sealed record DecisionsResponse(Dictionary<string, DecisionAnswer>? Answers, DecisionsUsage? Usage);

    private sealed record DecisionAnswer(
        string? Type,
        double? Noul,
        string? Choice,
        Dictionary<string, double>? Probabilities,
        double? Confidence);

    private sealed record DecisionsUsage(
        long? TotalInputTokens,
        long? InputTokens,
        long? TotalOutputTokens,
        long? OutputTokens);
}

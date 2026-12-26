using System.Diagnostics;
using Microsoft.Extensions.Options;
using Reelshelf.Core;
using Reelshelf.Exceptions;
using Reelshelf.Games;
using Reelshelf.Video;

namespace Reelshelf.ApexLegends.LegendDetection;

public class LegendDetectionService(
    LegendDetectionStatements statements,
    ClipsStatements clipsStatements,
    GameCategoryStatements gameCategoryStatements,
    ILegendRecognizerFactory recognizerFactory,
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<LegendDetectionOptions> options,
    ClipMediaUrls mediaUrls,
    ILogger<LegendDetectionService> logger)
{
    public const string FramesHttpClientName = "legend-detection-frames";

    private const string ApexLegendsSlug = "apex-legends";

    /// <summary>A wrong legend reported at or above this confidence counts as a confident mistake.</summary>
    private const double ConfidentAt = 0.8;

    /// <summary>Retry a failed attempt after this long, so a brief provider or CDN outage is not retried at once.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    /// <summary>A run still marked running after this long belonged to a worker that stopped; claim it again.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Queues the automatic run for a clip whose video has finished encoding, when automatic detection is on and
    /// the clip is Apex Legends. Safe to call on every webhook: a clip only ever gets one automatic run.
    /// </summary>
    public async Task QueueForEncodedClipAsync(ClipsStatements.ClipRow clip)
    {
        if (await AutomaticRunSettingsAsync(clip.GameCategoryId) is not { } run)
        {
            return;
        }

        if (await statements.QueueAutoRunAsync(clip.Id, run.Provider, run.Model, run.ReasoningEffort))
        {
            logger.LogInformation("Queued legend detection for clip {ClipId}", clip.Id);
        }
    }

    /// <summary>
    /// Queues the automatic run for clips its owner just moved to <paramref name="toCategoryId"/>, when automatic
    /// detection is on and that is Apex Legends, as if they had finished encoding there. Only ready clips without an
    /// automatic run are queued; one still encoding gets its run when the encode finishes, which reads its book then.
    /// </summary>
    public async Task QueueForMovedClipsAsync(IReadOnlyCollection<Guid> clipIds, Guid toCategoryId)
    {
        if (clipIds.Count == 0 || await AutomaticRunSettingsAsync(toCategoryId) is not { } run)
        {
            return;
        }

        int queued = await statements.QueueAutoRunsForClipsAsync(clipIds, toCategoryId, run.Provider, run.Model,
            run.ReasoningEffort);
        if (queued > 0)
        {
            logger.LogInformation("Queued legend detection for {Count} clips moved to Apex Legends", queued);
        }
    }

    private sealed record AutomaticRun(string Provider, string Model, string? ReasoningEffort);

    /// <summary>
    /// The provider, model and effort an automatic run uses, or null when there is none to queue: automatic detection
    /// is off or not configured, or <paramref name="gameCategoryId"/> isn't Apex Legends.
    /// </summary>
    private async Task<AutomaticRun?> AutomaticRunSettingsAsync(Guid gameCategoryId)
    {
        LegendDetectionOptions current = options.CurrentValue;
        string model = ModelOrDefault(current.Provider, current.Model);
        if (!current.AutoDetect || !recognizerFactory.IsConfigured(current.Provider) || model.Length == 0)
        {
            return null;
        }

        GameCategory? apex = await gameCategoryStatements.GetBySlugAsync(ApexLegendsSlug);
        if (apex is null || apex.Id != gameCategoryId)
        {
            return null;
        }

        try
        {
            string? reasoningEffort = recognizerFactory.SupportsReasoningEffort(current.Provider)
                ? LegendReasoningEffort.Normalize(current.ReasoningEffort)
                : null;
            return new AutomaticRun(current.Provider.ToLowerInvariant(), model, reasoningEffort);
        }
        catch (ArgumentException ex)
        {
            logger.LogWarning("Not queueing legend detection: LegendDetection:ReasoningEffort is invalid. {Error}", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Archives every run so detection can start again from scratch; usage totals keep the archived runs.
    /// </summary>
    public async Task<int> ArchiveAllRunsAsync()
    {
        int archived = await statements.ArchiveAllRunsAsync();
        logger.LogInformation("Archived {Count} legend detection runs", archived);
        return archived;
    }

    /// <summary>
    /// Queues the automatic run for every Apex Legends clip without an unarchived one, at
    /// <paramref name="reasoningEffort"/> or the configured default when it is empty.
    /// </summary>
    public async Task<int> BackfillAsync(string? reasoningEffort)
    {
        (string provider, string model, string? effort) = Resolve(null, null, reasoningEffort);
        GameCategory apex = await gameCategoryStatements.GetBySlugAsync(ApexLegendsSlug)
                            ?? throw new BadRequestException("Apex Legends category not found");
        return await statements.QueueAutoRunsForCategoryAsync(apex.Id, provider, model, effort);
    }

    /// <summary>
    /// Queues an extra run for one clip, optionally with a different provider, model or reasoning effort to compare
    /// against.
    /// </summary>
    public async Task<LegendDetectionStatements.LegendDetectionRunRow> QueueManualRunAsync(
        Guid clipId,
        string? provider,
        string? model,
        string? reasoningEffort)
    {
        (string resolvedProvider, string resolvedModel, string? effort) = Resolve(provider, model, reasoningEffort);
        _ = await clipsStatements.GetClipById(clipId) ?? throw new NotFoundException("Clip", clipId);
        return await statements.QueueManualRunAsync(clipId, resolvedProvider, resolvedModel, effort);
    }

    /// <summary>
    /// Starts an eval: one run of the provider, model and reasoning effort on every clip in the baseline (every
    /// labelled clip), scored against the labels on the evals page. Eval runs are claimed after every other run.
    /// </summary>
    public async Task<LegendEvalCreatedResponse> CreateEvalAsync(
        string? provider,
        string? model,
        string? reasoningEffort,
        Guid? createdBy)
    {
        (string resolvedProvider, string resolvedModel, string? effort) = Resolve(provider, model, reasoningEffort);
        (Guid? evalId, int queued) =
            await statements.CreateEvalAsync(resolvedProvider, resolvedModel, effort, createdBy);
        if (evalId is null)
        {
            throw new BadRequestException("No clip is labelled yet: confirm clips on the baseline page first");
        }

        logger.LogInformation("Started legend eval {EvalId} with {Provider}/{Model} ({ReasoningEffort}) on {Count} clips",
            evalId, resolvedProvider, resolvedModel, effort ?? "default effort", queued);
        return new LegendEvalCreatedResponse(evalId.Value, queued);
    }

    public async Task<List<LegendEval>> GetEvalsAsync()
    {
        return (await statements.GetEvalsAsync(ConfidentAt)).Select(LegendEval.From).ToList();
    }

    /// <summary>
    /// Every labelled clip with its playable video URL, detection thumbnail URLs, and ground-truth labels, for
    /// offline evaluation tools. Contains no user/owner metadata.
    /// </summary>
    public async Task<List<LegendEvalDatasetClip>> GetEvalDatasetAsync()
    {
        return (await statements.GetEvalDatasetAsync())
            .Select(row =>
            {
                ClipVideoRef video = row.ToVideoRef();
                return new LegendEvalDatasetClip(
                    row.ClipId,
                    row.Title ?? "Untitled",
                    row.Length,
                    row.VideoStatus,
                    video.Status.IsPlayable() ? mediaUrls.ServerStream(video).ToString() : null,
                    mediaUrls.DetectionFrames(video),
                    row.PlayerLegend,
                    row.TeammateLegends.ToList(),
                    row.ApexMap,
                    row.ApexMode,
                    row.LabelledAt);
            })
            .ToList();
    }

    /// <summary>
    /// Two evals' answers on each clip both have finished, for working out a cascade on the evals page; see
    /// <see cref="LegendCascadeClip"/>. <see cref="LegendDetectionOptions.EscalateBelow"/> is the threshold production
    /// uses today.
    /// </summary>
    public async Task<LegendCascade> GetCascadeAsync(Guid firstEvalId, Guid escalationEvalId)
    {
        if (!await statements.EvalExistsAsync(firstEvalId))
        {
            throw new NotFoundException("Eval", firstEvalId);
        }

        if (!await statements.EvalExistsAsync(escalationEvalId))
        {
            throw new NotFoundException("Eval", escalationEvalId);
        }

        List<LegendCascadeClip> clips = (await statements.GetCascadeRowsAsync(firstEvalId, escalationEvalId))
            .Select(row => new LegendCascadeClip(
                row.ClipId,
                row.LabelLegend,
                row.FirstStatus,
                row.FirstLegend,
                row.FirstConfidence,
                row.FirstHudDetected,
                row.FirstDurationMs,
                row.FirstCostUsd,
                row.EscalationStatus,
                row.EscalationLegend,
                row.EscalationDurationMs,
                row.EscalationCostUsd))
            .ToList();
        return new LegendCascade(options.CurrentValue.EscalateBelow, clips);
    }

    public async Task<List<LegendEvalMiss>> GetEvalMissesAsync(Guid evalId, string? field = null)
    {
        if (!await statements.EvalExistsAsync(evalId))
        {
            throw new NotFoundException("Eval", evalId);
        }

        string normalizedField = NormalizeEvalMissField(field);
        return (await statements.GetEvalMissesAsync(evalId, normalizedField))
            .Select(row => new LegendEvalMiss(
                row.RunId,
                row.ClipId,
                row.Title ?? "Untitled",
                mediaUrls.DetectionFrames(row.ToVideoRef()),
                row.Status,
                row.PlayerLegend,
                row.PlayerLegendConfidence,
                row.HudDetected,
                row.Error,
                row.LabelLegend,
                row.ApexMap,
                row.ApexMapConfidence,
                row.LabelApexMap,
                row.ApexMode,
                row.ApexModeConfidence,
                row.LabelApexMode))
            .ToList();
    }

    private static string NormalizeEvalMissField(string? field)
    {
        if (string.IsNullOrWhiteSpace(field))
        {
            return "legend";
        }

        return field.Trim().ToLowerInvariant() switch
        {
            "legend" => "legend",
            "map" => "map",
            "mode" => "mode",
            _ => throw new BadRequestException($"Unknown eval miss field '{field}'; expected legend, map, or mode")
        };
    }

    public async Task DeleteEvalAsync(Guid evalId)
    {
        if (!await statements.DeleteEvalAsync(evalId))
        {
            throw new NotFoundException("Eval", evalId);
        }
    }

    public async Task<List<LegendModelPrice>> GetPricesAsync()
    {
        return (await statements.GetPricesAsync())
            .Select(row => new LegendModelPrice(row.Provider, row.Model, row.InputPerMtok, row.CachedInputPerMtok,
                row.CacheWritePerMtok, row.OutputPerMtok))
            .ToList();
    }

    /// <summary>Sets a model's prices in US dollars per million tokens; a null price is not known.</summary>
    public async Task SetPriceAsync(LegendModelPrice price)
    {
        if (string.IsNullOrWhiteSpace(price.Provider) || string.IsNullOrWhiteSpace(price.Model))
        {
            throw new BadRequestException("A price needs a provider and a model");
        }

        decimal?[] values = [price.InputPerMtok, price.CachedInputPerMtok, price.CacheWritePerMtok, price.OutputPerMtok];
        if (values.Any(value => value is < 0))
        {
            throw new BadRequestException("Prices cannot be negative");
        }

        await statements.SetPriceAsync(new LegendDetectionStatements.PriceRow
        {
            Provider = price.Provider.Trim().ToLowerInvariant(),
            Model = price.Model.Trim(),
            InputPerMtok = price.InputPerMtok,
            CachedInputPerMtok = price.CachedInputPerMtok,
            CacheWritePerMtok = price.CacheWritePerMtok,
            OutputPerMtok = price.OutputPerMtok
        });
    }

    /// <summary>The providers a run can be queued against.</summary>
    public IReadOnlyList<string> GetProviders()
    {
        return recognizerFactory.ConfiguredProviders();
    }

    public async Task<List<LegendDetectionStatements.LegendDetectionRunRow>> GetRunsAsync(Guid clipId)
    {
        return await statements.GetRunsForClipAsync(clipId);
    }

    /// <summary>
    /// The owner's Apex Legends clips with their latest run, the thumbnails the model is sent and a player to
    /// check the result against.
    /// </summary>
    public async Task<List<LegendDetectionReviewClip>> GetClipsForReviewAsync()
    {
        GameCategory? apex = await gameCategoryStatements.GetBySlugAsync(ApexLegendsSlug);
        if (apex is null)
        {
            return [];
        }

        List<LegendDetectionStatements.ReviewClipRow> clips = await statements.GetClipsForReviewAsync(apex.Id);
        List<Guid> clipIds = clips.Select(clip => clip.Id).ToList();
        Dictionary<Guid, LegendDetectionStatements.LatestRunRow> latestRuns =
            (await statements.GetLatestRunsAsync(clipIds)).ToDictionary(run => run.ClipId);
        Dictionary<Guid, LegendDetectionStatements.LabelRow> labels =
            (await statements.GetLabelsAsync(clipIds)).ToDictionary(label => label.ClipId);

        return clips.Select(clip =>
        {
            latestRuns.TryGetValue(clip.Id, out LegendDetectionStatements.LatestRunRow? latest);
            labels.TryGetValue(clip.Id, out LegendDetectionStatements.LabelRow? label);
            return new LegendDetectionReviewClip(
                clip.Id,
                clip.Title ?? "Untitled",
                clip.OwnerName,
                clip.CreatedAt,
                clip.Length,
                clip.VideoStatus,
                mediaUrls.Sources(clip.ToVideoRef()),
                mediaUrls.DetectionFrames(clip.ToVideoRef()),
                latest is null ? null : LegendDetectionRun.From(latest),
                (int)(latest?.RunCount ?? 0),
                label is null
                    ? null
                    : new LegendDetectionLabel(
                        label.PlayerLegend,
                        label.TeammateLegends.ToList(),
                        label.LabelledAt,
                        label.LegendLabelledAt is not null,
                        label.ApexMap,
                        label.ApexMapLabelledAt,
                        label.ApexMode,
                        label.ApexModeLabelledAt));
        }).ToList();
    }

    /// <summary>
    /// Records the legends (and optionally map and mode) actually in a clip. Names are matched to the canonical
    /// lists; a null player legend means the owner's legend can't be identified, while null map/mode means not yet
    /// labelled for that field.
    /// </summary>
    public async Task SetLabelAsync(
        Guid clipId,
        string? playerLegend,
        List<string> teammateLegends,
        Guid labelledBy,
        string? apexMap = null,
        string? apexMode = null)
    {
        if (teammateLegends.Count > 2)
        {
            throw new BadRequestException("A squad has at most two teammates");
        }

        string? player = playerLegend is null ? null : CanonicalLegend(playerLegend);
        string[] teammates = teammateLegends.Select(CanonicalLegend).ToArray();
        string? map = string.IsNullOrWhiteSpace(apexMap) ? null : CanonicalMap(apexMap);
        string? mode = string.IsNullOrWhiteSpace(apexMode) ? null : CanonicalMode(apexMode);
        _ = await clipsStatements.GetClipById(clipId) ?? throw new NotFoundException("Clip", clipId);
        await statements.SetLabelAsync(clipId, player, teammates, labelledBy, map, mode);
    }

    /// <summary>
    /// Every Apex Legends clip with what the baseline page needs to confirm its owner's legend, map, and mode:
    /// its saved per-field labels, and the result Reelshelf currently uses for it (the latest succeeded run),
    /// which stands in until the clip is labelled.
    /// </summary>
    public async Task<List<LegendBaselineClip>> GetBaselineAsync()
    {
        GameCategory? apex = await gameCategoryStatements.GetBySlugAsync(ApexLegendsSlug);
        if (apex is null)
        {
            return [];
        }

        List<LegendDetectionStatements.ReviewClipRow> clips = await statements.GetClipsForReviewAsync(apex.Id);
        List<Guid> clipIds = clips.Select(clip => clip.Id).ToList();
        Dictionary<Guid, LegendDetectionStatements.LegendDetectionRunRow> results =
            (await statements.GetCurrentResultsAsync(clipIds)).ToDictionary(run => run.ClipId);
        Dictionary<Guid, LegendDetectionStatements.LabelRow> labels =
            (await statements.GetLabelsAsync(clipIds)).ToDictionary(label => label.ClipId);

        return clips.Select(clip =>
        {
            results.TryGetValue(clip.Id, out LegendDetectionStatements.LegendDetectionRunRow? result);
            labels.TryGetValue(clip.Id, out LegendDetectionStatements.LabelRow? label);
            return new LegendBaselineClip(
                clip.Id,
                clip.Title ?? "Untitled",
                clip.OwnerName,
                clip.CreatedAt,
                mediaUrls.DetectionFrames(clip.ToVideoRef()),
                label?.LegendLabelledAt is { } legendLabelledAt
                    ? new LegendBaselineLabel(label.PlayerLegend, legendLabelledAt)
                    : null,
                result is null
                    ? null
                    : new LegendBaselineResult(
                        result.PlayerLegend,
                        result.PlayerLegendConfidence,
                        result.Provider,
                        result.Model,
                        result.HudDetected,
                        result.ApexMap,
                        result.ApexMapConfidence,
                        result.ApexMode,
                        result.ApexModeConfidence),
                label?.ApexMapLabelledAt is { } mapLabelledAt && label.ApexMap is not null
                    ? new ApexContextBaselineLabel(label.ApexMap, mapLabelledAt)
                    : null,
                label?.ApexModeLabelledAt is { } modeLabelledAt && label.ApexMode is not null
                    ? new ApexContextBaselineLabel(label.ApexMode, modeLabelledAt)
                    : null);
        }).ToList();
    }

    /// <summary>The most labels one request may set, comfortably more than there are Apex clips.</summary>
    public const int MaxLabelsPerRequest = 5000;

    /// <summary>
    /// Records the owner's legend on many clips at once, as the baseline page confirms a group. Teammate legends
    /// already on a label are kept. Returns how many labels were written.
    /// </summary>
    public async Task<int> SetPlayerLabelsAsync(List<LegendPlayerLabel> labels, Guid labelledBy)
    {
        if (labels.Count > MaxLabelsPerRequest)
        {
            throw new BadRequestException($"At most {MaxLabelsPerRequest} labels can be set at once");
        }

        // The last label given for a clip wins, as it would if they were sent one at a time.
        List<LegendPlayerLabel> distinct = labels
            .GroupBy(label => label.ClipId)
            .Select(group => group.Last())
            .ToList();
        if (distinct.Count == 0)
        {
            return 0;
        }

        string?[] legends = distinct
            .Select(label => label.PlayerLegend is null ? null : CanonicalLegend(label.PlayerLegend))
            .ToArray();
        return await statements.SetPlayerLabelsAsync(
            distinct.Select(label => label.ClipId).ToArray(), legends, labelledBy);
    }

    /// <summary>Removes the legend labels of many clips at once. Returns how many there were.</summary>
    public async Task<int> ClearLabelsAsync(List<Guid> clipIds)
    {
        if (clipIds.Count > MaxLabelsPerRequest)
        {
            throw new BadRequestException($"At most {MaxLabelsPerRequest} labels can be cleared at once");
        }

        return clipIds.Count == 0 ? 0 : await statements.DeleteLabelsAsync(clipIds.Distinct().ToArray());
    }

    /// <summary>Records the Apex map label on many clips at once. Returns how many labels were written.</summary>
    public async Task<int> SetMapLabelsAsync(List<ApexContextLabel> labels, Guid labelledBy)
    {
        if (labels.Count > MaxLabelsPerRequest)
        {
            throw new BadRequestException($"At most {MaxLabelsPerRequest} labels can be set at once");
        }

        List<ApexContextLabel> distinct = labels
            .GroupBy(label => label.ClipId)
            .Select(group => group.Last())
            .ToList();
        if (distinct.Count == 0)
        {
            return 0;
        }

        string[] maps = distinct.Select(label => CanonicalMap(label.Value)).ToArray();
        return await statements.SetMapLabelsAsync(
            distinct.Select(label => label.ClipId).ToArray(), maps, labelledBy);
    }

    public async Task<int> ClearMapLabelsAsync(List<Guid> clipIds)
    {
        if (clipIds.Count > MaxLabelsPerRequest)
        {
            throw new BadRequestException($"At most {MaxLabelsPerRequest} labels can be cleared at once");
        }

        return clipIds.Count == 0 ? 0 : await statements.ClearMapLabelsAsync(clipIds.Distinct().ToArray());
    }

    /// <summary>Records the Apex mode label on many clips at once. Returns how many labels were written.</summary>
    public async Task<int> SetModeLabelsAsync(List<ApexContextLabel> labels, Guid labelledBy)
    {
        if (labels.Count > MaxLabelsPerRequest)
        {
            throw new BadRequestException($"At most {MaxLabelsPerRequest} labels can be set at once");
        }

        List<ApexContextLabel> distinct = labels
            .GroupBy(label => label.ClipId)
            .Select(group => group.Last())
            .ToList();
        if (distinct.Count == 0)
        {
            return 0;
        }

        string[] modes = distinct.Select(label => CanonicalMode(label.Value)).ToArray();
        return await statements.SetModeLabelsAsync(
            distinct.Select(label => label.ClipId).ToArray(), modes, labelledBy);
    }

    public async Task<int> ClearModeLabelsAsync(List<Guid> clipIds)
    {
        if (clipIds.Count > MaxLabelsPerRequest)
        {
            throw new BadRequestException($"At most {MaxLabelsPerRequest} labels can be cleared at once");
        }

        return clipIds.Count == 0 ? 0 : await statements.ClearModeLabelsAsync(clipIds.Distinct().ToArray());
    }

    public async Task DeleteLabelAsync(Guid clipId)
    {
        await statements.DeleteLabelAsync(clipId);
    }

    private static string CanonicalLegend(string legend)
    {
        return ApexLegendNames.Canonicalize(legend)
               ?? throw new BadRequestException($"'{legend}' is not a legend on the reference sheet");
    }

    private static string CanonicalMap(string map)
    {
        return ApexMapNames.Canonicalize(map)
               ?? throw new BadRequestException($"'{map}' is not a recognized Apex Legends map");
    }

    private static string CanonicalMode(string mode)
    {
        return ApexModeNames.Canonicalize(mode)
               ?? throw new BadRequestException($"'{mode}' is not a recognized Apex Legends mode");
    }

    public async Task<List<LegendDetectionUsage>> GetUsageAsync()
    {
        return (await statements.GetUsageAsync(ConfidentAt))
            .Select(row => new LegendDetectionUsage(
                row.Provider,
                row.Model,
                row.ReasoningEffort,
                row.PromptVersion,
                (int)row.Succeeded,
                (int)row.Failed,
                (int)row.Queued,
                row.InputTokens,
                row.CachedInputTokens,
                row.OutputTokens,
                row.AverageDurationMs,
                (int)row.Labelled,
                (int)row.PlayerCorrect,
                (int)row.SquadLabelled,
                (int)row.TeammatesCorrect,
                (int)row.ConfidentMistakes,
                (int)row.MapLabelled,
                (int)row.MapCorrect,
                (int)row.ModeLabelled,
                (int)row.ModeCorrect,
                row.ArchivedAt))
            .ToList();
    }

    /// <summary>Processes the next queued run. Returns false when there was nothing to do.</summary>
    public async Task<bool> ProcessNextRunAsync(CancellationToken cancellationToken)
    {
        int maxAttempts = options.CurrentValue.MaxAttempts;
        LegendDetectionStatements.ClaimedRunRow? run =
            await statements.ClaimNextRunAsync(RetryAfter, StaleAfter, maxAttempts);
        if (run is null)
        {
            return false;
        }

        bool canRetry = run.Attempts < maxAttempts;
        if (!recognizerFactory.IsConfigured(run.Provider))
        {
            await FailAsync(run, $"Provider '{run.Provider}' is not configured", null, null, retry: false);
            return true;
        }

        ILegendRecognizer recognizer;
        try
        {
            recognizer = recognizerFactory.Create(run.Provider, run.Model, run.ReasoningEffort);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Legend detection recognizer setup failed for clip {ClipId} with {Provider}/{Model}",
                run.ClipId, run.Provider, run.Model);
            await FailAsync(run, ex.Message, null, null, retry: false);
            return true;
        }

        ClipVideoRef video = run.ToVideoRef();
        Uri? videoUri = null;
        if (recognizer.InputKind is LegendInputKind.Video or LegendInputKind.VideoAndPanels)
        {
            if (!video.Status.IsPlayable())
            {
                await FailAsync(run, $"Clip video is not ready ({video.Status})", null, null, canRetry);
                return true;
            }

            videoUri = mediaUrls.ServerStream(video);
        }

        List<LegendFrame> frames = [];
        if (recognizer.InputKind is LegendInputKind.Screenshots or LegendInputKind.VideoAndPanels)
        {
            frames = await DownloadFramesAsync(video, cancellationToken);
            if (frames.Count == 0)
            {
                await FailAsync(run, "No thumbnails could be downloaded", null, null, canRetry);
                return true;
            }
        }

        LegendDetectionResult? completed = null;
        try
        {
            LegendClipInput input = recognizer.InputKind switch
            {
                LegendInputKind.Video => new LegendClipInput([], VideoUri: videoUri),
                LegendInputKind.VideoAndPanels => new LegendClipInput(
                    [],
                    VideoUri: videoUri,
                    HudPanels: await Task.WhenAll(
                        frames.Select(frame => LegendHudCropper.CropOwnerPanelAsync(frame, cancellationToken)))),
                _ => new LegendClipInput(
                    await Task.WhenAll(
                        frames.Select(frame => LegendHudCropper.PrepareAsync(frame, cancellationToken))))
            };
            Stopwatch stopwatch = Stopwatch.StartNew();
            LegendRecognition recognition = await recognizer.RecognizeAsync(input, cancellationToken);
            (bool written, bool archived) = await statements.CompleteRunAsync(run.Id, run.ClaimId,
                recognizer.PromptVersion, frames.Count, recognition, (int)stopwatch.ElapsedMilliseconds);
            if (!written)
            {
                logger.LogWarning(
                    "Dropped legend detection result for run {RunId} (clip {ClipId}): it was reclaimed or finished meanwhile",
                    run.Id, run.ClipId);
                return true;
            }

            // An archived run's answer is kept for comparison but no longer counts, so it never escalates.
            completed = archived ? null : recognition.Result;

            logger.LogInformation(
                "Legend detection for clip {ClipId} with {Provider}/{Model} ({ReasoningEffort}): {Legend} ({Confidence:0.00}) in {DurationMs}ms (stage {StageMs}ms, api {ApiMs}ms)",
                run.ClipId, run.Provider, run.Model, run.ReasoningEffort ?? "default effort",
                recognition.Result.Player.Legend ?? "none",
                recognition.Result.Player.LegendConfidence,
                (int)stopwatch.ElapsedMilliseconds,
                recognition.StageDurationMs,
                recognition.ApiDurationMs);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Legend detection attempt {Attempt} failed for clip {ClipId} with {Provider}/{Model}",
                run.Attempts, run.ClipId, run.Provider, run.Model);
            string? rawResponse = ex.Data["RawResponse"] as string;
            await FailAsync(run, ex.Message, recognizer.PromptVersion, rawResponse, canRetry);
        }

        // Outside the try: the run has already succeeded, so a failure here must not mark it failed.
        if (completed is not null && ShouldEscalate(run.Trigger, run.Model, completed, options.CurrentValue))
        {
            await QueueEscalationAsync(run);
        }

        return true;
    }

    /// <summary>Records a failed attempt under the run's claim, logging when it was reclaimed or finished meanwhile.</summary>
    private async Task FailAsync(
        LegendDetectionStatements.ClaimedRunRow run,
        string error,
        string? promptVersion,
        string? rawResponse,
        bool retry)
    {
        if (!await statements.FailRunAsync(run.Id, run.ClaimId, error, promptVersion, rawResponse, retry))
        {
            logger.LogWarning(
                "Dropped legend detection failure for run {RunId} (clip {ClipId}): it was reclaimed or finished meanwhile",
                run.Id, run.ClipId);
        }
    }

    /// <summary>
    /// Whether a run's answer should be handed to <see cref="LegendDetectionOptions.EscalationModel"/>: only
    /// automatic runs, only when the clip owner's panel was seen (a missing HUD is reliably right and a stronger
    /// model cannot see more), and only when the legend is missing or below
    /// <see cref="LegendDetectionOptions.EscalateBelow"/>. Manual and escalation runs never escalate.
    /// </summary>
    public static bool ShouldEscalate(
        string trigger,
        string model,
        LegendDetectionResult result,
        LegendDetectionOptions options)
    {
        return trigger == "auto"
               && !string.IsNullOrWhiteSpace(options.EscalationModel)
               && !string.Equals(model, options.EscalationModel.Trim(), StringComparison.OrdinalIgnoreCase)
               && result.HudDetected
               && (result.Player.Legend is null || result.Player.LegendConfidence < options.EscalateBelow);
    }

    private async Task QueueEscalationAsync(LegendDetectionStatements.ClaimedRunRow run)
    {
        LegendDetectionOptions current = options.CurrentValue;
        string provider = string.IsNullOrWhiteSpace(current.EscalationProvider)
            ? run.Provider
            : current.EscalationProvider.Trim().ToLowerInvariant();
        if (!recognizerFactory.IsConfigured(provider))
        {
            logger.LogWarning("Not escalating legend detection: provider '{Provider}' is not configured", provider);
            return;
        }

        string? reasoningEffort;
        try
        {
            reasoningEffort = recognizerFactory.SupportsReasoningEffort(provider)
                ? LegendReasoningEffort.Normalize(current.EscalationReasoningEffort)
                : null;
        }
        catch (ArgumentException ex)
        {
            logger.LogWarning("Not escalating legend detection: LegendDetection:EscalationReasoningEffort is invalid. {Error}",
                ex.Message);
            return;
        }

        string model = current.EscalationModel.Trim();
        await statements.QueueEscalationRunAsync(run.ClipId, provider, model, reasoningEffort);
        logger.LogInformation("Escalated legend detection for clip {ClipId} from {Provider}/{Model} to {EscalationProvider}/{EscalationModel}",
            run.ClipId, run.Provider, run.Model, provider, model);
    }

    private async Task<List<LegendFrame>> DownloadFramesAsync(ClipVideoRef video, CancellationToken cancellationToken)
    {
        HttpClient client = httpClientFactory.CreateClient(FramesHttpClientName);

        LegendFrame?[] frames = await Task.WhenAll(mediaUrls.DetectionFrames(video).Select(async url =>
        {
            try
            {
                using HttpResponseMessage response = await client.GetAsync(url, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    logger.LogInformation("Thumbnail {Url} returned {Status}; skipping it", url, (int)response.StatusCode);
                    return null;
                }

                byte[] data = await response.Content.ReadAsByteArrayAsync(cancellationToken);
                return new LegendFrame(data, response.Content.Headers.ContentType?.MediaType ?? "image/jpeg");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                       && !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Failed to download thumbnail {Url}", url);
                return null;
            }
        }));

        return frames.OfType<LegendFrame>().ToList();
    }

    /// <summary>
    /// The provider, model and reasoning effort for a run, each falling back to configuration when not given.
    /// </summary>
    private (string Provider, string Model, string? ReasoningEffort) Resolve(
        string? provider,
        string? model,
        string? reasoningEffort)
    {
        LegendDetectionOptions current = options.CurrentValue;
        string resolvedProvider = string.IsNullOrWhiteSpace(provider) ? current.Provider : provider.Trim();
        if (!recognizerFactory.IsConfigured(resolvedProvider))
        {
            throw new BadRequestException($"Legend detection provider '{resolvedProvider}' is not configured");
        }

        // The configured model belongs to the configured provider, so another provider falls back to its own.
        string resolvedModel = !string.IsNullOrWhiteSpace(model) ? model.Trim()
            : string.Equals(resolvedProvider, current.Provider, StringComparison.OrdinalIgnoreCase)
                ? ModelOrDefault(resolvedProvider, current.Model)
                : recognizerFactory.DefaultModel(resolvedProvider) ?? current.Model;

        if (string.IsNullOrWhiteSpace(resolvedModel))
        {
            throw new BadRequestException("No legend detection model given and LegendDetection:Model is not set");
        }

        if (!recognizerFactory.SupportsReasoningEffort(resolvedProvider))
        {
            return string.IsNullOrWhiteSpace(reasoningEffort)
                ? (resolvedProvider.ToLowerInvariant(), resolvedModel, null)
                : throw new BadRequestException($"Legend detection provider '{resolvedProvider}' takes no reasoning effort");
        }

        string? resolvedEffort;
        try
        {
            resolvedEffort = LegendReasoningEffort.Normalize(
                string.IsNullOrWhiteSpace(reasoningEffort) ? current.ReasoningEffort : reasoningEffort);
        }
        catch (ArgumentException ex)
        {
            throw new BadRequestException(ex.Message);
        }

        return (resolvedProvider.ToLowerInvariant(), resolvedModel, resolvedEffort);
    }

    private string ModelOrDefault(string provider, string model)
    {
        return string.IsNullOrWhiteSpace(model) ? recognizerFactory.DefaultModel(provider) ?? "" : model.Trim();
    }
}

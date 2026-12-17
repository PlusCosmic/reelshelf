using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Reelshelf.ApexLegends.LegendDetection;

namespace Reelshelf.LegendEvalCli;

public sealed record EvalRunConfig(
    string CacheDir,
    string Provider,
    string? Model,
    string? ReasoningEffort,
    string Split,
    int? Limit,
    int Concurrency,
    decimal MaxCostUsd,
    string VideoMode,
    string VideoResolution,
    double VideoFps,
    bool IncludeContextQuestions,
    decimal? InputPricePerMtok,
    decimal? OutputPricePerMtok,
    bool AllowHoldoutMisses,
    bool JsonOutput,
    string Note,
    IReadOnlyList<string>? ClipIdPrefixes = null);

public sealed record ClipEvalOutcome(
    Guid ClipId,
    string Title,
    string? LabelLegend,
    string Status,
    bool? HudDetected,
    string? PredictedLegend,
    double? Confidence,
    bool Correct,
    bool ConfidentMistake,
    long? InputTokens,
    long? CachedInputTokens,
    long? OutputTokens,
    decimal? CostUsd,
    int PrepareMs,
    int? StageMs,
    int? ApiMs,
    int TotalMs,
    string? Error,
    string? RawResponse);

public sealed record EvalSummaryReport(
    string RunId,
    DateTimeOffset StartedAt,
    string GitSha,
    string Provider,
    string Model,
    string? ReasoningEffort,
    string PromptVersion,
    string Split,
    string VideoMode,
    string VideoResolution,
    double VideoFps,
    bool IncludeContextQuestions,
    int PlannedClips,
    int Scored,
    int Succeeded,
    int Failed,
    bool StoppedByBudget,
    int Correct,
    double Accuracy,
    double WilsonLow,
    double WilsonHigh,
    int ConfidentMistakes,
    long InputTokens,
    long CachedInputTokens,
    long OutputTokens,
    decimal? TotalCostUsd,
    decimal? CostPerThousandUsd,
    int? P50TotalMs,
    int? P95TotalMs,
    int? P50PrepareMs,
    int? P50StageMs,
    int? P50ApiMs,
    int WallSeconds,
    string Note,
    List<ConfusionPair>? ConfusionPairs,
    List<ClipEvalOutcome>? Misses);

public sealed record ConfusionPair(string? Label, string? Predicted, int Count);

public static partial class EvalRunner
{
    public const double ConfidentAt = 0.8;
    public const string DirectVideoMode = "direct";
    public const string ProxyVideoMode = "proxy";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions LineJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    private static readonly Dictionary<string, (decimal InputPerMtok, decimal OutputPerMtok)> DefaultPrices =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["gemini-decision-1"] = (0.10m, 0.00m),
            ["gemini-decision-2"] = (0.10m, 0.00m)
        };

    public static async Task<EvalSummaryReport> RunAsync(EvalRunConfig config, CancellationToken cancellationToken)
    {
        ValidateVideoMode(config.VideoMode);
        EvalDataset dataset = await DatasetStore.LoadAsync(config.CacheDir, cancellationToken);
        List<DatasetClip> clips = DatasetStore.SelectSplit(dataset, config.Split, config.Limit);
        if (config.ClipIdPrefixes is { Count: > 0 } prefixes)
        {
            // Narrows within the chosen split only, so a holdout clip can never be picked out from another split.
            clips = clips
                .Where(clip => prefixes.Any(prefix =>
                    clip.ClipId.ToString("D").StartsWith(prefix.Trim(), StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        if (clips.Count == 0)
        {
            throw new InvalidOperationException($"Split '{config.Split}' matched 0 clips in '{config.CacheDir}'");
        }

        LegendDetectionOptions options = BuildOptions(config);
        LegendDetectionResources resources = new();
        using StaticHttpClientFactory httpFactory = new();
        LegendRecognizerFactory factory = new(new StaticOptionsMonitor(options), resources, httpFactory);

        if (!factory.IsConfigured(config.Provider))
        {
            throw new InvalidOperationException(
                $"Provider '{config.Provider}' has no API key configured. Set {ExpectedApiKeyHint(config.Provider)}.");
        }

        string model = string.IsNullOrWhiteSpace(config.Model)
            ? factory.DefaultModel(config.Provider)
              ?? throw new ArgumentException($"Provider '{config.Provider}' requires --model")
            : config.Model.Trim();

        string? effort = factory.SupportsReasoningEffort(config.Provider)
            ? LegendReasoningEffort.Normalize(config.ReasoningEffort)
            : string.IsNullOrWhiteSpace(config.ReasoningEffort)
                ? null
                : throw new ArgumentException($"Provider '{config.Provider}' takes no reasoning effort");

        ILegendRecognizer recognizer = factory.Create(config.Provider, model, effort);
        MediaCache mediaCache = new(config.CacheDir, httpFactory.CreateClient("LegendEval.MediaCache"));

        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        string runId = $"{startedAt:yyyyMMdd-HHmmss}-{config.Provider}-{config.Split}";
        string runDir = Path.Combine(config.CacheDir, "runs", runId);
        bool exposeMisses = !string.Equals(config.Split, DatasetStore.HoldoutSplit, StringComparison.OrdinalIgnoreCase)
                            || config.AllowHoldoutMisses;

        ConcurrentBag<ClipEvalOutcome> outcomes = [];
        ConcurrentDictionary<Guid, IReadOnlyList<LegendFrame>> savedPanelsForMisses = new();
        decimal spentUsd = 0m;
        object budgetLock = new();
        bool stoppedByBudget = false;
        int completed = 0;

        Stopwatch wallWatch = Stopwatch.StartNew();
        using SemaphoreSlim semaphore = new(Math.Max(1, config.Concurrency));

        List<Task> tasks = clips.Select(async clip =>
        {
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                lock (budgetLock)
                {
                    if (config.MaxCostUsd > 0 && spentUsd >= config.MaxCostUsd)
                    {
                        stoppedByBudget = true;
                        return;
                    }
                }

                (ClipEvalOutcome outcome, IReadOnlyList<LegendFrame>? panels) = await EvaluateClipAsync(
                    clip, recognizer, mediaCache, config, model, cancellationToken);
                outcomes.Add(outcome);
                if (exposeMisses && !outcome.Correct && panels is { Count: > 0 })
                {
                    savedPanelsForMisses[clip.ClipId] = panels;
                }

                if (outcome.CostUsd is { } cost)
                {
                    lock (budgetLock)
                    {
                        spentUsd += cost;
                    }
                }

                int done = Interlocked.Increment(ref completed);
                if (!config.JsonOutput && (done % 10 == 0 || done == clips.Count))
                {
                    Console.Error.WriteLine(
                        $"[{done}/{clips.Count}] {(outcome.Correct ? "ok" : "miss")} {clip.ClipId:D} " +
                        $"({outcome.TotalMs}ms; prep {outcome.PrepareMs}ms, stage {outcome.StageMs?.ToString() ?? "-"}ms, api {outcome.ApiMs?.ToString() ?? "-"}ms)");
                }
            }
            finally
            {
                semaphore.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks);
        wallWatch.Stop();

        List<ClipEvalOutcome> orderedOutcomes = outcomes.OrderBy(o => o.ClipId).ToList();
        EvalSummaryReport report = BuildReport(
            runId,
            startedAt,
            TryGitSha(),
            config,
            model,
            effort,
            recognizer.PromptVersion,
            clips.Count,
            stoppedByBudget,
            (int)Math.Round(wallWatch.Elapsed.TotalSeconds),
            orderedOutcomes,
            exposeMisses);

        await WriteArtifactsAsync(report, orderedOutcomes, savedPanelsForMisses, runDir, config.CacheDir, exposeMisses,
            cancellationToken);
        return report;
    }

    private static async Task<(ClipEvalOutcome Outcome, IReadOnlyList<LegendFrame>? Panels)> EvaluateClipAsync(
        DatasetClip clip,
        ILegendRecognizer recognizer,
        MediaCache mediaCache,
        EvalRunConfig config,
        string model,
        CancellationToken cancellationToken)
    {
        Stopwatch totalWatch = Stopwatch.StartNew();
        Stopwatch prepWatch = Stopwatch.StartNew();
        IReadOnlyList<LegendFrame>? panels = null;

        try
        {
            LegendClipInput input = await PrepareInputAsync(clip, recognizer.InputKind, mediaCache, config, cancellationToken);
            panels = input.HudPanels ?? input.Screenshots.Select(s => s.Panel).ToList();
            prepWatch.Stop();

            (LegendRecognition recognition, int callMs) = await RecognizeWithRateLimitRetryAsync(
                recognizer, input, cancellationToken);
            totalWatch.Stop();
            // Rate-limit backoff is a property of the eval account's quota, not of the recognizer, so latency
            // counts only preparation plus the attempt that succeeded.
            int totalMs = (int)prepWatch.ElapsedMilliseconds + callMs;

            string? predicted = recognition.Result.Player.Legend;
            double confidence = recognition.Result.Player.LegendConfidence;
            bool correct = string.Equals(predicted, clip.PlayerLegend, StringComparison.Ordinal);
            bool confidentMistake = !correct && predicted is not null && confidence >= ConfidentAt;
            decimal? cost = recognition.CostUsd ?? EstimateCost(
                model,
                recognition.InputTokens,
                recognition.OutputTokens,
                config.InputPricePerMtok,
                config.OutputPricePerMtok);

            return (new ClipEvalOutcome(
                clip.ClipId,
                clip.Title,
                clip.PlayerLegend,
                "succeeded",
                recognition.Result.HudDetected,
                predicted,
                confidence,
                correct,
                confidentMistake,
                recognition.InputTokens,
                recognition.CachedInputTokens,
                recognition.OutputTokens,
                cost,
                (int)prepWatch.ElapsedMilliseconds,
                recognition.StageDurationMs,
                recognition.ApiDurationMs ?? callMs,
                totalMs,
                null,
                recognition.RawResponse), panels);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            prepWatch.Stop();
            totalWatch.Stop();
            return (new ClipEvalOutcome(
                clip.ClipId,
                clip.Title,
                clip.PlayerLegend,
                "failed",
                null,
                null,
                null,
                false,
                false,
                null,
                null,
                null,
                null,
                (int)prepWatch.ElapsedMilliseconds,
                null,
                null,
                (int)totalWatch.ElapsedMilliseconds,
                ex.Message,
                ex.Data["RawResponse"] as string), panels);
        }
    }

    /// <summary>
    /// Retries a call the provider rejected with 429 (per-minute token quota), waiting as long as the error asks.
    /// Returns the recognition and how long the successful attempt took.
    /// </summary>
    private static async Task<(LegendRecognition Recognition, int CallMs)> RecognizeWithRateLimitRetryAsync(
        ILegendRecognizer recognizer,
        LegendClipInput input,
        CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            Stopwatch callWatch = Stopwatch.StartNew();
            try
            {
                LegendRecognition recognition = await recognizer.RecognizeAsync(input, cancellationToken);
                return (recognition, (int)callWatch.ElapsedMilliseconds);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests
                                                  && attempt < MaxRateLimitAttempts)
            {
                Match match = RetryInPattern().Match(ex.Message);
                int seconds = match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 30;
                await Task.Delay(TimeSpan.FromSeconds(seconds + Random.Shared.Next(1, 6)), cancellationToken);
            }
        }
    }

    private const int MaxRateLimitAttempts = 6;

    [GeneratedRegex(@"retry in (\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex RetryInPattern();

    private static async Task<LegendClipInput> PrepareInputAsync(
        DatasetClip clip,
        LegendInputKind inputKind,
        MediaCache mediaCache,
        EvalRunConfig config,
        CancellationToken cancellationToken)
    {
        Uri? videoUri = null;
        LegendFrame? inlineVideo = null;

        if (inputKind is LegendInputKind.Video or LegendInputKind.VideoAndPanels)
        {
            if (string.IsNullOrWhiteSpace(clip.VideoUrl))
            {
                throw new InvalidOperationException($"Clip {clip.ClipId} has no playable video URL");
            }

            if (string.Equals(config.VideoMode, ProxyVideoMode, StringComparison.OrdinalIgnoreCase))
            {
                inlineVideo = await mediaCache.GetProxyVideoAsync(clip, config.VideoFps, cancellationToken);
            }
            else
            {
                videoUri = new Uri(clip.VideoUrl);
            }
        }

        if (inputKind == LegendInputKind.Video)
        {
            return new LegendClipInput([], VideoUri: videoUri, InlineVideo: inlineVideo);
        }

        List<LegendFrame> frames = await mediaCache.GetFramesAsync(clip, cancellationToken);
        if (frames.Count == 0)
        {
            throw new InvalidOperationException($"Clip {clip.ClipId} has no downloadable thumbnails");
        }

        if (inputKind == LegendInputKind.VideoAndPanels)
        {
            LegendFrame[] panels = await Task.WhenAll(
                frames.Select(frame => LegendHudCropper.CropOwnerPanelAsync(frame, cancellationToken)));
            return new LegendClipInput([], VideoUri: videoUri, HudPanels: panels, InlineVideo: inlineVideo);
        }

        LegendScreenshot[] screenshots = await Task.WhenAll(
            frames.Select(frame => LegendHudCropper.PrepareAsync(frame, cancellationToken)));
        return new LegendClipInput(screenshots);
    }

    internal static EvalSummaryReport BuildReport(
        string runId,
        DateTimeOffset startedAt,
        string gitSha,
        EvalRunConfig config,
        string model,
        string? effort,
        string promptVersion,
        int plannedClips,
        bool stoppedByBudget,
        int wallSeconds,
        List<ClipEvalOutcome> outcomes,
        bool exposeMisses)
    {
        int scored = outcomes.Count;
        int succeeded = outcomes.Count(o => o.Status == "succeeded");
        int failed = outcomes.Count(o => o.Status == "failed");
        int correct = outcomes.Count(o => o.Correct);
        int confidentMistakes = outcomes.Count(o => o.ConfidentMistake);
        double accuracy = scored > 0 ? (double)correct / scored : 0;
        (double wilsonLow, double wilsonHigh) = WilsonInterval(correct, scored);

        long inputTokens = outcomes.Sum(o => o.InputTokens ?? 0);
        long cachedInputTokens = outcomes.Sum(o => o.CachedInputTokens ?? 0);
        long outputTokens = outcomes.Sum(o => o.OutputTokens ?? 0);

        List<ClipEvalOutcome> succeededList = outcomes.Where(o => o.Status == "succeeded").ToList();
        decimal? totalCost = succeededList.Count > 0 && succeededList.All(o => o.CostUsd.HasValue)
            ? succeededList.Sum(o => o.CostUsd!.Value)
            : null;
        decimal? costPerThousand = totalCost.HasValue && succeeded > 0
            ? totalCost.Value / succeeded * 1000m
            : null;

        int? p50Total = Percentile(succeededList.Select(o => o.TotalMs), 0.50);
        int? p95Total = Percentile(succeededList.Select(o => o.TotalMs), 0.95);
        int? p50Prep = Percentile(succeededList.Select(o => o.PrepareMs), 0.50);
        int? p50Stage = Percentile(succeededList.Where(o => o.StageMs.HasValue).Select(o => o.StageMs!.Value), 0.50);
        int? p50Api = Percentile(succeededList.Where(o => o.ApiMs.HasValue).Select(o => o.ApiMs!.Value), 0.50);

        List<ClipEvalOutcome>? misses = exposeMisses
            ? outcomes.Where(o => !o.Correct).OrderByDescending(o => o.Status == "failed").ThenByDescending(o => o.Confidence ?? 0).ToList()
            : null;
        List<ConfusionPair>? pairs = exposeMisses
            ? outcomes
                .Where(o => o.Status == "succeeded" && !o.Correct)
                .GroupBy(o => (o.LabelLegend, o.PredictedLegend))
                .Select(g => new ConfusionPair(g.Key.LabelLegend, g.Key.PredictedLegend, g.Count()))
                .OrderByDescending(p => p.Count)
                .Take(10)
                .ToList()
            : null;

        return new EvalSummaryReport(
            runId,
            startedAt,
            gitSha,
            config.Provider.ToLowerInvariant(),
            model,
            effort,
            promptVersion,
            config.Split.ToLowerInvariant(),
            config.VideoMode.ToLowerInvariant(),
            config.VideoResolution,
            config.VideoFps,
            config.IncludeContextQuestions,
            plannedClips,
            scored,
            succeeded,
            failed,
            stoppedByBudget,
            correct,
            accuracy,
            wilsonLow,
            wilsonHigh,
            confidentMistakes,
            inputTokens,
            cachedInputTokens,
            outputTokens,
            totalCost,
            costPerThousand,
            p50Total,
            p95Total,
            p50Prep,
            p50Stage,
            p50Api,
            wallSeconds,
            config.Note,
            pairs,
            misses);
    }

    private static async Task WriteArtifactsAsync(
        EvalSummaryReport report,
        List<ClipEvalOutcome> outcomes,
        ConcurrentDictionary<Guid, IReadOnlyList<LegendFrame>> savedPanelsForMisses,
        string runDir,
        string cacheDir,
        bool exposeMisses,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(runDir);
        await File.WriteAllTextAsync(
            Path.Combine(runDir, "report.json"),
            JsonSerializer.Serialize(report, JsonOptions),
            cancellationToken);

        if (exposeMisses)
        {
            // Every clip's outcome (not just misses) so calibration and decision rules can be studied offline.
            await File.WriteAllLinesAsync(
                Path.Combine(runDir, "outcomes.jsonl"),
                outcomes.Select(o => JsonSerializer.Serialize(o, LineJsonOptions)),
                cancellationToken);

            string missesDir = Path.Combine(runDir, "misses");
            foreach (ClipEvalOutcome miss in outcomes.Where(o => !o.Correct))
            {
                string clipDir = Path.Combine(missesDir, miss.ClipId.ToString("D"));
                Directory.CreateDirectory(clipDir);
                await File.WriteAllTextAsync(
                    Path.Combine(clipDir, "meta.json"),
                    JsonSerializer.Serialize(miss, JsonOptions),
                    cancellationToken);

                if (savedPanelsForMisses.TryGetValue(miss.ClipId, out IReadOnlyList<LegendFrame>? panels))
                {
                    for (int i = 0; i < panels.Count; i++)
                    {
                        await File.WriteAllBytesAsync(
                            Path.Combine(clipDir, $"panel_{i}.jpg"),
                            panels[i].Data,
                            cancellationToken);
                    }
                }
            }
        }

        await AppendResultsLogAsync(report, cacheDir, cancellationToken);
    }

    private static async Task AppendResultsLogAsync(
        EvalSummaryReport report,
        string cacheDir,
        CancellationToken cancellationToken)
    {
        string logPath = Path.Combine(cacheDir, "results.tsv");
        Directory.CreateDirectory(cacheDir);
        if (!File.Exists(logPath))
        {
            const string header =
                "timestamp\trun_id\tgit_sha\tprovider\tmodel\tprompt_version\tsplit\tvideo_mode\tres\tfps\t" +
                "scored\tcorrect\taccuracy\twilson_lo\twilson_hi\tconfident_mistakes\tfailed\t" +
                "cost_usd\tcost_per_1k\tp50_ms\tp95_ms\tp50_stage_ms\tp50_api_ms\twall_s\tnote\n";
            await File.WriteAllTextAsync(logPath, header, Encoding.UTF8, cancellationToken);
        }

        string safeNote = report.Note.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
        string line = string.Join('\t',
            report.StartedAt.ToString("O", CultureInfo.InvariantCulture),
            report.RunId,
            report.GitSha,
            report.Provider,
            report.Model,
            report.PromptVersion,
            report.Split,
            report.VideoMode,
            report.VideoResolution,
            report.VideoFps.ToString("0.##", CultureInfo.InvariantCulture),
            report.Scored,
            report.Correct,
            report.Accuracy.ToString("0.0000", CultureInfo.InvariantCulture),
            report.WilsonLow.ToString("0.0000", CultureInfo.InvariantCulture),
            report.WilsonHigh.ToString("0.0000", CultureInfo.InvariantCulture),
            report.ConfidentMistakes,
            report.Failed,
            report.TotalCostUsd?.ToString("0.000000", CultureInfo.InvariantCulture) ?? "",
            report.CostPerThousandUsd?.ToString("0.0000", CultureInfo.InvariantCulture) ?? "",
            report.P50TotalMs?.ToString(CultureInfo.InvariantCulture) ?? "",
            report.P95TotalMs?.ToString(CultureInfo.InvariantCulture) ?? "",
            report.P50StageMs?.ToString(CultureInfo.InvariantCulture) ?? "",
            report.P50ApiMs?.ToString(CultureInfo.InvariantCulture) ?? "",
            report.WallSeconds,
            safeNote) + "\n";
        await File.AppendAllTextAsync(logPath, line, Encoding.UTF8, cancellationToken);
    }

    internal static (double Low, double High) WilsonInterval(int k, int n)
    {
        if (n == 0)
        {
            return (0, 1);
        }

        const double z = 1.96;
        double p = (double)k / n;
        double denom = 1 + z * z / n;
        double center = (p + z * z / (2 * n)) / denom;
        double half = z * Math.Sqrt(p * (1 - p) / n + z * z / (4.0 * n * n)) / denom;
        return (Math.Max(0, center - half), Math.Min(1, center + half));
    }

    internal static int? Percentile(IEnumerable<int> values, double percentile)
    {
        int[] sorted = values.OrderBy(v => v).ToArray();
        if (sorted.Length == 0)
        {
            return null;
        }

        double index = (sorted.Length - 1) * percentile;
        int lo = (int)Math.Floor(index);
        int hi = (int)Math.Ceiling(index);
        if (lo == hi)
        {
            return sorted[lo];
        }

        return (int)Math.Round(sorted[lo] + (sorted[hi] - sorted[lo]) * (index - lo));
    }

    internal static decimal? EstimateCost(
        string model,
        long? inputTokens,
        long? outputTokens,
        decimal? inputOverride,
        decimal? outputOverride)
    {
        decimal? inputPrice = inputOverride;
        decimal? outputPrice = outputOverride;
        if (DefaultPrices.TryGetValue(model, out (decimal InputPerMtok, decimal OutputPerMtok) defaults))
        {
            inputPrice ??= defaults.InputPerMtok;
            outputPrice ??= defaults.OutputPerMtok;
        }

        if (!inputPrice.HasValue || !outputPrice.HasValue || !inputTokens.HasValue)
        {
            return null;
        }

        return (inputTokens.Value * inputPrice.Value + (outputTokens ?? 0) * outputPrice.Value) / 1_000_000m;
    }

    private static LegendDetectionOptions BuildOptions(EvalRunConfig config)
    {
        LegendDetectionOptions options = new();
        SetProvider(options, LegendRecognizerFactory.Gemini,
            FirstEnv("GEMINI_API_KEY", "LegendDetection__Providers__gemini__ApiKey"),
            p =>
            {
                p.VideoResolution = config.VideoResolution;
                p.VideoFps = config.VideoFps;
                p.IncludeContextQuestions = config.IncludeContextQuestions;
                // Proxy mode hands the recognizer a cached proxy; direct mode sends the clip's URL as production
                // did before proxies, so the two can still be compared.
                p.VideoProxy = string.Equals(config.VideoMode, ProxyVideoMode, StringComparison.OrdinalIgnoreCase);
            });
        SetProvider(options, LegendRecognizerFactory.OpenAI,
            FirstEnv("OPENAI_API_KEY", "LegendDetection__Providers__openai__ApiKey"));
        SetProvider(options, LegendRecognizerFactory.Anthropic,
            FirstEnv("ANTHROPIC_API_KEY", "LegendDetection__Providers__anthropic__ApiKey"));
        SetProvider(options, LegendRecognizerFactory.OpenRouter,
            FirstEnv("OPENROUTER_API_KEY", "LegendDetection__Providers__openrouter__ApiKey"));
        return options;
    }

    private static void SetProvider(
        LegendDetectionOptions options,
        string key,
        string? apiKey,
        Action<LegendDetectionProviderOptions>? configure = null)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return;
        }

        LegendDetectionProviderOptions providerOptions = new() { ApiKey = apiKey.Trim() };
        configure?.Invoke(providerOptions);
        options.Providers[key] = providerOptions;
    }

    private static string? FirstEnv(params string[] names)
    {
        foreach (string name in names)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    private static string ExpectedApiKeyHint(string provider)
    {
        return provider.ToLowerInvariant() switch
        {
            LegendRecognizerFactory.GeminiDecisionsVideo or LegendRecognizerFactory.GeminiDecisionsHybrid =>
                "GEMINI_API_KEY (or LegendDetection__Providers__gemini__ApiKey)",
            LegendRecognizerFactory.OpenAI or LegendRecognizerFactory.OpenAIDecisions =>
                "OPENAI_API_KEY (or LegendDetection__Providers__openai__ApiKey)",
            LegendRecognizerFactory.Anthropic =>
                "ANTHROPIC_API_KEY (or LegendDetection__Providers__anthropic__ApiKey)",
            LegendRecognizerFactory.OpenRouterDecisions =>
                "OPENROUTER_API_KEY (or LegendDetection__Providers__openrouter__ApiKey)",
            _ => "the provider's API key environment variable"
        };
    }

    private static void ValidateVideoMode(string mode)
    {
        if (!string.Equals(mode, DirectVideoMode, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(mode, ProxyVideoMode, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Unknown --video-mode '{mode}'; expected '{DirectVideoMode}' or '{ProxyVideoMode}'");
        }
    }

    private static string TryGitSha()
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo("git", "rev-parse --short HEAD")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            });
            if (process is null)
            {
                return "unknown";
            }

            string output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit(2000);
            return process.ExitCode == 0 && output.Length > 0 ? output : "unknown";
        }
        catch
        {
            return "unknown";
        }
    }

    private sealed class StaticOptionsMonitor(LegendDetectionOptions value) : IOptionsMonitor<LegendDetectionOptions>
    {
        public LegendDetectionOptions CurrentValue => value;
        public LegendDetectionOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<LegendDetectionOptions, string?> listener) => null;
    }

    private sealed class StaticHttpClientFactory : IHttpClientFactory, IDisposable
    {
        private readonly ConcurrentDictionary<string, HttpClient> clients = new();

        public HttpClient CreateClient(string name)
        {
            return clients.GetOrAdd(name, _ => new HttpClient { Timeout = TimeSpan.FromMinutes(5) });
        }

        public void Dispose()
        {
            foreach (HttpClient client in clients.Values)
            {
                client.Dispose();
            }
        }
    }
}

using System.Globalization;
using System.Text.Json;
using Reelshelf.ApexLegends.LegendDetection;
using Reelshelf.LegendEvalCli;

try
{
    return await RunCliAsync(args);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}

static async Task<int> RunCliAsync(string[] args)
{
    if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
    {
        PrintUsage();
        return 0;
    }

    string command = args[0].ToLowerInvariant();
    string[] rest = args[1..];
    return command switch
    {
        "sync" => await HandleSyncAsync(rest),
        "run" => await HandleRunAsync(rest),
        "remote" => await HandleRemoteAsync(rest),
        _ => throw new ArgumentException($"Unknown command '{args[0]}'. Run with --help for usage.")
    };
}

static async Task<int> HandleSyncAsync(string[] args)
{
    Dictionary<string, string?> flags = ParseFlags(args);
    string cacheDir = flags.GetValueOrDefault("cache") ?? ".eval-cache";

    EvalDataset dataset;
    if (flags.TryGetValue("from-file", out string? filePath) && !string.IsNullOrWhiteSpace(filePath))
    {
        dataset = await DatasetStore.ImportFromFileAsync(filePath, cacheDir, CancellationToken.None);
    }
    else
    {
        string baseUrl = RequireFlag(flags, "base-url", "REELSHELF_BASE_URL");
        string token = RequireFlag(flags, "token", "REELSHELF_EVAL_TOKEN");
        dataset = await DatasetStore.SyncFromRemoteAsync(new Uri(baseUrl), token, cacheDir, CancellationToken.None);
    }

    int dev = dataset.Clips.Count(c => c.Split == DatasetStore.DevSplit);
    int holdout = dataset.Clips.Count(c => c.Split == DatasetStore.HoldoutSplit);
    int quick = dataset.Clips.Count(c => c.InQuick);
    int distinctLegends = dataset.Clips.Select(c => c.PlayerLegend ?? "(unidentifiable)").Distinct().Count();
    Console.WriteLine($"Synced {dataset.Clips.Count} labelled clips to {DatasetStore.DatasetPath(cacheDir)}");
    Console.WriteLine($"Splits: quick={quick} (from dev), dev={dev}, holdout={holdout}, distinct classes={distinctLegends}");
    return 0;
}

static async Task<int> HandleRunAsync(string[] args)
{
    Dictionary<string, string?> flags = ParseFlags(args);
    EvalRunConfig config = new(
        CacheDir: flags.GetValueOrDefault("cache") ?? ".eval-cache",
        Provider: flags.GetValueOrDefault("provider") ?? LegendRecognizerFactory.GeminiDecisionsHybrid,
        Model: flags.GetValueOrDefault("model"),
        ReasoningEffort: flags.GetValueOrDefault("effort"),
        Split: flags.GetValueOrDefault("split") ?? DatasetStore.QuickSplit,
        Limit: ParseOptionalInt(flags, "limit"),
        Concurrency: ParseOptionalInt(flags, "concurrency") ?? 6,
        MaxCostUsd: ParseOptionalDecimal(flags, "max-cost-usd") ?? 1.00m,
        VideoMode: flags.GetValueOrDefault("video-mode") ?? EvalRunner.ProxyVideoMode,
        VideoResolution: flags.GetValueOrDefault("video-resolution") ?? GeminiDecisionsLegendRecognizer.DefaultVideoResolution,
        VideoFps: ParseOptionalDouble(flags, "video-fps") ?? GeminiDecisionsLegendRecognizer.DefaultVideoFps,
        IncludeContextQuestions: !flags.ContainsKey("no-context-questions"),
        InputPricePerMtok: ParseOptionalDecimal(flags, "input-price"),
        OutputPricePerMtok: ParseOptionalDecimal(flags, "output-price"),
        AllowHoldoutMisses: flags.ContainsKey("allow-holdout-misses"),
        JsonOutput: flags.ContainsKey("json"),
        Note: flags.GetValueOrDefault("note") ?? "",
        ClipIdPrefixes: flags.GetValueOrDefault("clips")?.Split(',', StringSplitOptions.RemoveEmptyEntries));

    EvalSummaryReport report = await EvalRunner.RunAsync(config, CancellationToken.None);
    if (config.JsonOutput)
    {
        Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            WriteIndented = true
        }));
        return 0;
    }

    PrintReport(report, config.CacheDir);
    return 0;
}

static async Task<int> HandleRemoteAsync(string[] args)
{
    if (args.Length == 0)
    {
        throw new ArgumentException("remote requires a subcommand: list, providers, start, or misses");
    }

    string sub = args[0].ToLowerInvariant();
    Dictionary<string, string?> flags = ParseFlags(args[1..]);
    string baseUrl = RequireFlag(flags, "base-url", "REELSHELF_BASE_URL");
    string token = RequireFlag(flags, "token", "REELSHELF_EVAL_TOKEN");
    using RemoteEvalClient client = new(new Uri(baseUrl), token);

    string raw = sub switch
    {
        "list" => await client.ListEvalsJsonAsync(CancellationToken.None),
        "providers" => await client.ListProvidersJsonAsync(CancellationToken.None),
        "start" => await client.StartEvalJsonAsync(
            flags.GetValueOrDefault("provider"),
            flags.GetValueOrDefault("model"),
            flags.GetValueOrDefault("effort"),
            CancellationToken.None),
        "misses" => await client.GetMissesJsonAsync(
            Guid.Parse(RequireFlag(flags, "eval-id")),
            CancellationToken.None),
        _ => throw new ArgumentException($"Unknown remote subcommand '{sub}'; expected list, providers, start, or misses")
    };

    using JsonDocument doc = JsonDocument.Parse(raw);
    Console.WriteLine(JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true }));
    return 0;
}

static void PrintReport(EvalSummaryReport report, string cacheDir)
{
    double half = (report.WilsonHigh - report.WilsonLow) / 2 * 100;
    Console.WriteLine();
    Console.WriteLine($"Run:       {report.RunId} (git {report.GitSha}, prompt {report.PromptVersion})");
    Console.WriteLine($"Model:     {report.Provider} / {report.Model} (split={report.Split}, video={report.VideoMode}, res={report.VideoResolution}, fps={report.VideoFps:0.##})");
    Console.WriteLine($"Accuracy:  {report.Accuracy * 100:0.0}% ±{half:0.0}% ({report.Correct}/{report.Scored}; failed={report.Failed}, confident_mistakes={report.ConfidentMistakes})");
    if (report.StoppedByBudget)
    {
        Console.WriteLine($"Budget:    STOPPED EARLY after {report.Scored}/{report.PlannedClips} clips due to --max-cost-usd cap");
    }

    string costText = report.TotalCostUsd.HasValue
        ? $"${report.TotalCostUsd:0.0000} (${report.CostPerThousandUsd:0.00}/1k clips)"
        : "unpriced";
    Console.WriteLine($"Tokens:    in={report.InputTokens:N0} (cached={report.CachedInputTokens:N0}), out={report.OutputTokens:N0} | Cost: {costText}");
    Console.WriteLine($"Latency:   p50={FormatMs(report.P50TotalMs)} / p95={FormatMs(report.P95TotalMs)} " +
                      $"(p50 prep={FormatMs(report.P50PrepareMs)}, stage={FormatMs(report.P50StageMs)}, api={FormatMs(report.P50ApiMs)}) | Wall: {report.WallSeconds}s");

    if (report.ConfusionPairs is { Count: > 0 })
    {
        Console.WriteLine("Top mix-ups:");
        foreach (ConfusionPair pair in report.ConfusionPairs)
        {
            Console.WriteLine($"  {pair.Label ?? "(unidentifiable)"} -> {pair.Predicted ?? "(unidentifiable)"} x{pair.Count}");
        }
    }

    string runDir = Path.Combine(cacheDir, "runs", report.RunId);
    Console.WriteLine($"Artifacts: {runDir}");
    if (report.Misses is null)
    {
        Console.WriteLine("Misses:    withheld for holdout split (pass --allow-holdout-misses only for human review)");
    }
    else
    {
        Console.WriteLine($"Misses:    {report.Misses.Count} saved under {Path.Combine(runDir, "misses")}");
    }

    Console.WriteLine($"Log:       {Path.Combine(cacheDir, "results.tsv")}");
}

static string FormatMs(int? ms) => ms is null ? "-" : $"{ms / 1000.0:0.0}s";

static Dictionary<string, string?> ParseFlags(string[] args)
{
    Dictionary<string, string?> result = new(StringComparer.OrdinalIgnoreCase);
    for (int i = 0; i < args.Length; i++)
    {
        string arg = args[i];
        if (!arg.StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Unexpected argument '{arg}'");
        }

        string key = arg[2..];
        int eq = key.IndexOf('=');
        if (eq >= 0)
        {
            result[key[..eq]] = key[(eq + 1)..];
        }
        else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
        {
            result[key] = args[++i];
        }
        else
        {
            result[key] = null;
        }
    }

    return result;
}

static string RequireFlag(Dictionary<string, string?> flags, string name, string? envFallback = null)
{
    if (flags.TryGetValue(name, out string? value) && !string.IsNullOrWhiteSpace(value))
    {
        return value;
    }

    if (envFallback is not null && Environment.GetEnvironmentVariable(envFallback) is { Length: > 0 } envValue)
    {
        return envValue;
    }

    string hint = envFallback is null ? $"--{name}" : $"--{name} (or {envFallback})";
    throw new ArgumentException($"Missing required option {hint}");
}

static int? ParseOptionalInt(Dictionary<string, string?> flags, string name)
{
    if (!flags.TryGetValue(name, out string? raw) || string.IsNullOrWhiteSpace(raw))
    {
        return null;
    }

    return int.Parse(raw, CultureInfo.InvariantCulture);
}

static double? ParseOptionalDouble(Dictionary<string, string?> flags, string name)
{
    if (!flags.TryGetValue(name, out string? raw) || string.IsNullOrWhiteSpace(raw))
    {
        return null;
    }

    return double.Parse(raw, CultureInfo.InvariantCulture);
}

static decimal? ParseOptionalDecimal(Dictionary<string, string?> flags, string name)
{
    if (!flags.TryGetValue(name, out string? raw) || string.IsNullOrWhiteSpace(raw))
    {
        return null;
    }

    return decimal.Parse(raw, CultureInfo.InvariantCulture);
}

static void PrintUsage()
{
    Console.WriteLine("""
        Reelshelf.LegendEval — offline legend detection eval harness and scoped remote client

        Commands:
          sync     Snapshot labelled clips from prod/dev or a local JSON file into .eval-cache/dataset.json
                   --base-url <url> --token <token>   (or REELSHELF_BASE_URL / REELSHELF_EVAL_TOKEN)
                   --from-file <path.json>            (accepts eval-dataset or /api/legend-detection/clips JSON)
                   --cache <dir>                      (default: .eval-cache)

          run      Evaluate the local ILegendRecognizer code directly against a cached split
                   --provider <name>                  (default: gemini-decisions-hybrid)
                   --model <name>                     (optional; defaults to provider default)
                   --effort <level>                   (optional reasoning effort for chat models)
                   --split <quick|dev|holdout|all>    (default: quick; holdout withholds per-clip misses)
                   --limit <n>                        (optional cap for smoke tests)
                   --clips <id-prefix,...>            (optional: only these clips within the split, to re-check misses)
                   --concurrency <n>                  (default: 6)
                   --max-cost-usd <usd>               (default: 1.00 spend guardrail)
                   --video-mode <direct|proxy>        (default: proxy, as production sends; direct sends the clip URL)
                   --video-resolution <low|medium|high> (default: medium)
                   --video-fps <fps>                  (default: 0.5)
                   --no-context-questions             (disable experimental extra context questions)
                   --note <text>                      (recorded in .eval-cache/results.tsv)
                   --json                             (emit JSON summary to stdout)

          remote   Interact with live prod/dev evals using the scoped LegendDetection:EvalApiToken
                   remote list --base-url <url> --token <token>
                   remote providers --base-url <url> --token <token>
                   remote start --base-url <url> --token <token> --provider <name> [--model <m>] [--effort <e>]
                   remote misses --base-url <url> --token <token> --eval-id <uuid>
        """);
}

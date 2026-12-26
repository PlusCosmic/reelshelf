using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Reelshelf.ApexLegends.LegendDetection;
using Reelshelf.Exceptions;
using Reelshelf.Test.Core;
using Xunit;

namespace Reelshelf.Test.ApexLegends;

public class LegendDetectionServiceTests
{
    private static readonly MethodInfo ResolveMethod =
        typeof(LegendDetectionService).GetMethod("Resolve", BindingFlags.Instance | BindingFlags.NonPublic)!;

    [Fact]
    public async Task Validation_RejectsInvalidLabelsBulkCapsDedupAndPrices()
    {
        LegendDetectionService service = CreateService(new LegendDetectionOptions());
        Guid clipId = Guid.NewGuid();
        Guid adminId = Guid.NewGuid();

        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.SetLabelAsync(clipId, "Wraith", ["Octane", "Lifeline", "Ash"], adminId));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.SetLabelAsync(clipId, "NotALegend", [], adminId));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.SetLabelAsync(clipId, "Wraith", ["NotALegend"], adminId));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.SetLabelAsync(clipId, "Wraith", [], adminId, apexMap: "not_a_map"));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.SetLabelAsync(clipId, "Wraith", [], adminId, apexMode: "not_a_mode"));

        Assert.Equal(0, await service.SetPlayerLabelsAsync([], adminId));
        Assert.Equal(0, await service.ClearLabelsAsync([]));
        Assert.Equal(0, await service.SetMapLabelsAsync([], adminId));
        Assert.Equal(0, await service.ClearMapLabelsAsync([]));
        Assert.Equal(0, await service.SetModeLabelsAsync([], adminId));
        Assert.Equal(0, await service.ClearModeLabelsAsync([]));

        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.SetMapLabelsAsync([new ApexContextLabel(clipId, "bad_map")], adminId));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.SetModeLabelsAsync([new ApexContextLabel(clipId, "bad_mode")], adminId));

        List<LegendPlayerLabel> tooManyLabels = Enumerable.Range(0, LegendDetectionService.MaxLabelsPerRequest + 1)
            .Select(_ => new LegendPlayerLabel(Guid.NewGuid(), "Wraith"))
            .ToList();
        await Assert.ThrowsAsync<BadRequestException>(() => service.SetPlayerLabelsAsync(tooManyLabels, adminId));

        List<Guid> tooManyClears = Enumerable.Range(0, LegendDetectionService.MaxLabelsPerRequest + 1)
            .Select(_ => Guid.NewGuid())
            .ToList();
        await Assert.ThrowsAsync<BadRequestException>(() => service.ClearLabelsAsync(tooManyClears));

        // Duplicate clip ids collapse with last-label-wins before canonicalization.
        BadRequestException dedupEx = await Assert.ThrowsAsync<BadRequestException>(() =>
            service.SetPlayerLabelsAsync(
            [
                new LegendPlayerLabel(clipId, "FirstFakeLegend"),
                new LegendPlayerLabel(clipId, "SecondFakeLegend")
            ], adminId));
        Assert.Contains("SecondFakeLegend", dedupEx.Message);
        Assert.DoesNotContain("FirstFakeLegend", dedupEx.Message);

        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.SetPriceAsync(new LegendModelPrice("", "gpt-6-luna", 1m, null, null, 2m)));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.SetPriceAsync(new LegendModelPrice("openai", "  ", 1m, null, null, 2m)));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.SetPriceAsync(new LegendModelPrice("openai", "gpt-6-luna", -0.01m, null, null, 2m)));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.SetPriceAsync(new LegendModelPrice("openai", "gpt-6-luna", 1m, -1m, null, 2m)));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.SetPriceAsync(new LegendModelPrice("openai", "gpt-6-luna", 1m, null, -1m, 2m)));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.SetPriceAsync(new LegendModelPrice("openai", "gpt-6-luna", 1m, null, null, -1m)));
    }

    [Fact]
    public async Task Resolve_AppliesProviderModelAndEffortFallbackRules()
    {
        LegendDetectionOptions options = new()
        {
            Provider = "openai",
            Model = "gpt-6-luna",
            ReasoningEffort = "Medium",
            Providers =
            {
                ["openai"] = new LegendDetectionProviderOptions { ApiKey = "oai" },
                ["openrouter"] = new LegendDetectionProviderOptions { ApiKey = "or" },
                ["gemini"] = new LegendDetectionProviderOptions { ApiKey = "gem" },
                ["anthropic"] = new LegendDetectionProviderOptions { ApiKey = "ant" }
            }
        };
        LegendDetectionService service = CreateService(options);

        // Default provider uses configured model and normalized configured effort.
        Assert.Equal(("openai", "gpt-6-luna", "medium"), InvokeResolve(service, null, null, null));
        // Explicit provider with its own default model uses that default and ignores configured effort when unsupported.
        Assert.Equal(("openai-decisions", DecisionsLegendRecognizer.DefaultModel, (string?)null),
            InvokeResolve(service, "OpenAI-Decisions", null, null));
        Assert.Equal(("openrouter-decisions", OpenRouterDecisionsLegendRecognizer.DefaultModel, (string?)null),
            InvokeResolve(service, "openrouter-decisions", null, null));
        Assert.Equal(("gemini-decisions-video", GeminiDecisionsLegendRecognizer.DefaultModel, (string?)null),
            InvokeResolve(service, "gemini-decisions-video", null, null));
        Assert.Equal(("gemini-decisions-hybrid", GeminiDecisionsLegendRecognizer.DefaultModel, (string?)null),
            InvokeResolve(service, "Gemini-Decisions-Hybrid", null, null));
        // Explicit provider without its own default model falls back to configured model and effort.
        Assert.Equal(("anthropic", "gpt-6-luna", "medium"), InvokeResolve(service, "Anthropic", null, null));
        // Explicit model and effort override configuration.
        Assert.Equal(("anthropic", "claude-sonnet-5-5", "high"),
            InvokeResolve(service, "anthropic", " claude-sonnet-5-5 ", " HIGH "));

        // Unconfigured provider, effort on a non-effort provider, and unknown effort all throw BadRequestException.
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.QueueManualRunAsync(Guid.NewGuid(), "unknown-provider", "m", null));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.QueueManualRunAsync(Guid.NewGuid(), "openai-decisions", null, "low"));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.QueueManualRunAsync(Guid.NewGuid(), "gemini-decisions-video", null, "low"));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.QueueManualRunAsync(Guid.NewGuid(), "openai", "gpt-6-luna", "extreme"));

        // Blank model with no default for the provider is rejected.
        LegendDetectionService noModel = CreateService(new LegendDetectionOptions
        {
            Provider = "openai",
            Model = "",
            Providers = { ["openai"] = new LegendDetectionProviderOptions { ApiKey = "oai" } }
        });
        await Assert.ThrowsAsync<BadRequestException>(() =>
            noModel.QueueManualRunAsync(Guid.NewGuid(), null, null, null));
    }

    private static (string Provider, string Model, string? ReasoningEffort) InvokeResolve(
        LegendDetectionService service,
        string? provider,
        string? model,
        string? reasoningEffort)
    {
        return ((string, string, string?))ResolveMethod.Invoke(service, [provider, model, reasoningEffort])!;
    }

    private static LegendDetectionService CreateService(LegendDetectionOptions options)
    {
        FixedOptions monitor = new(options);
        LegendRecognizerFactory factory = new(monitor, new LegendDetectionResources(), new UnusedHttpClients());
        return new LegendDetectionService(
            null!,
            null!,
            null!,
            factory,
            new UnusedHttpClients(),
            monitor,
            ClipMediaUrlsTests.Create(),
            NullLogger<LegendDetectionService>.Instance);
    }

    private sealed class FixedOptions(LegendDetectionOptions value) : IOptionsMonitor<LegendDetectionOptions>
    {
        public LegendDetectionOptions CurrentValue => value;
        public LegendDetectionOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<LegendDetectionOptions, string?> listener) => null;
    }

    private sealed class UnusedHttpClients : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}

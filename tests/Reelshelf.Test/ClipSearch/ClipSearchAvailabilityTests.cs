using System.ClientModel;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Reelshelf.Auth;
using Reelshelf.Billing;
using Reelshelf.ClipSearch;
using Reelshelf.ClipSummary;
using Reelshelf.Exceptions;
using Reelshelf.Games;
using Reelshelf.Test.Billing;
using Xunit;

namespace Reelshelf.Test.ClipSearch;

/// <summary>Who can search by description: plans with transcripts, where a model and an embedding key are set.</summary>
public class ClipSearchAvailabilityTests
{
    private static readonly ClipSearchRequest Request = new("funny clips", null, null);
    private static readonly MethodInfo ParseMethod =
        typeof(ClipSearchService).GetMethod("ParseAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo EmbedMethod =
        typeof(ClipSearchService).GetMethod("EmbedAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

    [Fact]
    public async Task AvailabilityAndAccess_CheckPlanBeforeConfiguration()
    {
        // Free and Plus are refused on plan even when the feature is also unconfigured.
        foreach (AccountTier? tier in new AccountTier?[] { null, AccountTier.Free, AccountTier.Plus })
        {
            foreach (bool configured in new[] { true, false })
            {
                ClipSearchService service = Service(parserConfigured: configured, embeddingConfigured: configured);
                AuthenticatedUser user = User(tier);

                Assert.Equal(new ClipSearchAvailability(false, ClipSearchAvailability.PlanReason),
                    await service.GetAvailabilityAsync(user));
                await Assert.ThrowsAsync<ForbiddenException>(() =>
                    service.SearchAsync(user, Request, CancellationToken.None));
            }
        }

        foreach ((bool parser, bool embedding) in new[] { (false, true), (true, false) })
        {
            ClipSearchService service = Service(parser, embedding);
            AuthenticatedUser pro = User(AccountTier.Pro);

            Assert.Equal(new ClipSearchAvailability(false, ClipSearchAvailability.NotConfiguredReason),
                await service.GetAvailabilityAsync(pro));
            await Assert.ThrowsAsync<ServiceUnavailableException>(() =>
                service.SearchAsync(pro, Request, CancellationToken.None));
        }

        ClipSearchService ready = Service(parserConfigured: true, embeddingConfigured: true);
        Assert.Equal(new ClipSearchAvailability(true, null), await ready.GetAvailabilityAsync(User(AccountTier.Pro)));
        Assert.Equal(new ClipSearchAvailability(true, null), await ready.GetAvailabilityAsync(User(AccountTier.Unlimited)));
    }

    [Fact]
    public async Task SearchValidation_RejectsTooLongOrEmptyWithoutFilters_AndAllowsEmptyWithFilters()
    {
        ClipSearchService service = Service(
            parserConfigured: true,
            embeddingConfigured: true,
            categories: new GameCategoryStatements(new NpgsqlConnection()));
        AuthenticatedUser user = User(AccountTier.Pro);

        await Assert.ThrowsAsync<BadRequestException>(() => service.SearchAsync(user,
            new ClipSearchRequest(new string('a', ClipSearchService.MaxQueryLength + 1), null, null),
            CancellationToken.None));
        await Assert.ThrowsAsync<BadRequestException>(() => service.SearchAsync(user,
            new ClipSearchRequest("   ", null, null), CancellationToken.None));

        // An empty query with non-null Filters passes validation and moves on to loading the library.
        ClipSearchFilters filters = new(null, null, null, ["funny"], null, null);
        Exception ex = await Record.ExceptionAsync(() => service.SearchAsync(user,
            new ClipSearchRequest("   ", filters, null), CancellationToken.None));
        Assert.NotNull(ex);
        Assert.IsNotType<BadRequestException>(ex);
    }

    [Fact]
    public async Task FactoryAndService_FallBackToSummaryKey_AndWrapProviderErrors()
    {
        ClipQueryParserResources resources = new();

        ClipQueryParserFactory unconfigured = new(
            new FixedOptions<ClipSearchOptions>(new ClipSearchOptions { Model = "gpt-5-mini" }),
            new FixedOptions<ClipSummaryOptions>(new ClipSummaryOptions()),
            resources);
        Assert.False(unconfigured.IsConfigured);
        Assert.Throws<InvalidOperationException>(() => unconfigured.Create());

        // Falls back to ClipSummary's OpenAI key when ClipSearch has none of its own.
        ClipQueryParserFactory sharedKey = new(
            new FixedOptions<ClipSearchOptions>(new ClipSearchOptions { Model = "gpt-5-mini" }),
            new FixedOptions<ClipSummaryOptions>(new ClipSummaryOptions
            {
                Providers = { ["openai"] = new ClipSummaryProviderOptions { ApiKey = "summary-key" } }
            }),
            resources);
        Assert.True(sharedKey.IsConfigured);
        Assert.IsType<ChatClientClipQueryParser>(sharedKey.Create());

        // Own key works even without ClipSummary's key.
        ClipQueryParserFactory ownKey = new(
            new FixedOptions<ClipSearchOptions>(new ClipSearchOptions
            {
                Model = "gpt-5-mini",
                Providers = { ["openai"] = new ClipSearchProviderOptions { ApiKey = "search-key" } }
            }),
            new FixedOptions<ClipSummaryOptions>(new ClipSummaryOptions()),
            resources);
        Assert.True(ownKey.IsConfigured);
        Assert.IsType<ChatClientClipQueryParser>(ownKey.Create());

        ClipQueryInput input = new("funny", new DateOnly(2026, 11, 11), []);

        // Provider failures in ParseAsync wrap into ServiceUnavailableException; caller cancellation propagates.
        foreach (Exception failure in new Exception[]
                 {
                     new JsonException("bad json"),
                     new HttpRequestException("network"),
                     new ClientResultException("rate limited"),
                     new OperationCanceledException("timeout")
                 })
        {
            ClipSearchService failing = Service(parserFactory: new ThrowingParsers(failure));
            await Assert.ThrowsAsync<ServiceUnavailableException>(() =>
                (Task<ClipQueryFilters>)ParseMethod.Invoke(failing, [input, CancellationToken.None])!);
        }

        using CancellationTokenSource parseCts = new();
        parseCts.Cancel();
        ClipSearchService canceledParser = Service(parserFactory: new ThrowingParsers(new OperationCanceledException(parseCts.Token)));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            (Task<ClipQueryFilters>)ParseMethod.Invoke(canceledParser, [input, parseCts.Token])!);

        // Same wrapping and cancellation semantics for EmbedAsync.
        foreach (Exception failure in new Exception[]
                 {
                     new HttpRequestException("network"),
                     new ClientResultException("rate limited"),
                     new InvalidOperationException("bad dimensions"),
                     new OperationCanceledException("timeout")
                 })
        {
            ClipSearchService failing = Service(summarizerFactory: new ThrowingSummarizers(failure));
            await Assert.ThrowsAsync<ServiceUnavailableException>(() =>
                (Task<ClipSearchStatements.SearchPhrase>)EmbedMethod.Invoke(failing, ["clutch", CancellationToken.None])!);
        }

        using CancellationTokenSource embedCts = new();
        embedCts.Cancel();
        ClipSearchService canceledEmbedder = Service(summarizerFactory: new ThrowingSummarizers(new OperationCanceledException(embedCts.Token)));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            (Task<ClipSearchStatements.SearchPhrase>)EmbedMethod.Invoke(canceledEmbedder, ["clutch", embedCts.Token])!);
    }

    private static AuthenticatedUser User(AccountTier? grantedTier) =>
        new(Guid.NewGuid(), "player", null, null, null, false, UserRole.Editor, grantedTier, []);

    // Everything after the checks is left null: a search refused before it reaches the database touches none of it.
    private static ClipSearchService Service(
        bool parserConfigured = true,
        bool embeddingConfigured = true,
        IClipQueryParserFactory? parserFactory = null,
        IClipSummarizerFactory? summarizerFactory = null,
        GameCategoryStatements? categories = null) =>
        new(parserFactory ?? new FakeParsers(parserConfigured),
            summarizerFactory ?? new FakeSummarizers(embeddingConfigured),
            new FixedOptions<ClipSearchOptions>(new ClipSearchOptions()),
            new FixedOptions<ClipSummaryOptions>(new ClipSummaryOptions()),
            new AccountTierService(new FakeStore(), null!),
            categories!, null!, null!, null!,
            TimeProvider.System,
            NullLogger<ClipSearchService>.Instance);

    private sealed class FakeParsers(bool configured) : IClipQueryParserFactory
    {
        public bool IsConfigured => configured;
        public IClipQueryParser Create() => throw new NotSupportedException();
    }

    private sealed class ThrowingParsers(Exception exception) : IClipQueryParserFactory
    {
        public bool IsConfigured => true;
        public IClipQueryParser Create() => new ThrowingParser(exception);

        private sealed class ThrowingParser(Exception exception) : IClipQueryParser
        {
            public Task<ClipQueryFilters> ParseAsync(ClipQueryInput input, CancellationToken cancellationToken) =>
                Task.FromException<ClipQueryFilters>(exception);
        }
    }

    private sealed class FakeSummarizers(bool embeddingConfigured) : IClipSummarizerFactory
    {
        public bool IsConfigured(string provider) => embeddingConfigured;
        public bool IsEmbeddingConfigured => embeddingConfigured;
        public IClipSummarizer Create(string provider, string model, string? reasoningEffort) =>
            throw new NotSupportedException();
        public IClipEmbedder CreateEmbedder(string model) => throw new NotSupportedException();
    }

    private sealed class ThrowingSummarizers(Exception exception) : IClipSummarizerFactory
    {
        public bool IsConfigured(string provider) => true;
        public bool IsEmbeddingConfigured => true;
        public IClipSummarizer Create(string provider, string model, string? reasoningEffort) =>
            throw new NotSupportedException();
        public IClipEmbedder CreateEmbedder(string model) => new ThrowingEmbedder(exception);

        private sealed class ThrowingEmbedder(Exception exception) : IClipEmbedder
        {
            public Task<ClipEmbedding> EmbedAsync(string text, CancellationToken cancellationToken) =>
                Task.FromException<ClipEmbedding>(exception);
        }
    }

    private sealed class FixedOptions<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}

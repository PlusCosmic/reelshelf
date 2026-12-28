using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Reelshelf.FeatureFlags;
using Reelshelf.Games;
using Reelshelf.LandingShelf;
using Reelshelf.Test.FeatureFlags;
using Xunit;

namespace Reelshelf.Test.Games;

public class LandingShelfTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Cache_StartsEmpty_AndRefresh_KeepsIgdbsOrder_WithNullClothWhenUnreadable()
    {
        LandingShelfCache cache = new();
        Assert.Empty(cache.Current.Games);
        Assert.Null(cache.Current.UpdatedAt);

        FakeSource source = new([Game(1, "Counter-Strike 2"), Game(2, "Dota 2"), Game(3, "PUBG: Battlegrounds")]);
        bool refreshed = await Refresher(source, cache, new LandingShelfOptions { PopularityType = 1, GameCount = 12 })
            .RefreshAsync(CancellationToken.None);

        Assert.True(refreshed);
        Assert.Equal((1, 12), source.LastRequest);
        Assert.Equal(["Counter-Strike 2", "Dota 2", "PUBG: Battlegrounds"], cache.Current.Games.Select(g => g.Name));
        Assert.Equal(Now, cache.Current.UpdatedAt);
        Assert.All(cache.Current.Games, g => Assert.Null(g.ClothColor));
        Assert.Equal("https://images.igdb.com/igdb/image/upload/t_cover_big/co1.jpg", cache.Current.Games[0].CoverUrl);
        Assert.Equal("https://images.igdb.com/igdb/image/upload/t_1080p/ar1.jpg", cache.Current.Games[0].KeyArtUrl);
        Assert.Equal(["https://images.igdb.com/igdb/image/upload/t_screenshot_med/sc1.jpg"],
            cache.Current.Games[0].ScreenshotUrls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Endpoint_SaysWhetherTheRefreshedPageIsOn_AndLeavesTheCacheAlone(bool on)
    {
        LandingShelfCache cache = new();
        cache.Set(new LandingShelfResponse(
            [new LandingShelfGame(1, "Minecraft", "minecraft", "https://x", "#5a9148", null, [])], Now));
        FeatureFlagService flags = FeatureFlagServiceTests.Service(
            new FeatureFlagServiceTests.FakeEvaluator { Enabled = on ? [FeatureFlagKeys.LandingRefresh] : [] });
        DefaultHttpContext http = new();

        LandingShelfResponse answer =
            (await LandingShelfEndpoints.GetLandingShelf(cache, flags, http, CancellationToken.None)).Value!;

        Assert.Equal(on, answer.RefreshedPage);
        Assert.Same(cache.Current.Games, answer.Games);
        Assert.False(cache.Current.RefreshedPage);
        Assert.Equal("public, max-age=300", http.Response.Headers.CacheControl);
    }

    [Fact]
    public async Task Refresh_KeepsThePreviousShelf_WhenIgdbReturnsNothing()
    {
        LandingShelfCache cache = new();
        LandingShelfResponse previous = new([new LandingShelfGame(1, "Minecraft", "minecraft", "https://x", "#5a9148", null, [])], Now);
        cache.Set(previous);

        bool refreshed = await Refresher(new FakeSource([]), cache).RefreshAsync(CancellationToken.None);

        Assert.False(refreshed);
        Assert.Same(previous, cache.Current);
    }

    private static PopularGame Game(long id, string name) =>
        new(id, name, name.ToLowerInvariant().Replace(' ', '-'),
            $"https://images.igdb.com/igdb/image/upload/t_cover_big/co{id}.jpg",
            $"https://images.igdb.com/igdb/image/upload/t_1080p/ar{id}.jpg",
            [$"https://images.igdb.com/igdb/image/upload/t_screenshot_med/sc{id}.jpg"]);

    private static LandingShelfRefresher Refresher(
        IPopularGameSource source, LandingShelfCache cache, LandingShelfOptions? options = null) =>
        new(
            source,
            new GameCoverColors(new NotFoundClients(), NullLogger<GameCoverColors>.Instance),
            cache,
            Options.Create(options ?? new LandingShelfOptions()),
            new FixedTime(Now),
            NullLogger<LandingShelfRefresher>.Instance);

    private sealed class FakeSource(IReadOnlyList<PopularGame> games) : IPopularGameSource
    {
        public (int PopularityType, int Count)? LastRequest { get; private set; }

        public Task<IReadOnlyList<PopularGame>> GetPopularGamesAsync(int popularityType, int count)
        {
            LastRequest = (popularityType, count);
            return Task.FromResult(games);
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // Every cover request gets a 404, so no test fetches an image or runs ffmpeg.
    private sealed class NotFoundClients : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new NotFound());

        private sealed class NotFound : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}

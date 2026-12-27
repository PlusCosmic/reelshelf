using IGDB;
using IGDB.Models;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Caching.Memory;
using Newtonsoft.Json;
using Reelshelf.Exceptions;
using Reelshelf.LandingShelf;

namespace Reelshelf.Games;

/// <summary>
/// Wraps the shared IGDB credentials. Registered as a singleton so the client's access token is reused
/// across requests, repeated lookups are served from memory, and the number of in-flight upstream calls
/// is capped process-wide. IGDB enforces a small per-application rate limit, so without this one account
/// could exhaust it for everyone now that sign-up is open.
/// </summary>
public class IgdbService : IPopularGameSource
{
    private const int DefaultMaxConcurrentUpstreamCalls = 4;
    // IGDB allows 4 requests per second per application. Pace the aggregate across all users to that.
    private const int DefaultUpstreamRequestsPerSecond = 4;
    private const int UpstreamQueueLimit = 64;
    // The landing page lists three example clips from a game, each with a screenshot for its thumbnail.
    private const int PopularGameScreenshots = 3;
    private static readonly TimeSpan SearchCacheDuration = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan GameCacheDuration = TimeSpan.FromHours(6);

    private readonly IGDBClient _client;
    private readonly IMemoryCache _cache;
    private readonly ILogger<IgdbService> _logger;
    private readonly SemaphoreSlim _upstreamCalls;
    private readonly TokenBucketRateLimiter _upstreamPacer;

    public IgdbService(IConfiguration configuration, IMemoryCache cache, ILogger<IgdbService> logger)
    {
        // IGDB has no credentials of its own: it accepts an app token for any Twitch application, so this
        // reuses the Twitch sign-in application.
        var clientId = configuration["TwitchClientId"]
            ?? throw new InvalidOperationException("TwitchClientId not configured");
        var clientSecret = configuration["TwitchClientSecret"]
            ?? throw new InvalidOperationException("TwitchClientSecret not configured");

        _client = new IGDBClient(clientId, clientSecret);
        _cache = cache;
        _logger = logger;

        int maxConcurrent = configuration.GetValue<int?>("Igdb:MaxConcurrentUpstreamCalls") ?? DefaultMaxConcurrentUpstreamCalls;
        _upstreamCalls = new SemaphoreSlim(Math.Max(1, maxConcurrent), Math.Max(1, maxConcurrent));

        int perSecond = Math.Max(1, configuration.GetValue<int?>("Igdb:UpstreamRequestsPerSecond") ?? DefaultUpstreamRequestsPerSecond);
        _upstreamPacer = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = perSecond,
            TokensPerPeriod = perSecond,
            ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            QueueLimit = UpstreamQueueLimit,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            AutoReplenishment = true
        });
    }

    public async Task<List<GameSearchResult>> SearchGamesAsync(string query, int limit = 10)
    {
        string cacheKey = $"igdb:search:{limit}:{query.Trim().ToLowerInvariant()}";
        if (_cache.TryGetValue(cacheKey, out List<GameSearchResult>? cached) && cached is not null)
        {
            return cached;
        }

        var games = await QueryUpstreamAsync<Game>(
            IGDBClient.Endpoints.Games,
            $"search \"{EscapeQuery(query)}\"; fields name,slug,cover.url; limit {limit};"
        );

        List<GameSearchResult> results = games.Select(g => new GameSearchResult(
            g.Id ?? 0,
            g.Name ?? "",
            g.Slug ?? "",
            g.Cover?.Value?.Url != null
                ? ConvertToHighResCover(g.Cover.Value.Url)
                : null
        )).ToList();

        _cache.Set(cacheKey, results, SearchCacheDuration);
        return results;
    }

    /// <summary>The game's details, from memory for up to six hours unless <paramref name="refresh"/> asks IGDB again.</summary>
    public async Task<GameDetails?> GetGameByIdAsync(long igdbId, bool refresh = false)
    {
        string cacheKey = $"igdb:game:{igdbId}";
        if (!refresh && _cache.TryGetValue(cacheKey, out GameDetails? cached) && cached is not null)
        {
            return cached;
        }

        GameDetails? details = await FetchGameByIdAsync(igdbId);
        if (details is not null)
        {
            _cache.Set(cacheKey, details, GameCacheDuration);
        }

        return details;
    }

    /// <summary>
    /// The <paramref name="count"/> games ranked highest by one of IGDB's popularity primitives (a
    /// <c>popularity_types</c> id: 1 is IGDB page visits, 5 is Steam's 24-hour peak players), best first, leaving out
    /// games without a cover. Three upstream calls: the ranking, the games it names, then their art.
    /// </summary>
    public async Task<IReadOnlyList<PopularGame>> GetPopularGamesAsync(int popularityType, int count)
    {
        // Ask for more than needed, since some ranked games have no cover and are left out.
        var ranking = await QueryUpstreamAsync<IgdbPopularityPrimitive>(
            "popularity_primitives",
            $"fields game_id,value; where popularity_type = {popularityType}; sort value desc; limit {Math.Min(500, count * 2)};"
        );

        List<long> gameIds = ranking.Select(p => p.GameId).OfType<long>().Distinct().ToList();
        if (gameIds.Count == 0) return [];

        var games = await QueryUpstreamAsync<IgdbGameDetails>(
            IGDBClient.Endpoints.Games,
            $"""
            where id = ({string.Join(",", gameIds)}) & cover != null;
            fields name,slug,cover.image_id,cover.url;
            limit {gameIds.Count};
            """
        );

        Dictionary<long, IgdbGameDetails> byId = games
            .Where(g => g.Id is not null)
            .GroupBy(g => g.Id!.Value)
            .ToDictionary(g => g.Key, g => g.First());

        List<PopularGame> popular = [];
        foreach (long id in gameIds)
        {
            if (!byId.TryGetValue(id, out IgdbGameDetails? game)) continue;
            string? coverUrl = GetCoverUrl(game.Cover);
            if (coverUrl is null || string.IsNullOrWhiteSpace(game.Name)) continue;

            popular.Add(new PopularGame(id, game.Name, game.Slug ?? "", coverUrl, null, []));
            if (popular.Count == count) break;
        }

        return await WithArtAsync(popular);
    }

    /// <summary>
    /// Adds each game's key art and a few screenshots, in one upstream call. The art is an extra: if it can't be had the
    /// games are returned without it.
    /// </summary>
    private async Task<IReadOnlyList<PopularGame>> WithArtAsync(List<PopularGame> popular)
    {
        if (popular.Count == 0) return popular;

        Dictionary<long, IgdbGameArt> artById;
        try
        {
            artById = (await QueryUpstreamAsync<IgdbGameArt>(
                    IGDBClient.Endpoints.Games,
                    $"""
                    where id = ({string.Join(",", popular.Select(game => game.IgdbId))});
                    fields artworks.image_id,artworks.width,artworks.height,artworks.artwork_type.name,artworks.artwork_type.slug,
                        screenshots.image_id,screenshots.width,screenshots.height;
                    limit {popular.Count};
                    """
                ))
                .Where(art => art.Id is not null)
                .GroupBy(art => art.Id!.Value)
                .ToDictionary(group => group.Key, group => group.First());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Couldn't fetch art for the popular games; continuing without it");
            return popular;
        }

        return popular.Select(game =>
        {
            if (!artById.TryGetValue(game.IgdbId, out IgdbGameArt? art)) return game;
            List<IgdbImage> screenshots = art.Screenshots ?? [];
            List<IgdbArtwork> artworks = (art.Artworks ?? []).Select(artwork => artwork.ToArtwork()).ToList();
            return game with
            {
                KeyArtUrl = SelectArtworkAssets(artworks, screenshots).KeyArtUrl,
                ScreenshotUrls = screenshots
                    .Select(GetImageId)
                    .OfType<string>()
                    .Take(PopularGameScreenshots)
                    .Select(imageId => BuildIgdbImageUrl(imageId, "screenshot_med"))
                    .ToList()
            };
        }).ToList();
    }

    /// <summary>
    /// Every call to IGDB goes through here so the process-wide pacing and concurrency cap apply uniformly,
    /// regardless of how many accounts are calling or how many upstream requests one lookup fans out into.
    /// </summary>
    private async Task<T[]> QueryUpstreamAsync<T>(string endpoint, string query)
    {
        using RateLimitLease lease = await _upstreamPacer.AcquireAsync(1);
        if (!lease.IsAcquired)
        {
            // The wait queue is full: the shared budget is saturated, so fail fast instead of piling on.
            throw new ServiceUnavailableException("Game lookups are busy right now. Try again in a moment.");
        }

        await _upstreamCalls.WaitAsync();
        try
        {
            return await _client.QueryAsync<T>(endpoint, query);
        }
        finally
        {
            _upstreamCalls.Release();
        }
    }

    private async Task<GameDetails?> FetchGameByIdAsync(long igdbId)
    {
        var games = await QueryUpstreamAsync<IgdbGameDetails>(
            IGDBClient.Endpoints.Games,
            $"""
            where id = {igdbId};
            fields name,slug,cover.image_id,cover.url,genres.name,platforms.name,summary;
            """
        );

        var game = games.FirstOrDefault();
        if (game == null) return null;

        var gameId = game.Id ?? igdbId;
        var artworkAssets = SelectArtworkAssets(
            await GetArtworksForGameAsync(gameId),
            await GetScreenshotsForGameAsync(gameId));

        return new GameDetails(
            game.Id ?? 0,
            game.Name ?? "",
            game.Slug ?? "",
            GetCoverUrl(game.Cover),
            artworkAssets.KeyArtUrl,
            artworkAssets.GameLogoUrl,
            game.Genres?.Select(g => g.Name ?? "").ToList() ?? [],
            game.Platforms?.Select(p => p.Name ?? "").ToList() ?? [],
            game.Summary
        );
    }

    private async Task<List<IgdbArtwork>> GetArtworksForGameAsync(long igdbId)
    {
        var artworks = (await QueryUpstreamAsync<IgdbArtwork>(
            "artworks",
            $"""
            where game = {igdbId};
            fields image_id,url,width,height,alpha_channel,artwork_type;
            limit 50;
            """
        )).ToList();

        var artworkTypeIds = artworks
            .Select(a => a.ArtworkTypeId)
            .OfType<long>()
            .Distinct()
            .ToList();

        if (artworkTypeIds.Count == 0) return artworks;

        var artworkTypes = (await QueryUpstreamAsync<IgdbNamedEntity>(
            "artwork_types",
            $"""
            where id = ({string.Join(",", artworkTypeIds)});
            fields id,name,slug;
            limit {artworkTypeIds.Count};
            """
        )).ToDictionary(t => t.Id);

        foreach (var artwork in artworks)
        {
            if (artwork.ArtworkTypeId is { } typeId && artworkTypes.TryGetValue(typeId, out var artworkType))
            {
                artwork.ArtworkType = artworkType;
            }
        }

        return artworks;
    }

    private async Task<List<IgdbImage>> GetScreenshotsForGameAsync(long igdbId)
    {
        return (await QueryUpstreamAsync<IgdbImage>(
            "screenshots",
            $"""
            where game = {igdbId};
            fields image_id,url,width,height;
            limit 50;
            """
        )).ToList();
    }

    private static string? GetCoverUrl(IgdbImage? cover)
    {
        if (cover == null) return null;

        return !string.IsNullOrWhiteSpace(cover.ImageId)
            ? BuildIgdbImageUrl(cover.ImageId, "cover_big")
            : cover.Url != null
                ? ConvertToHighResCover(cover.Url)
                : null;
    }

    private static string ConvertToHighResCover(string url)
    {
        // IGDB returns thumbnail URLs, convert to high-res
        // //images.igdb.com/igdb/image/upload/t_thumb/co1wj6.jpg
        // -> https://images.igdb.com/igdb/image/upload/t_cover_big/co1wj6.jpg
        return "https:" + url.Replace("t_thumb", "t_cover_big");
    }

    private static (string? KeyArtUrl, string? GameLogoUrl) SelectArtworkAssets(
        List<IgdbArtwork> artworks,
        List<IgdbImage> screenshots)
    {
        var orderedArtwork = artworks
            .Where(a => GetImageId(a) != null)
            .OrderByDescending(ImageScore)
            .ToList();

        var gameLogo = orderedArtwork.FirstOrDefault(IsGameLogo);
        var keyArt = orderedArtwork.FirstOrDefault(IsKeyArtWithoutLogo)
            ?? orderedArtwork.FirstOrDefault(a => !IsGameLogo(a));
        var screenshot = screenshots
            .Where(s => GetImageId(s) != null)
            .OrderByDescending(ImageScore)
            .FirstOrDefault();

        return (
            keyArt != null
                ? BuildIgdbImageUrl(GetImageId(keyArt)!, "1080p")
                : screenshot != null
                    ? BuildIgdbImageUrl(GetImageId(screenshot)!, "1080p")
                    : null,
            gameLogo != null ? BuildIgdbImageUrl(GetImageId(gameLogo)!, "1080p", "png") : null
        );
    }

    private static int ImageScore(IgdbImage image)
    {
        var width = image.Width ?? 0;
        var height = image.Height ?? 0;
        var landscapeBonus = width > height ? 1_000_000 : 0;
        return landscapeBonus + width * height;
    }

    private static bool IsGameLogo(IgdbArtwork artwork) =>
        NormalizedArtworkTypeValues(artwork).Any(value => value.Contains("logo"));

    private static bool IsKeyArtWithoutLogo(IgdbArtwork artwork) =>
        MatchesArtworkType(artwork, "key art without logo") || MatchesArtworkType(artwork, "key-art-without-logo");

    private static bool MatchesArtworkType(IgdbArtwork artwork, string expected)
    {
        var normalizedExpected = NormalizeArtworkType(expected);
        return NormalizeArtworkType(artwork.ArtworkType?.Name) == normalizedExpected
            || NormalizeArtworkType(artwork.ArtworkType?.Slug) == normalizedExpected;
    }

    private static string NormalizeArtworkType(string? value) =>
        (value ?? "").Replace("-", " ").Replace("_", " ").Trim().ToLowerInvariant();

    private static IEnumerable<string> NormalizedArtworkTypeValues(IgdbArtwork artwork)
    {
        yield return NormalizeArtworkType(artwork.ArtworkType?.Name);
        yield return NormalizeArtworkType(artwork.ArtworkType?.Slug);
    }

    private static string? GetImageId(IgdbImage image) =>
        !string.IsNullOrWhiteSpace(image.ImageId)
            ? image.ImageId
            : image.Url?.Split('/').LastOrDefault()?.Split('.').FirstOrDefault();

    private static string BuildIgdbImageUrl(string imageId, string size, string extension = "jpg") =>
        $"https://images.igdb.com/igdb/image/upload/t_{size}/{imageId}.{extension}";

    private static string EscapeQuery(string query)
    {
        return query.Replace("\"", "\\\"");
    }

    private sealed class IgdbGameDetails
    {
        [JsonProperty("id")]
        public long? Id { get; init; }

        [JsonProperty("name")]
        public string? Name { get; init; }

        [JsonProperty("slug")]
        public string? Slug { get; init; }

        [JsonProperty("cover")]
        public IgdbImage? Cover { get; init; }

        [JsonProperty("genres")]
        public List<IgdbNamedEntity>? Genres { get; init; }

        [JsonProperty("platforms")]
        public List<IgdbNamedEntity>? Platforms { get; init; }

        [JsonProperty("summary")]
        public string? Summary { get; init; }
    }

    /// <summary>A game's art with each artwork's type written out, rather than as an id to look up.</summary>
    private sealed class IgdbGameArt
    {
        [JsonProperty("id")]
        public long? Id { get; init; }

        [JsonProperty("artworks")]
        public List<IgdbTypedArtwork>? Artworks { get; init; }

        [JsonProperty("screenshots")]
        public List<IgdbImage>? Screenshots { get; init; }
    }

    private sealed class IgdbTypedArtwork : IgdbImage
    {
        [JsonProperty("artwork_type")]
        public IgdbNamedEntity? ArtworkType { get; init; }

        public IgdbArtwork ToArtwork() =>
            new() { ImageId = ImageId, Url = Url, Width = Width, Height = Height, ArtworkType = ArtworkType };
    }

    private sealed class IgdbPopularityPrimitive
    {
        [JsonProperty("game_id")]
        public long? GameId { get; init; }

        [JsonProperty("value")]
        public double? Value { get; init; }
    }

    private sealed class IgdbArtwork : IgdbImage
    {
        [JsonProperty("artwork_type")]
        public long? ArtworkTypeId { get; init; }

        [JsonIgnore]
        public IgdbNamedEntity? ArtworkType { get; set; }
    }

    private class IgdbImage
    {
        [JsonProperty("image_id")]
        public string? ImageId { get; init; }

        [JsonProperty("url")]
        public string? Url { get; init; }

        [JsonProperty("width")]
        public int? Width { get; init; }

        [JsonProperty("height")]
        public int? Height { get; init; }
    }

    private sealed class IgdbNamedEntity
    {
        [JsonProperty("id")]
        public long Id { get; init; }

        [JsonProperty("name")]
        public string? Name { get; init; }

        [JsonProperty("slug")]
        public string? Slug { get; init; }
    }
}

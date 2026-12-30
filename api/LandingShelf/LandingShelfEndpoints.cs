using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Net.Http.Headers;
using Reelshelf.FeatureFlags;

namespace Reelshelf.LandingShelf;

public static class LandingShelfEndpoints
{
    public static void MapLandingShelfEndpoints(this IEndpointRouteBuilder app)
    {
        // The signed-out landing page reads it, so it is public; it only ever serves the cached list.
        app.MapGet("landing/shelf", GetLandingShelf)
            .WithName("GetLandingShelf")
            .AllowAnonymous();
    }

    public static async Task<Ok<LandingShelfResponse>> GetLandingShelf(
        LandingShelfCache cache,
        FeatureFlagService featureFlags,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        LandingShelfResponse shelf = cache.Current with
        {
            RefreshedPage = await featureFlags.IsEnabledForAnonymousAsync(
                FeatureFlagKeys.LandingRefresh, cancellationToken)
        };
        // An admin's flag preview changes the answer for their browser alone, so it is never kept. An empty shelf is
        // waiting on its first refresh, so let browsers ask again soon. A full one is kept for only half a minute, so
        // turning the refreshed page on or off reaches everyone quickly.
        httpContext.Response.Headers.Append(HeaderNames.Vary, HeaderNames.Cookie);
        httpContext.Response.Headers.CacheControl =
            FeatureFlagPreviewCookie.IsPresent(httpContext.Request) ? "private, no-store"
            : shelf.Games.Count > 0 ? "public, max-age=30"
            : "no-store";
        return TypedResults.Ok(shelf);
    }
}

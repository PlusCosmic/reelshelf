using Microsoft.AspNetCore.Http.HttpResults;

namespace Reelshelf.Playback;

public static class PlaybackEndpoints
{
    public static void MapPlaybackEndpoints(this IEndpointRouteBuilder app)
    {
        // Anonymous, so plays on share links are counted too; rate-limited per account, or per address without one.
        app.MapPost("playback/fallback", ReportFallback)
            .WithName("ReportPlaybackFallback")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.PlaybackFallback);
    }

    /// <summary>Counts one play that fell back to the stream service. Unknown values are refused (400).</summary>
    private static Results<NoContent, ValidationProblem> ReportFallback(
        PlaybackFallbackRequest request,
        PlaybackMetrics metrics)
    {
        Dictionary<string, string[]> problems = PlaybackFallbackValues.Problems(request);
        if (problems.Count > 0)
        {
            return TypedResults.ValidationProblem(problems);
        }

        metrics.RecordFallback(request);
        return TypedResults.NoContent();
    }
}

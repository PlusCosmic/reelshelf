using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Reelshelf;

/// <summary>
/// Named rate-limit policies for endpoints that spend a shared, finite budget (upstream API quota, storage
/// operations). Partitions are per signed-in user (falling back to the client address for anonymous calls)
/// so one account cannot exhaust the budget for everyone.
/// </summary>
public static class RateLimitPolicies
{
    /// <summary>Game search and add-from-IGDB, which call IGDB with the application's shared credentials.</summary>
    public const string Igdb = "igdb";

    /// <summary>Clip preparation, which reserves storage and starts an upload before any bytes arrive.</summary>
    public const string ClipPrepare = "clip-prepare";

    /// <summary>
    /// Discord Activity sign-in, which spends the Discord application's API budget (code exchange, user and
    /// instance lookups). Callers have no session yet, so they partition by address, and Activity traffic reaches the API through Discord's proxy, so the limit is set for many rooms sharing one address.
    /// </summary>
    public const string ActivityToken = "activity-token";

    /// <summary>
    /// The transcode workers' API. Workers share one credential and have no account, so they partition by address.
    /// It runs after authorization, so it bounds a worker stuck in a loop rather than guessing at the secret, which
    /// is at least 32 characters (<see cref="Video.Transcoding.WorkerOptions"/>).
    /// </summary>
    public const string Worker = "worker";

    /// <summary>Starting Stripe Checkout and opening the Customer Portal, each of which calls Stripe.</summary>
    public const string Billing = "billing";

    /// <summary>Reporting a shared clip, which anyone with the link can do without signing in.</summary>
    public const string ContentReport = "content-report";

    /// <summary>Starting a device sign-in (ADR-0010). Anonymous, so it partitions by address.</summary>
    public const string DeviceAuthorize = "device-authorize";

    /// <summary>A device polling for its token. Anonymous, so it partitions by address.</summary>
    public const string DeviceToken = "device-token";

    /// <summary>
    /// The iOS and Android apps redeeming a sign-in or link (code or native Apple). Sign-in is anonymous, so it
    /// partitions by address; linking partitions by account.
    /// </summary>
    public const string AppSignIn = "app-sign-in";

    /// <summary>Searching clips by description, each search a paid model call and an embedding.</summary>
    public const string ClipSearch = "clip-search";

    /// <summary>
    /// Reporting a play that fell back to the stream service. Anyone watching a share link can, so it partitions per
    /// account when signed in and per address otherwise; a player reports once per clip it falls back on.
    /// </summary>
    public const string PlaybackFallback = "playback-fallback";

    private const int DefaultIgdbRequestsPerMinute = 30;

    private const int DefaultPlaybackFallbacksPerMinute = 30;

    private const int DefaultDeviceAuthorizationsPerMinute = 10;

    private const int DefaultDeviceTokenPollsPerMinute = 30;

    private const int DefaultAppSignInsPerMinute = 10;

    // The uploader runs at most three uploads at once, so a legitimate client prepares clips no faster than
    // it finishes them; this bound only bites on scripted bursts of never-uploaded reservations.
    private const int DefaultClipPreparationsPerMinute = 60;

    private const int DefaultActivityTokensPerMinute = 120;

    private const int DefaultBillingSessionsPerMinute = 10;

    private const int DefaultContentReportsPerMinute = 5;

    public static void AddReelshelfRateLimiting(this WebApplicationBuilder builder)
    {
        int igdbPerMinute = builder.Configuration.GetValue<int?>("Igdb:RequestsPerUserPerMinute") ?? DefaultIgdbRequestsPerMinute;
        int preparationsPerMinute = builder.Configuration.GetValue<int?>("Uploads:PreparationsPerUserPerMinute") ?? DefaultClipPreparationsPerMinute;

        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
                }

                context.HttpContext.Response.ContentType = "application/problem+json";
                await context.HttpContext.Response.WriteAsJsonAsync(new
                {
                    title = "Too Many Requests",
                    status = StatusCodes.Status429TooManyRequests,
                    detail = "You are doing that too quickly. Wait a moment and try again."
                }, cancellationToken);
            };

            options.AddPerUserSlidingWindow(Igdb, igdbPerMinute);
            options.AddPerUserSlidingWindow(ClipPrepare, preparationsPerMinute);
            options.AddPerUserSlidingWindow(ActivityToken,
                builder.Configuration.GetValue<int?>("DiscordActivity:TokensPerMinute") ?? DefaultActivityTokensPerMinute);
            options.AddPerUserSlidingWindow(Worker,
                builder.Configuration.GetValue<int?>("Worker:RequestsPerMinute") ?? new Video.Transcoding.WorkerOptions().RequestsPerMinute);
            options.AddPerUserSlidingWindow(Billing,
                builder.Configuration.GetValue<int?>("Billing:SessionsPerMinute") ?? DefaultBillingSessionsPerMinute);
            options.AddPerUserSlidingWindow(ContentReport,
                builder.Configuration.GetValue<int?>("Moderation:ReportsPerMinute") ?? DefaultContentReportsPerMinute);
            options.AddPerUserSlidingWindow(ClipSearch,
                builder.Configuration.GetValue<int?>("ClipSearch:RequestsPerMinute") ?? new global::Reelshelf.ClipSearch.ClipSearchOptions().RequestsPerMinute);
            options.AddPerUserSlidingWindow(DeviceAuthorize,
                builder.Configuration.GetValue<int?>("Devices:AuthorizationsPerMinute") ?? DefaultDeviceAuthorizationsPerMinute);
            options.AddPerUserSlidingWindow(PlaybackFallback,
                builder.Configuration.GetValue<int?>("Playback:FallbacksPerMinute") ?? DefaultPlaybackFallbacksPerMinute);
            options.AddPerUserSlidingWindow(AppSignIn,
                builder.Configuration.GetValue<int?>("AppSessions:SignInsPerMinute") ?? DefaultAppSignInsPerMinute);
            options.AddPerUserSlidingWindow(DeviceToken,
                builder.Configuration.GetValue<int?>("Devices:TokenPollsPerMinute") ?? DefaultDeviceTokenPollsPerMinute);
        });
    }

    private static void AddPerUserSlidingWindow(this RateLimiterOptions options, string policyName, int permitsPerMinute)
    {
        options.AddPolicy(policyName, httpContext => RateLimitPartition.GetSlidingWindowLimiter(
            PartitionKey(httpContext),
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = Math.Max(1, permitsPerMinute),
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6,
                QueueLimit = 0
            }));
    }

    private static string PartitionKey(HttpContext httpContext)
    {
        string? userId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!string.IsNullOrEmpty(userId))
        {
            return $"user:{userId}";
        }

        return $"ip:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
    }
}

namespace Reelshelf.FeatureFlags;

/// <summary>
/// Every feature flag the code checks (ADR-0009), by its key in PostHog. A flag is temporary: once its feature is out
/// to everyone, its constant goes, so every check of it stops compiling and is removed with it. The frontend mirrors
/// this list in <c>shared/services/featureFlags.ts</c>.
/// </summary>
public static class FeatureFlagKeys
{
    // Add a flag as a constant here and in All.

    /// <summary>
    /// Buying a paid plan: Checkout, changing plan, and the prices and upgrades Settings, <c>/plan</c> and the uploader
    /// offer. Off leaves an account as it is: a subscriber keeps their plan and Manage billing, and Stripe's webhook
    /// still syncs it.
    /// </summary>
    public const string PaidPlans = "paid-plans";

    /// <summary>
    /// The desktop uploader (ADR-0010): device sign-in, <c>/device</c>, Settings → Devices and the links to the Store
    /// listing. Upload endpoints aren't flagged, so a token already issued keeps working while it is off.
    /// </summary>
    public const string DesktopUploader = "desktop-uploader";

    /// <summary>
    /// Searching the library by description (ADR-0005): the library's "Describe a clip" search and
    /// <c>/api/clips/search</c>. Only plans with transcripts can use it, whatever the flag says.
    /// </summary>
    public const string ClipSearch = "clip-search";

    /// <summary>
    /// The monitor app's operations endpoints (<c>/api/admin/ops/</c>): storage, transcoding and the AI queues, for
    /// Admins only, whatever the flag says.
    /// </summary>
    public const string OpsMonitor = "ops-monitor";

    /// <summary>
    /// Streaming transcode: web uploads send container header parts first and kick off an in-progress transcode via
    /// S3 <c>GetPart</c> before the remaining parts finish uploading.
    /// </summary>
    public const string StreamingTranscode = "streaming-transcode";

    /// <summary>
    /// Sign in with Apple on the web: gates linking Apple in Settings per account, and showing Apple on the anonymous
    /// sign-in page once rolled out globally (and all five Apple keys are configured).
    /// </summary>
    public const string AppleSignIn = "apple-sign-in";

    /// <summary>
    /// The iOS and Android apps: creating an app session for the account that signed in (browser PKCE or native Apple),
    /// and Settings → Devices beside <see cref="DesktopUploader"/>. While it's off for an account, the apps say they
    /// aren't available to it yet. Sessions already issued keep working.
    /// </summary>
    public const string MobileApp = "mobile-app";

    /// <summary>
    /// The refreshed library: the shelf in wood, and the clip list headed by night rather than by month. Only the
    /// frontend checks it.
    /// </summary>
    public const string LibraryRefresh = "library-refresh";

    /// <summary>
    /// The refreshed signed-out landing page, built around the wooden shelf. Visitors have no account, so only a global
    /// rollout or an admin's preview turns it on; <c>GET /api/landing/shelf</c> tells the page.
    /// </summary>
    public const string LandingRefresh = "landing-refresh";

    /// <summary>The flags <c>GET /api/me/features</c> answers about; a key PostHog has but this list lacks is ignored.</summary>
    public static readonly IReadOnlyList<string> All =
        [PaidPlans, DesktopUploader, ClipSearch, OpsMonitor, StreamingTranscode, AppleSignIn, MobileApp, LibraryRefresh,
            LandingRefresh];

    public static bool IsKnown(string key)
    {
        return All.Contains(key, StringComparer.Ordinal);
    }
}

using Microsoft.Extensions.Options;

namespace Reelshelf.Devices;

/// <summary>
/// Refuses an app older than its minimum: every <c>/api</c> request whose <c>X-Reelshelf-Client</c> is
/// <c>uploader/&lt;version&gt;</c> below <see cref="UploaderOptions.MinimumVersion"/>, <c>ios/&lt;version&gt;</c> below
/// <see cref="IosAppOptions.MinimumVersion"/> or <c>android/&lt;version&gt;</c> below
/// <see cref="AndroidAppOptions.MinimumVersion"/> answers 426 with <c>{ error: "client_too_old", minimum_version }</c>,
/// which the app shows as an update prompt. Requests without the header, such as the website's, are never affected.
/// </summary>
public sealed class ClientVersionGate(
    RequestDelegate next,
    IOptionsMonitor<UploaderOptions> uploader,
    IOptionsMonitor<IosAppOptions> ios,
    IOptionsMonitor<AndroidAppOptions> android)
{
    public const string UploaderPrefix = "uploader/";
    public const string IosPrefix = "ios/";
    public const string AndroidPrefix = "android/";
    public const string TooOldError = "client_too_old";

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            string header = context.Request.Headers[DeviceTokenAuthentication.ClientHeader].ToString();
            if (MinimumFor(header) is { } gate && IsTooOld(header, gate.Prefix, gate.Minimum))
            {
                context.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
                await context.Response.WriteAsJsonAsync(
                    new ClientTooOldResponse(TooOldError, gate.Minimum.ToString()),
                    context.RequestAborted);
                return;
            }
        }

        await next(context);
    }

    /// <summary>The prefix and minimum version for the app the header names, or null when none is gated.</summary>
    private (string Prefix, Version Minimum)? MinimumFor(string header)
    {
        string trimmed = header.Trim();
        (string Prefix, string MinimumVersion)? gate =
            trimmed.StartsWith(UploaderPrefix, StringComparison.OrdinalIgnoreCase)
                ? (UploaderPrefix, uploader.CurrentValue.MinimumVersion)
                : trimmed.StartsWith(IosPrefix, StringComparison.OrdinalIgnoreCase)
                    ? (IosPrefix, ios.CurrentValue.MinimumVersion)
                    : trimmed.StartsWith(AndroidPrefix, StringComparison.OrdinalIgnoreCase)
                        ? (AndroidPrefix, android.CurrentValue.MinimumVersion)
                        : null;
        return gate is { } found && Version.TryParse(found.MinimumVersion, out Version? minimum)
            ? (found.Prefix, minimum)
            : null;
    }

    /// <summary>Whether the header names an uploader older than <paramref name="minimum"/>.</summary>
    public static bool IsTooOld(string? header, Version minimum) => IsTooOld(header, UploaderPrefix, minimum);

    /// <summary>
    /// Whether the header names the app with <paramref name="prefix"/> at a version older than
    /// <paramref name="minimum"/>. A version that can't be read counts as the oldest there is.
    /// </summary>
    public static bool IsTooOld(string? header, string prefix, Version minimum)
    {
        if (string.IsNullOrWhiteSpace(header) ||
            !header.Trim().StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string version = header.Trim()[prefix.Length..];
        // Drop build metadata or a pre-release suffix ("1.2.0-beta", "1.2.0+abc", "1.2.0 (45)").
        int suffix = version.IndexOfAny(['-', '+', ' ']);
        if (suffix >= 0)
        {
            version = version[..suffix];
        }

        Version parsed = Version.TryParse(version, out Version? read) ? read : new Version(0, 0);
        return Normalize(parsed) < Normalize(minimum);
    }

    // Version treats an unset build or revision as lower than 0, so "1.2" < "1.2.0"; compare them as equal.
    private static Version Normalize(Version version) => new(
        version.Major,
        version.Minor,
        Math.Max(version.Build, 0),
        Math.Max(version.Revision, 0));

    public sealed record ClientTooOldResponse(string Error, string MinimumVersion);
}

using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Reelshelf.AppSessions;
using Reelshelf.Devices;

namespace Reelshelf.Auth;

/// <summary>
/// The authorization policies. The default one (a bare <c>RequireAuthorization()</c>) accepts the site cookie or an
/// app session (<see cref="AppSessionAuthentication"/>), so the iOS and Android apps reach every user endpoint. An
/// endpoint's policies combine, and their schemes add up: a named policy beside a bare <c>RequireAuthorization()</c>
/// also accepts app sessions, so endpoints that must refuse them carry their named policy alone, and the policies that
/// refuse them check the principal as well.
/// </summary>
public static class AuthorizationPolicies
{
    /// <summary>
    /// The site cookie, an app session, or a device token (ADR-0010) for either desktop app. Only the endpoints the
    /// desktop uploader and the monitor app need carry it: listing books, the plan, preparing a clip, deleting one
    /// still awaiting its upload, the multipart upload endpoints, <c>GET /api/me</c> and <c>/api/me/features</c>.
    /// Every other endpoint refuses a device token with 401.
    /// </summary>
    public const string CookieOrDevice = "CookieOrDevice";

    /// <summary>
    /// The site cookie, or a device token signed in for the monitor app (<see cref="DeviceClients.Monitor"/>): the admin
    /// accounts, reports and ops endpoints, whose permissions keep them to Admins. Any other device token (an uploader's)
    /// authenticates but fails the policy, so it gets 403. An app session never reaches these: its scheme isn't asked,
    /// and a principal carrying an app session is refused all the same.
    /// </summary>
    public const string CookieOrMonitorDevice = "CookieOrMonitorDevice";

    /// <summary>
    /// The site cookie alone, for what only the website does: billing, approving a device sign-in, linking a sign-in
    /// through the browser, the admin pages outside <c>/admin/</c>, and setting a flag preview's cookie. An app session or device token gets 401, and a
    /// principal carrying either is refused all the same.
    /// </summary>
    public const string CookieOnly = "CookieOnly";

    /// <summary>A device token alone, for the uploader signing itself out.</summary>
    public const string Device = "Device";

    /// <summary>An app session alone, for linking another sign-in from the iOS or Android app.</summary>
    public const string AppSession = "AppSession";

    public static void AddReelshelfPolicies(this AuthorizationBuilder authorization)
    {
        authorization
            .SetDefaultPolicy(new AuthorizationPolicyBuilder(
                    CookieAuthenticationDefaults.AuthenticationScheme,
                    AppSessionAuthentication.SchemeName)
                .RequireAuthenticatedUser()
                .Build())
            .AddPolicy(CookieOrDevice, policy => policy
                .AddAuthenticationSchemes(CookieAuthenticationDefaults.AuthenticationScheme,
                    AppSessionAuthentication.SchemeName,
                    DeviceTokenAuthentication.SchemeName)
                .RequireAuthenticatedUser())
            .AddPolicy(CookieOrMonitorDevice, policy => policy
                .AddAuthenticationSchemes(CookieAuthenticationDefaults.AuthenticationScheme,
                    DeviceTokenAuthentication.SchemeName)
                .RequireAuthenticatedUser()
                // A cookie principal carries no device claims; a device principal must be the monitor's; an app session
                // never passes, even if another policy on the endpoint let its scheme in.
                .RequireAssertion(context =>
                    !HasAppSession(context) &&
                    (!context.User.HasClaim(claim => claim.Type == DeviceTokenAuthentication.DeviceIdClaim) ||
                     context.User.HasClaim(DeviceTokenAuthentication.DeviceClientClaim, DeviceClients.Monitor))))
            .AddPolicy(CookieOnly, policy => policy
                .AddAuthenticationSchemes(CookieAuthenticationDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .RequireAssertion(context =>
                    !HasAppSession(context) &&
                    !context.User.HasClaim(claim => claim.Type == DeviceTokenAuthentication.DeviceIdClaim)))
            .AddPolicy(Device, policy => policy
                .AddAuthenticationSchemes(DeviceTokenAuthentication.SchemeName)
                .RequireAuthenticatedUser()
                .RequireClaim(DeviceTokenAuthentication.DeviceIdClaim))
            .AddPolicy(AppSession, policy => policy
                .AddAuthenticationSchemes(AppSessionAuthentication.SchemeName)
                .RequireAuthenticatedUser()
                .RequireClaim(AppSessionAuthentication.SessionIdClaim));
    }

    private static bool HasAppSession(AuthorizationHandlerContext context) =>
        context.User.HasClaim(claim => claim.Type == AppSessionAuthentication.SessionIdClaim);
}

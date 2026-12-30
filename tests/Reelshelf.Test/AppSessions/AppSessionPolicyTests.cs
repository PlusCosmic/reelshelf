using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Reelshelf.AppSessions;
using Reelshelf.Devices;
using Xunit;

namespace Reelshelf.Test.AppSessions;

/// <summary>
/// Where an app session (<c>rsa_…</c>) is accepted, read from every mapped endpoint's combined authorization: never on
/// the admin, billing, device-approval, browser-linking and admin-tool routes, and on the user routes the apps use.
/// The same is checked over HTTP with a real token in <see cref="AppSessionApiTests"/>.
/// </summary>
public class AppSessionPolicyTests
{
    /// <summary>Route prefixes an app session must never reach.</summary>
    public static readonly string[] RestrictedPrefixes =
    [
        "/api/admin/",
        "/api/billing/",
        "/api/devices/authorize/",
        "/api/legend-detection",
        "/api/clip-transcription",
        "/api/clip-summary"
    ];

    /// <summary>Anonymous routes under those prefixes, which authenticate some other way.</summary>
    public static readonly string[] AnonymousRestricted = ["/api/billing/webhook"];

    /// <summary>Admin routes for the website alone: this one sets a cookie, which the monitor app has no use for.</summary>
    private static readonly string[] CookieOnlyAdmin = ["/api/admin/flag-preview"];

    public static bool IsRestricted(string path) =>
        RestrictedPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) ||
        path.Equals("/auth/{provider}/link", StringComparison.OrdinalIgnoreCase);

    [Fact]
    public async Task EveryRestrictedEndpoint_RefusesAnAppSession_AndUserEndpointsAcceptOne()
    {
        await using WebApplication app = BuildOpenApiApp();
        IAuthorizationPolicyProvider policies = app.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        IAuthorizationService authorization = app.Services.GetRequiredService<IAuthorizationService>();

        List<RouteEndpoint> endpoints = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToList();

        List<string> checkedRoutes = [];
        List<string> reachable = [];
        foreach (RouteEndpoint endpoint in endpoints)
        {
            string path = Path(endpoint);
            if (!IsRestricted(path))
            {
                continue;
            }

            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            {
                Assert.Contains(path, AnonymousRestricted);
                continue;
            }

            checkedRoutes.Add(path);
            if (await AcceptsAppSession(endpoint, policies, authorization))
            {
                reachable.Add($"{endpoint.DisplayName} ({path})");
            }
        }

        Assert.Empty(reachable);
        // Every group is covered, so a renamed route can't drop out of the check unnoticed.
        foreach (string prefix in RestrictedPrefixes)
        {
            Assert.Contains(checkedRoutes, path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        Assert.Contains("/auth/{provider}/link", checkedRoutes);

        // The user endpoints the apps rely on take an app session, through the default policy or CookieOrDevice.
        string[] userRoutes =
        [
            "/api/me", "/api/me/plan", "/api/me/features", "/api/me/identities", "/api/me/devices", "/api/clips",
            "/api/games/categories", "/api/clips/videos/{clipId:guid}/upload/parts",
            "/api/clips/videos/{clipId:guid}/upload/complete", "/api/app/sessions/current"
        ];
        foreach (string route in userRoutes)
        {
            RouteEndpoint[] matching = endpoints.Where(endpoint => Path(endpoint).TrimEnd('/') == route).ToArray();
            Assert.True(matching.Length > 0, route);
            foreach (RouteEndpoint endpoint in matching)
            {
                Assert.True(await AcceptsAppSession(endpoint, policies, authorization), $"{endpoint.DisplayName}");
            }
        }

        // A device token still reaches only what it did; linking from the app takes an app session alone.
        RouteEndpoint link = Assert.Single(endpoints, endpoint => Path(endpoint).TrimEnd('/') == "/api/app/links");
        Assert.True(await AcceptsAppSession(link, policies, authorization));
        Assert.False(await Accepts(link, policies, authorization, DevicePrincipal(DeviceClients.Uploader),
            DeviceTokenAuthentication.SchemeName));
        Assert.False(await Accepts(link, policies, authorization, CookiePrincipal(),
            CookieAuthenticationDefaults.AuthenticationScheme));
    }

    [Fact]
    public async Task AdminRoutes_StillTakeTheCookieAndTheMonitorsToken_AndCookieOnlyRoutesTheCookie()
    {
        await using WebApplication app = BuildOpenApiApp();
        IAuthorizationPolicyProvider policies = app.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        IAuthorizationService authorization = app.Services.GetRequiredService<IAuthorizationService>();
        List<RouteEndpoint> endpoints = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToList();

        foreach (RouteEndpoint endpoint in endpoints.Where(endpoint => IsRestricted(Path(endpoint)) &&
                                                                       endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null))
        {
            string path = Path(endpoint);
            Assert.True(await Accepts(endpoint, policies, authorization, CookiePrincipal(),
                CookieAuthenticationDefaults.AuthenticationScheme), path);
            Assert.False(await Accepts(endpoint, policies, authorization, DevicePrincipal(DeviceClients.Uploader),
                DeviceTokenAuthentication.SchemeName), path);
            bool admin = path.StartsWith("/api/admin/", StringComparison.OrdinalIgnoreCase) &&
                         !CookieOnlyAdmin.Contains(path);
            Assert.True(admin == await Accepts(endpoint, policies, authorization, DevicePrincipal(DeviceClients.Monitor),
                DeviceTokenAuthentication.SchemeName), path);
        }
    }

    private static string Path(RouteEndpoint endpoint) => "/" + (endpoint.RoutePattern.RawText ?? "").TrimStart('/');

    private static Task<bool> AcceptsAppSession(RouteEndpoint endpoint, IAuthorizationPolicyProvider policies,
        IAuthorizationService authorization) =>
        Accepts(endpoint, policies, authorization, AppSessionPrincipal(), AppSessionAuthentication.SchemeName);

    /// <summary>
    /// Whether a principal from <paramref name="scheme"/> gets through the endpoint's combined policy: the scheme must
    /// be one the policy authenticates with (no schemes means the cookie alone), and the policy must pass.
    /// </summary>
    private static async Task<bool> Accepts(RouteEndpoint endpoint, IAuthorizationPolicyProvider policies,
        IAuthorizationService authorization, ClaimsPrincipal principal, string scheme)
    {
        AuthorizationPolicy? policy = await AuthorizationPolicy.CombineAsync(policies,
            endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(),
            endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>());
        if (policy is null)
        {
            return endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
        }

        IReadOnlyList<string> schemes = policy.AuthenticationSchemes.Count > 0
            ? policy.AuthenticationSchemes
            : [CookieAuthenticationDefaults.AuthenticationScheme];
        if (!schemes.Contains(scheme))
        {
            return false;
        }

        return (await authorization.AuthorizeAsync(principal, resource: null, policy)).Succeeded;
    }

    private static ClaimsPrincipal AppSessionPrincipal() => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim(AppSessionAuthentication.SessionIdClaim, Guid.NewGuid().ToString()),
        new Claim(AppSessionAuthentication.ClientClaim, AppClients.Ios)
    ], AppSessionAuthentication.SchemeName));

    private static ClaimsPrincipal DevicePrincipal(string client) => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim(DeviceTokenAuthentication.DeviceIdClaim, Guid.NewGuid().ToString()),
        new Claim(DeviceTokenAuthentication.DeviceClientClaim, client)
    ], DeviceTokenAuthentication.SchemeName));

    private static ClaimsPrincipal CookiePrincipal() => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())],
        CookieAuthenticationDefaults.AuthenticationScheme));

    private static WebApplication BuildOpenApiApp()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "OpenApi"
        });
        builder.AddReelshelfApi();
        WebApplication app = builder.Build();
        app.UseReelshelfApi();
        app.MapReelshelfApi();
        return app;
    }
}

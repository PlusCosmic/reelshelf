using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Reelshelf.Devices;

namespace Reelshelf.AppSessions;

/// <summary>
/// The "AppSession" authentication scheme: the iOS or Android app's <c>Authorization: Bearer rsa_…</c>, hashed and
/// looked up among sessions that aren't revoked and whose account isn't suspended or being deleted. Its principal has
/// the cookie's shape (the account id as <see cref="ClaimTypes.NameIdentifier"/>), plus the session's id as
/// <see cref="SessionIdClaim"/> and its app as <see cref="ClientClaim"/>, so roles, plans and rate limits apply
/// unchanged. The default authorization policy accepts it beside the cookie; the cookie-only, admin and device
/// policies never do. It never reads a token from a query string or a cookie.
/// </summary>
public sealed class AppSessionAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IOptionsMonitor<DeviceOptions> deviceOptions)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "AppSession";

    /// <summary>The id of the <c>app_session</c> row the request authenticated with.</summary>
    public const string SessionIdClaim = "app_session_id";

    /// <summary>The app the session is for (<see cref="AppClients"/>): <c>ios</c> or <c>android</c>.</summary>
    public const string ClientClaim = "app_client";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? header = Request.Headers.Authorization;
        if (header is null || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        string token = header["Bearer ".Length..].Trim();
        if (!AppSessionCodes.LooksLikeToken(token))
        {
            // A device token, worker secret or room token isn't this scheme's to refuse.
            return AuthenticateResult.NoResult();
        }

        AppSessionStatements statements = Context.RequestServices.GetRequiredService<AppSessionStatements>();
        AppSessionRow? row = await statements.Find(AppSessionCodes.Hash(token));
        if (row is null)
        {
            return AuthenticateResult.Fail("Unknown or revoked app session");
        }

        string? clientVersion =
            DeviceTokenAuthentication.ReadClientVersion(Request.Headers[DeviceTokenAuthentication.ClientHeader].ToString());
        if (row.LastUsedAt < DateTimeOffset.UtcNow - deviceOptions.CurrentValue.LastUsedPrecision)
        {
            await statements.MarkUsed(row.Id, clientVersion ?? row.ClientVersion);
        }

        ClaimsIdentity identity = new(
            [
                new Claim(ClaimTypes.NameIdentifier, row.UserId.ToString()),
                new Claim(SessionIdClaim, row.Id.ToString()),
                new Claim(ClientClaim, row.Client)
            ],
            SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        return Task.CompletedTask;
    }

    /// <summary>The app session a request authenticated as, or null for the cookie or a device token.</summary>
    public static Guid? SessionId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirst(SessionIdClaim)?.Value, out Guid id) ? id : null;
}

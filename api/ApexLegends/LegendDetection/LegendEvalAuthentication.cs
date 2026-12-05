using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Reelshelf.Auth;

namespace Reelshelf.ApexLegends.LegendDetection;

/// <summary>
/// Scoped bearer token authentication for legend-detection evaluation automation (local eval CLI or an iterating agent).
/// Uses <see cref="LegendDetectionOptions.EvalApiToken"/> (minimum 32 characters, constant-time SHA-256 comparison).
/// Its principal carries only <see cref="EvalClaim"/> and never <see cref="ClaimTypes.NameIdentifier"/>, so it can
/// never satisfy any cookie, device, or admin-user endpoint outside the explicitly allowlisted eval endpoints.
/// </summary>
public sealed class LegendEvalAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IOptionsMonitor<LegendDetectionOptions> legendOptions)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "LegendEval";
    public const string AdminOrEvalPolicy = "AdminOrLegendEval";
    public const string EvalClaim = "urn:reelshelf:legend_eval";

    /// <summary>A token shorter than this counts as unset so a placeholder never opens the eval API.</summary>
    public const int MinimumTokenLength = 32;

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? header = Request.Headers.Authorization;
        if (header is null || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        string configured = legendOptions.CurrentValue.EvalApiToken.Trim();
        if (configured.Length < MinimumTokenLength)
        {
            return Task.FromResult(AuthenticateResult.Fail("LegendDetection:EvalApiToken is not configured"));
        }

        string provided = header["Bearer ".Length..].Trim();
        if (!Matches(configured, provided))
        {
            return Task.FromResult(AuthenticateResult.Fail("Invalid legend eval token"));
        }

        ClaimsIdentity identity = new([new Claim(EvalClaim, "true")], SchemeName);
        return Task.FromResult(
            AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        return Task.CompletedTask;
    }

    public static bool Matches(string configured, string provided)
    {
        if (configured.Length < MinimumTokenLength || provided.Length == 0)
        {
            return false;
        }

        byte[] expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(configured));
        byte[] providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        return CryptographicOperations.FixedTimeEquals(expectedHash, providedHash);
    }

    public static bool IsEvalTokenPrincipal(ClaimsPrincipal user)
    {
        return user.HasClaim(EvalClaim, "true");
    }
}

/// <summary>
/// Allows either a request authenticated via <see cref="LegendEvalAuthentication"/> or an admin site-cookie user.
/// </summary>
public sealed class RequireAdminOrLegendEvalFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (LegendEvalAuthentication.IsEvalTokenPrincipal(context.HttpContext.User))
        {
            return await next(context);
        }

        if (!context.HttpContext.Items.TryGetValue(AuthenticatedUser.HttpContextKey, out object? item)
            || item is not AuthenticatedUser user)
        {
            return TypedResults.Unauthorized();
        }

        if (!user.HasPermission(Permissions.AdminUsers))
        {
            return TypedResults.Forbid();
        }

        return await next(context);
    }
}

public static class LegendEvalAuthenticationExtensions
{
    public static void AddLegendEvalAuthentication(this WebApplicationBuilder builder)
    {
        builder.Services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, LegendEvalAuthentication>(
                LegendEvalAuthentication.SchemeName, _ => { });

        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(LegendEvalAuthentication.AdminOrEvalPolicy, policy => policy
                .AddAuthenticationSchemes(
                    CookieAuthenticationDefaults.AuthenticationScheme,
                    LegendEvalAuthentication.SchemeName)
                .RequireAuthenticatedUser());
    }
}

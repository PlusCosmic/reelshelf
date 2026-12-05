using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Reelshelf.Auth;
using Reelshelf.Auth.Apple;
using Reelshelf.Devices;
using Reelshelf.Email;
using Reelshelf.Users;

namespace Reelshelf.AppSessions;

/// <summary>Redeems a browser sign-in's one-time code for an app session.</summary>
/// <param name="Code">The <c>code</c> from <c>/auth/app/callback</c>.</param>
/// <param name="CodeVerifier">The PKCE verifier whose S256 challenge started the sign-in.</param>
/// <param name="DeviceName">The phone's name, as Settings → Devices shows it.</param>
public sealed record AppSessionRequest(string Code, string CodeVerifier, string DeviceName);

/// <summary>Native Sign in with Apple from the iOS app.</summary>
/// <param name="IdentityToken">The ID token <c>ASAuthorizationAppleIDCredential</c> gave the app.</param>
/// <param name="AuthorizationCode">The authorisation code it gave alongside.</param>
/// <param name="Nonce">The random nonce whose lowercase hex SHA-256 the app passed to Apple's request.</param>
/// <param name="FullName">The name Apple shares on the first authorisation only, if any.</param>
/// <param name="DeviceName">The phone's name, as Settings → Devices shows it.</param>
public sealed record AppleAppSessionRequest(
    string IdentityToken,
    string AuthorizationCode,
    string Nonce,
    string? FullName,
    string DeviceName);

/// <summary>Redeems a browser sign-in's one-time code (started with <c>intent=link</c>) to link its identity.</summary>
public sealed record AppLinkRequest(string Code, string CodeVerifier);

/// <summary>Links Apple to the account from the iOS app with native Sign in with Apple.</summary>
public sealed record AppleAppLinkRequest(string IdentityToken, string AuthorizationCode, string Nonce, string? FullName);

/// <summary>
/// The iOS and Android apps' sign-in (issue #397): trading a browser sign-in's one-time code for an app session,
/// native Sign in with Apple, linking another sign-in from the app, and signing the app out. Minting a session is
/// behind the <c>mobile-app</c> flag for the account that signed in; signing out never is.
/// </summary>
public static class AppSessionEndpoints
{
    public static void MapAppSessionEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder sessions = app.MapGroup("app/sessions");
        sessions.MapPost("", CreateSession).WithName("CreateAppSession")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.AppSignIn)
            .Produces<AppAuthError>(StatusCodes.Status403Forbidden);
        sessions.MapPost("apple", CreateAppleSession).WithName("CreateAppleAppSession")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.AppSignIn)
            .Produces<AppAuthError>(StatusCodes.Status403Forbidden);
        sessions.MapDelete("current", SignOutCurrent).WithName("SignOutCurrentAppSession")
            .RequireAuthorization();

        RouteGroupBuilder links = app.MapGroup("app/links")
            .RequireAuthorization(AuthorizationPolicies.AppSession)
            .RequireRateLimiting(RateLimitPolicies.AppSignIn);
        links.MapPost("", LinkIdentity).WithName("LinkAppIdentity");
        links.MapPost("apple", LinkApple).WithName("LinkAppleFromApp");
    }

    /// <summary>
    /// Trades the one-time code from a browser sign-in (<c>/auth/{provider}/login?client=…&amp;code_challenge=…</c>)
    /// and its PKCE verifier for an app session. 400 for a code that is unknown, expired, used, meant for linking, or
    /// whose verifier doesn't match; 403 for a suspended account or one the app isn't available to yet.
    /// </summary>
    private static async Task<Results<Ok<AppSessionResponse>, BadRequest<AppAuthError>, JsonHttpResult<AppAuthError>>>
        CreateSession(AppSessionRequest request, AppSessionService service, HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        string? deviceName = AppSessionService.NormalizeDeviceName(request.DeviceName);
        if (deviceName is null)
        {
            return TypedResults.BadRequest(AppAuthError.InvalidRequest("Give the phone a name."));
        }

        RedeemedAppCode? redeemed = await service.Redeem(request.Code, request.CodeVerifier, AppAuthIntents.Login);
        if (redeemed?.UserId is not { } userId)
        {
            return TypedResults.BadRequest(AppAuthError.InvalidCode);
        }

        (AppSessionResponse? session, AppAuthError? error) =
            await Mint(service, userId, redeemed.Client, deviceName, context);
        return session is not null ? TypedResults.Ok(session) : Forbidden(error!);
    }

    /// <summary>
    /// Native Sign in with Apple from the iOS app: signs in to (or creates) the account the Apple id belongs to and
    /// answers an app session. 404 when Apple isn't configured, 400 when Apple doesn't confirm the sign-in.
    /// </summary>
    private static async Task<Results<Ok<AppSessionResponse>, BadRequest<AppAuthError>, JsonHttpResult<AppAuthError>,
            NotFound>>
        CreateAppleSession(
            AppleAppSessionRequest request,
            AppleAuthService apple,
            AppSessionService service,
            AccountLinkingService accountLinking,
            ILogger<AppSessionService> logger,
            HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!apple.IsEnabled)
        {
            return TypedResults.NotFound();
        }

        string? deviceName = AppSessionService.NormalizeDeviceName(request.DeviceName);
        if (deviceName is null)
        {
            return TypedResults.BadRequest(AppAuthError.InvalidRequest("Give the phone a name."));
        }

        if (MissingAppleFields(request.IdentityToken, request.AuthorizationCode, request.Nonce) is { } missing)
        {
            return TypedResults.BadRequest(missing);
        }

        ExternalIdentity identity;
        try
        {
            identity = await service.VerifyNativeApple(request.IdentityToken, request.AuthorizationCode, request.Nonce,
                request.FullName, context.RequestAborted);
        }
        catch (AppleAuthException ex)
        {
            logger.LogWarning(ex, "Refused a native Sign in with Apple");
            return TypedResults.BadRequest(AppAuthError.InvalidAppleToken);
        }

        SignInOutcome outcome = await accountLinking.SignIn(identity);
        (AppSessionResponse? session, AppAuthError? error) =
            await Mint(service, outcome.User.Id, AppClients.Ios, deviceName, context);
        return session is not null ? TypedResults.Ok(session) : Forbidden(error!);
    }

    private static Task<(AppSessionResponse? Session, AppAuthError? Error)> Mint(AppSessionService service,
        Guid userId, string client, string deviceName, HttpContext context)
    {
        string? clientVersion = DeviceTokenAuthentication.ReadClientVersion(
            context.Request.Headers[DeviceTokenAuthentication.ClientHeader].ToString());
        return service.CreateSession(userId, client, deviceName, clientVersion, context.RequestAborted);
    }

    private static JsonHttpResult<AppAuthError> Forbidden(AppAuthError error) =>
        TypedResults.Json(error, statusCode: StatusCodes.Status403Forbidden);

    /// <summary>
    /// Links the identity a browser sign-in started with <c>intent=link</c> verified to the account this app session
    /// is signed in to. 400 for a bad, used or sign-in code; 409 when the account already has that provider or the
    /// identity belongs to another account.
    /// </summary>
    private static async Task<Results<Ok<AppLinkResponse>, BadRequest<AppAuthError>, Conflict<AppAuthError>>>
        LinkIdentity(
            AppLinkRequest request,
            AuthenticatedUser user,
            AppSessionService service,
            AccountLinkingService accountLinking,
            UserStatements userStatements,
            IEmailSender emailSender,
            AuthRedirectOptions redirects)
    {
        RedeemedAppCode? redeemed = await service.Redeem(request.Code, request.CodeVerifier, AppAuthIntents.Link);
        if (redeemed?.Identity is not { } identity)
        {
            return TypedResults.BadRequest(AppAuthError.InvalidCode);
        }

        (AppLinkResponse? linked, AppAuthError? conflict) =
            await Link(user.Id, identity, accountLinking, userStatements, emailSender, redirects);
        return linked is not null ? TypedResults.Ok(linked) : TypedResults.Conflict(conflict!);
    }

    /// <summary>
    /// Links Apple to the account this app session is signed in to, with native Sign in with Apple. 404 when Apple
    /// isn't configured, 400 when Apple doesn't confirm it, 409 as for <c>POST /api/app/links</c>.
    /// </summary>
    private static async Task<Results<Ok<AppLinkResponse>, BadRequest<AppAuthError>, Conflict<AppAuthError>, NotFound>>
        LinkApple(
            AppleAppLinkRequest request,
            AuthenticatedUser user,
            AppleAuthService apple,
            AppSessionService service,
            AccountLinkingService accountLinking,
            UserStatements userStatements,
            IEmailSender emailSender,
            AuthRedirectOptions redirects,
            ILogger<AppSessionService> logger,
            CancellationToken cancellationToken)
    {
        if (!apple.IsEnabled)
        {
            return TypedResults.NotFound();
        }

        if (MissingAppleFields(request.IdentityToken, request.AuthorizationCode, request.Nonce) is { } missing)
        {
            return TypedResults.BadRequest(missing);
        }

        ExternalIdentity identity;
        try
        {
            identity = await service.VerifyNativeApple(request.IdentityToken, request.AuthorizationCode, request.Nonce,
                request.FullName, cancellationToken);
        }
        catch (AppleAuthException ex)
        {
            logger.LogWarning(ex, "Refused a native Sign in with Apple link");
            return TypedResults.BadRequest(AppAuthError.InvalidAppleToken);
        }

        (AppLinkResponse? linked, AppAuthError? conflict) =
            await Link(user.Id, identity, accountLinking, userStatements, emailSender, redirects);
        return linked is not null ? TypedResults.Ok(linked) : TypedResults.Conflict(conflict!);
    }

    /// <summary>Links the identity, mailing the owner when it is new to the account; the response or the conflict.</summary>
    private static async Task<(AppLinkResponse? Linked, AppAuthError? Conflict)> Link(
        Guid userId,
        ExternalIdentity identity,
        AccountLinkingService accountLinking,
        UserStatements userStatements,
        IEmailSender emailSender,
        AuthRedirectOptions redirects)
    {
        LinkOutcome outcome = await accountLinking.Link(userId, identity);
        if (outcome == LinkOutcome.Linked)
        {
            await AuthEndpoints.NotifyIdentityLinked(userId, identity, userStatements, emailSender, redirects);
        }

        return outcome switch
        {
            LinkOutcome.Linked => (new AppLinkResponse(identity.Provider, "linked"), null),
            LinkOutcome.AlreadyLinked => (new AppLinkResponse(identity.Provider, "already_linked"), null),
            LinkOutcome.ProviderAlreadyLinked => (null, AppAuthError.ProviderAlreadyLinked),
            _ => (null, AppAuthError.LinkedToAnotherAccount)
        };
    }

    /// <summary>The app's Sign out: revokes the app session the request carries. 400 for the site cookie.</summary>
    private static async Task<Results<NoContent, BadRequest<AppAuthError>>> SignOutCurrent(
        AppSessionStatements statements,
        AuthenticatedUser user,
        ClaimsPrincipal principal)
    {
        if (AppSessionAuthentication.SessionId(principal) is not { } sessionId)
        {
            return TypedResults.BadRequest(AppAuthError.InvalidRequest("Only an app can sign itself out here."));
        }

        await statements.Revoke(sessionId, user.Id);
        return TypedResults.NoContent();
    }

    private static AppAuthError? MissingAppleFields(string? identityToken, string? authorizationCode, string? nonce)
    {
        return string.IsNullOrWhiteSpace(identityToken) || string.IsNullOrWhiteSpace(authorizationCode) ||
               string.IsNullOrWhiteSpace(nonce)
            ? AppAuthError.InvalidRequest("Sign in with Apple needs its identity token, authorisation code and nonce.")
            : null;
    }
}

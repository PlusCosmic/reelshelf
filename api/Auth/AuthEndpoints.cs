using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Reelshelf.AppSessions;
using Reelshelf.Auth.Apple;
using Reelshelf.Email;
using Reelshelf.FeatureFlags;
using Reelshelf.Users;

namespace Reelshelf.Auth;

/// <summary>
/// Per-host frontend origin and allowed post-login return origins, registered as a singleton from
/// <see cref="IConfiguration"/> so concurrent hosts (such as parallel tests) never overwrite each other's state.
/// </summary>
public sealed class AuthRedirectOptions
{
    public const string DefaultFrontendOrigin = "http://localhost:5173";

    public string FrontendOrigin { get; }
    public IReadOnlySet<string> AllowedReturnOrigins { get; }

    public AuthRedirectOptions(string? frontendOrigin = null, IEnumerable<string>? allowedReturnOrigins = null)
    {
        FrontendOrigin = string.IsNullOrWhiteSpace(frontendOrigin) ? DefaultFrontendOrigin : frontendOrigin.Trim();
        HashSet<string> allowed = allowedReturnOrigins is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : allowedReturnOrigins
                .Where(origin => !string.IsNullOrWhiteSpace(origin))
                .Select(origin => origin.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (allowed.Count == 0)
        {
            allowed.Add(FrontendOrigin);
        }

        AllowedReturnOrigins = allowed;
    }

    public static AuthRedirectOptions FromConfiguration(IConfiguration configuration)
    {
        string? frontendOrigin = configuration["FrontendOrigin"];
        string[] configuredOrigins = configuration.GetSection("Auth:AllowedReturnOrigins").Get<string[]>()
                                     ?? configuration["AllowedReturnOrigins"]?.Split(',',
                                         StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                                     ?? [];
        return new AuthRedirectOptions(frontendOrigin, configuredOrigins);
    }

    public string? ResolveReturnUrl(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            return null;
        }

        return AllowedReturnOrigins.Contains(uri.GetLeftPart(UriPartial.Authority)) ? url : null;
    }
}

public static class AuthEndpoints
{
    /// <summary>Frontend page that shows linked accounts; link flows land here by default.</summary>
    private const string SettingsPath = "/settings";
    private const string SignInPath = "/sign-in";

    /// <summary>
    /// Where a sign-in started by the iOS or Android app ends: a Universal Link (iOS) and verified App Link (Android),
    /// so only the app receives its one-time code.
    /// </summary>
    internal const string AppCallbackPath = "/auth/app/callback";

    /// <summary>The sign-in page's <c>auth_error</c> for an account an admin has suspended.</summary>
    internal const string SuspendedError = "suspended";

    /// <summary>The <c>error</c> for a cancelled or failed provider round-trip.</summary>
    internal const string ProviderFailedError = "provider_failed";

    /// <summary>The app callback's <c>error</c> for an account being deleted.</summary>
    internal const string AppAccountDeletedError = "account_deleted";

    /// <summary>Authentication-properties keys for a sign-in an app started (<see cref="AppSignIn"/>).</summary>
    private const string AppClientItem = "reelshelf.app_client";

    private const string AppCodeChallengeItem = "reelshelf.app_code_challenge";
    private const string AppIntentItem = "reelshelf.app_intent";

    public static void MapAuthEndpoints(this IEndpointRouteBuilder app, IConfiguration configuration)
    {
        RouteGroupBuilder group = app.MapGroup("auth");

        group.MapGet("{provider}/login", Login).WithName("Login").AllowAnonymous();
        // Linking through the browser needs the site cookie; the apps link with POST /api/app/links instead.
        group.MapGet("{provider}/link", Link).WithName("LinkIdentity")
            .RequireAuthorization(AuthorizationPolicies.CookieOnly);
        group.MapGet("post-login-redirect", PostLoginRedirect).WithName("PostLoginRedirect").AllowAnonymous();
        group.MapPost("dev-login", DevLogin).WithName("DevLogin").AllowAnonymous();
        group.MapPost("logout", Logout).WithName("Logout").AllowAnonymous();
        group.MapAppleNotifications();

        if (!app.ServiceProvider.GetRequiredService<AppleConfiguration>().IsEnabled)
        {
            app.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AuthEndpoints))
                .LogWarning("Sign in with Apple is switched off: set {Keys} to enable it",
                    "AppleServicesId, AppleBundleId, AppleTeamId, AppleKeyId and ApplePrivateKey");
        }
    }

    /// <summary>JSON auth metadata endpoints under <c>/api/auth</c>.</summary>
    public static void MapAuthApiEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("auth");
        group.MapGet("providers", GetProviders).WithName("GetAuthProviders").AllowAnonymous();
    }

    /// <summary>
    /// Sign-in providers offered on the anonymous sign-in page. Apple appears only once configured and rolled out
    /// globally through <see cref="FeatureFlagKeys.AppleSignIn"/>.
    /// </summary>
    public static async Task<Ok<AuthProvidersResponse>> GetProviders(
        AppleConfiguration apple,
        FeatureFlagService featureFlags,
        CancellationToken cancellationToken)
    {
        List<string> providers = [AuthProvider.Discord, AuthProvider.Twitch, AuthProvider.Google];
        if (apple.IsEnabled &&
            await featureFlags.IsEnabledForAnonymousAsync(FeatureFlagKeys.AppleSignIn, cancellationToken))
        {
            providers.Add(AuthProvider.Apple);
        }

        return TypedResults.Ok(new AuthProvidersResponse(providers));
    }

    /// <summary>
    /// Starts a sign-in with <paramref name="provider"/>; unknown providers, and Apple when unconfigured or behind
    /// an off <see cref="FeatureFlagKeys.AppleSignIn"/> flag, are a 404.
    ///
    /// The iOS and Android apps start theirs with <paramref name="client"/> (<c>ios</c> or <c>android</c>), an S256
    /// PKCE <paramref name="codeChallenge"/>, and an <paramref name="intent"/> of <c>login</c> (the default) or
    /// <c>link</c>. Such a sign-in sets no cookie: it ends at <c>/auth/app/callback</c> with a one-time code the app
    /// redeems with its verifier. Apple is offered to the apps whenever it is configured, since minting an app session
    /// checks the <c>mobile-app</c> flag for the account itself.
    /// </summary>
    public static async Task<Results<ChallengeHttpResult, NotFound, BadRequest<string>>> Login(
        string provider,
        string? returnUrl,
        string? client,
        [FromQuery(Name = "code_challenge")] string? codeChallenge,
        string? intent,
        IAuthenticationSchemeProvider schemes,
        FeatureFlagService featureFlags,
        AuthRedirectOptions redirects,
        CancellationToken cancellationToken)
    {
        string? scheme = await ConfiguredScheme(provider, schemes);
        if (scheme is null)
        {
            return TypedResults.NotFound();
        }

        AppSignIn? app = null;
        if (client is not null || codeChallenge is not null || intent is not null)
        {
            if (AppClients.Normalize(client) is not { } appClient)
            {
                return TypedResults.BadRequest($"client must be one of {string.Join(", ", AppClients.All)}.");
            }

            if (!AppSessionCodes.IsValidChallenge(codeChallenge))
            {
                return TypedResults.BadRequest(
                    "code_challenge must be an S256 PKCE challenge: 43 to 128 base64url characters.");
            }

            if (AppAuthIntents.Normalize(intent) is not { } appIntent)
            {
                return TypedResults.BadRequest(
                    $"intent must be {AppAuthIntents.Login} or {AppAuthIntents.Link}.");
            }

            app = new AppSignIn(appClient, codeChallenge!, appIntent);
        }

        if (scheme == AuthProvider.Apple && app is null &&
            !await featureFlags.IsEnabledForAnonymousAsync(FeatureFlagKeys.AppleSignIn, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Challenge(BuildChallengeProperties(scheme, returnUrl, linkUserId: null, app, redirects), [scheme]);
    }

    private static async Task<string?> ConfiguredScheme(string provider, IAuthenticationSchemeProvider schemes)
    {
        string? scheme = AuthProvider.Normalize(provider);
        return scheme is not null && await schemes.GetSchemeAsync(scheme) is not null ? scheme : null;
    }

    /// <summary>
    /// Attaches a second provider to the signed-in account. The account id travels in the protected
    /// authentication properties and is checked against the session again when the provider returns.
    /// </summary>
    public static async Task<Results<ChallengeHttpResult, NotFound, UnauthorizedHttpResult>> Link(
        string provider,
        string? returnUrl,
        ClaimsPrincipal user,
        IAuthenticationSchemeProvider schemes,
        FeatureFlagService featureFlags,
        AuthRedirectOptions redirects,
        CancellationToken cancellationToken)
    {
        string? scheme = await ConfiguredScheme(provider, schemes);
        if (scheme is null)
        {
            return TypedResults.NotFound();
        }

        Guid? currentUserId = GetUserId(user);
        if (currentUserId is null)
        {
            return TypedResults.Unauthorized();
        }

        if (scheme == AuthProvider.Apple &&
            !await featureFlags.IsEnabledAsync(FeatureFlagKeys.AppleSignIn, currentUserId.Value, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Challenge(BuildChallengeProperties(scheme, returnUrl, currentUserId, app: null, redirects), [scheme]);
    }

    public static async Task<Results<RedirectHttpResult, UnauthorizedHttpResult>> PostLoginRedirect(
        HttpContext ctx,
        string? returnUrl,
        AccountLinkingService accountLinking,
        UserStatements userStatements,
        IEmailSender emailSender,
        AppSessionService appSessions,
        AuthRedirectOptions redirects)
    {
        AuthenticateResult external = await ctx.AuthenticateAsync(AuthenticationSetup.ExternalScheme);
        if (!external.Succeeded || external.Principal is null || external.Properties is null)
        {
            return TypedResults.Unauthorized();
        }

        await ctx.SignOutAsync(AuthenticationSetup.ExternalScheme);

        AuthenticationProperties properties = external.Properties;
        string? provider = properties.GetString(AuthenticationSetup.ProviderItem);
        ExternalIdentity? identity = AuthProvider.IsKnown(provider)
            ? AuthenticationSetup.ReadExternalIdentity(provider!, external.Principal, properties)
            : null;
        if (identity is null)
        {
            return TypedResults.Unauthorized();
        }

        if (ReadAppSignIn(properties) is { } app)
        {
            return TypedResults.Redirect(await CompleteAppSignIn(app, identity, accountLinking, appSessions, redirects));
        }

        string? linkUserId = properties.GetString(AuthenticationSetup.LinkUserItem);
        if (linkUserId is not null)
        {
            return await CompleteLink(ctx, linkUserId, identity, returnUrl, accountLinking, userStatements, emailSender,
                redirects);
        }

        SignInOutcome outcome = await accountLinking.SignIn(identity);
        if (outcome.User.SuspendedAt is not null)
        {
            return TypedResults.Redirect(WithQuery(redirects.FrontendOrigin.TrimEnd('/') + SignInPath, "auth_error",
                SuspendedError));
        }

        await SignInAccount(ctx, outcome.User);

        return TypedResults.Redirect(redirects.ResolveReturnUrl(returnUrl) ?? redirects.FrontendOrigin);
    }

    /// <summary>
    /// Ends a sign-in an app started, without a cookie: a <c>login</c> signs in to (or creates) the account and hands
    /// the app a one-time code for it; a <c>link</c> changes no account and hands the app a code carrying the verified
    /// identity, which only <c>POST /api/app/links</c> redeems. Either way the destination is the app's callback.
    /// </summary>
    private static async Task<string> CompleteAppSignIn(
        AppSignIn app,
        ExternalIdentity identity,
        AccountLinkingService accountLinking,
        AppSessionService appSessions,
        AuthRedirectOptions redirects)
    {
        string callback = redirects.FrontendOrigin.TrimEnd('/') + AppCallbackPath;
        if (app.Intent == AppAuthIntents.Link)
        {
            string linkCode = await appSessions.IssueLinkCode(app.Client, app.CodeChallenge, identity);
            return QueryHelpers.AddQueryString(callback, new Dictionary<string, string?>
            {
                ["code"] = linkCode,
                ["intent"] = AppAuthIntents.Link
            });
        }

        SignInOutcome outcome = await accountLinking.SignIn(identity);
        if (await appSessions.AccountError(outcome.User.Id) is { } error)
        {
            return WithQuery(callback, "error",
                error == AppAuthError.AccountSuspended ? SuspendedError : AppAccountDeletedError);
        }

        string code = await appSessions.IssueLoginCode(app.Client, app.CodeChallenge, outcome.User.Id);
        return WithQuery(callback, "code", code);
    }

    private static async Task<Results<RedirectHttpResult, UnauthorizedHttpResult>> CompleteLink(
        HttpContext ctx,
        string linkUserId,
        ExternalIdentity identity,
        string? returnUrl,
        AccountLinkingService accountLinking,
        UserStatements userStatements,
        IEmailSender emailSender,
        AuthRedirectOptions redirects)
    {
        string destination = redirects.ResolveReturnUrl(returnUrl) ?? redirects.FrontendOrigin.TrimEnd('/') + SettingsPath;

        // The link must complete in the same session that started it.
        Guid? sessionUserId = GetUserId(ctx.User);
        if (sessionUserId is null || !Guid.TryParse(linkUserId, out Guid startedBy) || startedBy != sessionUserId)
        {
            return TypedResults.Redirect(WithQuery(destination, "link_error", "session_expired"));
        }

        LinkOutcome outcome = await accountLinking.Link(startedBy, identity);
        if (outcome == LinkOutcome.Linked)
        {
            await NotifyIdentityLinked(startedBy, identity, userStatements, emailSender, redirects);
        }

        string redirect = outcome switch
        {
            LinkOutcome.Linked or LinkOutcome.AlreadyLinked => WithQuery(destination, "linked", identity.Provider),
            LinkOutcome.ProviderAlreadyLinked => WithQuery(destination, "link_error", "provider_already_linked"),
            _ => WithQuery(destination, "link_error", "linked_to_another_account")
        };

        return TypedResults.Redirect(redirect);
    }

    /// <summary>Tells the account owner a new sign-in method was attached, so a hijacked link can be undone.</summary>
    internal static async Task NotifyIdentityLinked(
        Guid userId,
        ExternalIdentity identity,
        UserStatements userStatements,
        IEmailSender emailSender,
        AuthRedirectOptions redirects)
    {
        UserStatements.UserRow? user = await userStatements.GetUserById(userId);
        if (string.IsNullOrEmpty(user?.Email))
        {
            return;
        }

        string providerLabel = AuthProvider.Label(identity.Provider);
        string settingsUrl = redirects.FrontendOrigin.TrimEnd('/') + SettingsPath;
        await emailSender.SendAsync(AccountEmails.IdentityLinked(user.Email, providerLabel, identity.Username, settingsUrl));
    }

    /// <summary>
    /// Ends the session alone. An admin's flag preview (<see cref="FeatureFlagPreviewCookie"/>) stays, so they can sign
    /// out and see the signed-out pages with it.
    /// </summary>
    public static async Task Logout(HttpContext ctx)
    {
        await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    public static async Task<Results<Ok<DevLoginResponse>, NotFound, UnauthorizedHttpResult>> DevLogin(
        HttpContext ctx,
        IConfiguration configuration,
        AccountLinkingService accountLinking,
        AuthRedirectOptions redirects,
        DevLoginRequest request)
    {
        DevLoginOptions? options = GetDevLoginOptions(configuration);
        if (options is null)
        {
            return TypedResults.NotFound();
        }

        if (!ApiKeysMatch(options.ApiKey, request.ApiKey))
        {
            return TypedResults.Unauthorized();
        }

        string? avatarUrl = string.IsNullOrWhiteSpace(options.Avatar)
            ? null
            : options.Avatar.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? options.Avatar
                : AuthenticationSetup.DiscordAvatarUrl(options.DiscordId, options.Avatar);

        SignInOutcome outcome = await accountLinking.SignIn(new ExternalIdentity(
            AuthProvider.Discord,
            options.DiscordId,
            options.Username,
            string.IsNullOrWhiteSpace(options.GlobalName) ? null : options.GlobalName,
            avatarUrl,
            Email: null));

        await SignInAccount(ctx, outcome.User);

        return TypedResults.Ok(new DevLoginResponse(redirects.ResolveReturnUrl(request.ReturnUrl) ?? redirects.FrontendOrigin));
    }

    /// <summary>Where a failed or cancelled provider round-trip sends the browser.</summary>
    internal static string BuildFailureRedirect(
        AuthenticationProperties? properties,
        bool linking,
        AuthRedirectOptions? redirects = null)
    {
        AuthRedirectOptions effective = redirects ?? new AuthRedirectOptions();

        // An app's sign-in returns to the app, which closes its browser and says what happened.
        if (ReadAppSignIn(properties) is not null)
        {
            return WithQuery(effective.FrontendOrigin.TrimEnd('/') + AppCallbackPath, "error", ProviderFailedError);
        }

        // The challenge's RedirectUri is "/auth/post-login-redirect?returnUrl=..."; recover the returnUrl from it.
        string? returnUrl = null;
        if (properties?.RedirectUri is { } redirectUri &&
            Uri.TryCreate(new Uri("http://localhost"), redirectUri, out Uri? uri))
        {
            returnUrl = QueryHelpers.ParseQuery(uri.Query).GetValueOrDefault("returnUrl").ToString();
        }

        string destination = effective.ResolveReturnUrl(returnUrl)
                             ?? (linking ? effective.FrontendOrigin.TrimEnd('/') + SettingsPath : effective.FrontendOrigin);

        return WithQuery(destination, linking ? "link_error" : "auth_error", ProviderFailedError);
    }

    private static AuthenticationProperties BuildChallengeProperties(
        string provider,
        string? returnUrl,
        Guid? linkUserId,
        AppSignIn? app,
        AuthRedirectOptions redirects)
    {
        // An app's sign-in always ends at its callback, so it carries no return URL.
        string? safeReturnUrl = app is null ? redirects.ResolveReturnUrl(returnUrl) : null;

        AuthenticationProperties props = new()
        {
            RedirectUri = "/auth/post-login-redirect" +
                          (safeReturnUrl != null ? $"?returnUrl={Uri.EscapeDataString(safeReturnUrl)}" : "")
        };

        props.Items["state"] = GenerateSecureRandomState();
        props.Items[AuthenticationSetup.ProviderItem] = provider;
        if (linkUserId is { } userId)
        {
            props.Items[AuthenticationSetup.LinkUserItem] = userId.ToString();
        }

        if (app is not null)
        {
            props.Items[AppClientItem] = app.Client;
            props.Items[AppCodeChallengeItem] = app.CodeChallenge;
            props.Items[AppIntentItem] = app.Intent;
        }

        return props;
    }

    private static async Task SignInAccount(HttpContext ctx, UserStatements.UserRow user)
    {
        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Username)
        ];

        ClaimsPrincipal principal = new(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
        await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, SessionProperties());
    }

    /// <summary>
    /// Every session is persistent: without it the cookie has no Expires and the browser drops it when it closes
    /// (mobile browsers do so often), however long the ticket inside is valid. ExpiresUtc is left unset so the
    /// cookie scheme's ExpireTimeSpan and sliding renewal decide how long it lasts.
    /// </summary>
    internal static AuthenticationProperties SessionProperties()
    {
        return new AuthenticationProperties { IsPersistent = true };
    }

    /// <summary>The app sign-in the protected properties carry, or null for the website's.</summary>
    private static AppSignIn? ReadAppSignIn(AuthenticationProperties? properties)
    {
        return properties is not null &&
               AppClients.Normalize(properties.GetString(AppClientItem)) is { } client &&
               properties.GetString(AppCodeChallengeItem) is { } challenge &&
               AppSessionCodes.IsValidChallenge(challenge) &&
               AppAuthIntents.Normalize(properties.GetString(AppIntentItem)) is { } intent
            ? new AppSignIn(client, challenge, intent)
            : null;
    }

    private static Guid? GetUserId(ClaimsPrincipal principal)
    {
        return Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out Guid id) ? id : null;
    }

    private static string WithQuery(string url, string name, string value)
    {
        return QueryHelpers.AddQueryString(url, name, value);
    }

    private static string GenerateSecureRandomState()
    {
        byte[] randomBytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToHexString(randomBytes).ToLowerInvariant();
    }

    private static DevLoginOptions? GetDevLoginOptions(IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>("Auth:DevLogin:Enabled"))
        {
            return null;
        }

        string apiKey = configuration["Auth:DevLogin:ApiKey"] ?? "";
        string discordId = configuration["Auth:DevLogin:DiscordId"] ?? "";
        string username = configuration["Auth:DevLogin:Username"] ?? "dev-user";

        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(discordId))
        {
            return null;
        }

        return new DevLoginOptions(
            apiKey,
            discordId,
            username,
            configuration["Auth:DevLogin:GlobalName"],
            configuration["Auth:DevLogin:Avatar"]);
    }

    private static bool ApiKeysMatch(string configuredApiKey, string? providedApiKey)
    {
        if (string.IsNullOrEmpty(providedApiKey))
        {
            return false;
        }

        byte[] configured = Encoding.UTF8.GetBytes(configuredApiKey);
        byte[] provided = Encoding.UTF8.GetBytes(providedApiKey);

        return provided.Length == configured.Length &&
               CryptographicOperations.FixedTimeEquals(provided, configured);
    }

    /// <summary>A sign-in started by the iOS or Android app: which app, its PKCE challenge, and what it is for.</summary>
    private sealed record AppSignIn(string Client, string CodeChallenge, string Intent);

    private sealed record DevLoginOptions(
        string ApiKey,
        string DiscordId,
        string Username,
        string? GlobalName,
        string? Avatar);
}

public sealed record DevLoginRequest(
    string? ApiKey,
    string? ReturnUrl = null);

public sealed record DevLoginResponse(string RedirectUrl);

public sealed record AuthProvidersResponse(IReadOnlyList<string> Providers);

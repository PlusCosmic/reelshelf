using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Reelshelf.Users;

namespace Reelshelf.Auth.Apple;

public sealed class AppleAuthenticationOptions : RemoteAuthenticationOptions
{
    public AppleAuthenticationOptions()
    {
        CallbackPath = new PathString("/auth/apple/callback");
        // Apple posts the callback from its own site (response_mode=form_post), so the correlation cookie must be
        // sent on a cross-site POST: SameSite=None, which browsers accept only on secure cookies.
        CorrelationCookie.SameSite = SameSiteMode.None;
        CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
    }

    /// <summary>Protects the authentication properties Apple carries through the round-trip as <c>state</c>.</summary>
    public ISecureDataFormat<AuthenticationProperties> StateDataFormat { get; set; } = null!;
}

/// <summary>Gives the handler its state protector from the app's data-protection keys.</summary>
public sealed class AppleAuthenticationPostConfigure(IDataProtectionProvider dataProtection)
    : IPostConfigureOptions<AppleAuthenticationOptions>
{
    public void PostConfigure(string? name, AppleAuthenticationOptions options)
    {
        options.StateDataFormat ??= new PropertiesDataFormat(
            dataProtection.CreateProtector(typeof(AppleAuthenticationHandler).FullName!, name ?? "", "v1"));
    }
}

/// <summary>
/// The web's Sign in with Apple: an authorisation-code round-trip with <c>response_mode=form_post</c>, as Apple
/// requires when asking for the user's name and email. The code is exchanged for tokens by
/// <see cref="AppleAuthService"/>, whose validated ID token supplies the identity. Apple sends the user's name only
/// on the first authorisation, in the posted <c>user</c> field.
/// </summary>
public sealed class AppleAuthenticationHandler(
    IOptionsMonitor<AppleAuthenticationOptions> options,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    AppleAuthService apple)
    : RemoteAuthenticationHandler<AppleAuthenticationOptions>(options, loggerFactory, encoder)
{
    /// <summary>Authentication-properties key holding the nonce the ID token must carry.</summary>
    internal const string NonceItem = "reelshelf.apple_nonce";

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        if (string.IsNullOrEmpty(properties.RedirectUri))
        {
            properties.RedirectUri = OriginalPathBase + OriginalPath + Request.QueryString;
        }

        GenerateCorrelationId(properties);
        string nonce = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        properties.Items[NonceItem] = nonce;

        string url = QueryHelpers.AddQueryString(AppleAuthService.AuthorizationEndpoint, new Dictionary<string, string?>
        {
            ["client_id"] = apple.ServicesId,
            ["redirect_uri"] = BuildRedirectUri(Options.CallbackPath),
            ["response_type"] = "code",
            ["response_mode"] = "form_post",
            ["scope"] = "name email",
            ["nonce"] = nonce,
            ["state"] = Options.StateDataFormat.Protect(properties)
        });

        Response.Redirect(url);
        return Task.CompletedTask;
    }

    protected override async Task<HandleRequestResult> HandleRemoteAuthenticateAsync()
    {
        if (!HttpMethods.IsPost(Request.Method) || !Request.HasFormContentType)
        {
            return HandleRequestResult.Fail("Apple's callback must be a form post");
        }

        IFormCollection form = await Request.ReadFormAsync(Context.RequestAborted);
        AuthenticationProperties? properties = Options.StateDataFormat.Unprotect(form["state"]);
        if (properties is null)
        {
            return HandleRequestResult.Fail("The Apple sign-in state was missing or invalid");
        }

        if (!ValidateCorrelationId(properties))
        {
            return HandleRequestResult.Fail("Correlation failed", properties);
        }

        string? error = form["error"];
        if (!string.IsNullOrEmpty(error))
        {
            return HandleRequestResult.Fail($"Apple returned {error}", properties);
        }

        string? code = form["code"];
        if (string.IsNullOrEmpty(code) || !properties.Items.TryGetValue(NonceItem, out string? nonce) || nonce is null)
        {
            return HandleRequestResult.Fail("Apple's callback had no authorisation code", properties);
        }

        AppleTokenResponse tokens;
        AppleIdToken idToken;
        try
        {
            tokens = await apple.ExchangeCodeAsync(code, apple.ServicesId, BuildRedirectUri(Options.CallbackPath),
                Context.RequestAborted);
            idToken = await apple.ValidateIdTokenAsync(tokens.IdToken, nonce, apple.ServicesId, Context.RequestAborted);
        }
        catch (AppleAuthException ex)
        {
            return HandleRequestResult.Fail(ex, properties);
        }

        properties.Items.Remove(NonceItem);
        ClaimsIdentity identity = BuildIdentity(idToken, form["user"]);

        List<AuthenticationToken> stored = [new() { Name = "access_token", Value = tokens.AccessToken }];
        if (!string.IsNullOrEmpty(tokens.RefreshToken))
        {
            stored.Add(new AuthenticationToken { Name = "refresh_token", Value = tokens.RefreshToken });
        }

        if (tokens.ExpiresAt is { } expiresAt)
        {
            stored.Add(new AuthenticationToken
            {
                Name = "expires_at",
                Value = expiresAt.ToString("o", System.Globalization.CultureInfo.InvariantCulture)
            });
        }

        properties.StoreTokens(stored);
        return HandleRequestResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), properties, Scheme.Name));
    }

    /// <summary>
    /// The external identity's claims, in the shape <see cref="AuthenticationSetup.ReadExternalIdentity"/> reads. Apple
    /// has no usernames: the identity's username is its email (or, when the user shares none, its subject), which
    /// never becomes the account's (<see cref="AuthProvider.ProvidesUsername"/>).
    /// </summary>
    internal static ClaimsIdentity BuildIdentity(AppleIdToken idToken, string? userJson)
    {
        string? email = idToken.EmailVerified && !string.IsNullOrWhiteSpace(idToken.Email) ? idToken.Email : null;

        ClaimsIdentity identity = new(AuthProvider.Apple);
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, idToken.Subject));
        identity.AddClaim(new Claim(ClaimTypes.Name, email ?? idToken.Subject));
        if (email is not null)
        {
            identity.AddClaim(new Claim(AuthenticationSetup.EmailClaim, email));
        }

        if (ReadName(userJson) is { } name)
        {
            identity.AddClaim(new Claim(AuthenticationSetup.DisplayNameClaim, name));
        }

        return identity;
    }

    /// <summary>The name from Apple's first-authorisation <c>user</c> field: <c>{"name":{"firstName","lastName"}}</c>.</summary>
    internal static string? ReadName(string? userJson)
    {
        if (string.IsNullOrWhiteSpace(userJson))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(userJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("name", out JsonElement name) ||
                name.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string full = string.Join(' ', new[] { Part(name, "firstName"), Part(name, "lastName") }
                .Where(part => !string.IsNullOrWhiteSpace(part))
                .Select(part => part!.Trim()));
            return full.Length > 0 ? full : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Part(JsonElement name, string property)
    {
        return name.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }
}

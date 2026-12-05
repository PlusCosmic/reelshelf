using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Reelshelf.Auth.Apple;

/// <summary>
/// Talks to Sign in with Apple: mints the ES256 client secrets Apple takes in place of a static one, validates the
/// ID tokens and notifications it signs, exchanges authorisation codes and revokes refresh tokens. Both client ids
/// are served: the web's services id and the iOS app's bundle id.
/// </summary>
public sealed class AppleAuthService(
    AppleConfiguration configuration,
    IAppleSigningKeys signingKeys,
    IHttpClientFactory httpClientFactory,
    TimeProvider timeProvider,
    ILogger<AppleAuthService> logger) : IAppleTokenRevoker
{
    public const string HttpClientName = "Apple";
    public const string Issuer = "https://appleid.apple.com";
    public const string AuthorizationEndpoint = "https://appleid.apple.com/auth/authorize";
    public const string TokenEndpoint = "https://appleid.apple.com/auth/token";
    public const string RevokeEndpoint = "https://appleid.apple.com/auth/revoke";

    /// <summary>How long a client secret is valid; Apple allows up to six months, and a fresh one is cheap.</summary>
    private static readonly TimeSpan ClientSecretLifetime = TimeSpan.FromMinutes(10);

    private static readonly JsonWebTokenHandler TokenHandler = new() { MapInboundClaims = false };

    public bool IsEnabled => configuration.IsEnabled;

    /// <summary>The client id the web sign-in uses.</summary>
    public string ServicesId => configuration.ServicesId;

    /// <summary>The client id the iOS app signs in with.</summary>
    public string BundleId => configuration.BundleId;

    /// <summary>
    /// A client secret for <paramref name="clientId"/> (<see cref="ServicesId"/> or <see cref="BundleId"/>): a JWT
    /// signed with the team's key that Apple accepts as the <c>client_secret</c> of token and revoke calls.
    /// </summary>
    public string CreateClientSecret(string clientId)
    {
        EnsureEnabled();
        if (!configuration.ClientIds.Contains(clientId, StringComparer.Ordinal))
        {
            throw new ArgumentException($"{clientId} isn't one of Reelshelf's Apple client ids", nameof(clientId));
        }

        using ECDsa key = configuration.CreateSigningKey();
        DateTime now = timeProvider.GetUtcNow().UtcDateTime;
        SecurityTokenDescriptor descriptor = new()
        {
            Issuer = configuration.TeamId,
            Audience = Issuer,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.Add(ClientSecretLifetime),
            Subject = new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, clientId)]),
            // The key is disposed after this call, so it must not stay in the handler's provider cache.
            SigningCredentials = new SigningCredentials(
                new ECDsaSecurityKey(key)
                {
                    KeyId = configuration.KeyId,
                    CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false }
                },
                SecurityAlgorithms.EcdsaSha256)
        };

        return TokenHandler.CreateToken(descriptor);
    }

    /// <summary>
    /// Validates an Apple ID token: Apple's signature, its issuer, an audience of one of Reelshelf's client ids (or
    /// <paramref name="audience"/> alone when given) and its lifetime, plus <paramref name="nonce"/> when given.
    /// </summary>
    public async Task<AppleIdToken> ValidateIdTokenAsync(
        string idToken,
        string? nonce = null,
        string? audience = null,
        CancellationToken cancellationToken = default)
    {
        JsonWebToken token = await ValidateAsync(idToken, audience, requireExpiry: true, cancellationToken);

        if (nonce is not null &&
            !CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(StringClaim(token, "nonce") ?? ""),
                System.Text.Encoding.UTF8.GetBytes(nonce)))
        {
            throw new AppleAuthException("The Apple ID token's nonce doesn't match the sign-in");
        }

        return new AppleIdToken(
            token.Subject,
            StringClaim(token, "email"),
            BoolClaim(token, "email_verified"),
            BoolClaim(token, "is_private_email"),
            token.Audiences.FirstOrDefault() ?? "");
    }

    /// <summary>Validates a server-to-server notification's signed payload and reads its event.</summary>
    public async Task<AppleNotificationEvent> ValidateNotificationAsync(string payload, CancellationToken cancellationToken)
    {
        // Notifications carry no expiry; Apple's signature, issuer and audience are what make one genuine.
        JsonWebToken token = await ValidateAsync(payload, audience: null, requireExpiry: false, cancellationToken);
        if (!token.TryGetPayloadValue("events", out object? events) || events is null)
        {
            throw new AppleAuthException("The Apple notification has no events claim");
        }

        // Apple sends the event as a JSON string inside the JWT; accept an object as well.
        string json = events as string ?? JsonSerializer.Serialize(events);
        return AppleNotificationEvent.Parse(json);
    }

    /// <summary>Exchanges an authorisation code from <paramref name="clientId"/>'s sign-in for its tokens.</summary>
    public async Task<AppleTokenResponse> ExchangeCodeAsync(
        string code,
        string clientId,
        string? redirectUri,
        CancellationToken cancellationToken)
    {
        Dictionary<string, string> form = new()
        {
            ["client_id"] = clientId,
            ["client_secret"] = CreateClientSecret(clientId),
            ["code"] = code,
            ["grant_type"] = "authorization_code"
        };
        if (!string.IsNullOrEmpty(redirectUri))
        {
            form["redirect_uri"] = redirectUri;
        }

        HttpClient client = httpClientFactory.CreateClient(HttpClientName);
        using HttpResponseMessage response =
            await client.PostAsync(TokenEndpoint, new FormUrlEncodedContent(form), cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new AppleAuthException(
                $"Apple refused the authorisation code ({(int)response.StatusCode} {ErrorCode(body)})");
        }

        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;
        string? idToken = String(root, "id_token");
        string? accessToken = String(root, "access_token");
        if (string.IsNullOrEmpty(idToken) || string.IsNullOrEmpty(accessToken))
        {
            throw new AppleAuthException("Apple's token response had no ID or access token");
        }

        int? expiresIn = root.TryGetProperty("expires_in", out JsonElement expires) && expires.TryGetInt32(out int seconds)
            ? seconds
            : null;
        return new AppleTokenResponse(idToken, accessToken, String(root, "refresh_token"),
            expiresIn is { } value ? timeProvider.GetUtcNow().AddSeconds(value) : null);
    }

    /// <summary>
    /// Revokes a refresh token. Apple only accepts a revocation from the client the token was issued to, which isn't
    /// recorded, so each of Reelshelf's client ids is tried until one is accepted.
    /// </summary>
    public async Task<AppleRevokeResult> RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken)
    {
        EnsureEnabled();
        string lastError = "";
        foreach (string clientId in configuration.ClientIds.Distinct(StringComparer.Ordinal))
        {
            Dictionary<string, string> form = new()
            {
                ["client_id"] = clientId,
                ["client_secret"] = CreateClientSecret(clientId),
                ["token"] = refreshToken,
                ["token_type_hint"] = "refresh_token"
            };

            HttpClient client = httpClientFactory.CreateClient(HttpClientName);
            using HttpResponseMessage response =
                await client.PostAsync(RevokeEndpoint, new FormUrlEncodedContent(form), cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return AppleRevokeResult.Revoked;
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            lastError = $"{(int)response.StatusCode} {ErrorCode(body)}".Trim();
            // Only a token or client mismatch is worth trying the other client id for.
            if (response.StatusCode != HttpStatusCode.BadRequest)
            {
                break;
            }
        }

        return AppleRevokeResult.Failed(lastError);
    }

    private async Task<JsonWebToken> ValidateAsync(
        string jwt,
        string? audience,
        bool requireExpiry,
        CancellationToken cancellationToken)
    {
        EnsureEnabled();
        TokenValidationResult result = await ValidateWithKeysAsync(jwt, audience, requireExpiry, refresh: false, cancellationToken);
        if (result.Exception is SecurityTokenSignatureKeyNotFoundException)
        {
            // Apple may have rotated its keys since they were cached.
            result = await ValidateWithKeysAsync(jwt, audience, requireExpiry, refresh: true, cancellationToken);
        }

        if (!result.IsValid || result.SecurityToken is not JsonWebToken token)
        {
            logger.LogWarning(result.Exception, "Rejected a token claiming to be from Apple");
            throw new AppleAuthException("The token isn't a valid one from Apple", result.Exception);
        }

        return token;
    }

    private async Task<TokenValidationResult> ValidateWithKeysAsync(
        string jwt,
        string? audience,
        bool requireExpiry,
        bool refresh,
        CancellationToken cancellationToken)
    {
        IReadOnlyCollection<SecurityKey> keys = await signingKeys.GetAsync(refresh, cancellationToken);
        TokenValidationParameters parameters = new()
        {
            ValidIssuer = Issuer,
            ValidAudiences = audience is null ? configuration.ClientIds : [audience],
            IssuerSigningKeys = keys,
            ValidateIssuerSigningKey = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            RequireExpirationTime = requireExpiry,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(2),
            LifetimeValidator = (notBefore, expires, _, validation) =>
            {
                DateTime now = timeProvider.GetUtcNow().UtcDateTime;
                return (notBefore is null || notBefore.Value <= now.Add(validation.ClockSkew)) &&
                       (expires is null ? !requireExpiry : expires.Value >= now.Subtract(validation.ClockSkew));
            }
        };

        return await TokenHandler.ValidateTokenAsync(jwt, parameters);
    }

    private void EnsureEnabled()
    {
        if (!configuration.IsEnabled)
        {
            throw new InvalidOperationException("Sign in with Apple isn't configured on this instance");
        }
    }

    private static string? StringClaim(JsonWebToken token, string name)
    {
        return token.TryGetPayloadValue(name, out object? value) ? value?.ToString() : null;
    }

    /// <summary>Apple sends some booleans as JSON booleans and others as the strings "true" and "false".</summary>
    private static bool BoolClaim(JsonWebToken token, string name)
    {
        return token.TryGetPayloadValue(name, out object? value) && value switch
        {
            bool flag => flag,
            string text => bool.TryParse(text, out bool parsed) && parsed,
            _ => false
        };
    }

    private static string? String(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    /// <summary>Apple's OAuth error code from an error response, never the response's other content.</summary>
    private static string ErrorCode(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return String(document.RootElement, "error") ?? "";
        }
        catch (JsonException)
        {
            return "";
        }
    }
}

/// <summary>What an Apple ID token says about its user. <see cref="Subject"/> is stable per team.</summary>
public sealed record AppleIdToken(string Subject, string? Email, bool EmailVerified, bool IsPrivateEmail, string Audience);

/// <summary>Apple's answer to an authorisation code; the refresh token is what a later revocation needs.</summary>
public sealed record AppleTokenResponse(string IdToken, string AccessToken, string? RefreshToken, DateTimeOffset? ExpiresAt);

public sealed record AppleRevokeResult(bool Succeeded, string? Error)
{
    public static readonly AppleRevokeResult Revoked = new(true, null);
    public static AppleRevokeResult Failed(string error) => new(false, error);
}

/// <summary>Revokes provider refresh tokens; <see cref="AppleAuthService"/> is the only implementation.</summary>
public interface IAppleTokenRevoker
{
    Task<AppleRevokeResult> RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken);
}

/// <summary>A token from Apple that was missing, malformed, wrongly signed or refused.</summary>
public sealed class AppleAuthException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>One server-to-server notification event from Apple.</summary>
public sealed record AppleNotificationEvent(string Type, string Subject, string? Email, bool IsPrivateEmail)
{
    public const string EmailDisabled = "email-disabled";
    public const string EmailEnabled = "email-enabled";
    public const string ConsentRevoked = "consent-revoked";
    public const string AccountDeleted = "account-deleted";

    public static AppleNotificationEvent Parse(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            string? type = Read(root, "type");
            string? subject = Read(root, "sub");
            if (string.IsNullOrEmpty(type) || string.IsNullOrEmpty(subject))
            {
                throw new AppleAuthException("The Apple notification's event has no type or subject");
            }

            return new AppleNotificationEvent(type, subject, Read(root, "email"),
                string.Equals(Read(root, "is_private_email"), "true", StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException ex)
        {
            throw new AppleAuthException("The Apple notification's event isn't JSON", ex);
        }
    }

    private static string? Read(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => value.GetRawText()
        };
    }
}

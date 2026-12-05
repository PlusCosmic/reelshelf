using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Reelshelf.Auth.Apple;
using Reelshelf.Devices;
using Reelshelf.FeatureFlags;
using Reelshelf.Users;

namespace Reelshelf.AppSessions;

/// <summary>An app sign-in or link that didn't go through: a stable <see cref="Error"/> code and a sentence for people.</summary>
public sealed record AppAuthError(string Error, string Message)
{
    public static readonly AppAuthError InvalidCode = new("invalid_code",
        "That sign-in didn't finish in time or was already used. Start again.");

    public static readonly AppAuthError AccountSuspended = new("account_suspended",
        "This account is suspended, so it can't be signed in to.");

    public static readonly AppAuthError AccountDeleted = new("account_deleted",
        "This account is being deleted, so it can't be signed in to.");

    public static readonly AppAuthError MobileAppUnavailable = new("mobile_app_unavailable",
        "The Reelshelf app isn't available to your account yet.");

    public static readonly AppAuthError InvalidAppleToken = new("invalid_apple_token",
        "Apple didn't confirm that sign-in. Try again.");

    public static readonly AppAuthError ProviderAlreadyLinked = new("provider_already_linked",
        "Your account already has a sign-in from that provider. Remove it first to link a different one.");

    public static readonly AppAuthError LinkedToAnotherAccount = new("linked_to_another_account",
        "That sign-in belongs to another Reelshelf account, so nothing changed.");

    public static AppAuthError InvalidRequest(string message) => new("invalid_request", message);
}

/// <summary>A new app session: the token the app keeps (shown only here) and the row it is stored as.</summary>
public sealed record AppSessionResponse(
    string Token,
    Guid SessionId,
    string Client,
    string DeviceName,
    DateTimeOffset CreatedAt);

/// <summary>What linking a sign-in from the app did: <c>linked</c>, or <c>already_linked</c> to this account.</summary>
public sealed record AppLinkResponse(string Provider, string Outcome);

/// <summary>
/// App sign-in: the one-time codes a browser sign-in started by the iOS or Android app ends with, redeeming them with
/// PKCE, native Sign in with Apple, and minting app sessions for accounts the <c>mobile-app</c> flag is on for.
/// </summary>
public sealed class AppSessionService(
    AppSessionStatements statements,
    IDataProtectionProvider dataProtection,
    FeatureFlagService featureFlags,
    AppleAuthService apple)
{
    private const string IdentityProtectorPurpose = "Reelshelf.AppAuthCodes.v1";

    private IDataProtector IdentityProtector => dataProtection.CreateProtector(IdentityProtectorPurpose);

    /// <summary>A code that signs the app in to <paramref name="userId"/> once redeemed with the verifier.</summary>
    public async Task<string> IssueLoginCode(string client, string codeChallenge, Guid userId)
    {
        string code = AppSessionCodes.NewAuthCode();
        await statements.CreateAuthCode(AppSessionCodes.Hash(code), client, AppAuthIntents.Login, codeChallenge,
            userId, provider: null, identityPayload: null, AppSessionCodes.AuthCodeLifetime);
        return code;
    }

    /// <summary>
    /// A code carrying the provider identity a browser sign-in verified, to be linked to the account the app is signed
    /// in to. The identity, with any provider tokens, is stored encrypted.
    /// </summary>
    public async Task<string> IssueLinkCode(string client, string codeChallenge, ExternalIdentity identity)
    {
        string code = AppSessionCodes.NewAuthCode();
        string payload = IdentityProtector.Protect(JsonSerializer.Serialize(identity));
        await statements.CreateAuthCode(AppSessionCodes.Hash(code), client, AppAuthIntents.Link, codeChallenge,
            userId: null, identity.Provider, payload, AppSessionCodes.AuthCodeLifetime);
        return code;
    }

    /// <summary>
    /// Claims the code and checks its verifier and intent. Any failure answers null: an unknown, expired, used or
    /// wrong-intent code, or a verifier that doesn't match. The code is spent either way.
    /// </summary>
    public async Task<RedeemedAppCode?> Redeem(string? code, string? codeVerifier, string intent)
    {
        if (!AppSessionCodes.LooksLikeAuthCode(code) || !AppSessionCodes.IsValidVerifier(codeVerifier))
        {
            return null;
        }

        AppAuthCodeRow? row = await statements.ConsumeAuthCode(AppSessionCodes.Hash(code!));
        if (row is null || !AppSessionCodes.VerifierMatches(codeVerifier, row.CodeChallenge) || row.Intent != intent)
        {
            return null;
        }

        if (intent == AppAuthIntents.Login)
        {
            return row.UserId is { } userId ? new RedeemedAppCode(row.Client, userId, Identity: null) : null;
        }

        return ReadIdentity(row.IdentityPayload) is { } identity
            ? new RedeemedAppCode(row.Client, UserId: null, identity)
            : null;
    }

    /// <summary>
    /// Mints a session for the account, unless it is suspended or being deleted, or the <c>mobile-app</c> flag is off
    /// for it.
    /// </summary>
    public async Task<(AppSessionResponse? Session, AppAuthError? Error)> CreateSession(Guid userId, string client,
        string deviceName, string? clientVersion, CancellationToken cancellationToken)
    {
        if (await AccountError(userId) is { } accountError)
        {
            return (null, accountError);
        }

        if (!await featureFlags.IsEnabledAsync(FeatureFlagKeys.MobileApp, userId, cancellationToken))
        {
            return (null, AppAuthError.MobileAppUnavailable);
        }

        string token = AppSessionCodes.NewToken();
        CreatedAppSession? created = await statements.Create(userId, AppSessionCodes.Hash(token), client, deviceName,
            clientVersion);
        // Suspended or marked for deletion between the check and the insert.
        return created is null
            ? (null, AppAuthError.AccountSuspended)
            : (new AppSessionResponse(token, created.Id, client, deviceName, created.CreatedAt), null);
    }

    /// <summary>Why an account can't be signed in to, or null when it can.</summary>
    public async Task<AppAuthError?> AccountError(Guid userId)
    {
        AppAccountState? state = await statements.AccountState(userId);
        return state switch
        {
            null => AppAuthError.AccountDeleted,
            { Deleting: true } => AppAuthError.AccountDeleted,
            { Suspended: true } => AppAuthError.AccountSuspended,
            _ => null
        };
    }

    /// <summary>
    /// Native Sign in with Apple from the iOS app. The ID token must be Apple's, for the app's bundle id, and carry the
    /// SHA-256 of <paramref name="nonce"/>; the authorisation code is exchanged for the refresh token Reelshelf must
    /// revoke when the account goes, and must be for the same Apple id. Throws <see cref="AppleAuthException"/> when
    /// Apple doesn't confirm it.
    /// </summary>
    public async Task<ExternalIdentity> VerifyNativeApple(string identityToken, string authorizationCode,
        string nonce, string? fullName, CancellationToken cancellationToken)
    {
        AppleIdToken idToken = await apple.ValidateIdTokenAsync(identityToken, AppSessionCodes.AppleNonceClaim(nonce),
            apple.BundleId, cancellationToken);
        AppleTokenResponse tokens = await apple.ExchangeCodeAsync(authorizationCode, apple.BundleId, redirectUri: null,
            cancellationToken);
        AppleIdToken exchanged = await apple.ValidateIdTokenAsync(tokens.IdToken, nonce: null, apple.BundleId,
            cancellationToken);
        if (!string.Equals(exchanged.Subject, idToken.Subject, StringComparison.Ordinal))
        {
            throw new AppleAuthException("The Apple authorisation code is for a different Apple id");
        }

        string? email = idToken.EmailVerified && !string.IsNullOrWhiteSpace(idToken.Email) ? idToken.Email : null;
        return new ExternalIdentity(
            AuthProvider.Apple,
            idToken.Subject,
            // Apple has no usernames: like the web sign-in, the identity's username is its email, else its subject.
            email ?? idToken.Subject,
            NormalizeFullName(fullName),
            AvatarUrl: null,
            email,
            new ProviderTokens(tokens.AccessToken, tokens.RefreshToken, tokens.ExpiresAt, []));
    }

    /// <summary>
    /// A phone's name as stored: trimmed and cut to <see cref="DeviceSignInService.MaxDeviceNameLength"/> characters (a
    /// phone names itself, so a long name mustn't stop it signing in), or null when blank.
    /// </summary>
    public static string? NormalizeDeviceName(string? name)
    {
        string trimmed = name?.Trim() ?? "";
        return trimmed.Length == 0
            ? null
            : trimmed[..Math.Min(trimmed.Length, DeviceSignInService.MaxDeviceNameLength)].TrimEnd();
    }

    /// <summary>The name Apple gave the app on the first authorisation, trimmed and capped; null when blank.</summary>
    private static string? NormalizeFullName(string? fullName)
    {
        string trimmed = fullName?.Trim() ?? "";
        return trimmed.Length == 0 ? null : trimmed[..Math.Min(trimmed.Length, 100)];
    }

    private ExternalIdentity? ReadIdentity(string? payload)
    {
        if (string.IsNullOrEmpty(payload))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ExternalIdentity>(IdentityProtector.Unprotect(payload));
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or JsonException)
        {
            return null;
        }
    }
}

/// <summary>A redeemed code: the app it was for, and the account (sign-in) or identity (link) it carries.</summary>
public sealed record RedeemedAppCode(string Client, Guid? UserId, ExternalIdentity? Identity);

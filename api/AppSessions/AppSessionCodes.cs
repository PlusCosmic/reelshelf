using System.Security.Cryptography;
using System.Text;

namespace Reelshelf.AppSessions;

/// <summary>The phone apps an app session can be for (V74's <c>client</c>).</summary>
public static class AppClients
{
    public const string Ios = "ios";
    public const string Android = "android";

    public static readonly IReadOnlyList<string> All = [Ios, Android];

    /// <summary>The client a sign-in names, or null when it names none or an unknown one.</summary>
    public static string? Normalize(string? client)
    {
        string trimmed = client?.Trim().ToLowerInvariant() ?? "";
        return All.Contains(trimmed) ? trimmed : null;
    }
}

/// <summary>What a browser sign-in started by an app is for (V74's <c>app_auth_code.intent</c>).</summary>
public static class AppAuthIntents
{
    /// <summary>Sign in to (or create) the account the provider identity belongs to.</summary>
    public const string Login = "login";

    /// <summary>Attach the provider identity to the account the app is already signed in to.</summary>
    public const string Link = "link";

    /// <summary>The intent a sign-in names: login when it names none, null when it names an unknown one.</summary>
    public static string? Normalize(string? intent)
    {
        string trimmed = intent?.Trim().ToLowerInvariant() ?? "";
        return trimmed.Length == 0 ? Login : trimmed is Login or Link ? trimmed : null;
    }
}

/// <summary>
/// The secrets of app sign-in: the opaque <c>rsa_…</c> session token the app keeps, the one-time code the browser
/// hands it, and PKCE (RFC 7636, S256 only) binding that code to the app that started the sign-in. Only SHA-256 hashes
/// of tokens and codes are stored.
/// </summary>
public static class AppSessionCodes
{
    /// <summary>Lets secret scanners recognise a leaked token, and keeps it apart from a device token's <c>rsd_</c>.</summary>
    public const string TokenPrefix = "rsa_";

    /// <summary>How long the code from a browser sign-in can be redeemed for.</summary>
    public static readonly TimeSpan AuthCodeLifetime = TimeSpan.FromSeconds(60);

    private const int SecretBytes = 32;
    private const int MinPkceLength = 43;
    private const int MaxPkceLength = 128;

    public static string NewToken() => TokenPrefix + Base64Url(RandomNumberGenerator.GetBytes(SecretBytes));

    public static string NewAuthCode() => Base64Url(RandomNumberGenerator.GetBytes(SecretBytes));

    public static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));

    /// <summary>Whether a presented bearer is shaped like an app session token, before it is hashed and looked up.</summary>
    public static bool LooksLikeToken(string? token) =>
        token is { Length: > 4 and <= 128 } && token.StartsWith(TokenPrefix, StringComparison.Ordinal);

    /// <summary>Whether a one-time code is shaped like one this API issues.</summary>
    public static bool LooksLikeAuthCode(string? code) =>
        code is { Length: >= 20 and <= 128 } && code.All(IsBase64UrlChar);

    /// <summary>
    /// An S256 <c>code_challenge</c>: BASE64URL(SHA-256(verifier)) without padding, 43 to 128 characters (a SHA-256
    /// is always 43, but RFC 7636's limits are what clients are told).
    /// </summary>
    public static bool IsValidChallenge(string? challenge) =>
        challenge is { Length: >= MinPkceLength and <= MaxPkceLength } && challenge.All(IsBase64UrlChar);

    /// <summary>A <c>code_verifier</c>: 43 to 128 unreserved characters (RFC 7636, section 4.1).</summary>
    public static bool IsValidVerifier(string? verifier) =>
        verifier is { Length: >= MinPkceLength and <= MaxPkceLength } &&
        verifier.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~');

    /// <summary>Whether the verifier answers the challenge, compared in constant time.</summary>
    public static bool VerifierMatches(string? verifier, string challenge)
    {
        if (!IsValidVerifier(verifier))
        {
            return false;
        }

        byte[] expected = Encoding.ASCII.GetBytes(Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier!))));
        byte[] actual = Encoding.ASCII.GetBytes(challenge);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    /// <summary>
    /// What native Sign in with Apple's ID token carries as its nonce: the app hands Apple the lowercase hex SHA-256 of
    /// a random nonce and sends the API the nonce itself, so a token lifted from elsewhere can't be replayed here.
    /// </summary>
    public static string AppleNonceClaim(string nonce) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(nonce)));

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool IsBase64UrlChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_';
}

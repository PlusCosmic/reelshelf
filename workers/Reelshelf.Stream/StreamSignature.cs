using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Reelshelf.Stream;

/// <summary>
/// The URL signature the API makes (<c>api/Playback/StreamSignature.cs</c>, the same function; both test suites pin the
/// same vector): HMAC-SHA256 over the purpose, clip, version and expiry, base64url without padding. A playlist's
/// signature (<see cref="HlsPurpose"/>) can't open a download (<see cref="DownloadPurpose"/>), or the other way round.
/// </summary>
public static class StreamSignature
{
    public const string HlsPurpose = "hls";
    public const string DownloadPurpose = "download";

    public static string Compute(string signingKey, string purpose, Guid clipId, int version, long expiresAtUnixSeconds)
    {
        string payload = string.Create(CultureInfo.InvariantCulture,
            $"{purpose}\n{clipId:D}\n{version}\n{expiresAtUnixSeconds}");
        byte[] mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(signingKey), Encoding.UTF8.GetBytes(payload));
        return Convert.ToBase64String(mac).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>Whether <paramref name="signature"/> is this request's and <paramref name="expires"/> hasn't passed.</summary>
    public static bool IsValid(string signingKey, string purpose, Guid clipId, int version, string? expires,
        string? signature, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(signature) ||
            !long.TryParse(expires, NumberStyles.None, CultureInfo.InvariantCulture, out long expiresAt) ||
            expiresAt <= now.ToUnixTimeSeconds())
        {
            return false;
        }

        byte[] expected = Encoding.ASCII.GetBytes(Compute(signingKey, purpose, clipId, version, expiresAt));
        byte[] given = Encoding.ASCII.GetBytes(signature);
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }
}

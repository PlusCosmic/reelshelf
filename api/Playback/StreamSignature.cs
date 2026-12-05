using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Reelshelf.Playback;

/// <summary>
/// The stream service's URL signature: HMAC-SHA256 under <c>Stream:SigningKey</c> over the purpose, clip, version and
/// expiry, base64url without padding. The service checks it with the same function (its own copy in
/// <c>workers/Reelshelf.Stream/StreamSignature.cs</c>; both test suites pin the same vector). The purpose keeps a
/// playlist's signature from opening a download, and the other way round.
/// </summary>
public static class StreamSignature
{
    /// <summary>The playlist and its segments.</summary>
    public const string HlsPurpose = "hls";

    /// <summary>The H.264 MP4 download.</summary>
    public const string DownloadPurpose = "download";

    public static string Compute(string signingKey, string purpose, Guid clipId, int version, long expiresAtUnixSeconds)
    {
        string payload = string.Create(CultureInfo.InvariantCulture,
            $"{purpose}\n{clipId:D}\n{version}\n{expiresAtUnixSeconds}");
        byte[] mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(signingKey), Encoding.UTF8.GetBytes(payload));
        return Convert.ToBase64String(mac).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}

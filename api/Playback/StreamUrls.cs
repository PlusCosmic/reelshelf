using System.Globalization;
using Microsoft.Extensions.Options;
using Reelshelf.Video;

namespace Reelshelf.Playback;

/// <summary>
/// Signed URLs on the stream service (<see cref="StreamOptions"/>): a clip version's HLS playlist, handed out after the
/// AV1 file wherever sources are, and its H.264 MP4 download. Null while the service isn't configured.
/// </summary>
public sealed class StreamUrls(IOptions<StreamOptions> options, TimeProvider timeProvider)
{
    public const string HlsType = "application/vnd.apple.mpegurl";

    /// <summary>How long a playlist URL, and every segment URL inside it, works.</summary>
    public static readonly TimeSpan PlaylistLifetime = TimeSpan.FromHours(6);

    /// <summary>How long a download URL works; it is checked when the download starts.</summary>
    public static readonly TimeSpan DownloadLifetime = TimeSpan.FromHours(1);

    public bool IsConfigured => options.Value.IsPlaybackConfigured;

    public string? Playlist(ClipVideoRef video) =>
        Signed(video, "index.m3u8", StreamSignature.HlsPurpose, PlaylistLifetime);

    public string? Download(ClipVideoRef video, string fileName) =>
        Signed(video, "download.mp4", StreamSignature.DownloadPurpose, DownloadLifetime) is { } url
            ? $"{url}&filename={Uri.EscapeDataString(fileName)}"
            : null;

    private string? Signed(ClipVideoRef video, string file, string purpose, TimeSpan lifetime)
    {
        StreamOptions current = options.Value;
        if (!current.IsPlaybackConfigured)
        {
            return null;
        }

        long expires = (timeProvider.GetUtcNow() + lifetime).ToUnixTimeSeconds();
        string signature = StreamSignature.Compute(current.SigningKey!, purpose, video.VideoId, video.VideoVersion, expires);
        return string.Create(CultureInfo.InvariantCulture,
            $"{current.BaseUrl!.Trim().TrimEnd('/')}/clips/{video.VideoId:D}/v{video.VideoVersion}/{file}?exp={expires}&sig={signature}");
    }
}

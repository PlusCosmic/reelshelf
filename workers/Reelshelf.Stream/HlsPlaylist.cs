using System.Globalization;
using System.Text;

namespace Reelshelf.Stream;

/// <summary>
/// The complete VOD playlist of a clip version, answered before anything is encoded so the whole timeline is seekable
/// at once: <see cref="StreamSettings.SegmentDurationSeconds"/> segments, the last one the exact remainder.
/// </summary>
public static class HlsPlaylist
{
    /// <summary>A tail shorter than this joins the segment before it rather than being one of its own.</summary>
    public const double MinTailSeconds = 0.05;

    public static int SegmentCount(double durationSeconds, int segmentSeconds) =>
        Math.Max(1, (int)Math.Ceiling((durationSeconds - MinTailSeconds) / segmentSeconds));

    public static double SegmentLength(int index, double durationSeconds, int segmentSeconds)
    {
        int count = SegmentCount(durationSeconds, segmentSeconds);
        return index < count - 1
            ? segmentSeconds
            : Math.Max(0.001, durationSeconds - (double)segmentSeconds * (count - 1));
    }

    public static string SegmentName(int index) => string.Create(CultureInfo.InvariantCulture, $"seg_{index:D5}.ts");

    /// <summary>The playlist, each segment URL carrying <paramref name="query"/> (the request's own <c>exp</c> and <c>sig</c>).</summary>
    public static string Build(double durationSeconds, int segmentSeconds, string query)
    {
        int count = SegmentCount(durationSeconds, segmentSeconds);
        double longest = Enumerable.Range(0, count).Max(index => SegmentLength(index, durationSeconds, segmentSeconds));
        int target = Math.Max(segmentSeconds, (int)Math.Round(longest, MidpointRounding.AwayFromZero));
        StringBuilder playlist = new();
        playlist.Append("#EXTM3U\n");
        playlist.Append("#EXT-X-VERSION:3\n");
        playlist.Append("#EXT-X-PLAYLIST-TYPE:VOD\n");
        playlist.Append("#EXT-X-INDEPENDENT-SEGMENTS\n");
        playlist.Append(CultureInfo.InvariantCulture, $"#EXT-X-TARGETDURATION:{target}\n");
        playlist.Append("#EXT-X-MEDIA-SEQUENCE:0\n");
        for (int index = 0; index < count; index++)
        {
            playlist.Append(CultureInfo.InvariantCulture,
                $"#EXTINF:{SegmentLength(index, durationSeconds, segmentSeconds):0.000},\n");
            playlist.Append(SegmentName(index)).Append(query).Append('\n');
        }

        playlist.Append("#EXT-X-ENDLIST\n");
        return playlist.ToString();
    }
}

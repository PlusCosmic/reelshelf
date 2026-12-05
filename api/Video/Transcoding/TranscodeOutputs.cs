using System.Text.Json;
using System.Text.RegularExpressions;

namespace Reelshelf.Video.Transcoding;

/// <summary>
/// What the clip needs from a completion's <c>outputs</c> (<c>{"codecs": "...", "width": 1920, "height": 1080,
/// "fps": 60, "files": [...]}</c>): the codecs, size and rounded frame rate for its playback source. The rest stays on
/// the run as reported. A value that is missing or doesn't look right is left null rather than failing the report: the
/// clip still plays as plain <c>video/mp4</c>, and a worker too old to report <c>fps</c> leaves it to the metadata
/// backfill.
/// </summary>
public sealed partial record TranscodeOutputs(string? Codecs, int? Height, int? Width = null, int? Fps = null)
{
    public const int MaxCodecsLength = 128;
    public const int MaxHeight = 8640;
    public const int MaxWidth = 15360;
    public const int MaxFps = 1000;

    public static TranscodeOutputs From(JsonElement? outputs)
    {
        if (outputs is not { ValueKind: JsonValueKind.Object } value)
        {
            return new TranscodeOutputs(null, null);
        }

        string? codecs = value.TryGetProperty("codecs", out JsonElement codecsValue) &&
                         codecsValue.ValueKind == JsonValueKind.String
            ? NormalizeCodecs(codecsValue.GetString())
            : null;
        return new TranscodeOutputs(codecs, PositiveInt(value, "height", MaxHeight), PositiveInt(value, "width", MaxWidth),
            PositiveInt(value, "fps", MaxFps));
    }

    private static int? PositiveInt(JsonElement value, string name, int max) =>
        value.TryGetProperty(name, out JsonElement number) &&
        number.ValueKind == JsonValueKind.Number &&
        number.TryGetInt32(out int parsed) && parsed > 0 && parsed <= max
            ? parsed
            : null;

    /// <summary>
    /// An RFC 6381 codecs list such as <c>av01.0.08M.08,opus</c>, without spaces. It goes inside the quotes of a
    /// MIME type parameter, so anything beyond letters, digits and <c>. + -</c> between the commas is refused.
    /// </summary>
    public static string? NormalizeCodecs(string? codecs)
    {
        if (codecs is null)
        {
            return null;
        }

        string normalized = string.Join(',', codecs.Split(',').Select(codec => codec.Trim()));
        return normalized.Length <= MaxCodecsLength && CodecsPattern().IsMatch(normalized) ? normalized : null;
    }

    [GeneratedRegex(@"^[A-Za-z0-9.+\-]+(,[A-Za-z0-9.+\-]+)*$")]
    private static partial Regex CodecsPattern();
}

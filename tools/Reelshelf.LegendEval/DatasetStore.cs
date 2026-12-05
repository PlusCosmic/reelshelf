using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Reelshelf.ApexLegends.LegendDetection;

namespace Reelshelf.LegendEvalCli;

public sealed record EvalDataset(
    DateTimeOffset SyncedAt,
    string Source,
    List<DatasetClip> Clips);

public sealed record DatasetClip(
    Guid ClipId,
    string Title,
    int? LengthSeconds,
    string? VideoUrl,
    List<string> FrameUrls,
    string? PlayerLegend,
    List<string> TeammateLegends,
    string Split,
    bool InQuick);

/// <summary>
/// Loads, syncs, and deterministically splits the labelled clip dataset into <c>dev</c> (~80%),
/// <c>holdout</c> (~20%), and a stratified <c>quick</c> subset drawn strictly from <c>dev</c>.
/// </summary>
public static class DatasetStore
{
    public const string DevSplit = "dev";
    public const string HoldoutSplit = "holdout";
    public const string QuickSplit = "quick";
    public const string AllSplit = "all";

    public const int QuickPerLegend = 3;
    public const int QuickUnidentifiable = 8;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) }
    };

    public static string DatasetPath(string cacheDir) => Path.Combine(cacheDir, "dataset.json");

    public static async Task<EvalDataset> SyncFromRemoteAsync(
        Uri baseUrl,
        string token,
        string cacheDir,
        CancellationToken cancellationToken)
    {
        using HttpClient client = new() { Timeout = TimeSpan.FromMinutes(2) };
        Uri endpoint = new(baseUrl, "/api/legend-detection/eval-dataset");
        using HttpRequestMessage request = new(HttpMethod.Get, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
        string raw = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Fetching eval dataset from {endpoint} returned {(int)response.StatusCode}: {raw}",
                null,
                response.StatusCode);
        }

        List<RawClip> clips = ParseExportJson(raw);
        EvalDataset dataset = BuildDataset(clips, endpoint.ToString());
        await SaveAsync(dataset, cacheDir, cancellationToken);
        return dataset;
    }

    public static async Task<EvalDataset> ImportFromFileAsync(
        string jsonPath,
        string cacheDir,
        CancellationToken cancellationToken)
    {
        string raw = await File.ReadAllTextAsync(jsonPath, cancellationToken);
        List<RawClip> clips = ParseExportJson(raw);
        EvalDataset dataset = BuildDataset(clips, Path.GetFullPath(jsonPath));
        await SaveAsync(dataset, cacheDir, cancellationToken);
        return dataset;
    }

    public static async Task<EvalDataset> LoadAsync(string cacheDir, CancellationToken cancellationToken)
    {
        string path = DatasetPath(cacheDir);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"No cached dataset at '{path}'. Run 'sync --base-url ... --token ...' or 'sync --from-file ...' first.",
                path);
        }

        string raw = await File.ReadAllTextAsync(path, cancellationToken);
        return JsonSerializer.Deserialize<EvalDataset>(raw, JsonOptions)
               ?? throw new JsonException($"Dataset at '{path}' was empty");
    }

    public static async Task SaveAsync(EvalDataset dataset, string cacheDir, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(cacheDir);
        string path = DatasetPath(cacheDir);
        string temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(dataset, JsonOptions), cancellationToken);
        File.Move(temp, path, overwrite: true);
    }

    public static List<DatasetClip> SelectSplit(EvalDataset dataset, string split, int? limit = null)
    {
        string normalized = split.Trim().ToLowerInvariant();
        IEnumerable<DatasetClip> selected = normalized switch
        {
            QuickSplit => dataset.Clips.Where(clip => clip.InQuick),
            DevSplit => dataset.Clips.Where(clip => clip.Split == DevSplit),
            HoldoutSplit => dataset.Clips.Where(clip => clip.Split == HoldoutSplit),
            AllSplit => dataset.Clips,
            _ => throw new ArgumentException(
                $"Unknown split '{split}'; expected one of {QuickSplit}, {DevSplit}, {HoldoutSplit}, {AllSplit}")
        };

        List<DatasetClip> ordered = selected.OrderBy(clip => StableOrderKey(clip.ClipId)).ToList();
        return limit is { } max ? ordered.Take(max).ToList() : ordered;
    }

    /// <summary>
    /// Accepts either <c>GET /api/legend-detection/eval-dataset</c> JSON or browser-saved
    /// <c>GET /api/legend-detection/clips</c> JSON (filtering to labelled clips).
    /// </summary>
    internal static List<RawClip> ParseExportJson(string raw)
    {
        using JsonDocument doc = JsonDocument.Parse(raw);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("Expected a JSON array of clips");
        }

        List<RawClip> clips = [];
        foreach (JsonElement item in doc.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("clip_id", out JsonElement idEl)
                || !Guid.TryParse(idEl.GetString(), out Guid clipId))
            {
                continue;
            }

            string title = item.TryGetProperty("title", out JsonElement titleEl) && titleEl.ValueKind == JsonValueKind.String
                ? titleEl.GetString() ?? "Untitled"
                : "Untitled";

            int? lengthSeconds = item.TryGetProperty("length_seconds", out JsonElement lenEl)
                                 && lenEl.ValueKind == JsonValueKind.Number
                ? lenEl.GetInt32()
                : null;

            List<string> frameUrls = [];
            if (item.TryGetProperty("frame_urls", out JsonElement framesEl) && framesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement frame in framesEl.EnumerateArray())
                {
                    if (frame.ValueKind == JsonValueKind.String && frame.GetString() is { Length: > 0 } url)
                    {
                        frameUrls.Add(url);
                    }
                }
            }

            // Support both eval-dataset (video_url) and review-clips (sources[0].src) shapes.
            string? videoUrl = null;
            if (item.TryGetProperty("video_url", out JsonElement videoUrlEl) && videoUrlEl.ValueKind == JsonValueKind.String)
            {
                videoUrl = videoUrlEl.GetString();
            }
            else if (item.TryGetProperty("sources", out JsonElement sourcesEl) && sourcesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement source in sourcesEl.EnumerateArray())
                {
                    if (source.TryGetProperty("src", out JsonElement srcEl) && srcEl.ValueKind == JsonValueKind.String)
                    {
                        videoUrl = srcEl.GetString();
                        break;
                    }
                }
            }

            // Support both flat eval-dataset (player_legend) and nested review-clips (label.player_legend).
            string? playerLegend;
            List<string> teammateLegends = [];
            if (item.TryGetProperty("label", out JsonElement labelEl))
            {
                if (labelEl.ValueKind != JsonValueKind.Object)
                {
                    // Review-clips export includes unlabelled clips; skip them.
                    continue;
                }

                playerLegend = labelEl.TryGetProperty("player_legend", out JsonElement pl) && pl.ValueKind == JsonValueKind.String
                    ? ApexLegendNames.Canonicalize(pl.GetString())
                    : null;
                if (labelEl.TryGetProperty("teammate_legends", out JsonElement tl) && tl.ValueKind == JsonValueKind.Array)
                {
                    teammateLegends.AddRange(tl.EnumerateArray()
                        .Where(e => e.ValueKind == JsonValueKind.String)
                        .Select(e => ApexLegendNames.Canonicalize(e.GetString()))
                        .OfType<string>());
                }
            }
            else if (item.TryGetProperty("player_legend", out JsonElement flatLegendEl))
            {
                playerLegend = flatLegendEl.ValueKind == JsonValueKind.String
                    ? ApexLegendNames.Canonicalize(flatLegendEl.GetString())
                    : null;
                if (item.TryGetProperty("teammate_legends", out JsonElement tl) && tl.ValueKind == JsonValueKind.Array)
                {
                    teammateLegends.AddRange(tl.EnumerateArray()
                        .Where(e => e.ValueKind == JsonValueKind.String)
                        .Select(e => ApexLegendNames.Canonicalize(e.GetString()))
                        .OfType<string>());
                }
            }
            else
            {
                continue;
            }

            clips.Add(new RawClip(clipId, title, lengthSeconds, videoUrl, frameUrls, playerLegend, teammateLegends));
        }

        return clips;
    }

    /// <summary>
    /// Assigns each clip deterministically to <c>dev</c> (~80%) or <c>holdout</c> (~20%) stratified by legend,
    /// using a SHA-256 bucket of <c>clipId</c> so newly added clips never shift existing clips' split assignments.
    /// Then selects a stratified <c>quick</c> subset strictly from <c>dev</c>.
    /// </summary>
    internal static EvalDataset BuildDataset(List<RawClip> rawClips, string source)
    {
        Dictionary<Guid, string> splits = [];
        HashSet<Guid> quickIds = [];

        foreach (IGrouping<string, RawClip> group in rawClips.GroupBy(c => c.PlayerLegend ?? "__unidentifiable__"))
        {
            List<RawClip> ordered = group.OrderBy(c => StableOrderKey(c.ClipId)).ToList();
            List<RawClip> devInGroup = [];

            foreach (RawClip clip in ordered)
            {
                // Keep rare legends (< 5 clips) in dev so training/dev always sees them; otherwise 20% holdout by hash.
                bool isHoldout = ordered.Count >= 5 && StableBucket(clip.ClipId, 100) < 20;
                string split = isHoldout ? HoldoutSplit : DevSplit;
                splits[clip.ClipId] = split;
                if (split == DevSplit)
                {
                    devInGroup.Add(clip);
                }
            }

            int quickCap = group.Key == "__unidentifiable__" ? QuickUnidentifiable : QuickPerLegend;
            foreach (RawClip clip in devInGroup.Take(quickCap))
            {
                quickIds.Add(clip.ClipId);
            }
        }

        List<DatasetClip> clips = rawClips
            .OrderBy(c => c.ClipId)
            .Select(c => new DatasetClip(
                c.ClipId,
                c.Title,
                c.LengthSeconds,
                c.VideoUrl,
                c.FrameUrls,
                c.PlayerLegend,
                c.TeammateLegends,
                splits[c.ClipId],
                quickIds.Contains(c.ClipId)))
            .ToList();

        return new EvalDataset(DateTimeOffset.UtcNow, source, clips);
    }

    internal static ulong StableOrderKey(Guid clipId)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"reelshelf-eval-v1:{clipId:D}"));
        return BinaryPrimitives.ReadUInt64BigEndian(hash);
    }

    private static int StableBucket(Guid clipId, int modulus)
    {
        return (int)(StableOrderKey(clipId) % (ulong)modulus);
    }

    internal sealed record RawClip(
        Guid ClipId,
        string Title,
        int? LengthSeconds,
        string? VideoUrl,
        List<string> FrameUrls,
        string? PlayerLegend,
        List<string> TeammateLegends);
}

using System.Text.Json;
using Microsoft.Extensions.AI;
using Reelshelf.ClipSearch;
using Xunit;

namespace Reelshelf.Test.ClipSearch;

/// <summary>Reading a search into filters and a phrase, against a fake model.</summary>
public class ClipQueryParserTests
{
    private static readonly ClipQueryGame CallOfDuty = new(Guid.NewGuid(), "Call of Duty");
    private static readonly ClipQueryGame Apex = new(Guid.NewGuid(), "Apex Legends");
    private static readonly IReadOnlyList<ClipQueryGame> Games = [CallOfDuty, Apex];

    [Fact]
    public async Task ParseAsync_SendsTodayTheGamesAndTheSearch_WithTheSchema()
    {
        RecordingChatClient chat = new($$"""
            {"start_date":"2025-01-01","end_date":"2025-12-31","game_ids":["{{CallOfDuty.Id}}"],
             "mood_tags":["funny"],"people":[],"phrase":null}
            """);
        ClipQueryParserResources resources = new();
        ChatClientClipQueryParser parser = new(chat, resources);

        ClipQueryFilters filters = await parser.ParseAsync(
            new ClipQueryInput("  clips from 2025 playing cod where something funny happened ", new DateOnly(2026, 11, 11),
                Games),
            CancellationToken.None);

        Assert.Equal(new DateOnly(2025, 1, 1), filters.StartDate);
        Assert.Equal(new DateOnly(2025, 12, 31), filters.EndDate);
        Assert.Equal([CallOfDuty.Id], filters.GameCategoryIds);
        Assert.Equal(["funny"], filters.MoodTags);
        Assert.Empty(filters.People);
        Assert.Null(filters.Phrase);

        Assert.Equal(ChatRole.System, chat.Messages![0].Role);
        Assert.Equal(resources.Prompt, chat.Messages[0].Text);
        string message = chat.Messages[1].Text;
        Assert.Contains("Today: Wednesday 11 November 2026 (2026-11-11)", message);
        Assert.Contains($"- {CallOfDuty.Id}: Call of Duty", message);
        Assert.Contains($"- {Apex.Id}: Apex Legends", message);
        Assert.Contains("\"\"\"\nclips from 2025 playing cod where something funny happened\n\"\"\"", message.ReplaceLineEndings("\n"));
        ChatResponseFormatJson format = Assert.IsType<ChatResponseFormatJson>(chat.Options!.ResponseFormat);
        Assert.Equal("clip_search", format.SchemaName);

        // An empty library tells the model there are no games yet.
        string emptyGamesMessage = new ClipQueryInput("funny", new DateOnly(2026, 11, 11), []).ToMessage();
        Assert.Contains("Games in the library: none yet.", emptyGamesMessage);

        // The schema's mood tags and prompt stay in step with the summaries' fixed list.
        List<string> schemaTags = resources.ResponseSchema.GetProperty("properties").GetProperty("mood_tags")
            .GetProperty("items").GetProperty("enum").EnumerateArray().Select(tag => tag.GetString()!).ToList();
        Assert.Equal(Reelshelf.ClipSummary.ClipMoodTags.All, schemaTags);
        Assert.All(schemaTags, tag => Assert.Contains($"`{tag}`", resources.Prompt));
    }

    [Fact]
    public void ParseAndClean_NormalizeDatesGamesTagsPeopleAndCaps()
    {
        Guid someoneElsesGame = Guid.NewGuid();
        ClipQueryFilters parsed = ClipQueryFilters.Parse($$"""
            {"start_date":"2026-10-31","end_date":"2026-10-01",
             "game_ids":["{{Apex.Id}}","{{someoneElsesGame}}","not a guid","{{Apex.Id}}"],
             "mood_tags":["Clutch","sad","funny"],"people":[" Sam ","sam","", "Jake"],"phrase":"  falling off the map "}
            """, Games);

        // Backwards dates are swapped rather than matching nothing.
        Assert.Equal(new DateOnly(2026, 10, 1), parsed.StartDate);
        Assert.Equal(new DateOnly(2026, 10, 31), parsed.EndDate);
        Assert.Equal([Apex.Id], parsed.GameCategoryIds);
        // In the fixed list's order, whatever order the model gave.
        Assert.Equal(["funny", "clutch"], parsed.MoodTags);
        Assert.Equal(["Sam", "Jake"], parsed.People);
        Assert.Equal("falling off the map", parsed.Phrase);

        ClipQueryFilters badDates = ClipQueryFilters.Parse("""
            {"start_date":"last month","end_date":"2026-02-30","game_ids":[],"mood_tags":[],"people":[],"phrase":"  "}
            """, Games);
        Assert.Null(badDates.StartDate);
        Assert.Null(badDates.EndDate);
        Assert.Empty(badDates.GameCategoryIds);
        Assert.Null(badDates.Phrase);

        ClipQueryFilters cleaned = ClipQueryFilters.Clean(null, null, [Guid.Empty, Apex.Id, Apex.Id], null,
            Enumerable.Range(0, 10).Select(i => $"Friend {i}"), new string('a', 500));
        Assert.Equal([Apex.Id], cleaned.GameCategoryIds);
        Assert.Equal(ClipQueryFilters.MaxPeople, cleaned.People.Count);
        Assert.Equal(ClipQueryFilters.MaxPhraseLength, cleaned.Phrase!.Length);
        Assert.Empty(cleaned.MoodTags);
    }

    [Fact]
    public void Parse_ThrowsOnAnAnswerThatIsntTheSchema()
    {
        Assert.ThrowsAny<JsonException>(() => ClipQueryFilters.Parse("not json", Games));
        Assert.ThrowsAny<JsonException>(() => ClipQueryFilters.Parse("null", Games));
    }

    [Fact]
    public void Days_StartAtMidnightWhereTheSearcherIs()
    {
        TimeZoneInfo london = ClipSearchService.FindTimeZone("Europe/London");
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.FromHours(1)),
            ClipSearchService.StartOfDay(new DateOnly(2026, 7, 1), london));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            ClipSearchService.StartOfDay(new DateOnly(2026, 12, 1), london));
        Assert.Null(ClipSearchService.StartOfDay(null, london));
        Assert.Same(TimeZoneInfo.Utc, ClipSearchService.FindTimeZone("Not/AZone"));
        Assert.Same(TimeZoneInfo.Utc, ClipSearchService.FindTimeZone(null));

        // DST spring-forward at midnight (America/Havana jumps 00:00 -> 01:00 on 2026-03-08).
        TimeZoneInfo havana = ClipSearchService.FindTimeZone("America/Havana");
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 1, 0, 0, TimeSpan.FromHours(-4)),
            ClipSearchService.StartOfDay(new DateOnly(2026, 3, 8), havana));
    }

    [Fact]
    public void ReasoningEffort_MapsTheSettingsSpelling()
    {
        (string? Setting, ReasoningEffort? Expected)[] cases =
        [
            ("none", ReasoningEffort.None),
            ("minimal", ReasoningEffort.None),
            ("low", ReasoningEffort.Low),
            (" Medium ", ReasoningEffort.Medium),
            ("high", ReasoningEffort.High),
            ("xhigh", ReasoningEffort.ExtraHigh),
            (null, null),
            ("", null),
            ("loud", null)
        ];

        foreach ((string? setting, ReasoningEffort? expected) in cases)
        {
            Assert.Equal(expected, ClipQueryParserFactory.ToReasoningEffort(setting));
        }
    }

    private sealed class RecordingChatClient(string responseText) : IChatClient
    {
        public List<ChatMessage>? Messages { get; private set; }
        public ChatOptions? Options { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Messages = messages.ToList();
            Options = options;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, responseText)));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public object? GetService(Type serviceType, object? serviceKey = null)
        {
            return null;
        }

        public void Dispose()
        {
        }
    }
}

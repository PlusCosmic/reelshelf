using Dapper;
using Npgsql;
using Reelshelf.ApexLegends.LegendDetection;
using Reelshelf.Core;
using Xunit;

namespace Reelshelf.Test.ApexLegends;

/// <summary>
/// Runs the baseline page's bulk label save against a real Postgres. Temporary tables with the columns it touches
/// stand in for <c>clip</c> and <c>legend_detection_label</c>, and shadow any real ones for this connection.
/// </summary>
public class PlayerLabelStorageTests
{
    [PostgresFact]
    public async Task SetPlayerLabels_UpsertsTheOwnersLegend_KeepsTeammates_AndSkipsMissingClips()
    {
        await using NpgsqlDataSource dataSource = ReelshelfDataSource.Create(PostgresFactAttribute.ConnectionString!);
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync("""
            CREATE TEMP TABLE clip (id uuid PRIMARY KEY);
            CREATE TEMP TABLE legend_detection_label (
                clip_id uuid PRIMARY KEY REFERENCES clip(id) ON DELETE CASCADE,
                player_legend text,
                teammate_legends text[] NOT NULL DEFAULT '{}',
                labelled_by uuid,
                labelled_at timestamptz NOT NULL DEFAULT now(),
                legend_labelled_at timestamptz DEFAULT now(),
                apex_map text,
                apex_map_labelled_at timestamptz,
                apex_mode text,
                apex_mode_labelled_at timestamptz
            );
            """);

        Guid labelled = Guid.NewGuid();
        Guid unlabelled = Guid.NewGuid();
        Guid mapOnly = Guid.NewGuid();
        Guid deleted = Guid.NewGuid();
        Guid admin = Guid.NewGuid();
        await connection.ExecuteAsync("INSERT INTO clip (id) VALUES (@Labelled), (@Unlabelled), (@MapOnly)",
            new { Labelled = labelled, Unlabelled = unlabelled, MapOnly = mapOnly });
        await connection.ExecuteAsync("""
            INSERT INTO legend_detection_label (clip_id, player_legend, teammate_legends)
            VALUES (@ClipId, 'Wraith', ARRAY['Lifeline', 'Octane'])
            """, new { ClipId = labelled });

        LegendDetectionStatements statements = new(connection);
        int saved = await statements.SetPlayerLabelsAsync(
            [labelled, unlabelled, deleted], ["Valkyrie", null, "Ash"], admin);

        Assert.Equal(2, saved);
        List<LabelRow> rows = (await connection.QueryAsync<LabelRow>(
            """
            SELECT clip_id AS ClipId, player_legend AS PlayerLegend, teammate_legends AS TeammateLegends,
                   labelled_by AS LabelledBy, legend_labelled_at AS LegendLabelledAt,
                   apex_map AS ApexMap, apex_map_labelled_at AS ApexMapLabelledAt,
                   apex_mode AS ApexMode, apex_mode_labelled_at AS ApexModeLabelledAt
            FROM legend_detection_label
            """)).ToList();
        Assert.Equal(2, rows.Count);
        LabelRow corrected = rows.Single(row => row.ClipId == labelled);
        Assert.Equal("Valkyrie", corrected.PlayerLegend);
        Assert.Equal(["Lifeline", "Octane"], corrected.TeammateLegends);
        Assert.Equal(admin, corrected.LabelledBy);
        Assert.NotNull(corrected.LegendLabelledAt);
        LabelRow cantTell = rows.Single(row => row.ClipId == unlabelled);
        Assert.Null(cantTell.PlayerLegend);
        Assert.NotNull(cantTell.LegendLabelledAt);
        Assert.Empty(cantTell.TeammateLegends);

        // Labelling map/mode on a clip without a legend label keeps legend_labelled_at null, and never overwrites
        // existing legend labels on already-labelled clips.
        Assert.Equal(2, await statements.SetMapLabelsAsync([labelled, mapOnly, deleted], ["worlds_edge", "olympus", "e_district"], admin));
        Assert.Equal(1, await statements.SetModeLabelsAsync([mapOnly], ["battle_royale_ranked"], admin));

        rows = (await connection.QueryAsync<LabelRow>(
            """
            SELECT clip_id AS ClipId, player_legend AS PlayerLegend, teammate_legends AS TeammateLegends,
                   labelled_by AS LabelledBy, legend_labelled_at AS LegendLabelledAt,
                   apex_map AS ApexMap, apex_map_labelled_at AS ApexMapLabelledAt,
                   apex_mode AS ApexMode, apex_mode_labelled_at AS ApexModeLabelledAt
            FROM legend_detection_label
            """)).ToList();
        LabelRow mapOnlyRow = rows.Single(row => row.ClipId == mapOnly);
        Assert.Null(mapOnlyRow.LegendLabelledAt);
        Assert.Equal("olympus", mapOnlyRow.ApexMap);
        Assert.NotNull(mapOnlyRow.ApexMapLabelledAt);
        Assert.Equal("battle_royale_ranked", mapOnlyRow.ApexMode);
        Assert.NotNull(mapOnlyRow.ApexModeLabelledAt);

        // Clearing legend deletes a legend-only row, while clearing map preserves mode until the last field is gone.
        Assert.Equal(1, await statements.DeleteLabelsAsync([unlabelled, deleted]));
        Assert.Equal(1, await statements.ClearMapLabelsAsync([mapOnly]));
        Assert.Equal(2, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM legend_detection_label"));
        Assert.Equal(1, await statements.ClearModeLabelsAsync([mapOnly]));
        Assert.Equal([labelled], await connection.QueryAsync<Guid>("SELECT clip_id FROM legend_detection_label"));
    }

    [PostgresFact]
    public async Task V75Migration_BackfillsMapAndModeFromGeminiRawResponse_AndPreservesLegendLabels()
    {
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        string schema = $"apex_map_mode_migration_{Guid.NewGuid():N}";
        await using (NpgsqlConnection admin = new(PostgresFactAttribute.ConnectionString))
        {
            await admin.OpenAsync();
            await admin.ExecuteAsync($"CREATE SCHEMA {schema}");
        }

        await using NpgsqlDataSource dataSource = ReelshelfDataSource.Create(
            $"{PostgresFactAttribute.ConnectionString};Search Path={schema}");
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync();
        try
        {
            await connection.ExecuteAsync("""
                CREATE TABLE app_user (id uuid PRIMARY KEY);
                CREATE TABLE clip (id uuid PRIMARY KEY);
                """);
            foreach (string migration in new[] { "V26__legend_detection_run.sql", "V29__legend_detection_label.sql" })
            {
                await connection.ExecuteAsync(
                    await File.ReadAllTextAsync(Reelshelf.Test.Video.TestClipSchema.MigrationPath(migration)));
            }

            Guid clipId = Guid.NewGuid();
            DateTime originalLabelledAt = new(2026, 1, 15, 12, 30, 0, DateTimeKind.Utc);
            await connection.ExecuteAsync("INSERT INTO clip (id) VALUES (@ClipId)", new { ClipId = clipId });
            await connection.ExecuteAsync(
                "INSERT INTO legend_detection_label (clip_id, player_legend, labelled_at) VALUES (@ClipId, 'Horizon', @LabelledAt)",
                new { ClipId = clipId, LabelledAt = originalLabelledAt });

            Guid geminiRun = Guid.NewGuid();
            Guid openaiRun = Guid.NewGuid();
            const string geminiRaw = """
                {
                  "answers": {
                    "hud_detected": { "type": "noul", "noul": 0.99 },
                    "legend": { "type": "choice", "choice": "Horizon", "probabilities": { "Horizon": 0.97 } },
                    "apex_map": { "type": "choice", "choice": "worlds_edge", "probabilities": { "worlds_edge": 0.93 } },
                    "apex_mode": { "type": "choice", "choice": "battle_royale_ranked", "confidence": 0.88 }
                  }
                }
                """;
            await connection.ExecuteAsync("""
                INSERT INTO legend_detection_run (id, clip_id, trigger, provider, model, status, raw_response)
                VALUES
                    (@GeminiRun, @ClipId, 'auto', 'gemini-decisions-hybrid', 'gemini-decision-2', 'succeeded', @GeminiRaw),
                    (@OpenAiRun, @ClipId, 'manual', 'openai', 'gpt-6-luna', 'succeeded', '{"hud_detected":true}')
                """, new { GeminiRun = geminiRun, OpenAiRun = openaiRun, ClipId = clipId, GeminiRaw = geminiRaw });

            await connection.ExecuteAsync(
                await File.ReadAllTextAsync(
                    Reelshelf.Test.Video.TestClipSchema.MigrationPath("V75__apex_map_and_mode.sql")));

            (string? Map, float? MapConf, string? Mode, float? ModeConf) gemini =
                await connection.QuerySingleAsync<(string?, float?, string?, float?)>(
                    "SELECT apex_map, apex_map_confidence, apex_mode, apex_mode_confidence FROM legend_detection_run WHERE id = @Id",
                    new { Id = geminiRun });
            Assert.Equal("worlds_edge", gemini.Map);
            Assert.Equal(0.93f, gemini.MapConf!.Value, 3);
            Assert.Equal("battle_royale_ranked", gemini.Mode);
            Assert.Equal(0.88f, gemini.ModeConf!.Value, 3);

            (string? Map, string? Mode) openai = await connection.QuerySingleAsync<(string?, string?)>(
                "SELECT apex_map, apex_mode FROM legend_detection_run WHERE id = @Id",
                new { Id = openaiRun });
            Assert.Null(openai.Map);
            Assert.Null(openai.Mode);

            DateTime? legendLabelledAt = await connection.ExecuteScalarAsync<DateTime?>(
                "SELECT legend_labelled_at FROM legend_detection_label WHERE clip_id = @ClipId",
                new { ClipId = clipId });
            Assert.Equal(originalLabelledAt, legendLabelledAt);

            // Inserts omitting legend_labelled_at after migration still default to now().
            Guid clip2 = Guid.NewGuid();
            await connection.ExecuteAsync("INSERT INTO clip (id) VALUES (@ClipId)", new { ClipId = clip2 });
            await connection.ExecuteAsync(
                "INSERT INTO legend_detection_label (clip_id, player_legend) VALUES (@ClipId, 'Wraith')",
                new { ClipId = clip2 });
            Assert.NotNull(await connection.ExecuteScalarAsync<DateTime?>(
                "SELECT legend_labelled_at FROM legend_detection_label WHERE clip_id = @ClipId",
                new { ClipId = clip2 }));
        }
        finally
        {
            await connection.ExecuteAsync($"DROP SCHEMA {schema} CASCADE");
        }
    }

    private sealed class LabelRow
    {
        public Guid ClipId { get; set; }
        public string? PlayerLegend { get; set; }
        public string[] TeammateLegends { get; set; } = [];
        public Guid? LabelledBy { get; set; }
        public DateTimeOffset? LegendLabelledAt { get; set; }
        public string? ApexMap { get; set; }
        public DateTimeOffset? ApexMapLabelledAt { get; set; }
        public string? ApexMode { get; set; }
        public DateTimeOffset? ApexModeLabelledAt { get; set; }
    }
}

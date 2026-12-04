using Dapper;
using Npgsql;
using Reelshelf.Core;
using Reelshelf.Test.Video;
using Xunit;

namespace Reelshelf.Test.Plans;

/// <summary>Runs the plan's minute and clip usage queries against a real Postgres, on the V46 and V71 migrations.</summary>
public class ClipUsageStatementsTests
{
    [PostgresFact]
    public async Task ClipsAndCreations_AreCountedInSeconds_AndOldCreationsForgotten()
    {
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        string schema = $"plan_test_{Guid.NewGuid():N}";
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
            await connection.ExecuteAsync("CREATE TABLE app_user (id uuid PRIMARY KEY)");
            await TestClipSchema.CreateAsync(connection);
            await connection.ExecuteAsync(
                await File.ReadAllTextAsync(TestClipSchema.MigrationPath("V46__clip_creation.sql")));
            await connection.ExecuteAsync(
                await File.ReadAllTextAsync(TestClipSchema.MigrationPath("V71__clip_creation_length_seconds.sql")));
            await RunAsync(connection, new ClipsStatements(dataSource.CreateConnection()));
        }
        finally
        {
            await connection.ExecuteAsync($"DROP SCHEMA {schema} CASCADE");
        }
    }

    private static async Task RunAsync(NpgsqlConnection connection, ClipsStatements statements)
    {
        Guid owner = Guid.NewGuid();
        Guid other = Guid.NewGuid();
        await connection.ExecuteAsync("INSERT INTO app_user (id) VALUES (@owner), (@other)", new { owner, other });
        DateTimeOffset now = DateTimeOffset.UtcNow;

        // Two clips kept (a short 4 s clip billed at 10 s floor, and a 90 s clip), one upload_failed (ignored for
        // seconds), and one of someone else's.
        await InsertClip(connection, owner, fileSize: 1_000, storageSize: null, length: 4);
        await InsertClip(connection, owner, fileSize: null, storageSize: 5_000, length: 90);
        await InsertClip(connection, owner, fileSize: 100, storageSize: null, length: 300, videoState: "upload_failed");
        await InsertClip(connection, other, fileSize: 7, storageSize: null, length: 120);

        // Three creations: one long ago, one recent whose clip was deleted since, one kept.
        await connection.ExecuteAsync(
            "INSERT INTO clip_creation (owner_id, clip_id, created_at, length_seconds) VALUES (@owner, @clip, @at, 500)",
            new { owner, clip = Guid.NewGuid(), at = now.AddDays(-40) });
        await statements.RecordClipCreation(owner, Guid.NewGuid(), lengthSeconds: 45, forgetBefore: now.AddDays(-50));
        Guid kept = Guid.NewGuid();
        await statements.RecordClipCreation(owner, kept, lengthSeconds: 90, forgetBefore: now.AddDays(-50));

        ClipsStatements.OwnerClipUsage usage = await statements.GetOwnerClipUsage(owner, now.AddDays(-30));
        Assert.Equal(new ClipsStatements.OwnerClipUsage(3, 2, 100, 135, 6_100), usage);

        // Recording a creation forgets the owner's ones older than the window, and only theirs.
        await statements.RecordClipCreation(other, Guid.NewGuid(), lengthSeconds: 30, forgetBefore: now.AddDays(-30));
        Assert.Equal(3, await CountCreations(connection, owner));
        await statements.RecordClipCreation(owner, Guid.NewGuid(), lengthSeconds: 20, forgetBefore: now.AddDays(-30));
        Assert.Equal(3, await CountCreations(connection, owner));

        // A reservation given back forgets its own creation.
        await statements.ForgetClipCreation(kept);
        Assert.Equal(2, await CountCreations(connection, owner));
        Assert.Equal(30, (await statements.GetOwnerClipUsage(other, now.AddDays(-30))).NewSeconds);
    }

    private static Task InsertClip(NpgsqlConnection connection, Guid owner, long? fileSize, long? storageSize,
        int? length, string videoState = "ready") =>
        connection.ExecuteAsync("""
            INSERT INTO clip (id, owner_id, video_id, game_category_id, file_size, storage_size, length, video_state)
            VALUES (@id, @owner, @id, @id, @fileSize, @storageSize, @length, @videoState)
            """, new { id = Guid.NewGuid(), owner, fileSize, storageSize, length, videoState });

    private static Task<int> CountCreations(NpgsqlConnection connection, Guid owner) =>
        connection.QuerySingleAsync<int>("SELECT COUNT(*)::int FROM clip_creation WHERE owner_id = @owner", new { owner });
}

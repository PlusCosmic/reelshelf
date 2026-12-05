using Dapper;
using Npgsql;
using Xunit;

namespace Reelshelf.Test.Video;

/// <summary>
/// A minimal <c>clip</c> table with the columns the clip statements read, plus the video pipeline's migrations, the bin's, moving between books' and the playback metadata (V73), for
/// <see cref="PostgresFactAttribute"/> tests that run in a schema of their own. <paramref name="beforeV67"/> stops
/// before V67 drops the Bunny columns, for tests of migrations that ran while they were there.
/// </summary>
internal static class TestClipSchema
{
    public static async Task CreateAsync(NpgsqlConnection connection, bool beforeV67 = false)
    {
        await connection.ExecuteAsync("""
            CREATE TABLE clip (
                id uuid PRIMARY KEY,
                owner_id uuid NOT NULL,
                video_id uuid NOT NULL,
                game_category_id uuid NOT NULL,
                md5_hash text,
                created_at timestamptz NOT NULL DEFAULT now(),
                reserved_at timestamptz NOT NULL DEFAULT now(),
                title text,
                length integer,
                thumbnail_file_name text,
                date_uploaded timestamptz,
                storage_size bigint,
                video_status integer,
                video_state text NOT NULL DEFAULT 'awaiting_upload',
                video_host text NOT NULL DEFAULT 'r2',
                encode_progress integer,
                file_size bigint,
                kept_at timestamptz
            )
            """);
        await connection.ExecuteAsync(await File.ReadAllTextAsync(MigrationPath("V40__transcode_run.sql")));
        await connection.ExecuteAsync(await File.ReadAllTextAsync(MigrationPath("V42__clip_video_version.sql")));
        await connection.ExecuteAsync(await File.ReadAllTextAsync(MigrationPath("V44__bunny_migration.sql")));
        await connection.ExecuteAsync(await File.ReadAllTextAsync(MigrationPath("V55__clip_bin.sql")));
        await connection.ExecuteAsync(await File.ReadAllTextAsync(MigrationPath("V60__clip_filed_category.sql")));
        await connection.ExecuteAsync(await File.ReadAllTextAsync(MigrationPath("V62__bunny_removed.sql")));
        await connection.ExecuteAsync(await File.ReadAllTextAsync(MigrationPath("V66__transcode_run_audio.sql")));
        await connection.ExecuteAsync(await File.ReadAllTextAsync(MigrationPath("V70__transcode_run_stream_transcode.sql")));
        await connection.ExecuteAsync(await File.ReadAllTextAsync(MigrationPath("V73__clip_video_width_and_fps.sql")));
        if (!beforeV67)
        {
            await connection.ExecuteAsync(
                await File.ReadAllTextAsync(MigrationPath("V67__drop_bunny_and_whitelist_leftovers.sql")));
        }
    }

    public static string MigrationPath(string fileName)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Reelshelf.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine(directory.FullName, "migrations", "db", "migrations", fileName);
    }
}

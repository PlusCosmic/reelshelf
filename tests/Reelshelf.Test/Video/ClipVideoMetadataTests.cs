using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Reelshelf.Core;
using Reelshelf.Video.R2;
using Reelshelf.Video.Transcoding;
using Xunit;

namespace Reelshelf.Test.Video;

/// <summary>
/// V73's <c>video_width</c> and <c>video_fps</c>: the migration's backfill from the runs' reported outputs, its checks,
/// and the opt-in backfill that probes the rest over the media domain.
/// </summary>
public sealed class ClipVideoMetadataTests
{
    [PostgresFact]
    public async Task V73_BackfillsWidthFromTheCurrentVersionsLatestSucceededRun_AndCanRunAgain()
    {
        await using TestSchema test = await TestSchema.CreateAsync();
        Guid reported = await test.AddClipAsync(version: 2);
        await test.AddRunAsync(reported, 1, "succeeded", """{"outputs": {"width": 640}}""", minutesAgo: 30);
        await test.AddRunAsync(reported, 2, "succeeded", """{"outputs": {"width": 1280}}""", minutesAgo: 20);
        await test.AddRunAsync(reported, 2, "succeeded", """{"outputs": {"width": 1920}}""", minutesAgo: 10);
        await test.AddRunAsync(reported, 2, "failed", """{"outputs": {"width": 720}}""", minutesAgo: 1);
        Guid odd = await test.AddClipAsync();
        await test.AddRunAsync(odd, 1, "succeeded", """{"outputs": {"width": "wide"}}""", minutesAgo: 5);
        Guid alreadySet = await test.AddClipAsync();
        await test.Connection.ExecuteAsync("UPDATE clip SET video_width = 800 WHERE id = @alreadySet", new { alreadySet });
        await test.AddRunAsync(alreadySet, 1, "succeeded", """{"outputs": {"width": 1920}}""", minutesAgo: 5);

        // The schema ran V73 once already; it is idempotent.
        await test.Connection.ExecuteAsync(
            await File.ReadAllTextAsync(TestClipSchema.MigrationPath("V73__clip_video_width_and_fps.sql")));

        Assert.Equal(1920, await test.WidthAsync(reported));
        Assert.Null(await test.WidthAsync(odd));
        Assert.Equal(800, await test.WidthAsync(alreadySet));
        await Assert.ThrowsAsync<PostgresException>(() => test.Connection.ExecuteAsync(
            "UPDATE clip SET video_fps = 0 WHERE id = @odd", new { odd }));
        await Assert.ThrowsAsync<PostgresException>(() => test.Connection.ExecuteAsync(
            "UPDATE clip SET video_width = -1 WHERE id = @odd", new { odd }));
    }

    [PostgresFact]
    public async Task MetadataBackfill_ProbesReadyClipsOverTheMediaDomain_InBatches_UntilNoneRemain()
    {
        await using TestSchema test = await TestSchema.CreateAsync();
        Guid[] missing = [await test.AddClipAsync(version: 3), await test.AddClipAsync(), await test.AddClipAsync()];
        Guid failing = await test.AddClipAsync();
        Guid complete = await test.AddClipAsync();
        await test.Connection.ExecuteAsync("UPDATE clip SET video_width = 1920, video_fps = 60 WHERE id = @complete",
            new { complete });
        Guid processing = await test.AddClipAsync(state: "processing");
        FakeProbe probe = new(failing);
        ClipMetadataBackfill backfill = new(new ClipMetadataBackfillStatements(test.Connection), probe,
            new R2Options { MediaBaseUrl = "https://media.example/" }, NullLogger<ClipMetadataBackfill>.Instance);

        int updated = 0;
        Guid? cursor = null;
        int batches = 0;
        do
        {
            (cursor, int count) = await backfill.RunBatchAsync(cursor, batchSize: 2, CancellationToken.None);
            updated += count;
            batches++;
        } while (cursor is not null);

        Assert.Equal(3, updated);
        Assert.Equal(3, batches);
        Assert.All(missing, clip => Assert.Contains(probe.Probed, url => url.AbsolutePath.StartsWith($"/clips/{clip}/", StringComparison.Ordinal)));
        Assert.Contains(new Uri($"https://media.example/clips/{missing[0]}/v3/av1.mp4"), probe.Probed);
        Assert.DoesNotContain(probe.Probed, url => url.AbsolutePath.Contains(complete.ToString(), StringComparison.Ordinal) ||
                                                   url.AbsolutePath.Contains(processing.ToString(), StringComparison.Ordinal));
        foreach (Guid clip in missing)
        {
            Assert.Equal((1280, 720, 30), await test.MetadataAsync(clip));
        }

        Assert.Equal((null, null, null), await test.MetadataAsync(failing));
        Assert.Equal((1920, null, 60), await test.MetadataAsync(complete));
    }

    [Fact]
    public async Task FfprobeProbe_ReadsSizeAndRoundedFrameRate()
    {
        string file = Path.Combine(Path.GetTempPath(), $"reelshelf-metadata-{Guid.NewGuid():N}.mp4");
        try
        {
            System.Diagnostics.Process ffmpeg = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ffmpeg",
                ["-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i",
                 "testsrc2=size=320x240:rate=30000/1001:duration=1", "-c:v", "libx264", "-preset", "ultrafast",
                 "-pix_fmt", "yuv420p", "-movflags", "+faststart", file]))!;
            await ffmpeg.WaitForExitAsync();
            Assert.Equal(0, ffmpeg.ExitCode);

            ClipVideoMetadata? metadata = await new FfprobeClipMetadataProbe().ProbeAsync(new Uri(file), CancellationToken.None);

            Assert.Equal(new ClipVideoMetadata(320, 240, 30), metadata);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private sealed class FakeProbe(Guid failing) : IClipMetadataProbe
    {
        public List<Uri> Probed { get; } = [];

        public Task<ClipVideoMetadata?> ProbeAsync(Uri video, CancellationToken cancellationToken)
        {
            Probed.Add(video);
            return video.AbsolutePath.Contains(failing.ToString(), StringComparison.Ordinal)
                ? Task.FromException<ClipVideoMetadata?>(new TimeoutException("ffprobe took too long"))
                : Task.FromResult<ClipVideoMetadata?>(new ClipVideoMetadata(1280, 720, 30));
        }
    }

    private sealed class TestSchema : IAsyncDisposable
    {
        private readonly NpgsqlDataSource _dataSource;
        private readonly string _schema;

        private TestSchema(NpgsqlDataSource dataSource, NpgsqlConnection connection, string schema)
        {
            _dataSource = dataSource;
            Connection = connection;
            _schema = schema;
        }

        public NpgsqlConnection Connection { get; }

        public static async Task<TestSchema> CreateAsync()
        {
            DefaultTypeMap.MatchNamesWithUnderscores = true;
            string schema = $"metadata_test_{Guid.NewGuid():N}";
            await using (NpgsqlConnection admin = new(PostgresFactAttribute.ConnectionString))
            {
                await admin.OpenAsync();
                await admin.ExecuteAsync($"CREATE SCHEMA {schema}");
            }

            NpgsqlDataSource dataSource = ReelshelfDataSource.Create(
                $"{PostgresFactAttribute.ConnectionString};Search Path={schema}");
            NpgsqlConnection connection = await dataSource.OpenConnectionAsync();
            await TestClipSchema.CreateAsync(connection);
            return new TestSchema(dataSource, connection, schema);
        }

        public async Task<Guid> AddClipAsync(int version = 1, string state = "ready")
        {
            Guid clipId = Guid.NewGuid();
            await Connection.ExecuteAsync("""
                INSERT INTO clip (id, owner_id, video_id, game_category_id, video_state, video_host, video_version)
                VALUES (@clipId, @owner, @clipId, @category, @state, 'r2', @version)
                """, new { clipId, owner = Guid.NewGuid(), category = Guid.NewGuid(), state, version });
            return clipId;
        }

        public Task AddRunAsync(Guid clipId, int version, string status, string output, int minutesAgo) =>
            Connection.ExecuteAsync("""
                INSERT INTO transcode_run (clip_id, type, status, video_version, output, finished_at)
                VALUES (@clipId, 'transcode', @status, @version, @output::jsonb, now() - make_interval(mins => @minutesAgo))
                """, new { clipId, status, version, output, minutesAgo });

        public Task<int?> WidthAsync(Guid clipId) =>
            Connection.QuerySingleAsync<int?>("SELECT video_width FROM clip WHERE id = @clipId", new { clipId });

        public Task<(int?, int?, int?)> MetadataAsync(Guid clipId) =>
            Connection.QuerySingleAsync<(int?, int?, int?)>(
                "SELECT video_width, video_height, video_fps FROM clip WHERE id = @clipId", new { clipId });

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Connection.ExecuteAsync($"DROP SCHEMA {_schema} CASCADE");
            }
            finally
            {
                await Connection.DisposeAsync();
                await _dataSource.DisposeAsync();
            }
        }
    }
}

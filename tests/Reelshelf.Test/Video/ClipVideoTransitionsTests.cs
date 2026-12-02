using Dapper;
using Npgsql;
using Reelshelf.Core;
using Reelshelf.Video;
using Xunit;

namespace Reelshelf.Test.Video;

/// <summary>
/// The table of moves <c>clip.video_state</c> may make (<see cref="ClipVideoTransitions"/>), and each statement that
/// writes the column keeping to it against a real Postgres, in a schema of the test's own: in particular the moves
/// that used to happen (#322): progress reviving a failed clip, a transcode failure relabelling a failed upload, and a
/// retried upload reviving a rejected one.
/// </summary>
public class ClipVideoTransitionsTests
{
    private static readonly ClipVideoStatus[] AllStatuses = Enum.GetValues<ClipVideoStatus>();
    private static readonly string[] AllStatusNames = AllStatuses.Select(status => status.ToDatabase()).ToArray();

    [Fact]
    public void TransitionTable_MatchesEveryChangeAndStatusPair()
    {
        foreach (ClipVideoChange change in Enum.GetValues<ClipVideoChange>())
        {
            foreach (ClipVideoStatus to in AllStatuses)
            {
                string[] expected = (change, to) switch
                {
                    (ClipVideoChange.Attach, _) => ["awaiting_upload"],
                    (ClipVideoChange.SourceUploaded, ClipVideoStatus.Uploaded) => ["awaiting_upload"],
                    (ClipVideoChange.UploadFailed, ClipVideoStatus.UploadFailed) => ["awaiting_upload"],
                    (ClipVideoChange.TranscodeProgress, ClipVideoStatus.Processing) => ["uploaded", "processing"],
                    (ClipVideoChange.TranscodeReleased, ClipVideoStatus.Uploaded) => ["processing"],
                    (ClipVideoChange.TranscodeFailed, ClipVideoStatus.EncodeFailed) => ["uploaded", "processing"],
                    (ClipVideoChange.TranscodeReady, ClipVideoStatus.Ready) => AllStatusNames,
                    _ => []
                };

                Assert.Equal(expected, ClipVideoTransitions.FromStates(change, to));
            }
        }
    }

    [PostgresFact]
    public async Task UploadStateUpdates_KeepToTheirAllowedFromStates()
    {
        await using TestDatabase test = await TestDatabase.CreateAsync();

        // AttachVideo: succeeds only on awaiting_upload; throws and leaves every other status untouched.
        foreach (ClipVideoStatus status in AllStatuses)
        {
            string state = status.ToDatabase();
            Guid clipId = await test.AddClipAsync(state, encodeProgress: 50, length: 30);
            if (status == ClipVideoStatus.AwaitingUpload)
            {
                ClipsStatements.ClipRow attached = await test.Clips.AttachVideo(clipId,
                    new HostedVideo(Guid.NewGuid(), Report(ClipVideoStatus.AwaitingUpload, 0)));
                Assert.Equal("awaiting_upload", attached.VideoState);
            }
            else
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => test.Clips.AttachVideo(clipId,
                    new HostedVideo(Guid.NewGuid(), Report(ClipVideoStatus.AwaitingUpload, 0))));
                Assert.Equal((state, 50, 30, "Clip"), await test.RowAsync(clipId));
            }
        }

        // SetSourceUploaded: moves only awaiting_upload -> uploaded.
        foreach (ClipVideoStatus status in AllStatuses)
        {
            string state = status.ToDatabase();
            Guid clipId = await test.AddClipAsync(state);
            bool moved = await test.Clips.SetSourceUploaded(clipId);
            Assert.Equal(status == ClipVideoStatus.AwaitingUpload, moved);
            Assert.Equal(status == ClipVideoStatus.AwaitingUpload ? "uploaded" : state, await test.StateAsync(clipId));
        }

        // SetUploadFailed: moves only awaiting_upload -> upload_failed.
        foreach (ClipVideoStatus status in AllStatuses)
        {
            string state = status.ToDatabase();
            Guid clipId = await test.AddClipAsync(state);
            await test.Clips.SetUploadFailed(clipId);
            Assert.Equal(status == ClipVideoStatus.AwaitingUpload ? "upload_failed" : state, await test.StateAsync(clipId));
        }
    }

    [PostgresFact]
    public async Task TranscodeStateUpdates_KeepToTheirAllowedFromStates()
    {
        await using TestDatabase test = await TestDatabase.CreateAsync();

        // SetTranscodeProgress: moves only uploaded/processing -> (processing, 55); leaves state and progress alone otherwise.
        foreach (ClipVideoStatus status in AllStatuses)
        {
            string state = status.ToDatabase();
            int initialProgress = status == ClipVideoStatus.Ready ? 100 : 70;
            Guid clipId = await test.AddClipAsync(state, encodeProgress: initialProgress);
            await test.Clips.SetTranscodeProgress(clipId, 55);

            bool allowed = status is ClipVideoStatus.Uploaded or ClipVideoStatus.Processing;
            Assert.Equal(allowed ? ("processing", 55) : (state, initialProgress), await test.ProgressAsync(clipId));
        }

        // SetTranscodeFailed: moves only uploaded/processing -> encode_failed.
        foreach (ClipVideoStatus status in AllStatuses)
        {
            string state = status.ToDatabase();
            Guid clipId = await test.AddClipAsync(state);
            await test.Clips.SetTranscodeFailed(clipId);

            bool allowed = status is ClipVideoStatus.Uploaded or ClipVideoStatus.Processing;
            Assert.Equal(allowed ? "encode_failed" : state, await test.StateAsync(clipId));
        }

        // SetTranscodeReleased: moves only processing -> (uploaded, 0); leaves state and progress alone otherwise.
        foreach (ClipVideoStatus status in AllStatuses)
        {
            string state = status.ToDatabase();
            Guid clipId = await test.AddClipAsync(state, encodeProgress: 40);
            await test.Clips.SetTranscodeReleased(clipId);

            bool allowed = status == ClipVideoStatus.Processing;
            Assert.Equal(allowed ? ("uploaded", 0) : (state, 40), await test.ProgressAsync(clipId));
        }
    }

    private static HostedVideoInfo Report(ClipVideoStatus status, int encodeProgress) =>
        new("Host title", 12, status, encodeProgress, 1000, DateTimeOffset.UtcNow, "thumbnail.jpg");

    private sealed class TestDatabase : IAsyncDisposable
    {
        private readonly NpgsqlDataSource _dataSource;
        private readonly string _schema;

        private TestDatabase(NpgsqlDataSource dataSource, NpgsqlConnection connection, string schema)
        {
            _dataSource = dataSource;
            _schema = schema;
            Connection = connection;
            Clips = new ClipsStatements(dataSource.CreateConnection());
        }

        public NpgsqlConnection Connection { get; }

        public ClipsStatements Clips { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            DefaultTypeMap.MatchNamesWithUnderscores = true;
            string schema = $"transitions_test_{Guid.NewGuid():N}";
            await using (NpgsqlConnection admin = new(PostgresFactAttribute.ConnectionString))
            {
                await admin.OpenAsync();
                await admin.ExecuteAsync($"CREATE SCHEMA {schema}");
            }

            NpgsqlDataSource dataSource = ReelshelfDataSource.Create(
                $"{PostgresFactAttribute.ConnectionString};Search Path={schema}");
            NpgsqlConnection connection = await dataSource.OpenConnectionAsync();
            await TestClipSchema.CreateAsync(connection);
            return new TestDatabase(dataSource, connection, schema);
        }

        public async Task<Guid> AddClipAsync(string videoState, int? encodeProgress = null, int? length = null)
        {
            Guid clipId = Guid.NewGuid();
            await Connection.ExecuteAsync("""
                INSERT INTO clip (id, owner_id, video_id, game_category_id, title, video_state, encode_progress, length)
                VALUES (@ClipId, @OwnerId, @ClipId, @GameCategoryId, 'Clip', @VideoState, @EncodeProgress, @Length)
                """, new
            {
                ClipId = clipId, OwnerId = Guid.NewGuid(), GameCategoryId = Guid.NewGuid(), VideoState = videoState,
                EncodeProgress = encodeProgress, Length = length
            });
            return clipId;
        }

        public Task<string> StateAsync(Guid clipId) =>
            Connection.QuerySingleAsync<string>("SELECT video_state FROM clip WHERE id = @clipId", new { clipId });

        public Task<(string, int?)> ProgressAsync(Guid clipId) =>
            Connection.QuerySingleAsync<(string, int?)>(
                "SELECT video_state, encode_progress FROM clip WHERE id = @clipId", new { clipId });

        public Task<(string, int?, int?, string?)> RowAsync(Guid clipId) =>
            Connection.QuerySingleAsync<(string, int?, int?, string?)>(
                "SELECT video_state, encode_progress, length, title FROM clip WHERE id = @clipId", new { clipId });

        public async ValueTask DisposeAsync()
        {
            await Connection.DisposeAsync();
            await _dataSource.DisposeAsync();
            await using NpgsqlConnection admin = new(PostgresFactAttribute.ConnectionString);
            await admin.OpenAsync();
            await admin.ExecuteAsync($"DROP SCHEMA {_schema} CASCADE");
        }
    }
}

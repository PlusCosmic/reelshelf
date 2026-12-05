using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Web;
using Dapper;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Reelshelf.Auth;
using Reelshelf.Core;
using Reelshelf.FFmpeg;
using Reelshelf.Playback;
using Reelshelf.Test.Video;
using Reelshelf.Video;
using Reelshelf.Video.R2;
using Xunit;

namespace Reelshelf.Test.FFmpeg;

/// <summary>
/// <c>GET /api/ffmpeg/download/{videoId}</c>: an R2 clip is a redirect to a presigned URL for its current
/// <c>av1.mp4</c>, and needs the same access as viewing the clip.
/// Presigning signs with the key alone, so nothing here touches R2.
/// </summary>
public class DownloadEndpointTests
{
    private static readonly R2Options Options = new()
    {
        AccountId = "0123456789abcdef",
        AccessKeyId = "test-access-key",
        SecretAccessKey = "test-secret-key",
        Bucket = "reelshelf-dev",
        MediaBaseUrl = "https://media-dev.example"
    };

    [Fact]
    public void TheDisposition_QuotesAnAsciiName_NeutralizesControlChars_AndCarriesTheExactOneAsRfc5987()
    {
        (string FileName, string Expected)[] cases =
        [
            ("Clip.mp4", "attachment; filename=\"Clip.mp4\"; filename*=UTF-8''Clip.mp4"),
            ("Ace 1v3 (ranked).mp4",
                "attachment; filename=\"Ace 1v3 (ranked).mp4\"; filename*=UTF-8''Ace%201v3%20%28ranked%29.mp4"),
            ("Café — 100% it's over.mp4",
                "attachment; filename=\"Caf_ _ 100% it's over.mp4\"; filename*=UTF-8''Caf%C3%A9%20%E2%80%94%20100%25%20it%27s%20over.mp4"),
            ("清算 🎉.mp4", "attachment; filename=\"__ __.mp4\"; filename*=UTF-8''%E6%B8%85%E7%AE%97%20%F0%9F%8E%89.mp4"),
            ("a\"b\\c.mp4", "attachment; filename=\"a_b_c.mp4\"; filename*=UTF-8''a%22b%5Cc.mp4"),
            ("bad\r\nheader.mp4", "attachment; filename=\"bad__header.mp4\"; filename*=UTF-8''bad%0D%0Aheader.mp4")
        ];

        foreach ((string fileName, string expected) in cases)
        {
            Assert.Equal(expected, R2Downloads.AttachmentDisposition(fileName));
        }
    }

    [Fact]
    public void TheDownloadUrl_IsAShortLivedGetOfTheCurrentVersionsAv1_AsAnAttachment()
    {
        using R2Storage storage = new(Options, NullLogger<R2Storage>.Instance);
        Guid clipId = Guid.NewGuid();

        Uri url = new(new R2Downloads(storage).DownloadUrl(
            new ClipVideoRef(VideoHostNames.R2, clipId, VideoVersion: 3), "Café night.mp4"));

        AssertDownloadUrl(url, clipId, 3, "Café night.mp4");
    }

    [PostgresFact]
    public async Task AnR2Clip_RedirectsItsOwner_PlaylistCreator_AndCollaborator_ToR2()
    {
        await using DownloadApi api = await DownloadApi.StartAsync();
        Guid owner = Guid.NewGuid();
        Guid creator = Guid.NewGuid();
        Guid collaborator = Guid.NewGuid();
        Guid ownedClip = await api.AddClipAsync(owner, VideoHostNames.R2, "ready", "Ace: 1v3 / ranked?", version: 2);
        Guid sharedClip = await api.AddClipAsync(Guid.NewGuid(), VideoHostNames.R2, "ready", "Shared");
        await api.SharePlaylistAsync(sharedClip, creator, collaborator);

        using HttpResponseMessage ownerResponse = await api.GetAsync(ownedClip, owner);
        using HttpResponseMessage creatorResponse = await api.GetAsync(sharedClip, creator);
        using HttpResponseMessage collaboratorResponse = await api.GetAsync(sharedClip, collaborator);

        Assert.Equal(HttpStatusCode.Redirect, ownerResponse.StatusCode);
        Assert.Contains("no-store", ownerResponse.Headers.CacheControl?.ToString());
        AssertDownloadUrl(ownerResponse.Headers.Location!, ownedClip, 2, "Ace 1v3 ranked.mp4");

        Assert.Equal(HttpStatusCode.Redirect, creatorResponse.StatusCode);
        AssertDownloadUrl(creatorResponse.Headers.Location!, sharedClip, 1, "Shared.mp4");

        Assert.Equal(HttpStatusCode.Redirect, collaboratorResponse.StatusCode);
        AssertDownloadUrl(collaboratorResponse.Headers.Location!, sharedClip, 1, "Shared.mp4");
    }

    [PostgresFact]
    public async Task AnR2Clip_IsNotFound_ForAStranger_BeforeItIsReady_OrWithoutDownloadsHost_AndUnauthorizedWhenSignedOut()
    {
        await using DownloadApi api = await DownloadApi.StartAsync();
        Guid owner = Guid.NewGuid();
        Guid ready = await api.AddClipAsync(owner, VideoHostNames.R2, "ready", "Mine");
        Guid processing = await api.AddClipAsync(owner, VideoHostNames.R2, "processing", "Encoding");

        using HttpResponseMessage stranger = await api.GetAsync(ready, Guid.NewGuid());
        using HttpResponseMessage notReady = await api.GetAsync(processing, owner);
        using HttpResponseMessage unknown = await api.GetAsync(Guid.NewGuid(), owner);
        using HttpResponseMessage signedOut = await api.GetAsync(ready, user: null);

        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.Null(stranger.Headers.Location);
        Assert.Equal(HttpStatusCode.NotFound, notReady.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);

        // When no download host is registered for the clip's host (e.g., R2 unconfigured), download returns 404.
        await using DownloadApi noDownloads = await DownloadApi.StartAsync(registerDownloads: false);
        Guid readyWithoutHost = await noDownloads.AddClipAsync(owner, VideoHostNames.R2, "ready", "Mine");
        using HttpResponseMessage unregisteredHost = await noDownloads.GetAsync(readyWithoutHost, owner);
        Assert.Equal(HttpStatusCode.NotFound, unregisteredHost.StatusCode);
    }

    [PostgresFact]
    public async Task H264_RedirectsWithTheSameAccessToASignedStreamDownload_Or503WithoutTheService()
    {
        await using DownloadApi api = await DownloadApi.StartAsync();
        Guid owner = Guid.NewGuid();
        Guid clip = await api.AddClipAsync(owner, VideoHostNames.R2, "ready", "Ace: 1v3", version: 4);
        Guid processing = await api.AddClipAsync(owner, VideoHostNames.R2, "processing", "Encoding");

        using HttpResponseMessage h264 = await api.GetAsync(clip, owner, "h264");
        using HttpResponseMessage av1 = await api.GetAsync(clip, owner, "av1");
        using HttpResponseMessage stranger = await api.GetAsync(clip, Guid.NewGuid(), "h264");
        using HttpResponseMessage notReady = await api.GetAsync(processing, owner, "h264");
        using HttpResponseMessage unknownFormat = await api.GetAsync(clip, owner, "hevc");

        Assert.Equal(HttpStatusCode.Redirect, h264.StatusCode);
        Assert.Contains("no-store", h264.Headers.CacheControl?.ToString());
        Uri location = h264.Headers.Location!;
        Assert.Equal($"https://stream.example/clips/{clip}/v4/download.mp4", location.GetLeftPart(UriPartial.Path));
        var query = HttpUtility.ParseQueryString(location.Query);
        long expires = long.Parse(query["exp"]!);
        Assert.InRange(expires - DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 3500, 3600);
        Assert.Equal(StreamSignature.Compute(StreamKey, StreamSignature.DownloadPurpose, clip, 4, expires), query["sig"]);
        Assert.Equal("Ace 1v3.mp4", query["filename"]);

        Assert.Equal(HttpStatusCode.Redirect, av1.StatusCode);
        AssertDownloadUrl(av1.Headers.Location!, clip, 4, "Ace 1v3.mp4");
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notReady.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknownFormat.StatusCode);

        await using DownloadApi noStream = await DownloadApi.StartAsync(streamConfigured: false);
        Guid elsewhere = await noStream.AddClipAsync(owner, VideoHostNames.R2, "ready", "Mine");
        using HttpResponseMessage unavailable = await noStream.GetAsync(elsewhere, owner, "h264");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Null(unavailable.Headers.Location);
    }

    private const string StreamKey = "stream-signing-key-0123456789abcdef";

    private static void AssertDownloadUrl(Uri url, Guid clipId, int version, string fileName)
    {
        Assert.Equal("https", url.Scheme);
        Assert.Equal("0123456789abcdef.r2.cloudflarestorage.com", url.Host);
        Assert.Equal($"/reelshelf-dev/clips/{clipId}/v{version}/av1.mp4", url.AbsolutePath);
        var query = HttpUtility.ParseQueryString(url.Query);
        Assert.Equal("600", query["X-Amz-Expires"]);
        Assert.Equal("host", query["X-Amz-SignedHeaders"]);
        Assert.EndsWith("/auto/s3/aws4_request", query["X-Amz-Credential"]);
        Assert.Equal(R2Downloads.AttachmentDisposition(fileName), query["response-content-disposition"]);
        Assert.False(string.IsNullOrEmpty(query["X-Amz-Signature"]));
        Assert.DoesNotContain("test-secret-key", url.ToString());
    }

    /// <summary>
    /// The endpoint as mapped, served by Kestrel on a loopback port against a schema of its own, with a site scheme
    /// that signs in whoever <c>X-Test-User</c> names.
    /// </summary>
    private sealed class DownloadApi : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _client;
        private readonly NpgsqlDataSource _dataSource;
        private readonly NpgsqlConnection _connection;
        private readonly string _schema;
        private readonly R2Storage _storage;

        private DownloadApi(WebApplication app, HttpClient client, NpgsqlDataSource dataSource,
            NpgsqlConnection connection, string schema, R2Storage storage)
        {
            _app = app;
            _client = client;
            _dataSource = dataSource;
            _connection = connection;
            _schema = schema;
            _storage = storage;
        }

        public static async Task<DownloadApi> StartAsync(bool registerDownloads = true, bool streamConfigured = true)
        {
            DefaultTypeMap.MatchNamesWithUnderscores = true;
            string schema = $"download_test_{Guid.NewGuid():N}";
            await using (NpgsqlConnection admin = new(PostgresFactAttribute.ConnectionString))
            {
                await admin.OpenAsync();
                await admin.ExecuteAsync($"CREATE SCHEMA {schema}");
            }

            NpgsqlDataSource dataSource = ReelshelfDataSource.Create(
                $"{PostgresFactAttribute.ConnectionString};Search Path={schema}");
            NpgsqlConnection connection = await dataSource.OpenConnectionAsync();
            await TestClipSchema.CreateAsync(connection);
            await connection.ExecuteAsync("""
                CREATE TABLE playlists (id uuid PRIMARY KEY, creator_user_id uuid NOT NULL);
                CREATE TABLE playlist_collaborators (playlist_id uuid NOT NULL, user_id uuid NOT NULL);
                CREATE TABLE playlist_clips (playlist_id uuid NOT NULL, clip_id uuid NOT NULL);
                """);

            R2Storage storage = new(Options, NullLogger<R2Storage>.Instance);
            WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = "Testing"
            });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            builder.Services.AddAuthentication(TestUserScheme.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, TestUserScheme>(TestUserScheme.SchemeName, null);
            builder.Services.AddAuthorization();
            builder.Services.AddScoped(_ => dataSource.CreateConnection());
            builder.Services.AddScoped<ClipsStatements>();
            builder.Services.AddScoped<ClipVideoHosts>();
            builder.Services.AddSingleton(new StreamUrls(Microsoft.Extensions.Options.Options.Create(streamConfigured
                ? new StreamOptions { BaseUrl = "https://stream.example", SigningKey = StreamKey }
                : new StreamOptions()), TimeProvider.System));
            if (registerDownloads)
            {
                builder.Services.AddKeyedSingleton<IClipVideoDownloads>(VideoHostNames.R2, new R2Downloads(storage));
            }

            WebApplication app = builder.Build();
            app.UseAuthentication();
            app.Use(async (context, next) =>
            {
                // What AuthenticatedUserMiddleware does for a signed-in account, without the users table.
                if (Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out Guid userId))
                {
                    context.Items[AuthenticatedUser.HttpContextKey] = new AuthenticatedUser(userId, "user", null, null,
                        null, true, UserRole.Viewer, null, []);
                }

                await next(context);
            });
            app.UseAuthorization();
            app.MapGroup("/api").MapFFmpegEndpoints();
            await app.StartAsync();

            HttpClient client = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                BaseAddress = new Uri(app.Urls.First())
            };
            return new DownloadApi(app, client, dataSource, connection, schema, storage);
        }

        public async Task<Guid> AddClipAsync(Guid ownerId, string videoHost, string videoState, string title,
            int version = 1)
        {
            Guid clipId = Guid.NewGuid();
            // An R2 clip's video id is its clip id.
            await _connection.ExecuteAsync("""
                INSERT INTO clip (id, owner_id, video_id, game_category_id, title, video_state, video_host, video_version)
                VALUES (@ClipId, @OwnerId, @ClipId, @GameCategoryId, @Title, @VideoState, @VideoHost, @Version)
                """, new
            {
                ClipId = clipId, OwnerId = ownerId, GameCategoryId = Guid.NewGuid(), Title = title,
                VideoState = videoState, VideoHost = videoHost, Version = version
            });
            return clipId;
        }

        /// <summary>Puts the clip in a playlist created by <paramref name="creator"/> with <paramref name="collaborator"/>.</summary>
        public async Task SharePlaylistAsync(Guid clipId, Guid creator, Guid collaborator)
        {
            Guid playlistId = Guid.NewGuid();
            await _connection.ExecuteAsync("""
                INSERT INTO playlists (id, creator_user_id) VALUES (@PlaylistId, @Creator);
                INSERT INTO playlist_collaborators (playlist_id, user_id) VALUES (@PlaylistId, @Collaborator);
                INSERT INTO playlist_clips (playlist_id, clip_id) VALUES (@PlaylistId, @ClipId);
                """, new { PlaylistId = playlistId, Creator = creator, Collaborator = collaborator, ClipId = clipId });
        }

        public async Task<HttpResponseMessage> GetAsync(Guid videoId, Guid? user, string? format = null)
        {
            HttpRequestMessage request = new(HttpMethod.Get,
                $"/api/ffmpeg/download/{videoId}{(format is null ? "" : $"?format={format}")}");
            if (user is not null)
            {
                request.Headers.Add(TestUserScheme.Header, user.ToString());
            }

            return await _client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await _connection.ExecuteAsync($"DROP SCHEMA {_schema} CASCADE");
            }
            finally
            {
                _client.Dispose();
                await _app.StopAsync();
                await _app.DisposeAsync();
                await _connection.DisposeAsync();
                await _dataSource.DisposeAsync();
                _storage.Dispose();
            }
        }
    }

    private sealed class TestUserScheme(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Site";
        public const string Header = "X-Test-User";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(Header, out var user))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            ClaimsIdentity identity = new([new Claim(ClaimTypes.NameIdentifier, user.ToString())], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}

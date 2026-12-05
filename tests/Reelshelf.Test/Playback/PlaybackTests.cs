using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Reelshelf.Core.Models;
using Reelshelf.Moderation;
using Reelshelf.Playback;
using Reelshelf.Video;
using Reelshelf.Video.R2;
using Reelshelf.Video.Transcoding;
using Xunit;

namespace Reelshelf.Test.Playback;

public sealed class PlaybackTests
{
    private const string SigningKey = "0123456789abcdef0123456789abcdef";
    private static readonly Guid ClipId = Guid.Parse("6f1d8a52-3c1b-4c55-9a1f-2a2b3c4d5e6f");
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    /// <summary>The stream service checks with its own copy of the function; tests/Reelshelf.Stream.Test pins the same vector.</summary>
    [Fact]
    public void StreamSignature_MatchesTheVectorTheStreamServiceChecks()
    {
        Assert.Equal("EKfYvlVtrM-pm-ysNbpNeimD0PhrbpOLOOl-SuMMPgk",
            StreamSignature.Compute(SigningKey, StreamSignature.HlsPurpose, ClipId, 3, 1_800_021_600));
        Assert.NotEqual(StreamSignature.Compute(SigningKey, StreamSignature.HlsPurpose, ClipId, 3, 1_800_021_600),
            StreamSignature.Compute(SigningKey, StreamSignature.DownloadPurpose, ClipId, 3, 1_800_021_600));
    }

    [Fact]
    public void Sources_AddASignedSixHourHlsPlaylistAfterTheAv1File_OnlyWhenTheStreamServiceIsConfigured()
    {
        ClipVideoRef video = new(VideoHostNames.R2, ClipId, VideoVersion: 3, Codecs: "av01.0.08M.08,mp4a.40.2",
            Height: 1080, Width: 1920, Fps: 60);
        R2Options r2 = new() { MediaBaseUrl = "https://media.example" };

        List<PlaybackSource> sources = new R2MediaUrls(r2, Urls(new StreamOptions
        {
            BaseUrl = "https://stream.example/", SigningKey = SigningKey
        })).Sources(video);

        Assert.Equal(2, sources.Count);
        Assert.Equal(new PlaybackSource($"https://media.example/clips/{ClipId}/v3/av1.mp4",
            "video/mp4; codecs=\"av01.0.08M.08,mp4a.40.2\"", 1080, 1920, 60), sources[0]);
        long expires = (Now + TimeSpan.FromHours(6)).ToUnixTimeSeconds();
        string signature = StreamSignature.Compute(SigningKey, StreamSignature.HlsPurpose, ClipId, 3, expires);
        Assert.Equal(new PlaybackSource(
            $"https://stream.example/clips/{ClipId}/v3/index.m3u8?exp={expires}&sig={signature}",
            "application/vnd.apple.mpegurl"), sources[1]);

        // Unset (a deploy before the service exists), or half set: the AV1 file alone.
        Assert.Single(new R2MediaUrls(r2).Sources(video));
        Assert.Single(new R2MediaUrls(r2, Urls(new StreamOptions())).Sources(video));
        Assert.Single(new R2MediaUrls(r2, Urls(new StreamOptions { BaseUrl = "https://stream.example" })).Sources(video));
    }

    [Fact]
    public void Download_IsAnHourLongDownloadSignature_CarryingTheFileName()
    {
        StreamUrls urls = Urls(new StreamOptions { BaseUrl = "https://stream.example", SigningKey = SigningKey });

        string? url = urls.Download(new ClipVideoRef(VideoHostNames.R2, ClipId, VideoVersion: 2), "Ace 1v3 & more.mp4");

        long expires = (Now + TimeSpan.FromHours(1)).ToUnixTimeSeconds();
        string signature = StreamSignature.Compute(SigningKey, StreamSignature.DownloadPurpose, ClipId, 2, expires);
        Assert.Equal($"https://stream.example/clips/{ClipId}/v2/download.mp4?exp={expires}&sig={signature}" +
                     "&filename=Ace%201v3%20%26%20more.mp4", url);
        Assert.Null(Urls(new StreamOptions()).Download(new ClipVideoRef(VideoHostNames.R2, ClipId), "a.mp4"));
    }

    [Fact]
    public void StreamOptions_RefuseShortSecretsAndRelativeUrls_ButNotBeingUnset()
    {
        Assert.Empty(new StreamOptions().Problems());
        string problems = string.Join("\n", new StreamOptions
        {
            BaseUrl = "stream.example", SigningKey = "short", InternalUrl = "ftp://x", InternalSecret = "short"
        }.Problems());
        Assert.Contains("Stream:BaseUrl", problems);
        Assert.Contains("Stream:SigningKey", problems);
        Assert.Contains("Stream:InternalUrl", problems);
        Assert.Contains("Stream:InternalSecret", problems);

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection([new("Stream:SigningKey", "short")]);
        Assert.Throws<InvalidOperationException>(builder.AddPlayback);
    }

    [Fact]
    public void TranscodeOutputs_ReadWidthAndFps_IgnoringWhatDoesntLookRight()
    {
        using JsonDocument good = JsonDocument.Parse("""{"codecs": "av01.0.08M.08", "width": 1080, "height": 1920, "fps": 30}""");
        Assert.Equal(new TranscodeOutputs("av01.0.08M.08", 1920, 1080, 30), TranscodeOutputs.From(good.RootElement));

        // An older worker reports no fps; the backfill fills it later.
        using JsonDocument old = JsonDocument.Parse("""{"width": 1280, "height": 720}""");
        Assert.Equal(new TranscodeOutputs(null, 720, 1280, null), TranscodeOutputs.From(old.RootElement));

        using JsonDocument bad = JsonDocument.Parse("""{"width": 99999, "height": 0, "fps": 59.94}""");
        Assert.Equal(new TranscodeOutputs(null, null, null, null), TranscodeOutputs.From(bad.RootElement));
    }

    [Fact]
    public async Task HttpPurger_DeletesTheClipWithTheBearerSecret_AndThrowsWhenRefused()
    {
        RecordingHandler handler = new(HttpStatusCode.NoContent);
        HttpStreamCachePurger purger = new(new SingleClientFactory(handler), Options.Create(new StreamOptions
        {
            InternalUrl = "http://reelshelf-stream:8080/", InternalSecret = "internal-secret-0123456789abcdef0123"
        }));

        await purger.PurgeClipAsync(ClipId, CancellationToken.None);

        HttpRequestMessage request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal($"http://reelshelf-stream:8080/internal/clips/{ClipId}", request.RequestUri!.ToString());
        Assert.Equal("Bearer internal-secret-0123456789abcdef0123", request.Headers.Authorization!.ToString());

        handler.Status = HttpStatusCode.Unauthorized;
        await Assert.ThrowsAsync<HttpRequestException>(() => purger.PurgeClipAsync(ClipId, CancellationToken.None));

        // Unconfigured, it calls nothing.
        RecordingHandler unused = new(HttpStatusCode.NoContent);
        await new HttpStreamCachePurger(new SingleClientFactory(unused), Options.Create(new StreamOptions()))
            .PurgeClipAsync(ClipId, CancellationToken.None);
        Assert.Empty(unused.Requests);
    }

    [Fact]
    public async Task ModerationPurge_AlsoPurgesTheStreamCache_OnlyWhenItsPurgeIsConfigured()
    {
        (string, string)[] awsCloudFront =
        [
            ("Storage:Region", "eu-north-1"), ("Storage:AccessKeyId", "test-access-key"),
            ("Storage:SecretAccessKey", "test-secret-key"), ("Storage:Bucket", "reelshelf-dev"),
            ("Storage:MediaBaseUrl", "https://media-dev.example"), ("Moderation:CloudFront:DistributionId", "E123")
        ];
        using ServiceProvider plain = Moderation(awsCloudFront);
        Assert.IsType<CloudFrontCdnPurger>(plain.GetRequiredService<ICdnPurger>());

        using ServiceProvider withStream = Moderation([.. awsCloudFront,
            ("Stream:InternalUrl", "http://reelshelf-stream:8080"),
            ("Stream:InternalSecret", "internal-secret-0123456789abcdef0123")]);
        StreamPurgingCdnPurger decorated = Assert.IsType<StreamPurgingCdnPurger>(withStream.GetRequiredService<ICdnPurger>());
        Assert.IsType<CloudFrontCdnPurger>(decorated.Inner);

        // The CDN first, then the stream cache; a refused stream purge throws so the evidence processor retries.
        RecordingStreamCachePurger stream = new();
        StreamPurgingCdnPurger purger = new(new NoCdnPurger(CdnPurgeResults.NotConfigured), stream);
        Assert.Equal(CdnPurgeResults.NotConfigured, await purger.PurgeClipAsync(ClipId, 2, CancellationToken.None));
        Assert.Equal([ClipId], stream.Purged);
        stream.Fail = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => purger.PurgeClipAsync(ClipId, 2, CancellationToken.None));
    }

    [Fact]
    public async Task Fallback_CountsValidReportsFromAnyone_AndRefusesValuesOutsideTheLists()
    {
        List<Dictionary<string, object?>> recorded = [];
        await using FallbackApi api = await FallbackApi.StartAsync(perMinute: 100);
        using MeterListener listener = api.Listen(recorded);

        using HttpResponseMessage anonymous = await api.PostAsync(user: null, new
        {
            platform = "web", device_family = "iphone_pre_15pro", fps_bucket = ">30", reason = "no_decoder"
        });
        using HttpResponseMessage signedIn = await api.PostAsync(Guid.NewGuid(), new
        {
            platform = "android", device_family = "android_sw", fps_bucket = "<=30", reason = "fell_behind"
        });
        using HttpResponseMessage unknown = await api.PostAsync(user: null, new
        {
            platform = "windows", device_family = "iphone_17", fps_bucket = "60", reason = "no_decoder"
        });
        using HttpResponseMessage missing = await api.PostAsync(user: null, new { platform = "web" });

        Assert.Equal(HttpStatusCode.NoContent, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, signedIn.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        string problem = await unknown.Content.ReadAsStringAsync();
        Assert.Contains("\"platform\"", problem);
        Assert.Contains("\"device_family\"", problem);
        Assert.Contains("\"fps_bucket\"", problem);
        Assert.DoesNotContain("\"reason\"", problem);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        listener.RecordObservableInstruments();
        Assert.Equal(
        [
            "web/iphone_pre_15pro/>30/no_decoder",
            "android/android_sw/<=30/fell_behind"
        ], recorded.Select(tags => $"{tags["platform"]}/{tags["device_family"]}/{tags["fps_bucket"]}/{tags["reason"]}"));
    }

    [Fact]
    public async Task Fallback_IsRateLimitedPerAddressWhenAnonymous_AndPerAccountWhenSignedIn()
    {
        await using FallbackApi api = await FallbackApi.StartAsync(perMinute: 2);
        object report = new { platform = "ios", device_family = "iphone_pre_15pro", fps_bucket = "unknown", reason = "no_decoder" };

        HttpStatusCode[] anonymous = new HttpStatusCode[3];
        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage response = await api.PostAsync(user: null, report);
            anonymous[i] = response.StatusCode;
        }

        using HttpResponseMessage signedIn = await api.PostAsync(Guid.NewGuid(), report);

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.NoContent, HttpStatusCode.TooManyRequests], anonymous);
        Assert.Equal(HttpStatusCode.NoContent, signedIn.StatusCode);
    }

    private static StreamUrls Urls(StreamOptions options) => new(Options.Create(options), new FixedClock(Now));

    private static ServiceProvider Moderation(params (string Key, string Value)[] values)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Configuration.AddInMemoryCollection(
            values.Select(value => new KeyValuePair<string, string?>(value.Key, value.Value)));
        builder.AddPlayback();
        builder.AddModeration();
        return builder.Services.BuildServiceProvider();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RecordingHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = status;

        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(Status));
        }
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>
    /// The fallback endpoint as mapped, with the API's rate limiting and JSON names, on a loopback port, signing in
    /// whoever <c>X-Test-User</c> names.
    /// </summary>
    private sealed class FallbackApi : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _client;

        private FallbackApi(WebApplication app, HttpClient client)
        {
            _app = app;
            _client = client;
        }

        public static async Task<FallbackApi> StartAsync(int perMinute)
        {
            WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(
                [new("Playback:FallbacksPerMinute", perMinute.ToString(CultureInfo.InvariantCulture))]);
            builder.Services.Configure<JsonOptions>(options =>
                options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
            builder.Services.AddAuthentication(TestUserScheme.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, TestUserScheme>(TestUserScheme.SchemeName, null);
            builder.Services.AddAuthorization();
            builder.AddReelshelfRateLimiting();
            builder.AddPlayback();

            WebApplication app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseRateLimiter();
            app.MapGroup("/api").MapPlaybackEndpoints();
            await app.StartAsync();
            return new FallbackApi(app, new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(app.Urls.First())
            });
        }

        /// <summary>Records each fallback counted by this app's own meter, by its tags.</summary>
        public MeterListener Listen(List<Dictionary<string, object?>> recorded)
        {
            IMeterFactory factory = _app.Services.GetRequiredService<IMeterFactory>();
            MeterListener listener = new()
            {
                InstrumentPublished = (instrument, meterListener) =>
                {
                    if (instrument.Meter.Scope == factory && instrument.Name == PlaybackMetrics.FallbackInstrument)
                    {
                        meterListener.EnableMeasurementEvents(instrument);
                    }
                }
            };
            listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
            {
                Assert.Equal(1, value);
                Dictionary<string, object?> copy = [];
                foreach (KeyValuePair<string, object?> tag in tags)
                {
                    copy[tag.Key] = tag.Value;
                }

                lock (recorded)
                {
                    recorded.Add(copy);
                }
            });
            listener.Start();
            return listener;
        }

        public async Task<HttpResponseMessage> PostAsync(Guid? user, object body)
        {
            HttpRequestMessage request = new(HttpMethod.Post, "/api/playback/fallback")
            {
                Content = JsonContent.Create(body)
            };
            if (user is not null)
            {
                request.Headers.Add(TestUserScheme.Header, user.ToString());
            }

            return await _client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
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

/// <summary>Records the clips it was asked to purge; with <see cref="Fail"/>, refuses like a service that is down.</summary>
public sealed class RecordingStreamCachePurger : IStreamCachePurger
{
    public List<Guid> Purged { get; } = [];

    public bool Fail { get; set; }

    public Task PurgeClipAsync(Guid clipId, CancellationToken cancellationToken)
    {
        Purged.Add(clipId);
        return Fail
            ? Task.FromException(new HttpRequestException("The stream service is down"))
            : Task.CompletedTask;
    }
}

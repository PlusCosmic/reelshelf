using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Reelshelf.Video.Transcoding;
using Xunit;

namespace Reelshelf.Test.Video;

/// <summary>
/// The worker API's credential and request validation: the scheme on its own, and the endpoints as mapped, served by
/// Kestrel on a loopback port with a stand-in site scheme that signs every request in, as a site cookie would.
/// </summary>
public class WorkerAuthenticationTests
{
    private const string Secret = "worker-secret-0123456789abcdef-0123456789";
    private const string AwsSecret = "aws-overflow-secret-0123456789abcdef-01234";
    private const string HomeSecret = "home-server-secret-0123456789abcdef-012345";

    private static readonly Guid RunId = Guid.Parse("7d3c2f1e-0000-4000-8000-000000000001");
    private static readonly Guid LeaseId = Guid.Parse("8d3c2f1e-0000-4000-8000-000000000000");

    private static readonly string[] Endpoints =
    [
        "/api/worker/claim",
        $"/api/worker/{RunId}/source-parts",
        $"/api/worker/{RunId}/progress",
        $"/api/worker/{RunId}/complete",
        $"/api/worker/{RunId}/fail",
        $"/api/worker/{RunId}/release"
    ];

    [Fact]
    public void WorkerOptions_AndMatchSecret_ResolveValidNamedSecrets_AndIgnoreShortOrShadowedOnes()
    {
        // Unset secrets are not warned about.
        WorkerOptions empty = new() { Secret = "", Secrets = { ["aws"] = "", ["home"] = null } };
        Assert.Empty(empty.EffectiveSecrets);
        Assert.Empty(empty.IgnoredSecrets);

        // Short named secrets and a named "default" shadowed by Secret are ignored; valid ones still work.
        WorkerOptions options = Named(Secret);
        options.Secrets["short"] = "short-secret";
        options.Secrets["default"] = AwsSecret + "-other";
        Assert.Equal([Secret], options.EffectiveSecrets.Where(s => s.Name == "default").Select(s => s.Value));
        Assert.DoesNotContain(options.EffectiveSecrets, secret => secret.Name == "short");
        Assert.Contains(options.IgnoredSecrets, ignored => ignored.Name == "short");
        Assert.Contains(options.IgnoredSecrets, ignored => ignored.Name == "default");

        WorkerSecret[] secrets = [new("a", AwsSecret), new("b", HomeSecret), new("c", Secret)];
        Assert.Equal("c", WorkerAuthentication.MatchSecret(secrets, Secret));
        Assert.Equal("a", WorkerAuthentication.MatchSecret(secrets, AwsSecret));
        Assert.Null(WorkerAuthentication.MatchSecret(secrets, "nope"));
        Assert.Null(WorkerAuthentication.MatchSecret(secrets, ""));
        Assert.Null(WorkerAuthentication.MatchSecret([], Secret));
    }

    [Fact]
    public async Task Authentication_AcceptsDefaultAndNamedSecrets_WithWorkerNameAndNoAccount()
    {
        foreach ((string sent, string expectedName) in new[]
                 {
                     (Secret, WorkerOptions.DefaultSecretName),
                     (AwsSecret, "aws"),
                     (HomeSecret, "home")
                 })
        {
            AuthenticateResult result = await Authenticate(Named(Secret), $"Bearer {sent}");
            Assert.True(result.Succeeded);
            Assert.True(result.Principal!.HasClaim(WorkerAuthentication.WorkerClaim, "true"));
            Assert.Null(result.Principal.FindFirst(ClaimTypes.NameIdentifier));
            Assert.Equal(expectedName, WorkerAuthentication.WorkerName(result.Principal));
        }

        // Named secrets work even when the default Secret is empty; short named secrets fail.
        WorkerOptions namedOnly = Named(secret: "");
        namedOnly.Secrets["short"] = "short-secret";
        AuthenticateResult awsOnly = await Authenticate(namedOnly, $"Bearer {AwsSecret}");
        Assert.True(awsOnly.Succeeded);
        Assert.Equal("aws", WorkerAuthentication.WorkerName(awsOnly.Principal!));
        Assert.False((await Authenticate(namedOnly, $"Bearer {Secret}")).Succeeded);
        Assert.False((await Authenticate(namedOnly, "Bearer short-secret")).Succeeded);
    }

    [Theory]
    [InlineData(Secret, null, true)]
    [InlineData(Secret, "Basic d29ya2Vy", true)]
    [InlineData(Secret, $"Bearer {Secret}x", false)]
    [InlineData("short-secret", "Bearer short-secret", false)]
    public async Task Authentication_RejectsMissingNonBearerWrongOrUnusableSecrets(
        string configured,
        string? header,
        bool expectNoResult)
    {
        AuthenticateResult result = await Authenticate(configured, header);

        Assert.False(result.Succeeded);
        Assert.Equal(expectNoResult, result.None);
    }

    [Fact]
    public async Task Endpoints_EnforceDefaultAndNamedSecrets_RefusingMissingWrongShortAndSiteSessions()
    {
        await using WorkerApi api = await WorkerApi.StartAsync(Secret, new Dictionary<string, string?>
        {
            ["Worker:Secrets:aws"] = AwsSecret,
            ["Worker:Secrets:short"] = "short-secret"
        });

        foreach (string endpoint in Endpoints)
        {
            // Site session alone, wrong secret, short secret, and unconfigured secret are all refused with 401.
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.PostAsync(endpoint, bearer: null)).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.PostAsync(endpoint, bearer: "not-the-secret")).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.PostAsync(endpoint, bearer: "short-secret")).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.PostAsync(endpoint, bearer: HomeSecret)).Status);

            // Both the default secret and valid named secrets pass authentication and authorization.
            foreach (string bearer in new[] { Secret, AwsSecret })
            {
                HttpStatusCode status = (await api.PostAsync(endpoint, bearer)).Status;
                Assert.NotEqual(HttpStatusCode.Unauthorized, status);
                Assert.NotEqual(HttpStatusCode.Forbidden, status);
                Assert.NotEqual(HttpStatusCode.BadRequest, status);
            }
        }
    }

    [Fact]
    public async Task Endpoints_RefuseEverything_WhenNoSecretIsConfigured()
    {
        await using WorkerApi api = await WorkerApi.StartAsync(secret: "");

        foreach (string endpoint in Endpoints)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.PostAsync(endpoint, bearer: null)).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.PostAsync(endpoint, bearer: "")).Status);
        }
    }

    [Fact]
    public async Task Endpoints_RejectInvalidRequestPayloads_WithBadRequest()
    {
        await using WorkerApi api = await WorkerApi.StartAsync(Secret);
        string emptyLease = Guid.Empty.ToString();
        string validLease = LeaseId.ToString();

        (string Path, string Json, string? ExpectedMessage)[] cases =
        [
            ($"/api/worker/{RunId}/source-parts", $$"""{"lease_id":"{{emptyLease}}","part_numbers":[1]}""", "lease_id is required"),
            ($"/api/worker/{RunId}/progress", $$"""{"lease_id":"{{emptyLease}}","percent":50}""", "lease_id is required"),
            ($"/api/worker/{RunId}/complete", $$"""{"lease_id":"{{emptyLease}}","length_seconds":10,"size_bytes":100}""", "lease_id is required"),
            ($"/api/worker/{RunId}/fail", $$"""{"lease_id":"{{emptyLease}}","error":"boom","retryable":false}""", "lease_id is required"),
            ($"/api/worker/{RunId}/release", $$"""{"lease_id":"{{emptyLease}}"}""", "lease_id is required"),
            ($"/api/worker/{RunId}/progress", $$"""{"lease_id":"{{validLease}}","percent":-1}""", "percent must be between 0 and 100"),
            ($"/api/worker/{RunId}/progress", $$"""{"lease_id":"{{validLease}}","percent":101}""", "percent must be between 0 and 100"),
            ($"/api/worker/{RunId}/complete", $$"""{"lease_id":"{{validLease}}","length_seconds":-1,"size_bytes":100}""", "length_seconds must be between 0 and 86400"),
            ($"/api/worker/{RunId}/complete", $$"""{"lease_id":"{{validLease}}","length_seconds":86401,"size_bytes":100}""", "length_seconds must be between 0 and 86400"),
            ($"/api/worker/{RunId}/complete", $$"""{"lease_id":"{{validLease}}","length_seconds":"NaN","size_bytes":100}""", null),
            ($"/api/worker/{RunId}/complete", $$"""{"lease_id":"{{validLease}}","length_seconds":10,"size_bytes":0}""", "size_bytes must be positive"),
            ($"/api/worker/{RunId}/complete", $$"""{"lease_id":"{{validLease}}","length_seconds":10,"size_bytes":100,"outputs":[1,2]}""", "outputs must be an object"),
            ($"/api/worker/{RunId}/fail", $$"""{"lease_id":"{{validLease}}","error":"   ","retryable":true}""", "error is required")
        ];

        foreach ((string path, string json, string? expectedMessage) in cases)
        {
            (HttpStatusCode status, string body) = await api.PostAsync(path, Secret, json);
            Assert.Equal(HttpStatusCode.BadRequest, status);
            if (expectedMessage is not null)
            {
                Assert.Contains(expectedMessage, body);
            }
        }
    }

    private static WorkerOptions Named(string secret) => new()
    {
        Secret = secret,
        Secrets = { ["aws"] = AwsSecret, ["home"] = HomeSecret }
    };

    private static Task<AuthenticateResult> Authenticate(string configured, string? header) =>
        Authenticate(new WorkerOptions { Secret = configured }, header);

    private static async Task<AuthenticateResult> Authenticate(WorkerOptions workerOptions, string? header)
    {
        DefaultHttpContext context = new();
        context.Request.Path = "/api/worker/claim";
        if (header is not null)
        {
            context.Request.Headers.Authorization = header;
        }

        WorkerAuthentication handler = new(
            new FixedOptions<AuthenticationSchemeOptions>(new AuthenticationSchemeOptions()),
            NullLoggerFactory.Instance,
            UrlEncoder.Default,
            new FixedOptions<WorkerOptions>(workerOptions));
        await handler.InitializeAsync(
            new AuthenticationScheme(WorkerAuthentication.SchemeName, null, typeof(WorkerAuthentication)),
            context);
        return await handler.AuthenticateAsync();
    }

    private sealed class WorkerApi : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _client;

        private WorkerApi(WebApplication app, HttpClient client)
        {
            _app = app;
            _client = client;
        }

        public static async Task<WorkerApi> StartAsync(string secret, Dictionary<string, string?>? settings = null)
        {
            WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = "Testing"
            });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>(settings ?? [])
            {
                ["Worker:Secret"] = secret
            });

            builder.Services.ConfigureHttpJsonOptions(options =>
            {
                options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
            });

            // The site's default scheme stands in for a signed-in cookie: every request carries an account.
            builder.Services.AddAuthentication(SignedInSite.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, SignedInSite>(SignedInSite.SchemeName, null);
            builder.AddTranscodeWorkers();
            // Stand-in queue so endpoint validation executes without a database; valid payloads fail past validation.
            builder.Services.AddScoped(_ => new TranscodeQueue(null!, null!, null!, null!, NullLogger<TranscodeQueue>.Instance));
            builder.AddReelshelfRateLimiting();

            WebApplication app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseRateLimiter();
            app.MapGroup("/api").MapWorkerEndpoints();
            await app.StartAsync();

            HttpClient client = new(new HttpClientHandler { UseProxy = false })
            {
                BaseAddress = new Uri(app.Urls.First())
            };
            return new WorkerApi(app, client);
        }

        public async Task<(HttpStatusCode Status, string Body)> PostAsync(string path, string? bearer, string? json = null)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, path)
            {
                Content = new StringContent(
                    json ?? $$"""{"lease_id": "{{LeaseId}}", "percent": 5, "error": "x", "retryable": true, "length_seconds": 1, "size_bytes": 1, "part_numbers": [1]}""",
                    Encoding.UTF8, "application/json")
            };
            if (bearer is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            }

            using HttpResponseMessage response = await _client.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class SignedInSite(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Site";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            ClaimsIdentity identity = new([new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }

    private sealed class FixedOptions<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}

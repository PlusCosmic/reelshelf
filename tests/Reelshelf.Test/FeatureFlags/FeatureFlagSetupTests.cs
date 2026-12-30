using FeatBit.Sdk.Server;
using FeatBit.Sdk.Server.Options;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Reelshelf.Auth;
using Reelshelf.FeatureFlags;
using Xunit;

namespace Reelshelf.Test.FeatureFlags;

public class FeatureFlagSetupTests
{
    private static readonly Dictionary<string, string?> Configured = new()
    {
        ["PostHog:ProjectToken"] = "phc_x",
        ["PostHog:SecretKey"] = "phx_y",
        ["PostHog:ProjectId"] = "12345",
        ["PostHog:PersonalApiKey"] = "phx_personal"
    };

    private static readonly Dictionary<string, string?> FeatBitConfigured = new()
    {
        ["FeatBit:EnvSecret"] = " secret ",
        ["FeatBit:StreamingUri"] = " ws://127.0.0.1:1 ",
        ["FeatBit:EventUri"] = "http://127.0.0.1:1"
    };

    [Fact]
    public void PostHogSettings_ParsesEuDefaultsAndValidatesRequiredSecretKey()
    {
        Assert.Null(PostHogSettings.FromConfiguration(Section([])));

        // Without a secret key the SDK would ask PostHog on every check instead of evaluating locally.
        Dictionary<string, string?> missingSecret = new(Configured) { ["PostHog:SecretKey"] = null };
        Assert.Throws<InvalidOperationException>(() => PostHogSettings.FromConfiguration(Section(missingSecret)));

        PostHogSettings? full = PostHogSettings.FromConfiguration(Section(Configured));
        Assert.NotNull(full);
        Assert.Equal(PostHogSettings.DefaultHostUrl, full.HostUrl);
        Assert.Equal(PostHogSettings.DefaultApiHostUrl, full.ApiHostUrl);
        Assert.Equal(PostHogSettings.DefaultPersonSyncInterval, full.PersonSyncInterval);
        Assert.Equal("12345", full.ProjectId);
        Assert.True(full.SyncsPeople);

        PostHogSettings? withoutPeople = PostHogSettings.FromConfiguration(Section(
            new Dictionary<string, string?>(Configured) { ["PostHog:PersonalApiKey"] = " " }));
        Assert.NotNull(withoutPeople);
        Assert.False(withoutPeople.SyncsPeople);
    }

    [Fact]
    public void AddFeatureFlags_WithFullPostHogConfig_WiresEvaluatorPeopleClientAndSyncService()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(Configured);
        builder.AddFeatureFlags();

        using ServiceProvider services = builder.Services.BuildServiceProvider();
        PostHog.PostHogOptions options = services.GetRequiredService<IOptions<PostHog.PostHogOptions>>().Value;

        Assert.IsType<PostHogFeatureFlagEvaluator>(services.GetRequiredService<IFeatureFlagEvaluator>());
        Assert.IsType<PostHogPeopleClient>(services.GetRequiredService<IPostHogPeople>());
        Assert.Equal(PostHogSettings.DefaultHostUrl, options.HostUrl);
        Assert.Equal(FeatureFlagSetup.DefaultPollInterval, options.FeatureFlagPollInterval);
        // PostHog:PersonalApiKey is only for deleting people; flags keep the Project Secret API Key.
        Assert.Equal("phx_y", options.SecretKey);

        List<IHostedService> hosted = services.GetServices<IHostedService>().ToList();
        Assert.Contains(hosted, service => service is PostHogPersonSyncService);
        Assert.DoesNotContain(hosted, service => service is PostHogPersonSyncOffWarning);
    }

    [Fact]
    public void AddFeatureFlags_HandlesMissingPeopleConfigAndUnconfiguredPostHog()
    {
        foreach (string missing in new[] { "PostHog:ProjectId", "PostHog:PersonalApiKey" })
        {
            WebApplicationBuilder partial = WebApplication.CreateBuilder();
            partial.Configuration.AddInMemoryCollection(new Dictionary<string, string?>(Configured)
            {
                [missing] = null
            });
            partial.AddFeatureFlags();

            using ServiceProvider services = partial.Services.BuildServiceProvider();
            Assert.IsType<PostHogFeatureFlagEvaluator>(services.GetRequiredService<IFeatureFlagEvaluator>());
            Assert.IsType<NoPostHogPeople>(services.GetRequiredService<IPostHogPeople>());
            List<IHostedService> hosted = services.GetServices<IHostedService>().ToList();
            Assert.Contains(hosted, service => service is PostHogPersonSyncOffWarning);
            Assert.DoesNotContain(hosted, service => service is PostHogPersonSyncService);
        }

        WebApplicationBuilder unconfigured = WebApplication.CreateBuilder();
        unconfigured.AddFeatureFlags();
        using ServiceProvider noPostHog = unconfigured.Services.BuildServiceProvider();
        Assert.IsType<NoFeatureFlagEvaluator>(noPostHog.GetRequiredService<IFeatureFlagEvaluator>());
        Assert.IsType<NoPostHogPeople>(noPostHog.GetRequiredService<IPostHogPeople>());
        List<IHostedService> noHosted = noPostHog.GetServices<IHostedService>().ToList();
        Assert.DoesNotContain(noHosted, service => service is PostHogPersonSyncService or PostHogPersonSyncOffWarning);
    }

    [Fact]
    public void FeatBitSettings_TrimsAndDefaults_AndIsNullWithoutASecret()
    {
        Assert.Null(FeatBitSettings.FromConfiguration(FeatBitSection([])));
        Assert.Null(FeatBitSettings.FromConfiguration(FeatBitSection(
            new Dictionary<string, string?>(FeatBitConfigured) { ["FeatBit:EnvSecret"] = " " })));

        FeatBitSettings? defaults = FeatBitSettings.FromConfiguration(FeatBitSection(FeatBitConfigured));
        Assert.NotNull(defaults);
        Assert.Equal("secret", defaults.EnvSecret);
        Assert.Equal(new Uri("ws://127.0.0.1:1"), defaults.StreamingUri);
        Assert.Equal(new Uri("http://127.0.0.1:1/api/public/sdk/server/latest-all"), defaults.LatestAllUri);
        Assert.Equal(TimeSpan.FromSeconds(5), defaults.StartWaitTime);
        Assert.Null(defaults.SnapshotPath);

        FeatBitSettings? full = FeatBitSettings.FromConfiguration(FeatBitSection(
            new Dictionary<string, string?>(FeatBitConfigured)
            {
                ["FeatBit:StreamingUri"] = "wss://flags.test",
                ["FeatBit:EventUri"] = "https://flags.test/base/",
                ["FeatBit:StartWaitTime"] = "00:00:01",
                ["FeatBit:SnapshotPath"] = " /app/featbit/snapshot.json "
            }));
        Assert.NotNull(full);
        Assert.Equal(new Uri("https://flags.test/base/api/public/sdk/server/latest-all"), full.LatestAllUri);
        Assert.Equal(TimeSpan.FromSeconds(1), full.StartWaitTime);
        Assert.Equal("/app/featbit/snapshot.json", full.SnapshotPath);
    }

    [Theory]
    [InlineData("StreamingUri", null)]
    [InlineData("StreamingUri", " ")]
    [InlineData("StreamingUri", "featbit-evaluation:5100")]
    [InlineData("StreamingUri", "http://featbit-evaluation:5100")]
    [InlineData("EventUri", null)]
    [InlineData("EventUri", "/relative")]
    [InlineData("EventUri", "ws://featbit-evaluation:5100")]
    [InlineData("StartWaitTime", "00:00:00")]
    // Read as five days.
    [InlineData("StartWaitTime", "5")]
    [InlineData("StartWaitTime", "soon")]
    public void AddFeatureFlags_WithUnusableFeatBitSetting_FailsStartupNamingIt(string key, string? value)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>(FeatBitConfigured) { [$"FeatBit:{key}"] = value });

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(builder.AddFeatureFlags);

        Assert.Contains($"FeatBit:{key}", error.Message);
    }

    [Fact]
    public void FeatBitOptions_SendNoEvents_AndReconnectWithinFiveSeconds()
    {
        FbOptions options = FeatBitTestData.Settings().ToOptions();

        Assert.True(options.DisableEvents);
        Assert.False(options.Offline);
        Assert.Equal("secret", options.EnvSecret);
        Assert.Equal([0, 1, 2, 5], options.ReconnectRetryDelays.Select(delay => delay.TotalSeconds));
        // The SDK refuses a connect timeout longer than the wait.
        Assert.Equal(options.StartWaitTime, options.ConnectTimeout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddFeatureFlags_WithFeatBitConfigured_UsesItAloneEvenBesidePostHog(bool withPostHog)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(FeatBitConfigured);
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["FeatBit:StartWaitTime"] = "00:00:00.1" });
        if (withPostHog)
        {
            builder.Configuration.AddInMemoryCollection(Configured);
        }

        builder.AddFeatureFlags();

        await using ServiceProvider services = builder.Services.BuildServiceProvider();
        Assert.IsType<FeatBitFeatureFlagEvaluator>(services.GetRequiredService<IFeatureFlagEvaluator>());
        Assert.IsType<NoPostHogPeople>(services.GetRequiredService<IPostHogPeople>());
        Assert.Null(services.GetService<PostHog.IPostHogClient>());
        Assert.Equal(["featbit"], HealthChecks(services));
        List<IHostedService> hosted = services.GetServices<IHostedService>().ToList();
        Assert.Contains(hosted, service => service is FeatBitSnapshotSyncService);
        Assert.DoesNotContain(hosted, service => service is PostHogPersonSyncService or PostHogPersonSyncOffWarning);

        await services.GetRequiredService<IFbClient>().CloseAsync();
    }

    [Fact]
    public void AddFeatureFlags_RegistersNoFeatBit_WithPostHogAloneOrWhileGeneratingOpenApi()
    {
        WebApplicationBuilder posthog = WebApplication.CreateBuilder();
        posthog.Configuration.AddInMemoryCollection(Configured);
        posthog.AddFeatureFlags();
        using ServiceProvider withPostHog = posthog.Services.BuildServiceProvider();
        Assert.IsType<PostHogFeatureFlagEvaluator>(withPostHog.GetRequiredService<IFeatureFlagEvaluator>());
        Assert.Null(withPostHog.GetService<IFbClient>());
        Assert.Empty(HealthChecks(withPostHog));

        WebApplicationBuilder openApi = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "OpenApi"
        });
        openApi.Configuration.AddInMemoryCollection(Configured);
        openApi.Configuration.AddInMemoryCollection(FeatBitConfigured);
        openApi.AddFeatureFlags();
        using ServiceProvider generating = openApi.Services.BuildServiceProvider();
        Assert.IsType<NoFeatureFlagEvaluator>(generating.GetRequiredService<IFeatureFlagEvaluator>());
        Assert.IsType<NoPostHogPeople>(generating.GetRequiredService<IPostHogPeople>());
        Assert.Null(generating.GetService<IFbClient>());
        Assert.Empty(HealthChecks(generating));
    }

    [Fact]
    public async Task RequireFeature_ValidatesKeyAndEnforcesAuthAndFlagState()
    {
        Assert.Throws<ArgumentException>(() => new FakeEndpointBuilder().RequireFeature("no-such-flag"));

        // Missing AuthenticatedUser in HttpContext.Items answers 401 Unauthorized.
        object? unauthenticated = await Invoke(new FeatureFlagServiceTests.FakeEvaluator { Enabled = ["beta"] },
            "beta", authenticated: false);
        Assert.IsType<UnauthorizedHttpResult>(unauthenticated);

        object? off = await Invoke(new FeatureFlagServiceTests.FakeEvaluator(), "beta", authenticated: true);
        Assert.IsType<NotFound>(off);

        object? on = await Invoke(new FeatureFlagServiceTests.FakeEvaluator { Enabled = ["beta"] }, "beta",
            authenticated: true);
        Assert.Equal("endpoint ran", on);
    }

    private static async Task<object?> Invoke(IFeatureFlagEvaluator evaluator, string key, bool authenticated)
    {
        ServiceCollection services = new();
        services.AddScoped(_ => FeatureFlagServiceTests.Service(evaluator));
        DefaultHttpContext http = new() { RequestServices = services.BuildServiceProvider() };
        if (authenticated)
        {
            http.Items[AuthenticatedUser.HttpContextKey] = new AuthenticatedUser(Guid.NewGuid(), "ada", null, null,
                null, true, UserRole.Editor, null, []);
        }

        RequireFeatureFilter filter = new(key);
        return await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(http),
            _ => ValueTask.FromResult<object?>("endpoint ran"));
    }

    private static IConfigurationSection Section(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build().GetSection("PostHog");

    private static IConfigurationSection FeatBitSection(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build().GetSection(FeatBitSettings.SectionName);

    private static IEnumerable<string> HealthChecks(IServiceProvider services) =>
        services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Select(registration => registration.Name);

    private sealed class FakeEndpointBuilder : IEndpointConventionBuilder
    {
        public void Add(Action<EndpointBuilder> convention)
        {
        }
    }
}

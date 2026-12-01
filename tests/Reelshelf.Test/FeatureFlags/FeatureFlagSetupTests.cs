using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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

    private sealed class FakeEndpointBuilder : IEndpointConventionBuilder
    {
        public void Add(Action<EndpointBuilder> convention)
        {
        }
    }
}

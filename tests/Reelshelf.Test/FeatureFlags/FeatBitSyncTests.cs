using System.Diagnostics;
using FeatBit.Sdk.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Reelshelf.FeatureFlags;
using Xunit;
using static Reelshelf.Test.FeatureFlags.FeatBitTestData;

namespace Reelshelf.Test.FeatureFlags;

/// <summary>The flags as an app registers them, against an evaluation server over a real WebSocket.</summary>
public sealed class FeatBitSyncTests : IDisposable
{
    private readonly SnapshotDirectory _directory = new();
    private readonly RecordingLoggerProvider _logs = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Flags_SyncAndAreSaved_AndOutliveFeatBitAcrossARestart()
    {
        await using FakeEvaluationServer server = await FakeEvaluationServer.StartAsync(
            Json(Flag(FeatureFlagKeys.PaidPlans, rollout: 1), Flag(FeatureFlagKeys.ClipSearch)));
        await using WebApplication app = await StartAppAsync(server);

        Assert.True(await IsOn(app, FeatureFlagKeys.PaidPlans));
        Assert.Equal(HealthStatus.Healthy, await Health(app));
        // The first sync finished before anything subscribed to changes, and is saved all the same.
        await Eventually(() => Saved() == server.Flags);
        Assert.Equal("secret", server.SeenAuthorization);
        Assert.True(_logs.Has(LogLevel.Warning, FeatureFlagKeys.DesktopUploader));

        await server.PushAsync(Json(Flag(FeatureFlagKeys.PaidPlans), Flag(FeatureFlagKeys.ClipSearch, rollout: 1)));
        await Eventually(() => Saved() == server.Flags);
        Assert.False(await IsOn(app, FeatureFlagKeys.PaidPlans));
        Assert.True(await IsOn(app, FeatureFlagKeys.ClipSearch));

        await server.DisposeAsync();
        await Eventually(() => app.Services.GetRequiredService<IFbClient>().Status == FbClientStatus.Stale);
        Assert.Equal(HealthStatus.Healthy, await Health(app));
        Assert.True(await IsOn(app, FeatureFlagKeys.ClipSearch));

        await using WebApplication restarted = await StartAppAsync(server: null);
        Assert.Equal(HealthStatus.Degraded, await Health(restarted));
        Assert.True(await IsOn(restarted, FeatureFlagKeys.ClipSearch));
        Assert.False(await IsOn(restarted, FeatureFlagKeys.PaidPlans));
    }

    [Fact]
    public async Task AnEmptyEnvironment_IsLoggedAndLeavesTheSavedFlagsAlone()
    {
        string saved = Json(Flag(FeatureFlagKeys.PaidPlans, rollout: 1));
        _directory.Write(saved);
        await using FakeEvaluationServer server = await FakeEvaluationServer.StartAsync(Json());
        await using WebApplication app = await StartAppAsync(server);

        await Eventually(() => _logs.Has(LogLevel.Error, "keeping the snapshot already saved"));

        Assert.True(_logs.Has(LogLevel.Error, "no flags, so every flag is off"));
        Assert.Equal(saved, Saved());
    }

    [Fact]
    public async Task ARefusedSecret_IsUnhealthyEvenWithASnapshot()
    {
        _directory.Write(Json(Flag(FeatureFlagKeys.PaidPlans, rollout: 1)));
        await using FakeEvaluationServer server = await FakeEvaluationServer.StartAsync(Json(), refusesSecret: true);
        await using WebApplication app = await StartAppAsync(server);

        await Eventually(() => app.Services.GetRequiredService<IFbClient>().Status == FbClientStatus.Closed);

        Assert.Equal(HealthStatus.Unhealthy, await Health(app));
    }

    [Fact]
    public async Task ASecretRefusedAfterTheFirstSync_AndShuttingDown_KeepTheFlagsAndStayInService()
    {
        await using FakeEvaluationServer server = await FakeEvaluationServer.StartAsync(
            Json(Flag(FeatureFlagKeys.PaidPlans, rollout: 1)));
        await using WebApplication app = await StartAppAsync(server);
        IFbClient client = app.Services.GetRequiredService<IFbClient>();
        Assert.Equal(FbClientStatus.Ready, client.Status);

        // The SDK takes a refusal after a sync as passing, and keeps retrying instead of closing.
        await server.RefuseSecretAsync();
        await Eventually(() => client.Status == FbClientStatus.Stale && server.Refusals > 1);
        Assert.Equal(FbClientStatus.Stale, client.Status);
        Assert.Equal(HealthStatus.Healthy, await Health(app));
        Assert.True(await IsOn(app, FeatureFlagKeys.PaidPlans));

        // Stopping closes the client; taking the instance out of service is the shutdown drain's job.
        await app.StopAsync();
        Assert.Equal(FbClientStatus.Closed, client.Status);
        Assert.Equal(HealthStatus.Degraded, await Health(app));
        Assert.True(await IsOn(app, FeatureFlagKeys.PaidPlans));
    }

    /// <summary>Without a server, at an address nothing listens on.</summary>
    private async Task<WebApplication> StartAppAsync(FakeEvaluationServer? server)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Testing"
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(_logs);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FeatBit:EnvSecret"] = "secret",
            ["FeatBit:StreamingUri"] = (server?.WebSocketUri ?? new Uri("ws://127.0.0.1:1")).ToString(),
            ["FeatBit:EventUri"] = (server?.HttpUri ?? new Uri("http://127.0.0.1:1")).ToString(),
            // A start that can't sync waits this long; one that can returns as soon as it has.
            ["FeatBit:StartWaitTime"] = server is null || server.RefusesSecret ? "00:00:00.2" : "00:00:10",
            ["FeatBit:SnapshotPath"] = _directory.File
        });
        builder.AddFeatureFlags();
        WebApplication app = builder.Build();
        await app.StartAsync();
        return app;
    }

    private string? Saved() => File.Exists(_directory.File) ? File.ReadAllText(_directory.File) : null;

    private static async Task<bool> IsOn(WebApplication app, string key) =>
        (await app.Services.GetRequiredService<IFeatureFlagEvaluator>()
            .GetEnabledAsync(FeatureFlagSubject.Anonymous, [key], CancellationToken.None)).Contains(key);

    private static async Task<HealthStatus> Health(WebApplication app) =>
        (await app.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync()).Entries["featbit"].Status;

    private static async Task Eventually(Func<bool> condition)
    {
        Stopwatch waited = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(15), "It didn't happen in time");
            await Task.Delay(20);
        }
    }
}

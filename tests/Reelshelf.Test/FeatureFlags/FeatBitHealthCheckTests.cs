using FeatBit.Sdk.Server;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Reelshelf.FeatureFlags;
using Xunit;
using static Reelshelf.Test.FeatureFlags.FeatBitTestData;

namespace Reelshelf.Test.FeatureFlags;

public class FeatBitHealthCheckTests
{
    [Theory]
    [InlineData(FbClientStatus.Ready, true, false, HealthStatus.Healthy)]
    // Lost FeatBit while running: the flags are still in memory.
    [InlineData(FbClientStatus.Stale, true, false, HealthStatus.Healthy)]
    // Closed for good after a sync: still in memory, so it mustn't take running instances out of service.
    [InlineData(FbClientStatus.Closed, true, false, HealthStatus.Degraded)]
    [InlineData(FbClientStatus.Closed, true, true, HealthStatus.Degraded)]
    [InlineData(FbClientStatus.NotReady, false, true, HealthStatus.Degraded)]
    [InlineData(FbClientStatus.NotReady, false, false, HealthStatus.Unhealthy)]
    // Refused before the first sync, which the SDK never retries, so a snapshot mustn't let the deploy through.
    [InlineData(FbClientStatus.Closed, false, true, HealthStatus.Unhealthy)]
    [InlineData(FbClientStatus.Closed, false, false, HealthStatus.Unhealthy)]
    public async Task CheckHealthAsync_FollowsTheClientAndTheSnapshot(FbClientStatus status, bool initialized,
        bool hasSnapshot, HealthStatus expected)
    {
        using SnapshotDirectory directory = new();
        if (hasSnapshot)
        {
            directory.Write(Json(Flag("saved")));
        }

        FeatBitHealthCheck check = new(FakeFbClient.With(status, initialized).Client,
            new FeatBitSnapshotStore(Settings(directory.File), NullLogger<FeatBitSnapshotStore>.Instance));

        HealthCheckResult result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(expected, result.Status);
        Assert.Equal(status.ToString(), result.Data["status"]);
    }
}

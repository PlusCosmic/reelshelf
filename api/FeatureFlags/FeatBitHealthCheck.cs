using FeatBit.Sdk.Server;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Reelshelf.FeatureFlags;

/// <summary>
/// Holds a deploy back until flags are right. A client FeatBit refused before its first sync never retries, so it is
/// unhealthy even with a snapshot; one that is only waiting for FeatBit serves from its snapshot (degraded, which
/// <c>/health</c> still answers with 200). After the first sync the flags are in memory, so nothing about FeatBit fails
/// the check again: while the client reconnects it is healthy, and one closed for good, whose flags no longer change, is
/// degraded.
/// </summary>
public sealed class FeatBitHealthCheck(IFbClient online, FeatBitSnapshotStore snapshots) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        FbClientStatus status = online.Status;
        Dictionary<string, object> data = new() { ["status"] = status.ToString() };

        HealthCheckResult result = (online.Initialized, status) switch
        {
            (true, FbClientStatus.Closed) => HealthCheckResult.Degraded(
                "Serving the last synced feature flags; the FeatBit client is closed", data: data),
            (true, _) => HealthCheckResult.Healthy($"FeatBit flags are synced ({status})", data),
            (false, FbClientStatus.Closed) => HealthCheckResult.Unhealthy(
                "FeatBit closed the connection (check secret or clock skew)", data: data),
            _ when snapshots.Client is not null => HealthCheckResult.Degraded(
                "Serving feature flags from cached snapshot while waiting for FeatBit", data: data),
            _ => HealthCheckResult.Unhealthy("Waiting for initial FeatBit flag sync", data: data)
        };
        return Task.FromResult(result);
    }
}

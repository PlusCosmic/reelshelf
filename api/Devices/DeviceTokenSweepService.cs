using Microsoft.Extensions.Options;
using Reelshelf.AppSessions;

namespace Reelshelf.Devices;

/// <summary>What one sweep did.</summary>
public sealed record DeviceSweepResult(
    int ExpiredRequests,
    int RevokedTokens,
    int RevokedAppSessions,
    int DeletedAppAuthCodes);

/// <summary>
/// Deletes sign-in requests past their expiry, revokes device tokens and app sessions unused for
/// <see cref="DeviceOptions.RevokeUnusedAfter"/>, deletes the rows of devices and phones signed out since the last
/// sweep, and deletes the phone apps' one-time codes once expired or redeemed.
/// </summary>
public sealed class DeviceTokenSweeper(
    DeviceStatements statements,
    AppSessionStatements appSessions,
    IOptionsMonitor<DeviceOptions> options,
    ILogger<DeviceTokenSweeper> logger)
{
    public async Task<DeviceSweepResult> SweepAsync()
    {
        TimeSpan unusedFor = options.CurrentValue.RevokeUnusedAfter;
        int expired = await statements.DeleteExpiredAuthorizations();
        int revoked = await statements.RevokeUnused(unusedFor);
        int deleted = await statements.DeleteRevoked();
        int revokedSessions = await appSessions.RevokeUnused(unusedFor);
        int deletedSessions = await appSessions.DeleteRevoked();
        int deletedCodes = await appSessions.DeleteSpentAuthCodes();
        if (expired > 0 || revoked > 0 || deleted > 0 || revokedSessions > 0 || deletedSessions > 0 || deletedCodes > 0)
        {
            logger.LogInformation(
                "Deleted {ExpiredRequests} expired device sign-ins, revoked {RevokedTokens} unused device tokens " +
                "and {RevokedAppSessions} unused app sessions, deleted {DeletedTokens} signed-out devices and " +
                "{DeletedAppSessions} signed-out app sessions, and deleted {DeletedAppAuthCodes} spent app sign-in codes",
                expired, revoked, revokedSessions, deleted, deletedSessions, deletedCodes);
        }

        return new DeviceSweepResult(expired, revoked, revokedSessions, deletedCodes);
    }
}

/// <summary>Runs <see cref="DeviceTokenSweeper"/> every <see cref="DeviceOptions.SweepInterval"/>; never in <c>OpenApi</c>.</summary>
public sealed class DeviceTokenSweepService(
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<DeviceOptions> options,
    ILogger<DeviceTokenSweepService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // A while after startup, so a deploy's restart doesn't sweep before the rest of the app is up.
            await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<DeviceTokenSweeper>().SweepAsync();
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    logger.LogError(error, "The device token sweep failed");
                }

                await Task.Delay(options.CurrentValue.SweepInterval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}

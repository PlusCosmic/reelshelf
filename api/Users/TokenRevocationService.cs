using Reelshelf.Auth.Apple;

namespace Reelshelf.Users;

/// <summary>
/// Drains <c>pending_token_revocation</c>: revokes each queued Apple refresh token at Apple and removes it. A failed
/// revocation is retried with exponential backoff, and given up on (and the token dropped) after
/// <see cref="MaxAttempts"/>, so a token Apple keeps refusing isn't kept for ever.
/// </summary>
public sealed class TokenRevocationService(
    IPendingTokenRevocationStore store,
    IAppleTokenRevoker revoker,
    ProviderTokenProtector tokenProtector,
    ILogger<TokenRevocationService> logger)
{
    public const int MaxAttempts = 10;
    private const int BatchSize = 20;

    /// <summary>Long enough for one revocation call; a row whose drain died is retried after it.</summary>
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan FirstRetry = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LongestRetry = TimeSpan.FromHours(12);

    /// <summary>The wait after the <paramref name="failures"/>th failure: 1, 2, 4, 8 minutes and so on, up to 12 hours.</summary>
    public static TimeSpan RetryAfter(int failures)
    {
        double minutes = FirstRetry.TotalMinutes * Math.Pow(2, Math.Max(0, failures - 1));
        return minutes >= LongestRetry.TotalMinutes ? LongestRetry : TimeSpan.FromMinutes(minutes);
    }

    /// <summary>Works through every due row; returns how many tokens were revoked.</summary>
    public async Task<int> DrainAsync(CancellationToken cancellationToken)
    {
        int revoked = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            List<PendingTokenRevocation> batch = await store.ClaimDue(BatchSize, Lease);
            foreach (PendingTokenRevocation pending in batch)
            {
                if (await RevokeAsync(pending, cancellationToken))
                {
                    revoked++;
                }
            }

            if (batch.Count < BatchSize)
            {
                break;
            }
        }

        return revoked;
    }

    private async Task<bool> RevokeAsync(PendingTokenRevocation pending, CancellationToken cancellationToken)
    {
        string? refreshToken = tokenProtector.Unprotect(pending.RefreshToken);
        if (pending.Provider != AuthProvider.Apple || refreshToken is null)
        {
            // Encrypted with keys this instance no longer has, or from a provider with nothing to revoke.
            logger.LogWarning("Dropped queued {Provider} token {Id}: it can't be revoked", pending.Provider, pending.Id);
            await store.Remove(pending.Id);
            return false;
        }

        AppleRevokeResult result;
        try
        {
            result = await revoker.RevokeRefreshTokenAsync(refreshToken, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            result = AppleRevokeResult.Failed(ex.GetType().Name);
        }

        if (result.Succeeded)
        {
            await store.Remove(pending.Id);
            logger.LogInformation("Revoked queued {Provider} token {Id}", pending.Provider, pending.Id);
            return true;
        }

        int failures = pending.Attempts + 1;
        if (failures >= MaxAttempts)
        {
            logger.LogError("Gave up revoking {Provider} token {Id} after {Attempts} attempts ({Error}); dropped it",
                pending.Provider, pending.Id, failures, result.Error);
            await store.Remove(pending.Id);
            return false;
        }

        TimeSpan retryAfter = RetryAfter(failures);
        logger.LogWarning("Revoking {Provider} token {Id} failed ({Error}); retrying in {RetryAfter}",
            pending.Provider, pending.Id, result.Error, retryAfter);
        await store.RecordFailure(pending.Id, result.Error ?? "unknown", retryAfter);
        return false;
    }
}

/// <summary>Lets an unlink or account deletion start a revocation pass straight away instead of waiting for the next poll.</summary>
public sealed class TokenRevocationSignal
{
    private readonly SemaphoreSlim _wake = new(0, 1);

    public void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // A wake-up is already pending.
        }
    }

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        return _wake.WaitAsync(timeout, cancellationToken);
    }
}

/// <summary>
/// Revokes queued provider tokens as soon as they are queued, and retries failures as they fall due. Runs where
/// Apple is configured and <c>AccountDeletion:Enabled</c> is true, the instance that does account clean-up (dev shares
/// prod's database and leaves it to prod).
/// </summary>
public sealed class PendingTokenRevocationBackgroundService(
    ILogger<PendingTokenRevocationBackgroundService> logger,
    IServiceScopeFactory scopeFactory,
    TokenRevocationSignal signal,
    AppleConfiguration apple,
    IConfiguration configuration)
    : BackgroundService
{
    /// <summary>How often the queue is checked for retries that have fallen due when nothing wakes the service.</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!apple.IsEnabled || !configuration.GetValue("AccountDeletion:Enabled", true))
        {
            logger.LogInformation("Token revocation doesn't run on this instance");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using IServiceScope scope = scopeFactory.CreateScope();
                await scope.ServiceProvider.GetRequiredService<TokenRevocationService>().DrainAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Failed to drain the token revocation queue");
            }

            try
            {
                await signal.WaitAsync(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}

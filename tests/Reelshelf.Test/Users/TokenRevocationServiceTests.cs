using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Reelshelf.Auth.Apple;
using Reelshelf.Users;
using Xunit;

namespace Reelshelf.Test.Users;

public class TokenRevocationServiceTests
{
    private static readonly ProviderTokenProtector Protector = new(new EphemeralDataProtectionProvider());

    [Fact]
    public async Task Drain_RevokesAndRemovesQueuedTokens_RetriesFailuresWithBackoff_AndDropsUnreadableOnes()
    {
        FakeQueue queue = new();
        Guid ok = queue.Add(AuthProvider.Apple, Protector.Protect("rt-ok")!);
        Guid flaky = queue.Add(AuthProvider.Apple, Protector.Protect("rt-flaky")!, attempts: 2);
        Guid unreadable = queue.Add(AuthProvider.Apple, "ciphertext-from-another-key-ring");
        FakeRevoker revoker = new() { Failing = { "rt-flaky" } };
        TokenRevocationService service = new(queue, revoker, Protector, NullLogger<TokenRevocationService>.Instance);

        Assert.Equal(1, await service.DrainAsync(CancellationToken.None));

        Assert.Equal(["rt-ok", "rt-flaky"], revoker.Revoked);
        Assert.Equal([flaky], queue.Rows.Keys);
        Assert.Equal((3, "400 invalid_grant", TokenRevocationService.RetryAfter(3)), queue.Failures[flaky]);
        Assert.DoesNotContain(ok, queue.Rows.Keys);
        Assert.DoesNotContain(unreadable, queue.Rows.Keys);

        // Apple accepts it on a later pass.
        revoker.Failing.Clear();
        Assert.Equal(1, await service.DrainAsync(CancellationToken.None));
        Assert.Empty(queue.Rows);
    }

    [Fact]
    public async Task Drain_GivesUpAfterMaxAttempts_AndTreatsNetworkErrorsAsFailures()
    {
        FakeQueue queue = new();
        queue.Add(AuthProvider.Apple, Protector.Protect("rt-last")!, attempts: TokenRevocationService.MaxAttempts - 1);
        Guid offline = queue.Add(AuthProvider.Apple, Protector.Protect("rt-offline")!);
        FakeRevoker revoker = new() { Failing = { "rt-last" }, Throwing = { "rt-offline" } };
        TokenRevocationService service = new(queue, revoker, Protector, NullLogger<TokenRevocationService>.Instance);

        Assert.Equal(0, await service.DrainAsync(CancellationToken.None));

        Assert.Equal([offline], queue.Rows.Keys);
        Assert.Equal(1, queue.Failures[offline].Attempts);
        Assert.Equal("HttpRequestException", queue.Failures[offline].Error);
    }

    [Fact]
    public void RetryAfter_DoublesFromAMinute_UpToTwelveHours()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), TokenRevocationService.RetryAfter(1));
        Assert.Equal(TimeSpan.FromMinutes(2), TokenRevocationService.RetryAfter(2));
        Assert.Equal(TimeSpan.FromMinutes(256), TokenRevocationService.RetryAfter(9));
        Assert.Equal(TimeSpan.FromHours(12), TokenRevocationService.RetryAfter(20));
    }

    private sealed class FakeQueue : IPendingTokenRevocationStore
    {
        public Dictionary<Guid, PendingTokenRevocation> Rows { get; } = [];
        public Dictionary<Guid, (int Attempts, string Error, TimeSpan RetryAfter)> Failures { get; } = [];
        private readonly HashSet<Guid> _due = [];

        public Guid Add(string provider, string refreshToken, int attempts = 0)
        {
            Guid id = Guid.NewGuid();
            Rows[id] = new PendingTokenRevocation(id, provider, refreshToken, attempts);
            _due.Add(id);
            return id;
        }

        public Task<List<PendingTokenRevocation>> ClaimDue(int limit, TimeSpan lease)
        {
            List<PendingTokenRevocation> claimed = Rows.Values.Where(row => _due.Contains(row.Id)).Take(limit).ToList();
            foreach (PendingTokenRevocation row in claimed)
            {
                _due.Remove(row.Id);
            }

            return Task.FromResult(claimed);
        }

        public Task Remove(Guid id)
        {
            Rows.Remove(id);
            return Task.CompletedTask;
        }

        public Task RecordFailure(Guid id, string error, TimeSpan retryAfter)
        {
            PendingTokenRevocation row = Rows[id];
            Rows[id] = row with { Attempts = row.Attempts + 1 };
            Failures[id] = (row.Attempts + 1, error, retryAfter);
            // Fallen due again by the next pass, as if the backoff had passed.
            _due.Add(id);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeRevoker : IAppleTokenRevoker
    {
        public HashSet<string> Failing { get; } = [];
        public HashSet<string> Throwing { get; } = [];
        public List<string> Revoked { get; } = [];

        public Task<AppleRevokeResult> RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken)
        {
            if (Throwing.Contains(refreshToken))
            {
                throw new HttpRequestException("offline");
            }

            Revoked.Add(refreshToken);
            return Task.FromResult(Failing.Contains(refreshToken)
                ? AppleRevokeResult.Failed("400 invalid_grant")
                : AppleRevokeResult.Revoked);
        }
    }
}

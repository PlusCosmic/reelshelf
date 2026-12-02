using Reelshelf.Auth;
using Reelshelf.Billing;
using Reelshelf.Exceptions;
using Reelshelf.FeatureFlags;
using Xunit;

namespace Reelshelf.Test.Auth;

public class AccountAccessServiceTests
{
    private static readonly AuthenticatedUser Admin =
        new(Guid.NewGuid(), "admin", null, null, null, true, UserRole.Admin, null, []);

    [Fact]
    public async Task Validation_EnforcesReasonBoundsSelfGuardsAndGrantableTiers()
    {
        FakeStore store = new();
        AccountAccessService access = new(store);
        Guid target = Guid.NewGuid();

        await Assert.ThrowsAsync<BadRequestException>(() =>
            access.SetRole(Admin, Admin.Id, UserRole.Editor, "stepping down"));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            access.SetSuspended(Admin, Admin.Id, true, "self suspend"));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            access.SetGrantedTier(Admin, target, AccountTier.Free, "test"));

        foreach (string? badReason in new string?[] { null, "", "   ", new string('x', AccountAccessService.MaxReasonLength + 1) })
        {
            await Assert.ThrowsAsync<BadRequestException>(() => access.SetRole(Admin, target, UserRole.Admin, badReason));
            await Assert.ThrowsAsync<BadRequestException>(() =>
                access.SetGrantedTier(Admin, target, AccountTier.Pro, badReason));
            await Assert.ThrowsAsync<BadRequestException>(() => access.SetSuspended(Admin, target, true, badReason));
        }

        Assert.Empty(store.Calls);

        // Exact 500-character reason (after trimming) is accepted.
        string maxReason = new('x', AccountAccessService.MaxReasonLength);
        await access.SetGrantedTier(Admin, target, AccountTier.Pro, $" {maxReason} ");
        Assert.Equal([$"tier {target} Pro {Admin.Id} {maxReason}"], store.Calls);
    }

    [Fact]
    public async Task RoleAndTierChanges_TrimReason_AndWakePersonSyncOnlyWhenChanged()
    {
        FakeStore store = new() { Outcome = AccessChangeOutcome.Changed };
        PostHogPersonSyncSignal signal = new();
        AccountAccessService access = new(store, signal);
        Guid account = Guid.NewGuid();

        await access.SetRole(Admin, account, UserRole.Admin, " helps run the site ");
        Assert.True(await signal.WaitAsync(TimeSpan.Zero, CancellationToken.None));

        await access.SetGrantedTier(Admin, account, null, " no longer testing ");
        Assert.True(await signal.WaitAsync(TimeSpan.Zero, CancellationToken.None));

        // Unchanged outcomes must NOT wake the person sync.
        store.Outcome = AccessChangeOutcome.Unchanged;
        await access.SetRole(Admin, account, UserRole.Admin, "already admin");
        Assert.False(await signal.WaitAsync(TimeSpan.Zero, CancellationToken.None));
        await access.SetGrantedTier(Admin, account, null, "already none");
        Assert.False(await signal.WaitAsync(TimeSpan.Zero, CancellationToken.None));

        Assert.Equal(
        [
            $"role {account} Admin {Admin.Id} helps run the site",
            $"tier {account} none {Admin.Id} no longer testing",
            $"role {account} Admin {Admin.Id} already admin",
            $"tier {account} none {Admin.Id} already none"
        ], store.Calls);
    }

    [Fact]
    public async Task SetSuspended_TrimsReason_AndNeverWakesPersonSync()
    {
        FakeStore store = new() { Outcome = AccessChangeOutcome.Changed };
        PostHogPersonSyncSignal signal = new();
        AccountAccessService access = new(store, signal);
        Guid account = Guid.NewGuid();

        await access.SetSuspended(Admin, account, true, " repeated abuse ");
        await access.SetSuspended(Admin, account, false, " appeal upheld ");

        Assert.False(await signal.WaitAsync(TimeSpan.Zero, CancellationToken.None));
        Assert.Equal(
        [
            $"suspended {account} True {Admin.Id} repeated abuse",
            $"suspended {account} False {Admin.Id} appeal upheld"
        ], store.Calls);
    }

    [Fact]
    public async Task Outcomes_MapToExpectedHttpExceptions()
    {
        Guid target = Guid.NewGuid();

        await Assert.ThrowsAsync<ConflictException>(() =>
            new AccountAccessService(new FakeStore { Outcome = AccessChangeOutcome.LastAdmin })
                .SetRole(Admin, target, UserRole.Editor, "test"));
        await Assert.ThrowsAsync<ConflictException>(() =>
            new AccountAccessService(new FakeStore { Outcome = AccessChangeOutcome.IsAdmin })
                .SetSuspended(Admin, target, true, "test"));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            new AccountAccessService(new FakeStore { Outcome = AccessChangeOutcome.NotFound })
                .SetGrantedTier(Admin, target, AccountTier.Plus, "test"));
    }

    [Fact]
    public void GrantedTiers_Parse_MatchesGrantableTiersOnly()
    {
        Assert.Equal(AccountTier.Plus, GrantedTiers.Parse("plus"));
        Assert.Equal(AccountTier.Pro, GrantedTiers.Parse("Pro"));
        Assert.Equal(AccountTier.Unlimited, GrantedTiers.Parse("UNLIMITED"));

        foreach (string? invalid in new string?[] { "free", "3", "", null })
        {
            Assert.Null(GrantedTiers.Parse(invalid));
        }
    }

    private sealed class FakeStore : IAccountAccessStore
    {
        public AccessChangeOutcome Outcome { get; set; } = AccessChangeOutcome.Changed;

        public List<string> Calls { get; } = [];

        public Task<AccessChangeOutcome> SetRole(Guid userId, UserRole role, Guid changedBy, string reason)
        {
            Calls.Add($"role {userId} {role} {changedBy} {reason}");
            return Task.FromResult(Outcome);
        }

        public Task<AccessChangeOutcome> SetGrantedTier(Guid userId, AccountTier? tier, Guid changedBy,
            string reason)
        {
            Calls.Add($"tier {userId} {tier?.ToString() ?? "none"} {changedBy} {reason}");
            return Task.FromResult(Outcome);
        }

        public Task<AccessChangeOutcome> SetSuspended(Guid userId, bool suspended, Guid changedBy, string reason)
        {
            Calls.Add($"suspended {userId} {suspended} {changedBy} {reason}");
            return Task.FromResult(Outcome);
        }

        public Task<AccountTier?> GetGrantedTier(Guid userId) => throw new NotSupportedException();

        public Task<List<Guid>> GetUserIdsWithGrantedTierAtLeast(AccountTier minimum) =>
            throw new NotSupportedException();

        public Task<List<AccountAccessRow>> FindAccounts(string query, int limit) => throw new NotSupportedException();

        public Task<AccountAccessRow?> GetAccount(Guid userId) => throw new NotSupportedException();

        public Task<List<AccountAccessChange>> GetChanges(Guid userId) => throw new NotSupportedException();
    }
}

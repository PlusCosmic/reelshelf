using Dapper;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Reelshelf.Auth;
using Reelshelf.Billing;
using Reelshelf.Core;
using Reelshelf.Exceptions;
using Reelshelf.Plans;
using Reelshelf.Test.Billing;
using Reelshelf.Test.Video;
using Xunit;

namespace Reelshelf.Test.Plans;

public class TierLimitsTests
{
    [Fact]
    public void Tiers_HaveExpectedLimitsAndTranscriptEntitlements()
    {
        Assert.Equal(new TierLimits(100, 60, 200), TierLimits.For(AccountTier.Free));
        Assert.Equal(new TierLimits(1_000, 120, 2_000), TierLimits.For(AccountTier.Plus));
        Assert.Equal(new TierLimits(5_000, 120, 10_000), TierLimits.For(AccountTier.Pro));
        Assert.Equal(new TierLimits(null, null, null), TierLimits.For(AccountTier.Unlimited));

        Assert.False(TierLimits.HasTranscripts(AccountTier.Free));
        Assert.False(TierLimits.HasTranscripts(AccountTier.Plus));
        Assert.True(TierLimits.HasTranscripts(AccountTier.Pro));
        Assert.True(TierLimits.HasTranscripts(AccountTier.Unlimited));
    }

    [Fact]
    public void LengthProblem_AppliesOneSecondToleranceAndUpgradeWording()
    {
        TierLimits free = TierLimits.For(AccountTier.Free);
        foreach (double allowed in new[] { 30.0, 60.0, 60.99, 61.0 })
        {
            Assert.Null(free.LengthProblem(allowed));
        }

        Assert.NotNull(free.LengthProblem(61.01));
        Assert.Equal("This clip is 95 s. Your plan keeps clips up to 1 min, so trim it or upgrade for clips up to 2 min.",
            free.LengthProblem(95.4));

        foreach (AccountTier paid in new[] { AccountTier.Plus, AccountTier.Pro })
        {
            TierLimits limits = TierLimits.For(paid);
            Assert.Null(limits.LengthProblem(120.5));
            Assert.Null(limits.LengthProblem(121.0));
            Assert.NotNull(limits.LengthProblem(121.01));
            Assert.Equal("This clip is 150 s, and clips can be up to 2 min. Trim it, then add it again.",
                limits.LengthProblem(150));
        }

        Assert.Null(TierLimits.For(AccountTier.Unlimited).LengthProblem(3_600));
        Assert.Null(free.LengthProblem(null));
    }

    [Theory]
    [InlineData(AccountTier.Free, 100, 200, "Delete some, or upgrade to keep more.", "Try again later, or upgrade.")]
    [InlineData(AccountTier.Plus, 1_000, 2_000, "Delete some, or upgrade to keep more.", "Try again later, or upgrade.")]
    [InlineData(AccountTier.Pro, 5_000, 10_000, "Delete some to add more.", "Try again later.")]
    [InlineData(AccountTier.Unlimited, null, null, null, null)]
    public void NewClipProblem_EnforcesCountAnd30DayLimitsWithUpgradeWording(
        AccountTier tier, int? maxClips, int? maxNewClips, string? countEnding, string? windowEnding)
    {
        TierLimits limits = TierLimits.For(tier);
        if (maxClips is null || maxNewClips is null)
        {
            Assert.Null(new AccountPlan(tier, limits, 1_000_000, 1_000_000, 0).NewClipProblem());
            return;
        }

        Assert.Null(new AccountPlan(tier, limits, 0, 0, 0).NewClipProblem());
        Assert.Null(new AccountPlan(tier, limits, maxClips.Value - 1, maxNewClips.Value - 1, 0).NewClipProblem());

        string? atCount = new AccountPlan(tier, limits, maxClips.Value, 0, 0).NewClipProblem();
        Assert.NotNull(atCount);
        Assert.StartsWith($"Your plan keeps up to {maxClips.Value:N0} clips and you have {maxClips.Value:N0}.", atCount);
        Assert.EndsWith(countEnding!, atCount);

        string? overCount = new AccountPlan(tier, limits, maxClips.Value + 50, 0, 0).NewClipProblem();
        Assert.StartsWith($"Your plan keeps up to {maxClips.Value:N0} clips and you have {maxClips.Value + 50:N0}.",
            overCount);

        string? atWindow = new AccountPlan(tier, limits, 10, maxNewClips.Value, 0).NewClipProblem();
        Assert.NotNull(atWindow);
        Assert.StartsWith($"You've added {maxNewClips.Value:N0} clips in the last 30 days", atWindow);
        Assert.EndsWith(windowEnding!, atWindow);
    }

    [PostgresFact]
    public async Task AccountPlanService_EnsureCanCreateClip_EnforcesByteBackstopAndUnlimitedBypass()
    {
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        string schema = $"plan_service_test_{Guid.NewGuid():N}";
        await using (NpgsqlConnection admin = new(PostgresFactAttribute.ConnectionString))
        {
            await admin.OpenAsync();
            await admin.ExecuteAsync($"CREATE SCHEMA {schema}");
        }

        await using NpgsqlDataSource dataSource = ReelshelfDataSource.Create(
            $"{PostgresFactAttribute.ConnectionString};Search Path={schema}");
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync();
        try
        {
            await connection.ExecuteAsync("CREATE TABLE app_user (id uuid PRIMARY KEY)");
            await TestClipSchema.CreateAsync(connection);
            await connection.ExecuteAsync(
                await File.ReadAllTextAsync(TestClipSchema.MigrationPath("V46__clip_creation.sql")));

            Guid freeUser = Guid.NewGuid();
            Guid unlimitedUser = Guid.NewGuid();
            await connection.ExecuteAsync("INSERT INTO app_user (id) VALUES (@freeUser), (@unlimitedUser)",
                new { freeUser, unlimitedUser });

            await connection.ExecuteAsync("""
                INSERT INTO clip (id, owner_id, video_id, game_category_id, storage_size)
                VALUES (@c1, @freeUser, @c1, @c1, @freeUsed),
                       (@c2, @unlimitedUser, @c2, @c2, @unlimitedUsed)
                """, new
            {
                c1 = Guid.NewGuid(),
                freeUser,
                freeUsed = AccountPlanService.DefaultBackstopBytes - 100,
                c2 = Guid.NewGuid(),
                unlimitedUser,
                unlimitedUsed = AccountPlanService.DefaultBackstopBytes
            });

            FakeAccessStore access = new();
            access.GrantedTiers[unlimitedUser] = AccountTier.Unlimited;
            AccountTierService tiers = new(new FakeStore(), access);
            ClipsStatements clips = new(dataSource.CreateConnection());

            AccountPlanService defaultService = new(tiers, clips, TimeProvider.System,
                new ConfigurationBuilder().Build());

            // Exactly fills the 1 TiB backstop -> allowed; 1 byte over -> rejected.
            await defaultService.EnsureCanCreateClip(freeUser, 100, 61.0);
            PlanLimitExceededException overBackstop = await Assert.ThrowsAsync<PlanLimitExceededException>(() =>
                defaultService.EnsureCanCreateClip(freeUser, 101, 60.0));
            Assert.Contains("storage limit", overBackstop.Message);

            // Overflow-safe subtraction: long.MaxValue does not wrap around to pass.
            await Assert.ThrowsAsync<PlanLimitExceededException>(() =>
                defaultService.EnsureCanCreateClip(freeUser, long.MaxValue, 60.0));

            // Length boundary enforced through EnsureCanCreateClip too.
            await Assert.ThrowsAsync<PlanLimitExceededException>(() =>
                defaultService.EnsureCanCreateClip(freeUser, 10, 61.01));

            // Unlimited bypasses the byte backstop and length limit entirely.
            await defaultService.EnsureCanCreateClip(unlimitedUser, long.MaxValue, 3_600);

            // Custom backstop already exceeded -> even a 0-byte clip is rejected for non-Unlimited.
            IConfiguration smallBackstop = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:BackstopBytes"] = "500" })
                .Build();
            AccountPlanService tightService = new(tiers, clips, TimeProvider.System, smallBackstop);
            await Assert.ThrowsAsync<PlanLimitExceededException>(() =>
                tightService.EnsureCanCreateClip(freeUser, 0, 10.0));
        }
        finally
        {
            await connection.ExecuteAsync($"DROP SCHEMA {schema} CASCADE");
        }
    }

    private sealed class FakeAccessStore : IAccountAccessStore
    {
        public Dictionary<Guid, AccountTier?> GrantedTiers { get; } = [];

        public Task<AccountTier?> GetGrantedTier(Guid userId) =>
            Task.FromResult(GrantedTiers.GetValueOrDefault(userId));

        public Task<List<Guid>> GetUserIdsWithGrantedTierAtLeast(AccountTier minimum) =>
            Task.FromResult<List<Guid>>([]);

        public Task<List<AccountAccessRow>> FindAccounts(string query, int limit) =>
            throw new NotImplementedException();

        public Task<AccountAccessRow?> GetAccount(Guid userId) => throw new NotImplementedException();
        public Task<List<AccountAccessChange>> GetChanges(Guid userId) => throw new NotImplementedException();

        public Task<AccessChangeOutcome> SetRole(Guid userId, UserRole role, Guid changedBy, string reason) =>
            throw new NotImplementedException();

        public Task<AccessChangeOutcome> SetGrantedTier(Guid userId, AccountTier? tier, Guid changedBy, string reason) =>
            throw new NotImplementedException();

        public Task<AccessChangeOutcome> SetSuspended(Guid userId, bool suspended, Guid changedBy, string reason) =>
            throw new NotImplementedException();
    }
}

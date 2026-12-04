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
    public void Tiers_HaveExpectedMinuteLimitsAndTranscriptEntitlements()
    {
        Assert.Equal(new TierLimits(6_000, 900, 12_000), TierLimits.For(AccountTier.Free));
        Assert.Equal(new TierLimits(120_000, 900, 240_000), TierLimits.For(AccountTier.Plus));
        Assert.Equal(new TierLimits(600_000, 900, 1_200_000), TierLimits.For(AccountTier.Pro));
        Assert.Equal(new TierLimits(null, null, null), TierLimits.For(AccountTier.Unlimited));

        Assert.False(TierLimits.HasTranscripts(AccountTier.Free));
        Assert.False(TierLimits.HasTranscripts(AccountTier.Plus));
        Assert.True(TierLimits.HasTranscripts(AccountTier.Pro));
        Assert.True(TierLimits.HasTranscripts(AccountTier.Unlimited));
    }

    [Fact]
    public void BillableSeconds_AppliesTenSecondMinimumFloor()
    {
        Assert.Equal(10, TierLimits.BillableSeconds((int?)null));
        Assert.Equal(10, TierLimits.BillableSeconds(0));
        Assert.Equal(10, TierLimits.BillableSeconds(6));
        Assert.Equal(10, TierLimits.BillableSeconds(10));
        Assert.Equal(45, TierLimits.BillableSeconds(45));
        Assert.Equal(10, TierLimits.BillableSeconds(3.2));
        Assert.Equal(11, TierLimits.BillableSeconds(10.6));
        Assert.Equal(TierLimits.DefaultReservedClipSeconds, TierLimits.ReservedSeconds(null));
        Assert.Equal(10, TierLimits.ReservedSeconds(4.0));
        Assert.Equal(90, TierLimits.ReservedSeconds(90.0));
    }

    [Fact]
    public void LengthProblem_AppliesOneSecondToleranceAndFifteenMinuteCap()
    {
        foreach (AccountTier limited in new[] { AccountTier.Free, AccountTier.Plus, AccountTier.Pro })
        {
            TierLimits limits = TierLimits.For(limited);
            foreach (double allowed in new[] { 3.0, 30.0, 900.0, 900.99, 901.0 })
            {
                Assert.Null(limits.LengthProblem(allowed));
            }

            Assert.NotNull(limits.LengthProblem(901.01));
            Assert.Equal("This clip is 18 min, and clips can be up to 15 min. Trim it, then add it again.",
                limits.LengthProblem(1_080));
            Assert.Equal("This clip is 15 min 30 s, and clips can be up to 15 min. Trim it, then add it again.",
                limits.LengthProblem(930));
        }

        Assert.Null(TierLimits.For(AccountTier.Unlimited).LengthProblem(3_600));
        Assert.Null(TierLimits.For(AccountTier.Free).LengthProblem(null));
    }

    [Theory]
    [InlineData(AccountTier.Free, 6_000, 12_000, "Delete some, or upgrade to keep more.", "Try again later, or upgrade.")]
    [InlineData(AccountTier.Plus, 120_000, 240_000, "Delete some, or upgrade to keep more.", "Try again later, or upgrade.")]
    [InlineData(AccountTier.Pro, 600_000, 1_200_000, "Delete some to add more.", "Try again later.")]
    [InlineData(AccountTier.Unlimited, null, null, null, null)]
    public void NewClipProblem_EnforcesMinuteAnd30DayLimitsWithUpgradeWording(
        AccountTier tier, int? maxSeconds, int? maxNewSeconds, string? totalEnding, string? windowEnding)
    {
        TierLimits limits = TierLimits.For(tier);
        if (maxSeconds is null || maxNewSeconds is null)
        {
            Assert.Null(new AccountPlan(tier, limits, 1_000, 1_000, 10_000_000, 10_000_000, 0).NewClipProblem(900));
            return;
        }

        Assert.Null(new AccountPlan(tier, limits, 0, 0, 0, 0, 0).NewClipProblem(60));
        Assert.Null(new AccountPlan(tier, limits, 10, 10, maxSeconds.Value - 60, maxNewSeconds.Value - 60, 0)
            .NewClipProblem(60));

        // Already at full limit
        string? atTotal = new AccountPlan(tier, limits, 100, 0, maxSeconds.Value, 0, 0).NewClipProblem(10);
        Assert.NotNull(atTotal);
        Assert.StartsWith($"Your plan keeps up to {TierLimits.FormatMinutes(maxSeconds.Value)} of clips", atTotal);
        Assert.EndsWith(totalEnding!, atTotal);

        // Under limit, but incoming clip would push over
        string? wouldOverflow = new AccountPlan(tier, limits, 10, 0, maxSeconds.Value - 180, 0, 0).NewClipProblem(360);
        Assert.NotNull(wouldOverflow);
        Assert.Contains("This clip (6 min) would put you over your plan's", wouldOverflow);
        Assert.EndsWith(totalEnding!, wouldOverflow);

        // 30-day fair use window
        string? atWindow = new AccountPlan(tier, limits, 10, 10, 600, maxNewSeconds.Value, 0).NewClipProblem(10);
        Assert.NotNull(atWindow);
        Assert.StartsWith($"You've added {TierLimits.FormatUsedMinutes(maxNewSeconds.Value)} of clips in the last 30 days",
            atWindow);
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
            await connection.ExecuteAsync(
                await File.ReadAllTextAsync(TestClipSchema.MigrationPath("V71__clip_creation_length_seconds.sql")));

            Guid freeUser = Guid.NewGuid();
            Guid unlimitedUser = Guid.NewGuid();
            await connection.ExecuteAsync("INSERT INTO app_user (id) VALUES (@freeUser), (@unlimitedUser)",
                new { freeUser, unlimitedUser });

            await connection.ExecuteAsync("""
                INSERT INTO clip (id, owner_id, video_id, game_category_id, storage_size, length)
                VALUES (@c1, @freeUser, @c1, @c1, @freeUsed, 60),
                       (@c2, @unlimitedUser, @c2, @c2, @unlimitedUsed, 60)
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
            await defaultService.EnsureCanCreateClip(freeUser, 100, 901.0);
            PlanLimitExceededException overBackstop = await Assert.ThrowsAsync<PlanLimitExceededException>(() =>
                defaultService.EnsureCanCreateClip(freeUser, 101, 60.0));
            Assert.Contains("storage limit", overBackstop.Message);

            // Overflow-safe subtraction: long.MaxValue does not wrap around to pass.
            await Assert.ThrowsAsync<PlanLimitExceededException>(() =>
                defaultService.EnsureCanCreateClip(freeUser, long.MaxValue, 60.0));

            // Length boundary (15 min + 1 s tolerance) enforced through EnsureCanCreateClip too.
            await Assert.ThrowsAsync<PlanLimitExceededException>(() =>
                defaultService.EnsureCanCreateClip(freeUser, 10, 901.01));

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

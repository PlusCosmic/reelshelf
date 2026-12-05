using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;
using Reelshelf.Users;
using Xunit;

namespace Reelshelf.Test.Users;

/// <summary>
/// The SQL behind Sign in with Apple against a real Postgres: profile preservation on repeat sign-ins, the V72
/// revocation queue filled on unlink and account deletion, and its drain's claims. Runs in a schema of its own.
/// </summary>
public class AppleIdentityStatementsTests
{
    private static readonly ProviderTokenProtector Protector = new(new EphemeralDataProtectionProvider());

    [PostgresFact]
    public async Task RepeatAppleSignIn_KeepsTheStoredNameAndEmail_WhileOtherProvidersOverwrite()
    {
        await using TestDatabase test = await TestDatabase.CreateAsync();
        UserStatements statements = new(test.Connection, Protector);
        ExternalIdentity apple = new(AuthProvider.Apple, "001234.abc", "abc@privaterelay.appleid.com", "Harry Smith",
            null, "abc@privaterelay.appleid.com", new ProviderTokens("at-1", "rt-1", null, []));
        UserStatements.UserRow user = (await statements.CreateUserWithIdentity(apple, "harrysmith"))!;
        UserStatements.UserIdentityRow identity = (await statements.GetIdentity(AuthProvider.Apple, "001234.abc"))!;

        // Apple's second sign-in: no name, no email, a new token.
        ExternalIdentity repeat = apple with
        {
            Username = "001234.abc", DisplayName = null, Email = null,
            Tokens = new ProviderTokens("at-2", "rt-2", null, [])
        };
        await statements.UpdateIdentityProfile(identity.Id, repeat);
        await statements.UpdateUserProfile(user.Id, AuthProvider.Apple, null, repeat.DisplayName, repeat.AvatarUrl);

        UserStatements.UserIdentityRow stored = (await statements.GetIdentity(AuthProvider.Apple, "001234.abc"))!;
        Assert.Equal(("abc@privaterelay.appleid.com", "Harry Smith", "abc@privaterelay.appleid.com"),
            (stored.Username, stored.DisplayName, stored.Email));
        Assert.Equal("Harry Smith", (await statements.GetUserById(user.Id))!.GlobalName);
        Assert.Equal("rt-2", (await statements.GetIdentityTokens(user.Id, AuthProvider.Apple))!.Tokens!.RefreshToken);

        // A name Apple does send replaces the stored one.
        await statements.UpdateIdentityProfile(identity.Id, repeat with { DisplayName = "Harry S" });
        Assert.Equal("Harry S", (await statements.GetIdentity(AuthProvider.Apple, "001234.abc"))!.DisplayName);

        // Discord overwrites, including with nothing.
        ExternalIdentity discord = new(AuthProvider.Discord, "1001", "harry", "Harry", "https://cdn.example/a.png", "h@example.com");
        UserStatements.UserRow discordUser = (await statements.CreateUserWithIdentity(discord, "harry"))!;
        UserStatements.UserIdentityRow discordIdentity = (await statements.GetIdentity(AuthProvider.Discord, "1001"))!;
        await statements.UpdateIdentityProfile(discordIdentity.Id, discord with { DisplayName = null, Email = null });
        await statements.UpdateUserProfile(discordUser.Id, AuthProvider.Discord, "harry", null, null);
        Assert.Equal(((string?)null, (string?)null),
            ((await statements.GetIdentity(AuthProvider.Discord, "1001"))!.DisplayName,
                (await statements.GetIdentity(AuthProvider.Discord, "1001"))!.Email));
        Assert.Null((await statements.GetUserById(discordUser.Id))!.GlobalName);
    }

    [PostgresFact]
    public async Task UnlinkAndDeletion_QueueOnlyAppleRefreshTokens_AndTheDrainClaimsBacksOffAndRemoves()
    {
        await using TestDatabase test = await TestDatabase.CreateAsync();
        UserStatements statements = new(test.Connection, Protector);
        AccountLinkingService linking = new(statements);
        PendingTokenRevocationStatements queue = new(test.Connection);

        ExternalIdentity discord = new(AuthProvider.Discord, "1001", "harry", "Harry", null, null);
        ExternalIdentity apple = new(AuthProvider.Apple, "001234.abc", "001234.abc", null, null, null,
            new ProviderTokens("at", "rt-unlinked", null, []));
        SignInOutcome harry = await linking.SignIn(discord);
        Assert.Equal(LinkOutcome.Linked, await linking.Link(harry.User.Id, apple));

        // Unlinking Apple queues its token in the unlink's transaction; the identity is gone.
        Assert.Equal(UnlinkOutcome.Unlinked, await linking.Unlink(harry.User.Id, AuthProvider.Apple));
        Assert.Null(await statements.GetIdentity(AuthProvider.Apple, "001234.abc"));
        List<PendingTokenRevocation> queued = await queue.ClaimDue(10, TimeSpan.FromMinutes(5));
        PendingTokenRevocation unlinked = Assert.Single(queued);
        Assert.Equal((AuthProvider.Apple, "rt-unlinked", 0),
            (unlinked.Provider, Protector.Unprotect(unlinked.RefreshToken), unlinked.Attempts));

        // A claimed row is leased: a second drainer skips it.
        Assert.Empty(await queue.ClaimDue(10, TimeSpan.FromMinutes(5)));

        // A failure counts an attempt and waits; once due again it's claimed with its count.
        await queue.RecordFailure(unlinked.Id, "400 invalid_grant", TimeSpan.Zero);
        PendingTokenRevocation retried = Assert.Single(await queue.ClaimDue(10, TimeSpan.FromMinutes(5)));
        Assert.Equal(1, retried.Attempts);
        Assert.Equal("400 invalid_grant",
            await test.Connection.QuerySingleAsync<string>("SELECT last_error FROM pending_token_revocation"));
        await queue.Remove(retried.Id);

        // Deleting an account queues its Apple token before its identities go; Discord has nothing to revoke.
        await linking.Link(harry.User.Id, apple with { Tokens = new ProviderTokens("at", "rt-deleted", null, []) });
        AccountDeletionStatements deletion = new(test.Connection);
        AccountDeletionRequest request = (await deletion.MarkForDeletion(harry.User.Id))!;
        Assert.True(request.QueuedTokenRevocation);
        Assert.Equal(0, await test.Connection.QuerySingleAsync<int>("SELECT count(*) FROM user_identity"));
        PendingTokenRevocation deleted = Assert.Single(await queue.ClaimDue(10, TimeSpan.FromMinutes(5)));
        Assert.Equal("rt-deleted", Protector.Unprotect(deleted.RefreshToken));

        // An account without an Apple token queues nothing.
        SignInOutcome other = await linking.SignIn(discord with { ProviderUserId = "1002" });
        Assert.False((await deletion.MarkForDeletion(other.User.Id))!.QueuedTokenRevocation);
    }

    [PostgresFact]
    public async Task ClearUserEmail_ClearsOnlyAMatchingAddress_IgnoringCase()
    {
        await using TestDatabase test = await TestDatabase.CreateAsync();
        UserStatements statements = new(test.Connection, Protector);
        UserStatements.UserRow user = (await statements.CreateUserWithIdentity(
            new ExternalIdentity(AuthProvider.Apple, "s", "s", null, null, null), "player"))!;
        await statements.SetUserEmail(user.Id, "ABC@privaterelay.appleid.com");

        Assert.False(await statements.ClearUserEmail(user.Id, "xyz@privaterelay.appleid.com"));
        Assert.Equal("ABC@privaterelay.appleid.com", (await statements.GetUserById(user.Id))!.Email);
        Assert.True(await statements.ClearUserEmail(user.Id, "abc@privaterelay.appleid.com"));
        Assert.Null((await statements.GetUserById(user.Id))!.Email);
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private readonly string _schema;

        private TestDatabase(NpgsqlConnection connection, string schema)
        {
            Connection = connection;
            _schema = schema;
        }

        public NpgsqlConnection Connection { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            DefaultTypeMap.MatchNamesWithUnderscores = true;
            string schema = $"apple_test_{Guid.NewGuid():N}";
            NpgsqlConnection connection = new($"{PostgresFactAttribute.ConnectionString};Search Path={schema}");
            await connection.OpenAsync();
            await connection.ExecuteAsync($"CREATE SCHEMA {schema}");
            // The parts of app_user and user_identity the statements use; pending_token_revocation comes from V72.
            await connection.ExecuteAsync("""
                CREATE TABLE app_user (
                    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                    username text NOT NULL,
                    username_chosen_at timestamptz,
                    global_name text,
                    avatar_url text,
                    email text,
                    role text NOT NULL DEFAULT 'Editor',
                    granted_tier text,
                    suspended_at timestamptz,
                    onboarding_completed_at timestamptz,
                    deletion_requested_at timestamptz
                );
                CREATE TABLE user_identity (
                    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                    user_id uuid NOT NULL REFERENCES app_user(id) ON DELETE CASCADE,
                    provider text NOT NULL,
                    provider_user_id text NOT NULL,
                    username text NOT NULL,
                    display_name text,
                    avatar_url text,
                    email text,
                    access_token text,
                    refresh_token text,
                    token_expires_at timestamptz,
                    token_scopes text,
                    linked_at timestamptz NOT NULL DEFAULT clock_timestamp(),
                    UNIQUE (provider, provider_user_id),
                    UNIQUE (user_id, provider)
                );
                """);
            foreach (string migration in new[] { "V72__pending_token_revocation.sql", "V74__app_sessions.sql" })
            {
                await connection.ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(RepositoryRoot(), "migrations",
                    "db", "migrations", migration)));
            }

            return new TestDatabase(connection, schema);
        }

        public async ValueTask DisposeAsync()
        {
            await Connection.ExecuteAsync($"DROP SCHEMA {_schema} CASCADE");
            await Connection.DisposeAsync();
        }

        private static string RepositoryRoot()
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Reelshelf.sln")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new InvalidOperationException("Reelshelf.sln not found");
        }
    }
}

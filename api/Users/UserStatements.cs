using Dapper;
using Npgsql;

namespace Reelshelf.Users;

public class UserStatements(NpgsqlConnection connection, ProviderTokenProtector tokenProtector)
    : IUserIdentityStore, IProviderTokenStore, Plans.IClipLimitWarningStore, Auth.Apple.IAppleAccountStore
{
    private const string UserColumns =
        "id, username, username_chosen_at, global_name, avatar_url, email, role, granted_tier, suspended_at";

    private const string IdentityColumns =
        "id, user_id, provider, provider_user_id, username, display_name, avatar_url, email, linked_at";

    /// <summary>
    /// Accounts being deleted are treated as gone, so their sessions stop resolving to a user the moment
    /// deletion is requested, before the background service has removed their clips.
    /// </summary>
    public async Task<UserRow?> GetUserById(Guid id)
    {
        string sql = $@"
            SELECT {UserColumns}
            FROM app_user
            WHERE id = @id AND deletion_requested_at IS NULL
            LIMIT 1";

        return await connection.QuerySingleOrDefaultAsync<UserRow>(sql, new { id });
    }

    /// <summary>
    /// Accounts whose username matches exactly. Usernames come from different providers, so more than
    /// one account can legitimately share one; callers decide what to do with an ambiguous match.
    /// </summary>
    public async Task<List<UserRow>> GetUsersByUsername(string username)
    {
        string sql = $@"
            SELECT {UserColumns}
            FROM app_user
            WHERE username = @username AND deletion_requested_at IS NULL
            ORDER BY id
            LIMIT 2";

        IEnumerable<UserRow> result = await connection.QueryAsync<UserRow>(sql, new { username });
        return result.ToList();
    }

    public async Task<UserIdentityRow?> GetIdentity(string provider, string providerUserId)
    {
        string sql = $@"
            SELECT {IdentityColumns}
            FROM user_identity
            WHERE provider = @provider AND provider_user_id = @providerUserId
            LIMIT 1";

        return await connection.QuerySingleOrDefaultAsync<UserIdentityRow>(sql, new { provider, providerUserId });
    }

    /// <summary>Identities linked to an account, oldest first; the first one is the primary identity.</summary>
    public async Task<List<UserIdentityRow>> GetIdentitiesForUser(Guid userId)
    {
        string sql = $@"
            SELECT {IdentityColumns}
            FROM user_identity
            WHERE user_id = @userId
            ORDER BY linked_at, id";

        IEnumerable<UserIdentityRow> result = await connection.QueryAsync<UserIdentityRow>(sql, new { userId });
        return result.ToList();
    }

    /// <summary>
    /// Creates an account owning <paramref name="identity"/>. Returns null when the identity already exists,
    /// i.e. a concurrent first sign-in won; the account row inserted here is rolled back with the transaction.
    /// </summary>
    public async Task<UserRow?> CreateUserWithIdentity(ExternalIdentity identity, string accountUsername)
    {
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync();
        }

        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();

        string insertUser = $@"
            INSERT INTO app_user (username, global_name, avatar_url)
            VALUES (@username, @globalName, @avatarUrl)
            RETURNING {UserColumns}";

        UserRow user = await connection.QuerySingleAsync<UserRow>(
            insertUser,
            new { username = accountUsername, globalName = identity.DisplayName, avatarUrl = identity.AvatarUrl },
            transaction);

        try
        {
            await InsertIdentity(user.Id, identity, transaction);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await transaction.RollbackAsync();
            return null;
        }

        await transaction.CommitAsync();
        return user;
    }

    /// <summary>Returns null when the identity already exists for some account (unique violation).</summary>
    public async Task<UserIdentityRow?> LinkIdentity(Guid userId, ExternalIdentity identity)
    {
        try
        {
            return await InsertIdentity(userId, identity, transaction: null);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return null;
        }
    }

    /// <summary>
    /// Opens a transaction holding a per-account advisory lock so identity checks and the writes that follow
    /// cannot interleave with another link or unlink for the same account. Dispose without committing to roll back.
    /// </summary>
    public async Task<IAccountScope> LockAccount(Guid userId)
    {
        bool openedConnection = false;
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync();
            openedConnection = true;
        }

        NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync(
            "SELECT pg_advisory_xact_lock(hashtext(@key))",
            new { key = $"account:{userId}" },
            transaction);
        return new AccountScope(connection, transaction, openedConnection);
    }

    private sealed class AccountScope(NpgsqlConnection connection, NpgsqlTransaction transaction, bool openedConnection)
        : IAccountScope
    {
        public Task CommitAsync() => transaction.CommitAsync();

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            if (openedConnection)
            {
                await connection.CloseAsync();
            }
        }
    }

    private async Task<UserIdentityRow> InsertIdentity(Guid userId, ExternalIdentity identity, NpgsqlTransaction? transaction)
    {
        string sql = $@"
            INSERT INTO user_identity (user_id, provider, provider_user_id, username, display_name, avatar_url, email,
                                       access_token, refresh_token, token_expires_at, token_scopes)
            VALUES (@userId, @provider, @providerUserId, @username, @displayName, @avatarUrl, @email,
                    @accessToken, @refreshToken, @tokenExpiresAt, @tokenScopes)
            RETURNING {IdentityColumns}";

        ProtectedTokens tokens = Protect(identity.Tokens);
        return await connection.QuerySingleAsync<UserIdentityRow>(
            sql,
            new
            {
                userId,
                provider = identity.Provider,
                providerUserId = identity.ProviderUserId,
                username = identity.Username,
                displayName = identity.DisplayName,
                avatarUrl = identity.AvatarUrl,
                email = identity.Email,
                accessToken = tokens.AccessToken,
                refreshToken = tokens.RefreshToken,
                tokenExpiresAt = tokens.ExpiresAt,
                tokenScopes = tokens.Scopes
            },
            transaction);
    }

    /// <summary>
    /// Refreshes the provider profile and, when the sign-in carried tokens, replaces the stored ones. A sign-in
    /// without tokens (Discord, or a provider round-trip that did not save them) leaves existing tokens alone.
    /// Apple sends the name only on the first authorisation and the email only while the user shares it, so for
    /// Apple a missing value keeps the stored one (and the username, which is the email, with it).
    /// </summary>
    public async Task UpdateIdentityProfile(Guid identityId, ExternalIdentity identity)
    {
        const string sql = @"
            UPDATE user_identity
            SET username = CASE WHEN @keepMissing AND @email IS NULL THEN username ELSE @username END,
                display_name = CASE WHEN @keepMissing THEN COALESCE(@displayName, display_name) ELSE @displayName END,
                avatar_url = CASE WHEN @keepMissing THEN COALESCE(@avatarUrl, avatar_url) ELSE @avatarUrl END,
                email = CASE WHEN @keepMissing THEN COALESCE(@email, email) ELSE @email END,
                access_token = CASE WHEN @hasTokens THEN @accessToken ELSE access_token END,
                refresh_token = CASE WHEN @hasTokens THEN @refreshToken ELSE refresh_token END,
                token_expires_at = CASE WHEN @hasTokens THEN @tokenExpiresAt ELSE token_expires_at END,
                token_scopes = CASE WHEN @hasTokens THEN @tokenScopes ELSE token_scopes END
            WHERE id = @identityId";

        ProtectedTokens tokens = Protect(identity.Tokens);
        await connection.ExecuteAsync(sql, new
        {
            identityId,
            keepMissing = AuthProvider.KeepsMissingProfile(identity.Provider),
            username = identity.Username,
            displayName = identity.DisplayName,
            avatarUrl = identity.AvatarUrl,
            email = identity.Email,
            hasTokens = identity.Tokens is not null,
            accessToken = tokens.AccessToken,
            refreshToken = tokens.RefreshToken,
            tokenExpiresAt = tokens.ExpiresAt,
            tokenScopes = tokens.Scopes
        });
    }

    /// <summary>The identity an account holds for <paramref name="provider"/>, with its decrypted tokens, or null.</summary>
    public async Task<ProviderIdentityTokens?> GetIdentityTokens(Guid userId, string provider)
    {
        const string sql = @"
            SELECT id, provider_user_id, username, display_name, access_token, refresh_token, token_expires_at, token_scopes
            FROM user_identity
            WHERE user_id = @userId AND provider = @provider
            LIMIT 1";

        TokenRow? row = await connection.QuerySingleOrDefaultAsync<TokenRow>(sql, new { userId, provider });
        if (row is null)
        {
            return null;
        }

        string? accessToken = tokenProtector.Unprotect(row.AccessToken);
        ProviderTokens? tokens = accessToken is null
            ? null
            : new ProviderTokens(
                accessToken,
                tokenProtector.Unprotect(row.RefreshToken),
                row.TokenExpiresAt,
                ProviderTokens.ParseScopes(row.TokenScopes));

        return new ProviderIdentityTokens(row.Id, row.ProviderUserId, row.Username, row.DisplayName, tokens);
    }

    /// <summary>Stores refreshed tokens, or clears them (null) when the provider says they are no longer valid.</summary>
    public async Task UpdateIdentityTokens(Guid identityId, ProviderTokens? tokens)
    {
        const string sql = @"
            UPDATE user_identity
            SET access_token = @accessToken,
                refresh_token = @refreshToken,
                token_expires_at = @tokenExpiresAt,
                token_scopes = @tokenScopes
            WHERE id = @identityId";

        ProtectedTokens protectedTokens = Protect(tokens);
        await connection.ExecuteAsync(sql, new
        {
            identityId,
            accessToken = protectedTokens.AccessToken,
            refreshToken = protectedTokens.RefreshToken,
            tokenExpiresAt = protectedTokens.ExpiresAt,
            tokenScopes = protectedTokens.Scopes
        });
    }

    private ProtectedTokens Protect(ProviderTokens? tokens)
    {
        return tokens is null
            ? new ProtectedTokens(null, null, null, null)
            : new ProtectedTokens(
                tokenProtector.Protect(tokens.AccessToken),
                tokenProtector.Protect(tokens.RefreshToken),
                tokens.ExpiresAt,
                tokens.ScopesAsString());
    }

    private sealed record ProtectedTokens(string? AccessToken, string? RefreshToken, DateTimeOffset? ExpiresAt, string? Scopes);

    private sealed class TokenRow
    {
        public Guid Id { get; set; }
        public string ProviderUserId { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
        public string? DisplayName { get; set; }
        public string? AccessToken { get; set; }
        public string? RefreshToken { get; set; }
        public DateTimeOffset? TokenExpiresAt { get; set; }
        public string? TokenScopes { get; set; }
    }

    public async Task UpdateUserProfile(Guid userId, string provider, string? username, string? globalName,
        string? avatarUrl)
    {
        const string sql = @"
            UPDATE app_user
            SET username = CASE WHEN @username IS NULL OR username_chosen_at IS NOT NULL THEN username ELSE @username END,
                global_name = CASE WHEN @keepMissing THEN COALESCE(@globalName, global_name) ELSE @globalName END,
                avatar_url = CASE WHEN @keepMissing THEN COALESCE(@avatarUrl, avatar_url) ELSE @avatarUrl END
            WHERE id = @userId";

        await connection.ExecuteAsync(sql, new
        {
            userId,
            keepMissing = AuthProvider.KeepsMissingProfile(provider),
            username,
            globalName,
            avatarUrl
        });
    }

    public async Task<bool> QueueTokenRevocation(Guid identityId)
    {
        string sql = PendingTokenRevocationStatements.QueueFromIdentitiesSql("id = @identityId");
        return await connection.ExecuteAsync(sql, new { identityId }) > 0;
    }

    public async Task<bool> ClearUserEmail(Guid userId, string email)
    {
        const string sql = "UPDATE app_user SET email = NULL WHERE id = @userId AND lower(email) = lower(@email)";
        return await connection.ExecuteAsync(sql, new { userId, email }) > 0;
    }

    // storage_warned_at marks the clip-limit notice; it kept its name from when plans limited bytes.
    public async Task<Plans.ClipLimitWarningState> GetState(Guid userId)
    {
        const string sql = "SELECT email, storage_warned_at AS warned_at FROM app_user WHERE id = @userId";
        return await connection.QuerySingleOrDefaultAsync<Plans.ClipLimitWarningState>(sql, new { userId })
               ?? new Plans.ClipLimitWarningState(null, null);
    }

    // The same billable seconds as ClipsStatements.GetOwnerClipUsage, evaluated in the update itself.
    private static readonly string LiveUsedSecondsSql =
        $"(SELECT COALESCE(SUM({Core.ClipsStatements.BillableSecondsExpression()}), 0) FROM clip WHERE owner_id = @userId AND video_state <> 'upload_failed')";

    public async Task<bool> MarkWarned(Guid userId, int thresholdSeconds)
    {
        string sql = $@"
            UPDATE app_user
            SET storage_warned_at = now()
            WHERE id = @userId
              AND storage_warned_at IS NULL
              AND {LiveUsedSecondsSql} >= @thresholdSeconds";
        return await connection.ExecuteAsync(sql, new { userId, thresholdSeconds }) == 1;
    }

    public async Task ClearWarned(Guid userId, int thresholdSeconds)
    {
        string sql = $@"
            UPDATE app_user
            SET storage_warned_at = NULL
            WHERE id = @userId
              AND storage_warned_at IS NOT NULL
              AND {LiveUsedSecondsSql} < @thresholdSeconds";
        await connection.ExecuteAsync(sql, new { userId, thresholdSeconds });
    }

    /// <summary>
    /// Gives the account the username its owner chose, unless another account (one being deleted aside) already
    /// has it, ignoring case; false then. Concurrent choices of the same name are serialised by an advisory lock
    /// on it. Provider sign-ins can still rename an account onto a taken name, as they always could.
    /// </summary>
    public async Task<bool> SetChosenUsername(Guid userId, string username)
    {
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync();
        }

        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync(
            "SELECT pg_advisory_xact_lock(hashtext(@key))",
            new { key = $"username:{username.ToLowerInvariant()}" },
            transaction);

        const string sql = @"
            UPDATE app_user
            SET username = @username,
                username_chosen_at = now()
            WHERE id = @userId
              AND NOT EXISTS (
                  SELECT 1 FROM app_user other
                  WHERE other.id <> @userId
                    AND lower(other.username) = lower(@username)
                    AND other.deletion_requested_at IS NULL)";

        int updated = await connection.ExecuteAsync(sql, new { userId, username }, transaction);
        await transaction.CommitAsync();
        return updated == 1;
    }

    /// <summary>The account's colour scheme as stored: a name from <see cref="ColorSchemes"/>, or null for the default.</summary>
    public async Task<string?> GetColorScheme(Guid userId)
    {
        const string sql = "SELECT color_scheme FROM app_user WHERE id = @userId";
        return await connection.ExecuteScalarAsync<string?>(sql, new { userId });
    }

    /// <summary>Records the colour scheme the owner picked; <paramref name="scheme"/> is one of <see cref="ColorSchemes.All"/>.</summary>
    public async Task SetColorScheme(Guid userId, string scheme)
    {
        const string sql = "UPDATE app_user SET color_scheme = @scheme WHERE id = @userId";
        await connection.ExecuteAsync(sql, new { userId, scheme });
    }

    /// <summary>
    /// Records the address the user chose for account mail. <c>onboarding_completed_at</c> is still written but no
    /// longer read: onboarding is done once <c>email</c> is set (and the username, where one is needed).
    /// </summary>
    public async Task SetUserEmail(Guid userId, string email)
    {
        const string sql = @"
            UPDATE app_user
            SET email = @email,
                onboarding_completed_at = COALESCE(onboarding_completed_at, now())
            WHERE id = @userId";

        await connection.ExecuteAsync(sql, new { userId, email });
    }

    public async Task DeleteIdentity(Guid identityId)
    {
        const string sql = "DELETE FROM user_identity WHERE id = @identityId";
        await connection.ExecuteAsync(sql, new { identityId });
    }

    /// <summary>
    /// Users who have personally added <paramref name="userId"/> as a collaborator on a playlist they created.
    /// Being added by the creator is a deliberate act by that user, so this is the set of people who have
    /// opted in to sharing with the caller. Rows added by other collaborators do not count, because any
    /// collaborator can add users and that would let a third party manufacture the creator's consent.
    /// </summary>
    public async Task<List<UserRow>> GetUsersWhoAddedMe(Guid userId)
    {
        const string sql = @"
            SELECT DISTINCT u.id, u.username, u.global_name, u.avatar_url, u.email, u.role, u.granted_tier
            FROM playlist_collaborators pc
            JOIN playlists p ON p.id = pc.playlist_id
            JOIN app_user u ON u.id = p.creator_user_id
            WHERE pc.user_id = @userId
              AND pc.added_by_user_id = p.creator_user_id
              AND p.creator_user_id != @userId";

        var result = await connection.QueryAsync<UserRow>(sql, new { userId });
        return result.ToList();
    }

    /// <summary>
    /// Users who already share a playlist with <paramref name="userId"/>: collaborators on playlists they own,
    /// and owners plus fellow collaborators of playlists they collaborate on. Never lists strangers.
    /// </summary>
    public async Task<List<UserRow>> GetPlaylistPeers(Guid userId)
    {
        const string sql = @"
            WITH my_playlists AS (
                SELECT id FROM playlists WHERE creator_user_id = @userId
                UNION
                SELECT playlist_id FROM playlist_collaborators WHERE user_id = @userId
            ),
            peer_ids AS (
                SELECT p.creator_user_id AS user_id
                FROM playlists p
                JOIN my_playlists mp ON mp.id = p.id
                UNION
                SELECT pc.user_id
                FROM playlist_collaborators pc
                JOIN my_playlists mp ON mp.id = pc.playlist_id
            )
            SELECT u.id, u.username, u.global_name, u.avatar_url, u.role
            FROM app_user u
            JOIN peer_ids pi ON pi.user_id = u.id
            WHERE u.id != @userId
            ORDER BY u.global_name, u.username";

        var result = await connection.QueryAsync<UserRow>(sql, new { userId });
        return result.ToList();
    }

    public async Task<List<UserRow>> GetAllUsers()
    {
        string sql = $@"
            SELECT {UserColumns}
            FROM app_user
            ORDER BY role DESC, global_name, username";

        var result = await connection.QueryAsync<UserRow>(sql);
        return result.ToList();
    }

    public class UserRow
    {
        public Guid Id { get; set; }
        public string Username { get; set; } = string.Empty;

        /// <summary>Set once the owner has chosen the username; provider sign-ins no longer change it.</summary>
        public DateTimeOffset? UsernameChosenAt { get; set; }

        public string? GlobalName { get; set; }
        public string? AvatarUrl { get; set; }
        public string? Email { get; set; }
        public string Role { get; set; } = "Editor";
        public string? GrantedTier { get; set; }

        /// <summary>Set while an admin has suspended the account: it can't sign in or be used.</summary>
        public DateTimeOffset? SuspendedAt { get; set; }
    }

    public class UserIdentityRow
    {
        public Guid Id { get; set; }
        public Guid UserId { get; set; }
        public string Provider { get; set; } = string.Empty;
        public string ProviderUserId { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
        public string? DisplayName { get; set; }
        public string? AvatarUrl { get; set; }
        public string? Email { get; set; }
        public DateTimeOffset LinkedAt { get; set; }

        public UserIdentityRef ToRef() => new(Provider, ProviderUserId);
    }
}

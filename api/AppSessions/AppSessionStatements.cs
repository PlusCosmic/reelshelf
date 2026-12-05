using Dapper;
using Npgsql;

namespace Reelshelf.AppSessions;

/// <summary>A session as its scheme reads it: whose it is and when it was last written.</summary>
public sealed class AppSessionRow
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Client { get; set; } = AppClients.Ios;
    public DateTimeOffset LastUsedAt { get; set; }
    public string? ClientVersion { get; set; }
}

/// <summary>A live session as Settings → Devices lists it.</summary>
public sealed class AppSessionListRow
{
    public Guid Id { get; set; }
    public string DeviceName { get; set; } = "";
    public string Client { get; set; } = AppClients.Ios;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastUsedAt { get; set; }
}

/// <summary>A newly created session.</summary>
public sealed class CreatedAppSession
{
    public Guid Id { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Whether an account can be signed in to.</summary>
public sealed class AppAccountState
{
    public bool Suspended { get; set; }
    public bool Deleting { get; set; }
}

/// <summary>A one-time code as claimed: what it was issued for.</summary>
public sealed class AppAuthCodeRow
{
    public string Client { get; set; } = AppClients.Ios;
    public string Intent { get; set; } = AppAuthIntents.Login;
    public string CodeChallenge { get; set; } = "";
    public Guid? UserId { get; set; }
    public string? Provider { get; set; }
    public string? IdentityPayload { get; set; }
}

/// <summary>Signs an account's apps out, for callers outside this module (Apple's notifications, suspension).</summary>
public interface IAppSessionRevoker
{
    /// <summary>Revokes every live session of the account; the number revoked.</summary>
    Task<int> RevokeAllForUser(Guid userId);
}

/// <summary>The app sign-in tables (V74): <c>app_session</c> and <c>app_auth_code</c>.</summary>
public sealed class AppSessionStatements(NpgsqlConnection connection) : IAppSessionRevoker
{
    /// <summary>
    /// The SQL that revokes every live session of <c>@userId</c>, for transactions elsewhere (account deletion,
    /// suspension) that must sign the apps out with the rest of their change.
    /// </summary>
    public const string RevokeAllForUserSql =
        "UPDATE app_session SET revoked_at = now() WHERE user_id = @userId AND revoked_at IS NULL";

    /// <summary>
    /// Stores a session for an account that is neither suspended nor being deleted; null (and nothing stored) when it
    /// is, so a session is never minted for an account that couldn't use it.
    /// </summary>
    public async Task<CreatedAppSession?> Create(Guid userId, byte[] tokenHash, string client, string deviceName,
        string? clientVersion)
    {
        return await connection.QuerySingleOrDefaultAsync<CreatedAppSession>("""
            INSERT INTO app_session (user_id, token_hash, client, device_name, client_version)
            SELECT id, @tokenHash, @client, @deviceName, @clientVersion
            FROM app_user
            WHERE id = @userId AND suspended_at IS NULL AND deletion_requested_at IS NULL
            RETURNING id, created_at
            """, new { userId, tokenHash, client, deviceName, clientVersion });
    }

    /// <summary>Whether the account exists, is suspended, or is being deleted; null when there is no such account.</summary>
    public async Task<AppAccountState?> AccountState(Guid userId)
    {
        return await connection.QuerySingleOrDefaultAsync<AppAccountState>("""
            SELECT suspended_at IS NOT NULL AS suspended, deletion_requested_at IS NOT NULL AS deleting
            FROM app_user
            WHERE id = @userId
            """, new { userId });
    }

    /// <summary>
    /// The live session with this hash, or null. A revoked session, or one whose account is suspended or being
    /// deleted, is refused here, so it gets 401 before anything else runs.
    /// </summary>
    public async Task<AppSessionRow?> Find(byte[] tokenHash)
    {
        return await connection.QuerySingleOrDefaultAsync<AppSessionRow>("""
            SELECT s.id, s.user_id, s.client, s.last_used_at, s.client_version
            FROM app_session s
            JOIN app_user u ON u.id = s.user_id
            WHERE s.token_hash = @tokenHash
              AND s.revoked_at IS NULL
              AND u.suspended_at IS NULL
              AND u.deletion_requested_at IS NULL
            """, new { tokenHash });
    }

    public async Task MarkUsed(Guid sessionId, string? clientVersion)
    {
        await connection.ExecuteAsync(
            "UPDATE app_session SET last_used_at = now(), client_version = @clientVersion WHERE id = @sessionId",
            new { sessionId, clientVersion });
    }

    /// <summary>The account's live sessions, newest first.</summary>
    public async Task<List<AppSessionListRow>> List(Guid userId)
    {
        return (await connection.QueryAsync<AppSessionListRow>("""
            SELECT id, device_name, client, created_at, last_used_at
            FROM app_session
            WHERE user_id = @userId AND revoked_at IS NULL
            ORDER BY created_at DESC, id
            """, new { userId })).ToList();
    }

    /// <summary>Revokes one of the account's sessions; false when it has no live one by that id.</summary>
    public async Task<bool> Revoke(Guid sessionId, Guid userId)
    {
        return await connection.ExecuteAsync("""
            UPDATE app_session SET revoked_at = now()
            WHERE id = @sessionId AND user_id = @userId AND revoked_at IS NULL
            """, new { sessionId, userId }) == 1;
    }

    public async Task<int> RevokeAllForUser(Guid userId)
    {
        return await connection.ExecuteAsync(RevokeAllForUserSql, new { userId });
    }

    /// <summary>Revokes sessions unused for <paramref name="unusedFor"/>.</summary>
    public async Task<int> RevokeUnused(TimeSpan unusedFor)
    {
        return await connection.ExecuteAsync("""
            UPDATE app_session SET revoked_at = now()
            WHERE revoked_at IS NULL AND last_used_at < now() - @unusedFor
            """, new { unusedFor });
    }

    /// <summary>
    /// Deletes signed-out sessions, so a phone's name and use are kept only while it is signed in, as for device
    /// tokens. A revoked token is refused whether its row is there or not.
    /// </summary>
    public async Task<int> DeleteRevoked()
    {
        return await connection.ExecuteAsync("DELETE FROM app_session WHERE revoked_at IS NOT NULL");
    }

    /// <summary>Stores a one-time code from a browser sign-in for the app to redeem.</summary>
    public async Task CreateAuthCode(byte[] codeHash, string client, string intent, string codeChallenge,
        Guid? userId, string? provider, string? identityPayload, TimeSpan lifetime)
    {
        await connection.ExecuteAsync("""
            INSERT INTO app_auth_code
                (code_hash, client, intent, code_challenge, user_id, provider, identity_payload, expires_at)
            VALUES
                (@codeHash, @client, @intent, @codeChallenge, @userId, @provider, @identityPayload, now() + @lifetime)
            """, new { codeHash, client, intent, codeChallenge, userId, provider, identityPayload, lifetime });
    }

    /// <summary>
    /// Claims a live, unclaimed code in one statement, so two redemptions (on either API container during a deploy)
    /// can't both have it. The claim stands whatever the caller then finds wrong with it: a code is tried once.
    /// </summary>
    public async Task<AppAuthCodeRow?> ConsumeAuthCode(byte[] codeHash)
    {
        return await connection.QuerySingleOrDefaultAsync<AppAuthCodeRow>("""
            UPDATE app_auth_code SET consumed_at = now()
            WHERE code_hash = @codeHash AND consumed_at IS NULL AND expires_at > now()
            RETURNING client, intent, code_challenge, user_id, provider, identity_payload
            """, new { codeHash });
    }

    /// <summary>Deletes codes that have expired or been redeemed.</summary>
    public async Task<int> DeleteSpentAuthCodes()
    {
        return await connection.ExecuteAsync(
            "DELETE FROM app_auth_code WHERE consumed_at IS NOT NULL OR expires_at <= now()");
    }
}

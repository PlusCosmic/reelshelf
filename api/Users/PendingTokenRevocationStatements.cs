using Dapper;
using Npgsql;

namespace Reelshelf.Users;

/// <summary>
/// The queue of provider refresh tokens waiting to be revoked (<c>pending_token_revocation</c>, V72). Tokens are
/// copied in from <c>user_identity</c> as the ciphertext they are stored as, in the transaction that deletes the
/// identity, and leave the queue once revoked or given up on.
/// </summary>
public sealed class PendingTokenRevocationStatements(NpgsqlConnection connection) : IPendingTokenRevocationStore
{
    /// <summary>
    /// Copies the Apple refresh tokens of the identities matching <paramref name="identityFilter"/> (a condition on
    /// <c>user_identity</c>) into the queue. Only Apple's are revoked: Apple requires it, and the other providers'
    /// tokens are either never stored or expire on their own.
    /// </summary>
    public static string QueueFromIdentitiesSql(string identityFilter) => $"""
        INSERT INTO pending_token_revocation (provider, refresh_token)
        SELECT provider, refresh_token
        FROM user_identity
        WHERE {identityFilter} AND provider = '{AuthProvider.Apple}' AND refresh_token IS NOT NULL
        """;

    /// <summary>
    /// Claims up to <paramref name="limit"/> due rows by pushing their next attempt <paramref name="lease"/> ahead, so
    /// another instance draining at the same time (as during a rolling deploy) skips them.
    /// </summary>
    public async Task<List<PendingTokenRevocation>> ClaimDue(int limit, TimeSpan lease)
    {
        const string sql = """
            UPDATE pending_token_revocation
            SET next_attempt_at = now() + @lease
            WHERE id IN (
                SELECT id
                FROM pending_token_revocation
                WHERE next_attempt_at <= now()
                ORDER BY next_attempt_at, created_at
                LIMIT @limit
                FOR UPDATE SKIP LOCKED)
            RETURNING id, provider, refresh_token AS refreshtoken, attempts
            """;
        return (await connection.QueryAsync<PendingTokenRevocation>(sql, new { limit, lease })).ToList();
    }

    public async Task Remove(Guid id)
    {
        await connection.ExecuteAsync("DELETE FROM pending_token_revocation WHERE id = @id", new { id });
    }

    public async Task RecordFailure(Guid id, string error, TimeSpan retryAfter)
    {
        const string sql = """
            UPDATE pending_token_revocation
            SET attempts = attempts + 1,
                last_error = @error,
                next_attempt_at = now() + @retryAfter
            WHERE id = @id
            """;
        await connection.ExecuteAsync(sql, new { id, error, retryAfter });
    }
}

/// <summary>A queued token: <see cref="RefreshToken"/> is still encrypted.</summary>
public sealed record PendingTokenRevocation(Guid Id, string Provider, string RefreshToken, int Attempts);

public interface IPendingTokenRevocationStore
{
    Task<List<PendingTokenRevocation>> ClaimDue(int limit, TimeSpan lease);
    Task Remove(Guid id);
    Task RecordFailure(Guid id, string error, TimeSpan retryAfter);
}

-- Provider refresh tokens waiting to be revoked at the provider (Sign in with Apple requires apps to revoke a user's
-- tokens when they delete their account or unlink Apple). A row is queued in the same transaction that removes the
-- identity holding the token, so the token outlives the identity only here. refresh_token holds the same opaque
-- ciphertext as user_identity.refresh_token (ASP.NET data protection).
--
-- A new table only: API containers still running the previous image never read or write it.
CREATE TABLE IF NOT EXISTS pending_token_revocation (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    provider text NOT NULL,
    refresh_token text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    attempts integer NOT NULL DEFAULT 0,
    last_error text,
    next_attempt_at timestamptz NOT NULL DEFAULT now()
);

-- The drain claims rows that are due, oldest first.
CREATE INDEX IF NOT EXISTS pending_token_revocation_due_idx
    ON pending_token_revocation (next_attempt_at);

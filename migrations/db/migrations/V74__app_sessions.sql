-- App sessions for the iOS and Android apps (issue #397). The apps sign in through the browser with PKCE, or natively
-- with Apple on iOS, and keep an opaque bearer token (rsa_...). Only its SHA-256 hash is stored. last_used_at and
-- client_version are written at most hourly; the daily device sweep revokes sessions unused for 90 days and deletes
-- revoked rows.
--
-- New tables only: API containers still running the previous image never read or write them.
CREATE TABLE IF NOT EXISTS app_session (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id uuid NOT NULL REFERENCES app_user(id) ON DELETE CASCADE,
    token_hash bytea NOT NULL UNIQUE,
    client text NOT NULL CHECK (client IN ('ios', 'android')),
    device_name text NOT NULL CHECK (length(device_name) BETWEEN 1 AND 64),
    -- The last X-Reelshelf-Client header seen.
    client_version text,
    created_at timestamptz NOT NULL DEFAULT now(),
    last_used_at timestamptz NOT NULL DEFAULT now(),
    revoked_at timestamptz
);

-- Settings -> Devices lists an account's sessions newest first.
CREATE INDEX IF NOT EXISTS app_session_user_created_idx ON app_session (user_id, created_at);
-- The sweep revokes live sessions by last use, then deletes revoked ones.
CREATE INDEX IF NOT EXISTS app_session_active_last_used_idx ON app_session (last_used_at) WHERE revoked_at IS NULL;
CREATE INDEX IF NOT EXISTS app_session_revoked_idx ON app_session (revoked_at) WHERE revoked_at IS NOT NULL;

-- One-time codes from the browser sign-in, redeemed by the app with its PKCE verifier. Kept in Postgres rather than
-- in memory so that during a rolling deploy either API container can redeem a code the other one issued. A code lives
-- 60 seconds and is claimed once (consumed_at). A 'login' code names the account it signs in to; a 'link' code carries
-- the provider identity it verified, encrypted with the app's data-protection keys, and is never redeemable as a
-- sign-in.
CREATE TABLE IF NOT EXISTS app_auth_code (
    code_hash bytea PRIMARY KEY,
    client text NOT NULL CHECK (client IN ('ios', 'android')),
    intent text NOT NULL CHECK (intent IN ('login', 'link')),
    -- BASE64URL(SHA-256(code_verifier)), PKCE's S256 method.
    code_challenge text NOT NULL,
    user_id uuid REFERENCES app_user(id) ON DELETE CASCADE,
    provider text,
    identity_payload text,
    created_at timestamptz NOT NULL DEFAULT now(),
    expires_at timestamptz NOT NULL,
    consumed_at timestamptz,
    CONSTRAINT app_auth_code_intent_shape CHECK (
        (intent = 'login' AND user_id IS NOT NULL AND identity_payload IS NULL) OR
        (intent = 'link' AND user_id IS NULL AND provider IS NOT NULL AND identity_payload IS NOT NULL)
    )
);

-- The sweep deletes expired and spent codes.
CREATE INDEX IF NOT EXISTS app_auth_code_expires_idx ON app_auth_code (expires_at);

-- V006: Refresh token session store — managed exclusively by orqentra-iam.
-- refresh_token_hash is an Argon2id hash of the issued opaque token.
-- The plaintext token is never stored; only the hash is persisted.
-- Sessions are revoked (revoked_at set) on logout, password change, or MFA re-enrollment.
-- Expired and revoked sessions are cleaned up by a scheduled job.

CREATE TABLE user_sessions (
  id                  UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
  user_id             UUID        NOT NULL REFERENCES users(id),
  organization_id     UUID        NOT NULL REFERENCES organizations(id),
  refresh_token_hash  TEXT        NOT NULL UNIQUE,
  issued_at           TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  expires_at          TIMESTAMPTZ NOT NULL,
  revoked_at          TIMESTAMPTZ NULL,
  ip_address          TEXT        NULL,
  user_agent          TEXT        NULL
);

CREATE INDEX idx_user_sessions_user_id         ON user_sessions (user_id);
CREATE INDEX idx_user_sessions_organization_id ON user_sessions (organization_id);
-- Partial index: non-revoked sessions. Expiry filtering happens at query time.
CREATE INDEX idx_user_sessions_active          ON user_sessions (user_id, expires_at)
  WHERE revoked_at IS NULL;

-- V032: refresh-token session families with replay detection.
--
-- Replaces the single-row `user_sessions.refresh_token_hash` model, in which one session held
-- exactly one refresh-token hash that was overwritten on rotation. That design could not detect
-- replay: once a token was rotated the old hash was simply gone, so presenting it again was
-- indistinguishable from presenting a random invalid token, and the descendant issued to the
-- attacker stayed usable.
--
-- New model:
--
--   user_sessions            = the session FAMILY root (one per login)
--   session_refresh_tokens   = APPEND-ONLY history of every refresh token in that family
--
-- Rotation appends a new history row and marks the previous one consumed, inside one
-- transaction. Presenting an already-consumed token is a replay: the whole family is revoked,
-- which invalidates the legitimate descendant too. That is the intended trade-off — once a token
-- has demonstrably leaked, the safe action is to end the session, not to keep serving it.
--
-- EXISTING SESSIONS ARE INVALIDATED BY THIS MIGRATION.
-- Old rows carry an Argon2id hash of a secret that cannot be reversed, and there is no safe way
-- to interpret a legacy hash as a member of the new family model without weakening it. Legacy
-- sessions are therefore marked revoked with an explicit reason and affected users must log in
-- again. This was verified safe before application: `user_sessions` held 0 rows.
--
-- `refresh_token_hash` is deliberately RETAINED (made nullable) rather than dropped, so this
-- migration is reversible by configuration and the legacy shape stays inspectable for one
-- release. New runtime code never reads or writes it. A later migration removes it.

-- ── 1. Session family root ───────────────────────────────────────────────────

ALTER TABLE user_sessions
    -- Absolute lifetime. Set once at login and NEVER extended by a refresh, so a session cannot
    -- be kept alive indefinitely by simply using it.
    ADD COLUMN IF NOT EXISTS absolute_expires_at TIMESTAMPTZ,

    -- Idle tracking. Advanced on every successful refresh; a family whose last activity is older
    -- than the configured idle window is dead even though its absolute expiry is in the future.
    ADD COLUMN IF NOT EXISTS last_activity_at    TIMESTAMPTZ,

    -- Why the family ended. Distinguishes an ordinary logout from a replay-driven revocation,
    -- which matters when reviewing the audit trail.
    ADD COLUMN IF NOT EXISTS revoked_reason      TEXT;

-- The legacy column becomes optional. New sessions never populate it.
ALTER TABLE user_sessions ALTER COLUMN refresh_token_hash DROP NOT NULL;

COMMENT ON COLUMN user_sessions.refresh_token_hash IS
    'LEGACY (pre-V032 single-hash session model). Never read or written by current runtime code; '
    'refresh credentials now live in session_refresh_tokens. Retained for one release, then dropped.';
COMMENT ON COLUMN user_sessions.absolute_expires_at IS
    'Hard session ceiling. Set at login, never extended by refresh.';
COMMENT ON COLUMN user_sessions.last_activity_at IS
    'Advanced on each successful refresh; drives idle expiry.';

ALTER TABLE user_sessions
    ADD CONSTRAINT user_sessions_revoked_reason_check
    CHECK (revoked_reason IS NULL OR revoked_reason IN (
        'logout',
        'refresh_token_replay',
        'account_deactivated',
        'membership_revoked',
        'idle_expired',
        'absolute_expired',
        'legacy_session_model_retired'
    ));

-- Backfill so existing rows satisfy the new model's invariants.
UPDATE user_sessions
   SET absolute_expires_at = COALESCE(absolute_expires_at, expires_at),
       last_activity_at    = COALESCE(last_activity_at, issued_at);

-- Retire any surviving legacy session. Their hashes belong to the old model and must never be
-- treated as members of a family. Verified to affect 0 rows at authoring time; written to be
-- correct regardless.
UPDATE user_sessions
   SET revoked_at     = COALESCE(revoked_at, now()),
       revoked_reason = COALESCE(revoked_reason, 'legacy_session_model_retired')
 WHERE refresh_token_hash IS NOT NULL
   AND revoked_at IS NULL;

ALTER TABLE user_sessions ALTER COLUMN absolute_expires_at SET NOT NULL;
ALTER TABLE user_sessions ALTER COLUMN last_activity_at    SET NOT NULL;

-- ── 2. Append-only refresh-token history ─────────────────────────────────────

CREATE TABLE session_refresh_tokens (
    -- Non-secret public lookup value. Safe to index and to log; on its own it grants nothing.
    selector          TEXT        NOT NULL PRIMARY KEY,

    session_id        UUID        NOT NULL REFERENCES user_sessions(id) ON DELETE CASCADE,

    -- Denormalised from the session so the RLS policy can scope this table directly, without a
    -- join back to user_sessions on every check.
    organization_id   UUID        NOT NULL,

    -- Argon2id verifier of the secret half. The secret itself is never stored in any form that
    -- could be replayed, and is never logged.
    token_hash        TEXT        NOT NULL,

    issued_at         TIMESTAMPTZ NOT NULL DEFAULT now(),

    -- Set when this token is successfully exchanged. A second presentation of a consumed token
    -- is the replay signal that revokes the family.
    consumed_at       TIMESTAMPTZ,

    -- Set when the token is invalidated without being used (family revocation, logout).
    revoked_at        TIMESTAMPTZ,

    -- Rotation lineage, for audit reconstruction of a family's chain.
    replaced_by       TEXT        REFERENCES session_refresh_tokens(selector) ON DELETE SET NULL,

    created_at        TIMESTAMPTZ NOT NULL DEFAULT now()
);

COMMENT ON TABLE session_refresh_tokens IS
    'Append-only refresh-token history. Rows are never deleted or rewritten in place except to '
    'set consumed_at / revoked_at / replaced_by, so a family chain stays reconstructable for audit.';
COMMENT ON COLUMN session_refresh_tokens.selector IS
    'Non-secret lookup half of the refresh token. Grants nothing without the secret half.';
COMMENT ON COLUMN session_refresh_tokens.token_hash IS
    'Argon2id verifier of the secret half. Never a recoverable credential.';

CREATE INDEX idx_session_refresh_tokens_session ON session_refresh_tokens (session_id);
CREATE INDEX idx_session_refresh_tokens_org     ON session_refresh_tokens (organization_id);

-- Fast lookup of the live token in a family.
CREATE INDEX idx_session_refresh_tokens_active
    ON session_refresh_tokens (session_id)
    WHERE consumed_at IS NULL AND revoked_at IS NULL;

-- ── 3. Tenant isolation ──────────────────────────────────────────────────────
-- Same shape as every other tenant table: FORCE, and the NULLIF form so an empty context
-- denies cleanly instead of raising 22P02.

ALTER TABLE session_refresh_tokens ENABLE ROW LEVEL SECURITY;
ALTER TABLE session_refresh_tokens FORCE  ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation ON session_refresh_tokens
    USING (organization_id = NULLIF(current_setting('app.current_organization_id', true), '')::uuid)
    WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', true), '')::uuid);

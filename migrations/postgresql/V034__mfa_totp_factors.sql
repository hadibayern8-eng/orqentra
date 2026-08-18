-- V034 — TOTP multi-factor authentication
--
-- MFA v1 is TOTP (RFC 6238) plus single-use recovery codes. Nothing here is vendor-specific:
-- enrollment produces a standard otpauth:// URI, so Microsoft Authenticator, Google
-- Authenticator, 1Password and any other RFC-compliant app work identically.
--
-- WHY NOT users.mfa_secret
--
-- users.mfa_secret has existed since V005 and has never been read or written by any code. It is
-- deliberately left alone and deprecated in place rather than reused, for three reasons:
--
--   1. Re-enrollment needs a PENDING secret to coexist with the still-ACTIVE one, which a single
--      nullable column cannot express.
--   2. TOTP replay prevention needs somewhere to record the last accepted counter.
--   3. Writing it would require granting orqentra_iam UPDATE on `users` — the table holding
--      password_hash, role, platform_role and deactivated_at. A separate table keeps that grant
--      down to UPDATE (mfa_enabled) on a single display column.
--
-- Removing users.mfa_secret is separate cleanup for a later migration.
--
-- AUTHORITY
--
-- The authoritative MFA state is an ACTIVE row in user_mfa_factors. users.mfa_enabled is a
-- denormalised read-model flag that the resource API and dashboard already display; it is
-- maintained in the same transaction as the factor so the two cannot drift.

-- ─────────────────────────────────────────────────────────────────────────────
-- user_mfa_factors
-- ─────────────────────────────────────────────────────────────────────────────

CREATE TABLE IF NOT EXISTS user_mfa_factors (
    id                UUID PRIMARY KEY DEFAULT gen_random_uuid(),

    user_id           UUID NOT NULL REFERENCES users (id),
    -- Tenant scope for RLS. Denormalised from users deliberately: the policy must be evaluable
    -- without joining, exactly as every other tenant table in this schema does it.
    organization_id   UUID NOT NULL REFERENCES organizations (id),

    -- Only TOTP exists today. The CHECK is a guard, not a limitation: adding a method means a
    -- migration that widens it, which is the review point we want.
    factor_type       TEXT NOT NULL DEFAULT 'totp' CHECK (factor_type = 'totp'),

    -- Vault Transit ciphertext ("vault:v1:..."). The plaintext seed NEVER reaches this database.
    secret_ciphertext TEXT NOT NULL,
    -- Which Transit key produced it, so the key can be rotated without a migration.
    secret_key_ref    TEXT NOT NULL,

    status            TEXT NOT NULL CHECK (status IN ('pending', 'active', 'revoked')),

    -- Pending factors expire. An abandoned enrollment is an unconfirmed credential lying around,
    -- and a pending factor past this instant must never confirm.
    expires_at        TIMESTAMPTZ NULL,
    confirmed_at      TIMESTAMPTZ NULL,
    revoked_at        TIMESTAMPTZ NULL,
    -- Why the factor left active/pending. Useful for support without exposing anything secret.
    revoked_reason    TEXT NULL CHECK (revoked_reason IS NULL OR revoked_reason IN (
                          'replaced', 'user_disabled', 'enrollment_expired', 'enrollment_cancelled'
                      )),

    last_used_at      TIMESTAMPTZ NULL,
    -- The last TOTP counter accepted for this factor. Verification requires the candidate counter
    -- to be strictly GREATER than this, not merely different: a merely-different rule would let an
    -- older adjacent-window counter be replayed after a newer one had been used.
    last_used_counter BIGINT NULL,

    created_at        TIMESTAMPTZ NOT NULL DEFAULT now(),

    -- A pending factor must have an expiry; an active one must not carry a stale deadline.
    CONSTRAINT user_mfa_factors_pending_expires
        CHECK ((status = 'pending' AND expires_at IS NOT NULL) OR status <> 'pending'),
    CONSTRAINT user_mfa_factors_active_confirmed
        CHECK ((status = 'active' AND confirmed_at IS NOT NULL) OR status <> 'active'),
    CONSTRAINT user_mfa_factors_revoked_at_set
        CHECK ((status = 'revoked' AND revoked_at IS NOT NULL) OR status <> 'revoked')
);

COMMENT ON TABLE user_mfa_factors IS
    'Authoritative MFA state. An ACTIVE row means the user has MFA. users.mfa_enabled is a '
    'denormalised display flag maintained in the same transaction. Seeds are Vault Transit '
    'ciphertext; plaintext never reaches this database.';

-- There may be at most ONE active and at most ONE pending TOTP factor per user, while still
-- permitting one of each simultaneously — which is exactly the re-enrollment case: a new pending
-- factor is confirmed, and only then does the previous active one become revoked.
--
-- Enforced in the database rather than in application code because "two active factors" is a
-- state no amount of careful service logic should be trusted to prevent.
CREATE UNIQUE INDEX IF NOT EXISTS idx_user_mfa_factors_one_active
    ON user_mfa_factors (user_id, factor_type) WHERE status = 'active';

CREATE UNIQUE INDEX IF NOT EXISTS idx_user_mfa_factors_one_pending
    ON user_mfa_factors (user_id, factor_type) WHERE status = 'pending';

-- Login asks "does this user have an active factor" on every password success.
CREATE INDEX IF NOT EXISTS idx_user_mfa_factors_user_status
    ON user_mfa_factors (user_id, status);

CREATE INDEX IF NOT EXISTS idx_user_mfa_factors_org
    ON user_mfa_factors (organization_id);

ALTER TABLE user_mfa_factors ENABLE ROW LEVEL SECURITY;
ALTER TABLE user_mfa_factors FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON user_mfa_factors;
CREATE POLICY tenant_isolation ON user_mfa_factors
  AS PERMISSIVE FOR ALL
  USING (
    organization_id =
      NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID
  )
  WITH CHECK (
    organization_id =
      NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID
  );

-- ─────────────────────────────────────────────────────────────────────────────
-- user_mfa_recovery_codes
-- ─────────────────────────────────────────────────────────────────────────────

CREATE TABLE IF NOT EXISTS user_mfa_recovery_codes (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),

    user_id         UUID NOT NULL REFERENCES users (id),
    organization_id UUID NOT NULL REFERENCES organizations (id),

    -- Argon2id verifier. This is the ONLY authority for whether a submitted code is correct.
    code_hash       TEXT NOT NULL,

    -- Non-secret lookup value so verification targets one row instead of Argon2-hashing every
    -- code in the generation. It is a SHA-256 prefix of the code, never the code itself, and is
    -- never treated as proof: a lookup hit still has to pass code_hash verification, and a
    -- collision simply means more than one candidate row is checked.
    lookup_digest   TEXT NOT NULL,

    -- Regeneration bumps this. Only the highest generation for a user is valid, so old codes stop
    -- working the instant new ones are issued, without deleting the evidence that they existed.
    generation      INTEGER NOT NULL,

    used_at         TIMESTAMPTZ NULL,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now()
);

COMMENT ON TABLE user_mfa_recovery_codes IS
    'Single-use MFA recovery codes, stored as Argon2id verifiers. A recovery code is a SECOND '
    'FACTOR presented at the MFA challenge; it never bypasses the password leg. Only the highest '
    'generation per user is valid.';

CREATE INDEX IF NOT EXISTS idx_user_mfa_recovery_lookup
    ON user_mfa_recovery_codes (user_id, generation, lookup_digest);

CREATE INDEX IF NOT EXISTS idx_user_mfa_recovery_org
    ON user_mfa_recovery_codes (organization_id);

ALTER TABLE user_mfa_recovery_codes ENABLE ROW LEVEL SECURITY;
ALTER TABLE user_mfa_recovery_codes FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON user_mfa_recovery_codes;
CREATE POLICY tenant_isolation ON user_mfa_recovery_codes
  AS PERMISSIVE FOR ALL
  USING (
    organization_id =
      NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID
  )
  WITH CHECK (
    organization_id =
      NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID
  );

-- ─────────────────────────────────────────────────────────────────────────────
-- Session assurance
-- ─────────────────────────────────────────────────────────────────────────────

-- Records HOW this session family was authenticated. Refresh does NOT re-challenge — requiring
-- TOTP every fifteen minutes would be unusable — so this is the durable record that lets a
-- refreshed access token carry a truthful `amr` claim.
--
-- WHY THE METHOD AND NOT A BOOLEAN
--
-- A boolean would say only THAT a second factor was used. The two approved amr values differ by
-- method — ["pwd","otp"] for TOTP, ["pwd","mfa"] for a recovery code — so a boolean forces refresh
-- to either guess (emitting "otp" for a recovery-code session, which is simply false) or flatten
-- every session to "mfa", silently downgrading a TOTP session's specificity the first time it
-- refreshes. Storing the method removes the choice.
--
-- It is deliberately the SINGLE representation: "was MFA used" is derivable as
-- `mfa_method IS NOT NULL`, and keeping a second stored boolean alongside it would only create
-- something for the two to drift apart on.
--
-- NULL means the session was not MFA-authenticated. Existing sessions therefore migrate to NULL,
-- which is the correct and honest description of how they were established.
--
-- This is HISTORICAL authentication state, not a view of the user's current configuration. A
-- session established with a recovery code stays 'recovery_code' even after the user's TOTP
-- factor is active again, and a session established with TOTP stays 'totp' after recovery codes
-- are regenerated. Recomputing it from the current factor at refresh time would misreport how the
-- caller in front of us actually authenticated.
--
-- Set only by IAM after server-side factor verification. It is never accepted from a client.
ALTER TABLE user_sessions
    ADD COLUMN IF NOT EXISTS mfa_method TEXT NULL;

ALTER TABLE user_sessions DROP CONSTRAINT IF EXISTS user_sessions_mfa_method_check;
ALTER TABLE user_sessions ADD CONSTRAINT user_sessions_mfa_method_check
    CHECK (mfa_method IS NULL OR mfa_method IN ('totp', 'recovery_code'));

COMMENT ON COLUMN user_sessions.mfa_method IS
    'How this session was authenticated: NULL = password only, totp = password + TOTP, '
    'recovery_code = password + recovery code. Historical state; never recomputed from the '
    'user''s current factor configuration.';

-- Enabling or disabling MFA revokes every session family for that user: a session established
-- under the previous security state must not outlive the change.
ALTER TABLE user_sessions DROP CONSTRAINT IF EXISTS user_sessions_revoked_reason_check;
ALTER TABLE user_sessions ADD CONSTRAINT user_sessions_revoked_reason_check
    CHECK (
        revoked_reason IS NULL OR revoked_reason IN (
            'logout',
            'refresh_token_replay',
            'account_deactivated',
            'membership_revoked',
            'idle_expired',
            'absolute_expired',
            'legacy_session_model_retired',
            'mfa_state_changed'
        )
    );

-- V026: Invitation table — tracks pending, accepted, expired, and revoked org invitations.
-- token_hash: SHA-256 of the plaintext invite token; the raw token is never stored here.
-- invited_by_user_id: NULL for dev/seeded records; enforced non-null at the app layer in production.
-- super_admin is excluded from invitable roles — it is a platform-provisioned role only.
-- Uniqueness: only one pending invitation per (organization_id, email) at a time.

CREATE TABLE invitations (
  id                  UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
  organization_id     UUID        NOT NULL REFERENCES organizations(id),
  email               TEXT        NOT NULL,
  role                TEXT        NOT NULL CHECK (role IN (
                                    'admin', 'executive', 'manager', 'analyst', 'employee'
                                  )),
  token_hash          TEXT        NOT NULL UNIQUE,
  invited_by_user_id  UUID        NULL REFERENCES users(id),
  status              TEXT        NOT NULL DEFAULT 'pending'
                                    CHECK (status IN ('pending', 'accepted', 'expired', 'revoked')),
  expires_at          TIMESTAMPTZ NOT NULL,
  accepted_at         TIMESTAMPTZ NULL,
  revoked_at          TIMESTAMPTZ NULL,
  created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Prevents duplicate pending invitations for the same email within the same org.
-- Expired/revoked invitations can coexist (no constraint on those statuses).
CREATE UNIQUE INDEX idx_invitations_pending_per_org_email
  ON invitations (organization_id, email)
  WHERE status = 'pending';

CREATE INDEX idx_invitations_organization_id ON invitations (organization_id);
CREATE INDEX idx_invitations_status          ON invitations (organization_id, status);
CREATE INDEX idx_invitations_email           ON invitations (organization_id, email);

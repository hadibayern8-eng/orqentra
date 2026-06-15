-- V005: User accounts with role-based access control.
-- password_hash is NULL for SSO-only users.
-- mfa_secret is encrypted at rest by the application layer (AES-256-GCM) before storage;
-- it must never be returned in any API response.
-- deactivated_at replaces hard delete to preserve audit trail integrity.

CREATE TABLE users (
  id               UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
  organization_id  UUID        NOT NULL REFERENCES organizations(id),
  email            TEXT        NOT NULL UNIQUE,
  password_hash    TEXT        NULL,
  role             TEXT        NOT NULL CHECK (role IN (
                                 'super_admin', 'admin', 'executive',
                                 'manager', 'analyst', 'employee'
                               )),
  department       TEXT        NULL,
  mfa_enabled      BOOLEAN     NOT NULL DEFAULT FALSE,
  mfa_secret       TEXT        NULL,
  created_at       TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  deactivated_at   TIMESTAMPTZ NULL
);

CREATE INDEX idx_users_organization_id ON users (organization_id);
CREATE INDEX idx_users_email           ON users (email);
CREATE INDEX idx_users_role            ON users (organization_id, role);
-- Partial index: active users only.
CREATE INDEX idx_users_active          ON users (organization_id) WHERE deactivated_at IS NULL;

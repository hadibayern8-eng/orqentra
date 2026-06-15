-- V014: Immutable audit log — 7-year retention per compliance requirements.
-- organization_id is intentionally NOT a foreign key: the log must survive org soft-delete.
-- actor_user_id is NULL for system-initiated actions (connector sync, AI pipeline, scheduler).
-- No updated_at column — rows are never mutated after insertion.
-- Deletion is prohibited at the application layer; TTL is enforced at the storage level.

CREATE TABLE audit_log (
  id              UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
  organization_id UUID        NOT NULL,
  actor_user_id   UUID        NULL,
  action          TEXT        NOT NULL,
  resource_type   TEXT        NOT NULL,
  resource_id     TEXT        NOT NULL,
  changes         JSONB       NULL,
  ip_address      TEXT        NULL,
  created_at      TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_audit_log_organization_id ON audit_log (organization_id);
CREATE INDEX idx_audit_log_actor           ON audit_log (organization_id, actor_user_id) WHERE actor_user_id IS NOT NULL;
CREATE INDEX idx_audit_log_action          ON audit_log (organization_id, action);
CREATE INDEX idx_audit_log_resource        ON audit_log (organization_id, resource_type, resource_id);
CREATE INDEX idx_audit_log_created_at      ON audit_log (organization_id, created_at DESC);

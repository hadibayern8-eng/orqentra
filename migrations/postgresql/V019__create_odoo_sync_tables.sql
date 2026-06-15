-- V019: Odoo sync run history and per-record idempotency tracking.
--
-- odoo_sync_runs: persistent record of every sync operation with outcome metrics.
-- odoo_synced_records: deduplication registry keyed by (org, connector, model, record_id).
--   idempotency_key encodes (record_id + write_date); a changed write_date produces a new
--   key, which is treated as a new version and re-dispatched.
--
-- Both tables use the same tenant_isolation RLS pattern as all other tables.

-- ── odoo_sync_runs ─────────────────────────────────────────────────────────────

CREATE TABLE odoo_sync_runs (
    sync_run_id       UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
    connector_id      UUID        NOT NULL,
    organization_id   UUID        NOT NULL,
    mode              TEXT        NOT NULL CHECK (mode IN ('mock', 'real')),
    started_at        TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    finished_at       TIMESTAMPTZ NULL,
    status            TEXT        NOT NULL DEFAULT 'running'
                        CHECK (status IN ('running', 'success', 'partial_success', 'failed')),
    records_fetched   INTEGER     NOT NULL DEFAULT 0,
    events_dispatched INTEGER     NOT NULL DEFAULT 0,
    duplicates_skipped INTEGER    NOT NULL DEFAULT 0,
    failed_records    INTEGER     NOT NULL DEFAULT 0,
    error_message     TEXT        NULL
);

CREATE INDEX idx_odoo_sync_runs_org_connector
  ON odoo_sync_runs (organization_id, connector_id, started_at DESC);

ALTER TABLE odoo_sync_runs ENABLE ROW LEVEL SECURITY;
ALTER TABLE odoo_sync_runs FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON odoo_sync_runs
  AS PERMISSIVE FOR ALL
  USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
  WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);

-- ── odoo_synced_records ────────────────────────────────────────────────────────

CREATE TABLE odoo_synced_records (
    organization_id UUID        NOT NULL,
    connector_id    UUID        NOT NULL,
    record_model    TEXT        NOT NULL,
    record_id       TEXT        NOT NULL,
    idempotency_key TEXT        NOT NULL,
    first_synced_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    last_synced_at  TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (organization_id, connector_id, record_model, record_id)
);

CREATE INDEX idx_odoo_synced_records_org_connector
  ON odoo_synced_records (organization_id, connector_id, record_model);

ALTER TABLE odoo_synced_records ENABLE ROW LEVEL SECURITY;
ALTER TABLE odoo_synced_records FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON odoo_synced_records
  AS PERMISSIVE FOR ALL
  USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
  WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);

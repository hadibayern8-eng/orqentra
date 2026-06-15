-- V024: Per-model sync run results for multi-model Odoo sync.
-- Stores one row per model per sync run, enabling per-model history and incremental sync.

CREATE TABLE IF NOT EXISTS odoo_sync_run_models (
    id                  BIGSERIAL PRIMARY KEY,
    sync_run_id         UUID        NOT NULL REFERENCES odoo_sync_runs(sync_run_id) ON DELETE CASCADE,
    organization_id     UUID        NOT NULL,
    connector_id        UUID        NOT NULL,
    model_name          TEXT        NOT NULL,
    status              TEXT        NOT NULL DEFAULT 'running',   -- running|success|partial_success|failed|skipped
    records_fetched     INT         NOT NULL DEFAULT 0,
    events_dispatched   INT         NOT NULL DEFAULT 0,
    duplicates_skipped  INT         NOT NULL DEFAULT 0,
    failed_records      INT         NOT NULL DEFAULT 0,
    skipped_reason      TEXT,
    started_at          TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    finished_at         TIMESTAMPTZ,
    error               TEXT,

    UNIQUE (sync_run_id, model_name)
);

-- Enable RLS
ALTER TABLE odoo_sync_run_models ENABLE ROW LEVEL SECURITY;

CREATE POLICY odoo_sync_run_models_org_isolation ON odoo_sync_run_models
    USING (organization_id = current_setting('app.current_organization_id', true)::uuid);

-- Index for per-connector model queries
CREATE INDEX IF NOT EXISTS idx_odoo_sync_run_models_connector_model
    ON odoo_sync_run_models (organization_id, connector_id, model_name, started_at DESC);

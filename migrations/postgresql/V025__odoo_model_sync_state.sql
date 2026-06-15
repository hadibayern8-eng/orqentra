-- V025: Per-model sync state for incremental Odoo sync.
-- Stores the last successful sync timestamp per model, enabling write_date-based incremental fetches.

CREATE TABLE IF NOT EXISTS odoo_model_sync_state (
    organization_id         UUID        NOT NULL,
    connector_id            UUID        NOT NULL,
    model_name              TEXT        NOT NULL,
    last_successful_sync_at TIMESTAMPTZ,
    last_seen_write_date    TEXT,
    last_run_id             UUID,
    status                  TEXT        NOT NULL DEFAULT 'success',
    updated_at              TIMESTAMPTZ NOT NULL DEFAULT NOW(),

    PRIMARY KEY (organization_id, connector_id, model_name)
);

-- Enable RLS
ALTER TABLE odoo_model_sync_state ENABLE ROW LEVEL SECURITY;

CREATE POLICY odoo_model_sync_state_org_isolation ON odoo_model_sync_state
    USING (organization_id = current_setting('app.current_organization_id', true)::uuid);

-- Index for incremental sync lookups
CREATE INDEX IF NOT EXISTS idx_odoo_model_sync_state_connector
    ON odoo_model_sync_state (organization_id, connector_id);

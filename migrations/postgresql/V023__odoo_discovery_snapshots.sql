-- V023: Odoo discovery snapshots
-- Stores the result of running connector discovery for each tenant.
-- Each row captures a point-in-time view of which Odoo models, fields, and
-- modules were available, plus the recommended sync plan.

CREATE TABLE IF NOT EXISTS odoo_discovery_snapshots (
    snapshot_id       UUID        NOT NULL DEFAULT gen_random_uuid(),
    organization_id   UUID        NOT NULL,
    connector_id      UUID        NOT NULL,
    odoo_version      TEXT,
    api_mode          TEXT,
    timezone          TEXT,
    date_format       TEXT,
    modules           JSONB       NOT NULL DEFAULT '[]',
    sync_plan         JSONB       NOT NULL DEFAULT '{}',
    status            TEXT        NOT NULL DEFAULT 'pending',
    error             TEXT,
    discovered_at     TIMESTAMPTZ NOT NULL DEFAULT NOW(),

    CONSTRAINT odoo_discovery_snapshots_pkey PRIMARY KEY (snapshot_id),
    CONSTRAINT odoo_discovery_snapshots_status_check
        CHECK (status IN ('pending', 'success', 'partial', 'failed'))
);

-- Tenant isolation index — used by all queries
CREATE INDEX IF NOT EXISTS odoo_discovery_snapshots_org_connector_idx
    ON odoo_discovery_snapshots (organization_id, connector_id, discovered_at DESC);

-- Row-Level Security
ALTER TABLE odoo_discovery_snapshots ENABLE ROW LEVEL SECURITY;

CREATE POLICY odoo_discovery_snapshots_tenant_isolation
    ON odoo_discovery_snapshots
    USING (organization_id = current_setting('app.current_organization_id', TRUE)::UUID);

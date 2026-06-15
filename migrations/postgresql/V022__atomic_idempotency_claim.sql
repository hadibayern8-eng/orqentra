-- V022: Atomic idempotency claim for odoo_synced_records.
--
-- Problem: the old dedup strategy read all known keys into memory, then wrote
-- them back after dispatch. Two concurrent syncs could both read the same key
-- set, both see the same records as "new", and both dispatch — causing duplicate
-- rows in ClickHouse.
--
-- Fix: make the claim atomic using INSERT ... ON CONFLICT (idempotency_key).
-- The primary key moves from (org, connector, model, record_id) to the
-- globally-unique idempotency_key, allowing multiple versions of the same
-- record_id (one per write_date) and enabling safe concurrent inserts.
--
-- Status lifecycle:
--   claimed    → inserted by sync run, dispatch pending
--   dispatched → event successfully sent to ingest pipeline
--   failed     → dispatch failed; next sync re-claims and retries

-- 1. Add status / timing columns before changing the PK so defaults can apply.
ALTER TABLE odoo_synced_records
    ADD COLUMN IF NOT EXISTS status TEXT NOT NULL DEFAULT 'dispatched'
        CHECK (status IN ('claimed', 'dispatched', 'failed')),
    ADD COLUMN IF NOT EXISTS claimed_at         TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    ADD COLUMN IF NOT EXISTS dispatch_failed_at TIMESTAMPTZ;

-- 2. Deduplicate any rows with the same idempotency_key before the unique index.
--    Keep the most-recently-updated row per key.
DELETE FROM odoo_synced_records a
USING odoo_synced_records b
WHERE a.idempotency_key = b.idempotency_key
  AND a.ctid > b.ctid;

-- 3. Drop old primary key (org + connector + model + record_id).
ALTER TABLE odoo_synced_records
    DROP CONSTRAINT IF EXISTS odoo_synced_records_pkey;

-- 4. New primary key on idempotency_key only.
ALTER TABLE odoo_synced_records
    ADD PRIMARY KEY (idempotency_key);

-- 5. Keep a non-unique index on (org, connector, model) for history look-ups.
CREATE INDEX IF NOT EXISTS idx_odoo_synced_records_org_connector_v2
    ON odoo_synced_records (organization_id, connector_id, record_model);

-- 6. Also add 'skipped' to odoo_sync_runs.status so the service can store
--    a no-op result when a concurrent run is blocked by the in-process lock.
ALTER TABLE odoo_sync_runs
    DROP CONSTRAINT IF EXISTS odoo_sync_runs_status_check;
ALTER TABLE odoo_sync_runs
    ADD CONSTRAINT odoo_sync_runs_status_check
        CHECK (status IN ('running', 'success', 'partial_success', 'failed', 'skipped'));

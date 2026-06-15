-- V020: Add trigger column to odoo_sync_runs and grant BYPASSRLS to scheduler role.
--
-- trigger distinguishes manual syncs (user-initiated via API) from scheduled syncs
-- (automatic background polling). Default is 'manual' for backward compatibility.
--
-- BYPASSRLS on orqentra_dev is needed for the OdooSchedulerService to query
-- enabled connectors across all organizations. In production, grant BYPASSRLS to
-- the service account that runs orqentra-api instead.

ALTER TABLE odoo_sync_runs
  ADD COLUMN trigger TEXT NOT NULL DEFAULT 'manual'
    CHECK (trigger IN ('manual', 'scheduled'));

-- Grant BYPASSRLS so the scheduler can list connectors across all tenants.
-- This is a development convenience. In production, use a dedicated service role.
DO $$
BEGIN
  IF EXISTS (SELECT FROM pg_roles WHERE rolname = 'orqentra_dev') THEN
    ALTER ROLE orqentra_dev BYPASSRLS;
  END IF;
END
$$;

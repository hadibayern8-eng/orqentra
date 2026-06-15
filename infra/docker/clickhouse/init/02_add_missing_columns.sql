-- =============================================================================
-- Migration: add source_raw, department, location, entity_resolution_status
-- These columns exist in the NormalizedEvent / StoredEvent types but were
-- missing from the initial table definition. This file is idempotent —
-- ADD COLUMN IF NOT EXISTS is safe to run on an already-migrated table.
-- Run automatically on first container start (ClickHouse init runs all *.sql
-- files in /docker-entrypoint-initdb.d in lexicographic order).
-- For an existing container: docker exec orqentra-clickhouse \
--   clickhouse-client --query "$(cat infra/docker/clickhouse/init/02_add_missing_columns.sql)"
-- =============================================================================

ALTER TABLE orqentra.events
    ADD COLUMN IF NOT EXISTS source_raw              Nullable(String)              AFTER raw_event_id,
    ADD COLUMN IF NOT EXISTS department              LowCardinality(Nullable(String)) AFTER source_raw,
    ADD COLUMN IF NOT EXISTS location                LowCardinality(Nullable(String)) AFTER department,
    ADD COLUMN IF NOT EXISTS entity_resolution_status LowCardinality(Nullable(String)) AFTER entities;

-- V017: Extend connectors table with all fields required by the connector contract.
-- V007 created the table with the minimal set; this adds the remaining fields.
-- All columns use safe defaults so existing rows (if any) remain valid.

ALTER TABLE connectors
  ADD COLUMN auth_method                TEXT        NOT NULL DEFAULT '',
  ADD COLUMN polling_interval_sec       INTEGER     NULL,
  ADD COLUMN retry_policy               JSONB       NOT NULL DEFAULT '{}',
  ADD COLUMN rate_limit_policy          JSONB       NOT NULL DEFAULT '{}',
  ADD COLUMN version                    TEXT        NOT NULL DEFAULT '',
  ADD COLUMN backfill_supported         BOOLEAN     NULL,
  ADD COLUMN incremental_sync_supported BOOLEAN     NULL,
  ADD COLUMN data_retention_policy      TEXT        NULL,
  ADD COLUMN sync_log_retention_days    INTEGER     NULL,
  ADD COLUMN last_error_occurred_at     TIMESTAMPTZ NULL,
  ADD COLUMN events_ingested_today      INTEGER     NOT NULL DEFAULT 0,
  ADD COLUMN consecutive_failures       INTEGER     NOT NULL DEFAULT 0;

-- last_error in V007 stores the error message text; last_error_occurred_at (above)
-- stores the companion timestamp, completing the ConnectorLastError structure.
-- Both columns are updated by orqentra-ingest at runtime, not by this API.

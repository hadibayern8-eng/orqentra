-- V039 — Odoo state ownership fencing (Item 11, O1a)
--
-- Two ownership tokens for Odoo's durable sync state, and nothing else. They let the runtime prove who
-- may finish a record's dispatch and who may move a model's state, without trusting timestamps.
--
-- odoo_model_sync_state.version   BIGINT NOT NULL DEFAULT 0, CHECK (version >= 0)
--   The row's ownership generation. Every mutation increments it: a checkpoint or completion write names
--   the version it read and loses if anything wrote in between, and a reset moves it forward instead of
--   deleting the row. Existing rows start at 0.
--
-- odoo_synced_records.claim_token UUID NULL
--   The per-record dispatch ownership token: a fresh random value on every acquisition or
--   reacquisition, required by every mark, cleared on the terminal transition. claimed_at stays the
--   lease clock only. Existing rows start NULL, which is correct for dispatched and failed rows (nobody
--   owns them) and safe for any legacy claimed row: a NULL token matches no mark, so such a row can only
--   be reclaimed once its lease expires.
--
-- WHY NOT THE EXISTING TIMESTAMPS. updated_at and claimed_at hold NOW(), a transaction start time. The
-- schema does not make them unique, and a database clock step can repeat one, so a stale worker holding
-- a repeated value could commit against somebody else's state. A monotonic integer and a random UUID
-- have no such failure mode. The shapes are the ones V038 already uses for generic persistence
-- (connector_sync_checkpoints.version, connector_dispatch_claims.claim_token).
--
-- DELIBERATELY ABSENT:
--   * No CHECK tying status = 'claimed' to a non-NULL claim_token. Pre-existing claimed rows have no
--     token and must stay representable; the acquisition statement is what installs one.
--   * No index. Every statement that reads these columns addresses the row by its primary key.
--   * No data change of any kind — no INSERT, UPDATE, DELETE, MERGE or TRUNCATE. Both columns are
--     valid for every existing row through their defaults alone.
--   * No policy change. RLS on these tables is untouched.
--   * No GRANT or REVOKE. Runtime privileges live only in
--     infra/docker/postgres/operator/orqentra_api_grants.sql; the companion change there (removing the
--     runtime role's DELETE on odoo_model_sync_state, because model-state rows are never deleted any
--     more) is an operator step, never a migration.
--   * No generic table and no rename. V033-V038 are FROZEN and untouched.
--
-- Flyway runs each migration in its own transaction; per V033 no explicit BEGIN appears here.
--
-- A VERSIONED MIGRATION THAT FAILS LOUDLY. V039 runs exactly once, against the V038 schema. Neither
-- column can legitimately exist beforehand, so no statement carries IF NOT EXISTS; a same-named column
-- already present is schema drift and the migration stops on it.
--
-- ADD COLUMN with a constant default is a catalog-only change in PostgreSQL 11+, and a nullable column
-- with no default is too; neither rewrites the table. The CHECK validates existing rows, all of which
-- hold the default 0.
--
-- SET LOCAL, never a session-level SET: Flyway reuses one connection across migrations, and a
-- session-level setting would outlive this file. The timeout bounds the ACCESS EXCLUSIVE locks the
-- ALTERs take, so a busy table makes the migration fail rather than queue every reader behind it.

SET LOCAL lock_timeout = '5s';

ALTER TABLE odoo_model_sync_state
    ADD COLUMN version BIGINT NOT NULL DEFAULT 0;

ALTER TABLE odoo_model_sync_state
    ADD CONSTRAINT odoo_model_sync_state_version_non_negative CHECK (version >= 0);

ALTER TABLE odoo_synced_records
    ADD COLUMN claim_token UUID NULL;

COMMENT ON COLUMN odoo_model_sync_state.version IS
    'Ownership generation (V039). Incremented by every mutation; writes are compare-and-set on the version read; reset tombstones increment it; rows are never deleted by the runtime.';

COMMENT ON COLUMN odoo_synced_records.claim_token IS
    'Dispatch ownership token (V039). Fresh random UUID on every acquisition; every mark requires it; cleared on the terminal transition. claimed_at is the lease clock only.';

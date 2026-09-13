-- V038 — Generic (source-neutral) connector execution persistence
--
-- The first persistence a SECOND connector can use. Every live write store until now is Odoo-shaped
-- by name, by column vocabulary and by grant: odoo_sync_runs.mode is CHECK (mode IN ('mock','real')),
-- odoo_model_sync_state stores last_seen_write_date (an Odoo write_date), odoo_discovery_snapshots
-- carries odoo_version / api_mode / timezone / sync_plan. None of that generalizes, so Business
-- Central Discovery and Sync have nowhere to persist a run, a checkpoint, a dispatch claim or a
-- discovery snapshot. These four tables are that place, named for the FRAMEWORK and not for a source.
--
-- FOUR TABLES, ONE COHERENT DESIGN:
--   connector_sync_runs             one row per sync operation, terminal once
--   connector_sync_checkpoints      one row per (connector, stream), advanced by compare-and-set
--   connector_dispatch_claims       the per-record dispatch claim ledger, with lease + ownership token
--   connector_discovery_snapshots   append-only persisted discovery results
--
-- THIS MIGRATION IS DORMANT ON ARRIVAL, like V035 before it. The repositories added alongside it are
-- registered but have zero production execution consumers: Business Central still declares exactly
-- one capability, TestConnection. Nothing reads or writes these tables until S4 (Discovery) and S5
-- (Sync), and the existing Odoo tables keep every byte of their data and every one of their policies.
--
-- THE ODOO TABLES ARE NOT TOUCHED. No rename, no data copy, no dual write, no RLS correction, no
-- grant change. Odoo convergence onto these tables is a later, separately approved decision; doing
-- it here would create two independently writable stores with no defined authority between them.
--
-- PURELY ADDITIVE. No INSERT, UPDATE, DELETE, MERGE or TRUNCATE of any kind. No GRANT: runtime
-- privileges live only in infra/docker/postgres/operator/orqentra_api_grants.sql, which is an
-- operator script applied by hand to an already-migrated database. V033-V037 are FROZEN and
-- untouched.
--
-- Flyway runs each migration in its own transaction; per V033 no explicit BEGIN appears here. That
-- is what makes the lock_timeout below transaction-local and therefore safe.
--
-- A VERSIONED MIGRATION THAT FAILS LOUDLY. V038 runs exactly once, against the expected V037 schema,
-- and Flyway's schema history and checksum are what stop it from ever running again. Nothing this
-- file creates can legitimately exist beforehand, so no statement carries IF NOT EXISTS and nothing
-- is dropped first. An object that already exists under one of these names is schema drift, and the
-- migration stops on it: IF NOT EXISTS compares NAMES ONLY, so it would silently accept a same-named
-- object with a different definition — for the connectors key below, an index that is not unique, is
-- partial, or covers other columns — and everything built on top would rest on a shape nobody
-- reviewed.


-- ─────────────────────────────────────────────────────────────────────────────
-- Lock discipline
-- ─────────────────────────────────────────────────────────────────────────────
--
-- SET LOCAL, never a session-level SET. Flyway reuses one connection across every migration in a
-- run, so a session setting would silently change the lock behaviour of every later migration and of
-- whatever else that connection does afterwards — action at a distance nobody reviewed. SET LOCAL is
-- discarded at commit.
--
-- connectors is the only existing table this migration locks. The unique index below is an ordinary
-- CREATE UNIQUE INDEX: it takes a SHARE lock, which blocks concurrent writes to connectors while the
-- index is built but permits ordinary reads. CREATE INDEX CONCURRENTLY cannot run inside the
-- transaction Flyway wraps this migration in, and connectors is a low-volume table, so the in-line
-- build is correct. The two composite foreign keys that reference connectors take SHARE ROW EXCLUSIVE
-- on it, which likewise blocks writes and permits reads. Every lock is held until the migration
-- commits. The timeout makes a blocked acquisition fail fast and retriably instead of queueing behind
-- a stuck session.

SET LOCAL lock_timeout = '5s';


-- ─────────────────────────────────────────────────────────────────────────────
-- connectors — a redundant composite key, added for one security reason
-- ─────────────────────────────────────────────────────────────────────────────
--
-- WHY THIS EXISTS. PostgreSQL performs referential-integrity checks internally, OUTSIDE the querying
-- role's row-level security policies. A child FK of the form (connector_id) -> connectors(id)
-- therefore proves only that the connector exists SOMEWHERE IN THE CLUSTER — it does not prove the
-- connector belongs to the tenant writing the row. Under an Org A session, inserting a child row
-- carrying organization_id = A and another tenant's connector_id passes the WITH CHECK policy (its
-- own organization_id is genuinely A) and passes the single-column FK (the referenced row exists, RLS
-- notwithstanding). The cross-tenant link lands inside Org A's own visible data, and the FK doubles
-- as an oracle: success tells the caller whether an arbitrary UUID is a connector in ANY tenant.
--
-- Encoding the tenant INTO the referenced key closes both. (A, connectorOwnedByB) is simply not a
-- pair that exists in connectors, so the database refuses it with no dependence on RLS, on session
-- context, on a trigger definition or on application code — and failure is indistinguishable between
-- "no such connector" and "belongs to someone else", which is all the caller could already infer
-- about its own organization.
--
-- PostgreSQL requires an FK's referenced column set to be covered by a unique constraint or a
-- non-partial unique index, and (organization_id, id) had neither. Hence this index. Its ONLY purpose
-- is to be that target.
--
-- IT ADDS NO BUSINESS UNIQUENESS. id is already the primary key and therefore globally unique, so
-- (organization_id, id) is unique by implication: this index forbids nothing that was previously
-- permitted.
--
-- THE MULTI-INSTANCE INVARIANT IS UNCHANGED AND BINDING: NO unique constraint and NO unique index on
-- connectors may contain source_system — in particular never UNIQUE (organization_id, source_system).
-- One organization owning two connectors of the same source system is architecturally valid and is
-- proven behaviourally by test. idx_connectors_source_system stays NON-UNIQUE.
--
-- A STANDALONE UNIQUE INDEX, NOT AN ADD CONSTRAINT UNIQUE.
--
-- PostgreSQL permits a foreign key to reference the columns of a non-partial unique index exactly as
-- it permits one to reference a unique constraint — measured, not assumed, on PostgreSQL 16: the
-- composite FK is accepted against it and a cross-tenant reference is still refused. It enforces the
-- same uniqueness, and its SHARE lock is weaker than the ACCESS EXCLUSIVE an ADD CONSTRAINT would
-- take. The name keeps the conventional _key suffix so the catalog reads the same either way. It
-- cannot fail on data: id is already unique.
--
-- Its exact shape — unique, non-partial, no expression, key columns (organization_id, id) in that
-- order, nothing included — is pinned against the catalog by test, because the name alone proves
-- none of it.

CREATE UNIQUE INDEX connectors_organization_id_id_key
    ON connectors (organization_id, id);


-- ─────────────────────────────────────────────────────────────────────────────
-- connector_sync_runs
-- ─────────────────────────────────────────────────────────────────────────────
--
-- NO mode COLUMN. odoo_sync_runs.mode is 'mock' or 'real' — an Odoo concept with no meaning for a
-- source that has no mock mode. The current generic history wire contract still carries the field, so
-- a later read provider projects the constant onto it; persistence does not store a column whose
-- only non-'real' value is unreachable for every connector but one.
--
-- NO source_system COLUMN. connector_id identifies the instance and, through connectors, its source
-- system. Duplicating it would add a write to every row and a second place the two could disagree.

CREATE TABLE connector_sync_runs (
    sync_run_id            UUID        NOT NULL DEFAULT gen_random_uuid(),
    organization_id        UUID        NOT NULL,
    connector_id           UUID        NOT NULL,
    trigger                TEXT        NOT NULL,
    status                 TEXT        NOT NULL DEFAULT 'running',
    started_at             TIMESTAMPTZ NOT NULL DEFAULT now(),
    finished_at            TIMESTAMPTZ NULL,
    records_fetched        INTEGER     NOT NULL DEFAULT 0,
    events_dispatched      INTEGER     NOT NULL DEFAULT 0,
    duplicates_skipped     INTEGER     NOT NULL DEFAULT 0,
    failed_records         INTEGER     NOT NULL DEFAULT 0,
    error_message          TEXT        NULL,
    configuration_revision BIGINT      NOT NULL,

    CONSTRAINT connector_sync_runs_pkey PRIMARY KEY (sync_run_id),

    -- Redundant on purpose, and load-bearing: this is the FK target that lets a checkpoint and a
    -- dispatch claim reference a run of THE SAME connector in THE SAME tenant. sync_run_id alone is
    -- already unique, so this constrains nothing new.
    CONSTRAINT connector_sync_runs_org_connector_run_key
        UNIQUE (organization_id, connector_id, sync_run_id),

    -- The tenant-safe anchor. Every other table in this migration depends on this one either
    -- directly or transitively.
    CONSTRAINT connector_sync_runs_connector_fkey
        FOREIGN KEY (organization_id, connector_id)
        REFERENCES connectors (organization_id, id)
        ON DELETE NO ACTION ON UPDATE NO ACTION,

    -- The framework's ConnectorSyncTrigger enum is closed at two members and its label mapping is an
    -- exhaustive switch that throws on anything else. No 'webhook': no webhook transport exists, and
    -- inventing the value would create a state nothing can reach.
    CONSTRAINT connector_sync_runs_trigger_valid
        CHECK (trigger IN ('manual', 'scheduled')),

    -- Mirrors ConnectorOperationStatus, INCLUDING 'skipped'. Skipped is a legitimate generic outcome
    -- (nothing was done because an equivalent run was already in progress); V022 had to retrofit it
    -- onto odoo_sync_runs for exactly that reason, and a generic table that cannot represent a
    -- generic outcome would need the same retrofit.
    CONSTRAINT connector_sync_runs_status_valid
        CHECK (status IN ('running', 'success', 'partial_success', 'failed', 'skipped')),

    -- A biconditional, not an implication: a running run cannot carry a finish time and a terminal
    -- run cannot lack one.
    CONSTRAINT connector_sync_runs_finished_matches_status
        CHECK ((status = 'running') = (finished_at IS NULL)),

    -- Chronology. Both timestamps are database-authored (DEFAULT now() and now() at completion), so
    -- this is a generic invariant rather than a claim about any source's clock.
    CONSTRAINT connector_sync_runs_finished_after_started
        CHECK (finished_at IS NULL OR finished_at >= started_at),

    CONSTRAINT connector_sync_runs_counters_non_negative
        CHECK (records_fetched    >= 0
           AND events_dispatched  >= 0
           AND duplicates_skipped >= 0
           AND failed_records     >= 0),

    -- Bounded so that a well-meant "include the response for debugging" cannot put a vendor body in
    -- the database. The column holds only sanitized, connector-authored text: never a secret, a
    -- token, a raw vendor body, a vendor error_description, a trace or correlation id, a URL, or an
    -- exception's ToString().
    CONSTRAINT connector_sync_runs_error_message_bounded
        CHECK (error_message IS NULL OR length(error_message) <= 1000),

    -- >= 0, NOT > 0. V035 defines revision 0 as "generic configuration persistence is not yet
    -- authoritative for this connector" — a live, legitimate epoch value, not an absence. A > 0
    -- constraint would make this table unusable for every connector still at revision 0 and would
    -- contradict connectors_configuration_revision_non_negative.
    CONSTRAINT connector_sync_runs_configuration_revision_non_negative
        CHECK (configuration_revision >= 0)
);

-- Serves the history read exactly: keyset pagination compares (started_at, sync_run_id) as one row
-- comparison, so sync_run_id belongs in the index. The UNIQUE above cannot substitute — different
-- column order.
CREATE INDEX connector_sync_runs_history_idx
    ON connector_sync_runs (organization_id, connector_id, started_at DESC, sync_run_id DESC);


-- ─────────────────────────────────────────────────────────────────────────────
-- connector_sync_checkpoints
-- ─────────────────────────────────────────────────────────────────────────────
--
-- THE CHECKPOINT CONTRACT, source-independent:
--
--   watermark_at     the source's own ordering timestamp of the last record in a FULLY TERMINAL
--                    prefix — every record at or before this point reached a terminal claim state
--   tie_breaker_key  a stable, unique, immutable per-stream identifier of the last fully terminal
--                    record AT watermark_at, used only to disambiguate equal timestamps
--
-- tie_breaker_key IS NOT a URL, a nextLink, a vendor continuation token, a serialized page or a
-- request cursor. That is a SEMANTIC definition and a CONSUMER rule — no production code may
-- dereference this value as a destination — not something a length bound could enforce: a short URL
-- fits in 200 characters. The bound below is a plain bounded-vendor-data measure and nothing more,
-- and no pattern heuristic pretends otherwise. S5 adds the structural no-dereference guard when it
-- adds the first consumer; in S3 there is no consumer at all.
--
-- NO UNINITIALIZED PLACEHOLDER ROW. Absence of a row is the only representation of "never advanced",
-- so watermark_at and last_sync_run_id are NOT NULL: a row that exists always describes a real
-- advance by a real run. A stream discovered but never synced is recorded by a discovery snapshot; a
-- run that fetched nothing is recorded by that run's counters. Neither needs a row asserting nothing.
--
-- A purely SEQUENCE-ordered source (monotonic id, no timestamp) is deliberately not expressible here.
-- The contract above defines the cursor as a timestamp plus a tie-break; a sequence-only source is a
-- different cursor model that earns its own reviewed column in a later additive migration, rather
-- than a repurposed nullable field or an abuse of tie_breaker_key.

CREATE TABLE connector_sync_checkpoints (
    organization_id  UUID        NOT NULL,
    connector_id     UUID        NOT NULL,
    stream_key       TEXT        NOT NULL,
    watermark_at     TIMESTAMPTZ NOT NULL,
    tie_breaker_key  TEXT        NULL,
    version          BIGINT      NOT NULL,
    last_sync_run_id UUID        NOT NULL,
    updated_at       TIMESTAMPTZ NOT NULL DEFAULT now(),

    CONSTRAINT connector_sync_checkpoints_pkey
        PRIMARY KEY (organization_id, connector_id, stream_key),

    -- ONE foreign key, not two. Connector ownership is enforced TRANSITIVELY: last_sync_run_id is NOT
    -- NULL so this check always fires; it requires a connector_sync_runs row with exactly this
    -- (organization_id, connector_id, sync_run_id); and that run row's own composite FK requires
    -- (organization_id, connector_id) to be a real connector IN THAT TENANT. Composing the two, a
    -- checkpoint can only ever name a connector its own organization owns. A direct connectors FK
    -- would add a second index probe per write and prove nothing further.
    CONSTRAINT connector_sync_checkpoints_run_fkey
        FOREIGN KEY (organization_id, connector_id, last_sync_run_id)
        REFERENCES connector_sync_runs (organization_id, connector_id, sync_run_id)
        ON DELETE NO ACTION ON UPDATE NO ACTION,

    -- The adapter names its own logical streams and the framework never interprets them. No pattern
    -- check: a regex here would encode one source system's entity naming into generic SQL.
    CONSTRAINT connector_sync_checkpoints_stream_key_bounded
        CHECK (stream_key <> '' AND length(stream_key) <= 200),

    CONSTRAINT connector_sync_checkpoints_tie_breaker_bounded
        CHECK (tie_breaker_key IS NULL OR length(tie_breaker_key) <= 200),

    -- Rows are created at version 1, so an expected version of 0 can never match an existing row —
    -- which is what lets one compare-and-set statement mean both "create" and "advance" without
    -- ambiguity.
    CONSTRAINT connector_sync_checkpoints_version_positive
        CHECK (version > 0)
);

-- No index beyond the primary key. It serves every read and the compare-and-set; last_sync_run_id is
-- only ever validated against the parent's key on write, and no cascade or runtime DELETE exists that
-- would scan children.


-- ─────────────────────────────────────────────────────────────────────────────
-- connector_dispatch_claims
-- ─────────────────────────────────────────────────────────────────────────────
--
-- THE PER-RECORD DISPATCH CLAIM LEDGER: source-executor idempotency, crash/retry ownership, and
-- evidence of dispatch or permanent rejection. It is NOT the downstream durable event-store dedup
-- authority — the validate-stage Redis dedup key has a finite TTL and cannot carry a durable claim,
-- and ClickHouse is not the claim authority either.
--
-- NAMED FOR WHAT IT IS. "synced records" describes a different thing: only the dispatched rows are
-- synced records, and the table's whole purpose is the states that are not.
--
-- THE PRIMARY KEY IS ORGANIZATION-SCOPED, AND THAT IS A SECURITY PROPERTY, NOT TIDINESS.
-- odoo_synced_records keys on idempotency_key ALONE (V022). Under RLS, INSERT ... ON CONFLICT DO
-- UPDATE requires the conflicting row to be VISIBLE; a collision with another tenant's row is
-- invisible and surfaces as a hard unique violation instead of the normal conflict path — a
-- cross-tenant existence oracle and a hard failure. With the organization and connector in the key, a
-- conflict can only ever be with a row this tenant can see, so that class of failure is structurally
-- impossible. (Pre-existing Odoo debt, recorded and deliberately not fixed here.)
--
-- The key is per CONNECTOR INSTANCE, never global: two instances pointing at the same source company
-- are independent by design and their dispatch histories must not interfere.
--
-- A PERMANENT FAILURE FOR AN EXACT KEY IS TERMINAL. It is never reclaimed and never retried: a record
-- the source has fundamentally rejected does not become acceptable because time passed, and retrying
-- it forever is how one poison record consumes a connector. The escape hatch is the key itself — a
-- new source version produces a new idempotency key, which is an absent row and therefore a fresh
-- claim. That is the source's decision, not the connector's.
--
-- NO TRIGGER ON THIS TABLE, EVER. The acquisition statement is a single upsert whose conflict action
-- carries no WHERE clause, so a non-reclaimable row is reassigned its own current values in order
-- that exactly one row is always returned for classification. That is a semantic no-op only while
-- nothing observes the write: an updated_at trigger added later would silently touch terminal rows.
--
-- NO attempt_count, NO source_system, NO source_record_id, NO event_type, NO stream_key, NO payload,
-- NO failure message, NO updated_at. The first has no reader and no redrive mechanism to serve; the
-- middle group is already inside the hashed idempotency_key preimage and storing it again would put
-- source record identifiers in a second place; the last two have no consumer.

CREATE TABLE connector_dispatch_claims (
    organization_id UUID        NOT NULL,
    connector_id    UUID        NOT NULL,
    idempotency_key TEXT        NOT NULL,
    sync_run_id     UUID        NOT NULL,
    status          TEXT        NOT NULL,
    failure_class   TEXT        NULL,
    claim_token     UUID        NOT NULL,
    claimed_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    dispatched_at   TIMESTAMPTZ NULL,
    failed_at       TIMESTAMPTZ NULL,

    CONSTRAINT connector_dispatch_claims_pkey
        PRIMARY KEY (organization_id, connector_id, idempotency_key),

    -- One foreign key, transitively enforcing connector ownership exactly as the checkpoint FK does.
    -- sync_run_id tracks the run that CURRENTLY owns the claim and is overwritten on every successful
    -- reacquisition, so a terminal row names the run that produced its terminal outcome — the only
    -- provenance an operator can act on.
    CONSTRAINT connector_dispatch_claims_run_fkey
        FOREIGN KEY (organization_id, connector_id, sync_run_id)
        REFERENCES connector_sync_runs (organization_id, connector_id, sync_run_id)
        ON DELETE NO ACTION ON UPDATE NO ACTION,

    -- SHA-256 lowercase hex. Already the framework's convention — both existing key builders hash
    -- organization, connector, source, entity, record id, event type and version into 64 hex
    -- characters. Fixed length, no source data in the key, bounded index size.
    CONSTRAINT connector_dispatch_claims_idempotency_key_shape
        CHECK (idempotency_key ~ '^[0-9a-f]{64}$'),

    CONSTRAINT connector_dispatch_claims_status_valid
        CHECK (status IN ('claimed', 'dispatched', 'failed')),

    CONSTRAINT connector_dispatch_claims_failure_class_valid
        CHECK (failure_class IS NULL OR failure_class IN ('transient', 'permanent')),

    -- The three biconditionals below jointly make every illegal combination unrepresentable.
    CONSTRAINT connector_dispatch_claims_failure_class_matches_status
        CHECK ((status = 'failed') = (failure_class IS NOT NULL)),

    -- Consequence worth stating: a permanently failed row NECESSARILY has dispatched_at NULL.
    -- dispatched_at is the evidence that an event reached the ingest boundary, and a permanently
    -- rejected record never did. Allowing both would make "was this delivered?" unanswerable from the
    -- row, which is the ledger's entire purpose.
    CONSTRAINT connector_dispatch_claims_dispatched_at_matches_status
        CHECK ((status = 'dispatched') = (dispatched_at IS NOT NULL)),

    CONSTRAINT connector_dispatch_claims_failed_at_matches_status
        CHECK ((status = 'failed') = (failed_at IS NOT NULL)),

    -- Chronology. Every one of these timestamps is database-authored, so ordering them is a generic
    -- invariant. They complement the biconditionals above rather than replacing them.
    CONSTRAINT connector_dispatch_claims_dispatched_after_claimed
        CHECK (dispatched_at IS NULL OR dispatched_at >= claimed_at),

    CONSTRAINT connector_dispatch_claims_failed_after_claimed
        CHECK (failed_at IS NULL OR failed_at >= claimed_at)
);

-- No secondary index. The primary key serves acquisition, the conflict target and both marks, and
-- there is no stale-claim scanner to serve: staleness is only ever evaluated for one exact key during
-- acquisition. An index for a redrive job that does not exist would be write cost on the hottest
-- table in the design.


-- ─────────────────────────────────────────────────────────────────────────────
-- connector_discovery_snapshots
-- ─────────────────────────────────────────────────────────────────────────────
--
-- APPEND-ONLY. Grants are SELECT and INSERT; no UPDATE, no DELETE.
--
-- NO status COLUMN. The generic discovery read vocabulary declares exactly one member, 'success',
-- because the live failure path is returned to the caller of the execution operation and is NEVER
-- persisted. A column whose check admits one value stores no state; it advertises a state machine
-- that does not exist. odoo_discovery_snapshots is the cautionary precedent: four allowed values, a
-- 'pending' DEFAULT no writer ever intends, and only 'success' ever written. If persisted-failure
-- discovery is ever approved, that slice adds the column and the vocabulary member together.
--
-- NO error COLUMN either, for the same reason, and NO source_system.
--
-- entities HAS NO DEFAULT, DELIBERATELY. A DEFAULT '[]' would turn a missing parameter binding — an
-- omitted column, a wiring bug, a renamed parameter — into a successfully persisted, empty,
-- apparently valid snapshot that the read provider would then serve as the tenant's latest discovery.
-- That is the failure mode most likely to go unnoticed, because nothing errors. With no default the
-- same bug is a NOT NULL violation on the first insert. An intentionally empty discovery stays fully
-- expressible by writing an explicit empty array.
--
-- source_version is UNBOUNDED TEXT on purpose. The generic discovery contract defines no length
-- limit, and persistence must not be silently stricter than the contract it stores. Source response
-- sizes are bounded at the connector/client boundary. If the framework later adopts a reviewed
-- generic limit, persistence adopts the same one in a later additive migration.

CREATE TABLE connector_discovery_snapshots (
    snapshot_id            UUID        NOT NULL DEFAULT gen_random_uuid(),
    organization_id        UUID        NOT NULL,
    connector_id           UUID        NOT NULL,
    discovered_at          TIMESTAMPTZ NOT NULL DEFAULT now(),
    configuration_revision BIGINT      NOT NULL,
    source_version         TEXT        NULL,
    entities               JSONB       NOT NULL,

    CONSTRAINT connector_discovery_snapshots_pkey PRIMARY KEY (snapshot_id),

    -- Direct composite FK: a discovery snapshot is not produced by a sync run, so it has no run to
    -- anchor to and takes the tenant-safe connector reference itself.
    CONSTRAINT connector_discovery_snapshots_connector_fkey
        FOREIGN KEY (organization_id, connector_id)
        REFERENCES connectors (organization_id, id)
        ON DELETE NO ACTION ON UPDATE NO ACTION,

    -- The contract is a LIST of discovered entities. An object, a bare scalar or a JSON null root has
    -- no representation in it, so storing one could only be corruption.
    CONSTRAINT connector_discovery_snapshots_entities_is_array
        CHECK (jsonb_typeof(entities) = 'array'),

    CONSTRAINT connector_discovery_snapshots_config_revision_non_negative
        CHECK (configuration_revision >= 0)
);

-- Matches the latest-snapshot read exactly, including the deterministic tiebreak for equal timestamps.
CREATE INDEX connector_discovery_snapshots_latest_idx
    ON connector_discovery_snapshots (organization_id, connector_id, discovered_at DESC, snapshot_id DESC);


-- ─────────────────────────────────────────────────────────────────────────────
-- Row-Level Security
-- ─────────────────────────────────────────────────────────────────────────────
--
-- All four tables are tenant-owned and use the MODERN form from V016/V019: ENABLE plus FORCE, one
-- PERMISSIVE FOR ALL policy, with USING *and* WITH CHECK.
--
-- Fail-closed by construction: with no tenant context current_setting(..., TRUE) is NULL, NULLIF maps
-- the empty string to NULL, the comparison is NULL, reads return zero rows and writes are refused.
--
-- FORCE matters because the schema owner is also the migration identity; without it a policy would
-- not apply to the owner and a development mistake could read across tenants.
--
-- This deliberately does NOT copy the weaker legacy form used by V023/V024/V025, which omits FORCE,
-- omits WITH CHECK, and casts current_setting without NULLIF so an empty context raises instead of
-- failing closed. Those three tables keep their policies — changing a live policy is a separate
-- approved security change — but no new table inherits the debt.

ALTER TABLE connector_sync_runs ENABLE ROW LEVEL SECURITY;
ALTER TABLE connector_sync_runs FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON connector_sync_runs
    AS PERMISSIVE FOR ALL
    USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
    WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);

ALTER TABLE connector_sync_checkpoints ENABLE ROW LEVEL SECURITY;
ALTER TABLE connector_sync_checkpoints FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON connector_sync_checkpoints
    AS PERMISSIVE FOR ALL
    USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
    WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);

ALTER TABLE connector_dispatch_claims ENABLE ROW LEVEL SECURITY;
ALTER TABLE connector_dispatch_claims FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON connector_dispatch_claims
    AS PERMISSIVE FOR ALL
    USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
    WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);

ALTER TABLE connector_discovery_snapshots ENABLE ROW LEVEL SECURITY;
ALTER TABLE connector_discovery_snapshots FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON connector_discovery_snapshots
    AS PERMISSIVE FOR ALL
    USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
    WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);


-- ─────────────────────────────────────────────────────────────────────────────
-- Documentation
-- ─────────────────────────────────────────────────────────────────────────────

COMMENT ON INDEX connectors_organization_id_id_key IS
    'Redundant composite key whose ONLY purpose is to be a tenant-safe foreign-key target. '
    'PostgreSQL performs FK checks outside the querying role RLS policies, so a single-column '
    'reference to connectors(id) proves existence but not tenant ownership; encoding organization_id '
    'into the referenced key makes a cross-tenant child row impossible. Adds no business uniqueness '
    'because id is already the primary key. NO unique constraint or index on connectors may ever '
    'contain source_system: one organization owning several connectors of the same source system is '
    'valid and intentional.';

COMMENT ON TABLE connector_sync_runs IS
    'Source-neutral sync-run history. One row per sync operation; inserted running, transitioned '
    'exactly once to a terminal status, immutable afterwards. Deliberately carries no mode column - '
    'that is an Odoo concept projected by the read provider, not stored here.';

COMMENT ON COLUMN connector_sync_runs.configuration_revision IS
    'DESCRIPTIVE PROVENANCE ONLY: which configuration epoch produced this run. Never authority - no '
    'code may read it to re-authorize, re-verify or re-certify anything; connectors.'
    'verified_configuration_revision remains the only thing that certifies an epoch. 0 is legitimate '
    '(generic configuration persistence not yet authoritative), which is why the check is >= 0.';

COMMENT ON TABLE connector_sync_checkpoints IS
    'Source-neutral incremental-sync cursor, one row per (connector, stream), advanced only by '
    'compare-and-set on version. Absence of a row means never advanced; there is no uninitialized '
    'placeholder row.';

COMMENT ON COLUMN connector_sync_checkpoints.watermark_at IS
    'The SOURCE ordering timestamp of the last record in a fully terminal prefix - every record at or '
    'before it reached a terminal claim state. Application-supplied from the source payload, never '
    'the database clock: writing now() here would claim the source had progressed to our clock.';

COMMENT ON COLUMN connector_sync_checkpoints.tie_breaker_key IS
    'A stable, unique, immutable per-stream identifier of the last fully terminal record AT '
    'watermark_at, used only to disambiguate equal timestamps. It is NOT a URL, nextLink, vendor '
    'continuation token, serialized page or request cursor, and NO production consumer may dereference '
    'it as a destination - that is a semantic and consumer rule, not something the length bound '
    'enforces. Ordering at equal timestamps is decided by source-specific application code, never by '
    'generic SQL.';

COMMENT ON TABLE connector_dispatch_claims IS
    'The per-record dispatch claim ledger: idempotency, crash/retry ownership through a lease plus an '
    'ownership token, and evidence of dispatch or permanent rejection. NOT the downstream durable '
    'dedup authority. A permanent failure for an exact idempotency_key is TERMINAL and never '
    'reclaimed; a new source version means a new key. This table must never carry a trigger.';

COMMENT ON COLUMN connector_dispatch_claims.claim_token IS
    'Ownership credential, regenerated on every acquisition and reacquisition. Necessary even with row '
    'locking because no lock is held across the dispatch: the claim commits, an HTTP call happens, and '
    'only then is the result written. A worker whose lease expired must not be able to mark a result '
    'another worker now owns.';

COMMENT ON COLUMN connector_dispatch_claims.claimed_at IS
    'Database-authored. The reclaim decision compares it against database now() minus a caller-supplied '
    'stale-after interval; no lease duration is persisted here or read from configuration, because the '
    'correct value derives from the maximum legitimate per-record ownership duration, which the sync '
    'slice determines.';

COMMENT ON COLUMN connector_dispatch_claims.sync_run_id IS
    'The run that CURRENTLY owns this claim, overwritten on every successful reacquisition, so a '
    'terminal row names the run that produced its terminal outcome.';

COMMENT ON TABLE connector_discovery_snapshots IS
    'Append-only persisted discovery results, source-neutral. Success-only by construction: the live '
    'failure path is returned to the caller and never persisted, which is why there is no status and '
    'no error column. entities has no default so a missing binding fails loudly instead of persisting '
    'an empty snapshot that looks like a real one.';

COMMENT ON COLUMN connector_discovery_snapshots.source_version IS
    'Descriptive source/product version. Deliberately unbounded TEXT: the generic discovery contract '
    'defines no limit and persistence must not be silently stricter than the contract. Never a '
    'destination, never credential material.';

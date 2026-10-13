# 04 — Database Schema

Schema documentation for all Orqentra databases.

Source: Section 12 of `/docs/Orqentra_Master_Documentation.md`.

---

## Database Overview

| Database | Category | Role |
|----------|----------|------|
| **PostgreSQL 16** | Relational | Orgs, users, config, entity registry, tenant plans |
| **ClickHouse** | Columnar analytics | Event store — 4-tier tiered storage |
| **Neo4j** (Enterprise) / **PostgreSQL + AGE** (Starter/Growth) | Graph | Entity dependency graphs |
| **Redis 7** | In-memory cache | Cache + real-time pub/sub |
| **Pinecone** | Vector | Semantic similarity search |
| Apache Kafka | Streaming platform *(not a database)* | Durable inter-service message bus |
| S3 + Parquet | Object storage *(ClickHouse archive tier)* | Warm/cold/archive event storage |

---

## PostgreSQL — Key Tables

### organizations

| Column | Type | Notes |
|--------|------|-------|
| `id` | UUID PK | `org_xxx` format |
| `name` | TEXT | Display name |
| `slug` | TEXT UNIQUE | URL-safe identifier |
| `timezone` | TEXT | e.g., `Asia/Dubai` |
| `region` | TEXT | `me-south`, `eu-west`, `us-east` |
| `created_at` | TIMESTAMPTZ | |
| `deleted_at` | TIMESTAMPTZ NULL | Soft delete for GDPR |

### users

| Column | Type | Notes |
|--------|------|-------|
| `id` | UUID PK | |
| `organization_id` | UUID FK → organizations | RLS policy enforced |
| `email` | TEXT UNIQUE | |
| `password_hash` | TEXT | Argon2id — null for SSO-only users |
| `role` | TEXT | `super_admin`, `admin`, `executive`, `manager`, `analyst`, `employee` |
| `department` | TEXT NULL | For department-scoped visibility |
| `mfa_enabled` | BOOLEAN | Mandatory for admin/executive roles |
| `mfa_secret` | TEXT NULL | TOTP secret (encrypted at rest) |
| `created_at` | TIMESTAMPTZ | |
| `deactivated_at` | TIMESTAMPTZ NULL | |

### Identity Transition Note

**Current state (through migration V030):** the `users` table above is as applied. `organization_memberships` exists (V028–V030) and `users.platform_role` exists (V029).

- **Legacy / transitional `users` fields.** `users.organization_id` and `users.role` are legacy. They are still in use today but are transitional and will be superseded by `organization_memberships`.
- **Organization membership & role — target source of truth.** `organization_memberships` (one row per user per organization) is the approved source of truth for organization membership and organization role. `orqentra-iam` owns writes to it.
- **Platform role.** `users.platform_role` is platform-only and currently permits `super_admin`. It is distinct from organization role.
- **Session / refresh-token family model — APPLIED (V032).** A session family (`user_sessions`) plus an append-only refresh-token history table (`session_refresh_tokens`) keyed by a non-secret `selector` with an Argon2id verifier of the secret, with rotation, replay detection, family revocation, idle expiry and absolute expiry. `user_sessions.refresh_token_hash` remains as a nullable legacy column and is no longer used.

### refresh_token_tenant_index (V033) — routing only

| Column | Type | Notes |
|--------|------|-------|
| `selector` | TEXT PK | FK → `session_refresh_tokens(selector)` ON DELETE CASCADE |
| `organization_id` | UUID NOT NULL | FK → `organizations` |
| `created_at` | TIMESTAMPTZ | |

**This table is not authentication authority.** It answers exactly one question — *which RLS context must IAM enter before it may read the real refresh-token row* — and a hit authorizes nothing.

It exists because every tenant table has a FORCED policy of the form `organization_id = current_setting('app.current_organization_id')`, while the refresh flow starts from a bare selector taken out of an HttpOnly cookie that carries no tenant identifier. `SessionFamilyRepository.lockToken()` looks the token up by selector alone, so under RLS it returned zero rows and refresh, rotation, replay detection and logout were impossible for a non-BYPASSRLS role. That was proven against a disposable database before the table was designed.

- **Deliberately no RLS.** It cannot have any: its whole purpose is to be readable before a tenant context exists. That is safe only because of what it holds — a random selector and an organization id, and nothing else. No user id, no session id, no token hash, no secret, no email, no role, no address, no device data.
- **`session_refresh_tokens` remains the authoritative token record** and `user_sessions` the authoritative family record. The full chain still runs after the lookup: RLS-scoped read → Argon2id verification → family validity → account-active re-check → current membership re-check.
- **Atomicity by construction.** An `AFTER INSERT` trigger on `session_refresh_tokens` writes the mapping in the same transaction, so a committed token can never lack one, and a rolled-back token leaves no orphan.
- **Consumed mappings are retained.** Replay detection depends on it: a rotated selector must still resolve so the consumed row can be loaded and recognised as reuse. Retention tracks token-history retention through the cascade.
- **Narrow access.** `orqentra_iam` holds **no** privilege on the table. Reads go through `resolve_refresh_selector_organization()` (SECURITY DEFINER, returns only `organization_id`); writes happen inside the SECURITY DEFINER trigger. Both are owned by `orqentra_bootstrap_resolver` — NOLOGIN, non-superuser, non-BYPASSRLS, whose only privilege anywhere is SELECT/INSERT on this one table.

All future changes remain in the single shared Flyway stream (`migrations/postgresql/`).

---

## PostgreSQL runtime identities

Neither application service connects as the schema owner.

| Service | Role | SUPERUSER | BYPASSRLS | Notes |
|---------|------|-----------|-----------|-------|
| `orqentra-api` | `orqentra_api` | false | false | Resource API. Grants in `infra/docker/postgres/operator/orqentra_api_grants.sql`. H1c's declaration replacement needs no grant change: it updates `connectors` and inserts `audit_log` under the existing grants, and holds NO privilege on `connector_event_type_declaration_generations` (V042's definer triggers maintain it) |
| `orqentra-iam` | `orqentra_iam` | false | false | Identity. Grants in `infra/docker/postgres/operator/orqentra_iam_grants.sql` |
| `orqentra-ingest` | `orqentra_ingest` | false | false | Connector-binding read only. Grants in `infra/docker/postgres/operator/orqentra_ingest_grants.sql`. **Provisioned in real development by the Item 12 S5 cutover (2026-09-29)**; the S2 script is the only grant authority and no migration owns the role |
| `orqentra-validate` (E1 grants → F5 posture; E3/F5 source; E5 tooling) | `orqentra_validate` | false | false | Connector-**contract** read only, generation-bound since H1c-F5: `SELECT (id, organization_id, source_system)` on `connectors` + `SELECT (organization_id, connector_id, fence_generation, event_type_definitions)` on `connector_event_type_declaration_generations` (V042 required; the E1 `connectors.event_type_definitions` grant is REVOKED; never `event_type_fence_generation`, the hash or the timestamps). Grants in `infra/docker/postgres/operator/orqentra_validate_grants.sql` — the only grant authority. Created only by `scripts/validate-db-credential.ps1 -Action provision-role` (E5: `LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT`, then that committed script byte-for-byte; an existing role is refused, never altered). **NOT PROVISIONED in real development**: no role, grant or credential there, and no real-development service connects as it (E3 not deployed); the tooling has been exercised only in disposable infrastructure. No migration owns the role |
| (function owner) | `orqentra_bootstrap_resolver` | false | false | NOLOGIN. Owns the two routing functions only |
| (function owner, H1c-F2a bootstrap + H1c-F2 V042; NOT created in real development) | `orqentra_event_type_fence` | false | false | NOLOGIN NOINHERIT, no password, no membership. Created by `infra/docker/postgres/operator/orqentra_event_type_fence_grants.sql` before V042. V042 (FROZEN, not applied to real development) embeds its posture contract, refuses on absence / drift, transfers the five `public.event_type_fence_*` functions to it, and grants it exactly `USAGE` on `public` + `SELECT, INSERT, UPDATE` on `connector_event_type_declaration_generations` (no connectors privilege, no DELETE, no CREATE). V042 adds `connectors.event_type_fence_generation BIGINT NOT NULL DEFAULT 1` and the RLS-forced, trigger-maintained `connector_event_type_declaration_generations` (per-generation declaration history), written only by SECURITY DEFINER triggers. since H1c-F5 (committed source; NOT applied to real development) `orqentra_validate` holds exactly a 4-column SELECT on it; `orqentra_ingest` needs no change (its table-level `connectors` SELECT already covers the new column). Since H1c-F3 `orqentra-api` reads `connectors.event_type_fence_generation` in its H1b ownership statement only, under its existing table-level `connectors` SELECT — no grant change; the API never reads the history table. See docs/06 → "Runtime Event-Type H1c-F2" |
| `orqentra-resolve` (S13-2: bootstrap + grants IN SOURCE; NOT provisioned anywhere live; no credential) | `orqentra_resolve` | false | false | LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT. The 50-column matrix on the three entity tables only, as column grants (`infra/docker/postgres/operator/orqentra_resolve_bootstrap.sql`, `orqentra_resolve_grants.sql`). UPDATE only on `entity_aliases(subject_evidence_digest)` and `entity_merge_proposals(status, superseded_at, superseded_reason)`. S13-4 mounted the core in source behind `ENTITY_REGISTRY_PERSISTENT_ENABLED` (checked in false); S13-5 added the password / DPAPI / runtime tooling (`scripts/resolve-db-credential.ps1`, `scripts/resolve-runtime.ps1`), disposable-proven only — no live credential exists (S13-9) |
| Flyway / operator | `orqentra_dev` | true | true | Schema owner and migration identity **only** — never an application runtime identity |

**Runtime Event-Type H1 is DONE + VERIFIED (2026-10-03) in source and disposable infrastructure only:** V042 exists in the repository (SHA-256 `5eca2401…5225`) but is NOT APPLIED to real development (head V041), and the `orqentra_event_type_fence` owner and the F5 validate grants are NOT provisioned there; applying them is E6.

**V043 — scheduler enumeration policy (Connector Scheduler Identity SI-1; FROZEN IN SOURCE; APPLIED to real development 2026-10-04 by SI-5B).** `orqentra_scheduler_fleet_select ON public.connectors AS PERMISSIVE FOR SELECT TO orqentra_scheduler USING (true)`, SHA-256 `bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d`. `connectors` now carries TWO policies: V016 `tenant_isolation` (unchanged; PUBLIC, FOR ALL, `organization_id = app.current_organization_id`) and this role-scoped one — permissive policies OR per role, so only `orqentra_scheduler` gains fleet rows; ENABLE + FORCE RLS unchanged. The role (operator bootstrap, prerequisite-first) holds column SELECT on exactly `id, organization_id, source_system, enabled` (operator grant script) — no other column, no table-level grant, no write, no other table. Real development: head V042; role and policy absent until SI-5.

**E6-P1 (2026-10-03, read only):** real development re-verified at V041 — zero failed Flyway rows, no V042 artifact (no `event_type_fence_generation` column, no history table, no `event_type_fence_*` function), no `orqentra_event_type_fence` or `orqentra_validate` role; migration identity `orqentra_dev` (SUPERUSER + BYPASSRLS), the F2-supported owner of V042's ownership transfer. E6-P2 applies V042 exactly once with Flyway 10.22.0 `-target=042`, after a `pg_dump -Fc` backup proven by a disposable restore and after the F2a owner bootstrap; V042 is forward-only (a correction is V043).

**E6-P2A (2026-10-03, DONE): real development is at V042.** Applied once (Flyway 10.22.0 `-target=042`, checksum `-525464683`, installed by `orqentra_dev`, pre/post `validate` clean, no V043) after a restore-proven `pg_dump -Fc` backup (SHA-256 `7ff3f198…3f26e`) and the F2a owner bootstrap. Live catalog = the F2 contract: `connectors.event_type_fence_generation` bigint NOT NULL DEFAULT 1 CHECK `>= 1`; `connector_event_type_declaration_generations` with PK `(organization_id, connector_id, fence_generation)`, composite FK to `connectors (organization_id, id)`, the current-row partial unique index, RLS enabled + forced with `tenant_isolation`; five `event_type_fence_*` functions owned by `orqentra_event_type_fence` (`search_path = pg_catalog`, no PUBLIC EXECUTE). Epoch backfill: the one connector at generation 1 with one current history row whose hash equals its declaration's. Application data unchanged. Roles now present: `orqentra_event_type_fence` (NOLOGIN owner) and `orqentra_validate` (F5 column grants; inert — no service uses it yet). *(E6-P2B, 2026-10-03: no schema, role or grant change; F4 ingest now reads `event_type_fence_generation` through `orqentra_ingest`'s existing table SELECT in its binding statement, and the F3 API reads it in the H1b ownership statement; the history table still has no runtime reader until F5.)* *(E6-P2C / R1, 2026-10-03 — E6 DONE + VERIFIED: `orqentra_validate` is now the history's one runtime reader (column SELECT, RLS forced, generation-bound PK lookup observed live); no schema, grant or role change; the declaration and its one epoch-generation history row are unchanged; the controlled syncs wrote only normal sync state — runs, model state, synced records, connector sync timestamps.)*

**SI-5B (2026-10-04, DONE): real development is at V043.** Applied once by `orqentra_dev` at 09:07:47Z (Flyway 10.22.0, checksum `-2097496559`, pre- and post-`validate` 44 migrations, 0 failed rows) after a restore-proven `pg_dump -Fc` (`orqentra-pre-v043-20261004-090600.dump`). The committed bootstrap created `orqentra_scheduler` (LOGIN, NOINHERIT, every other attribute false, no membership, owns nothing) first; the committed grant script then granted exactly SELECT on `connectors(id, organization_id, source_system, enabled)`. `connectors` now carries exactly `tenant_isolation` and `orqentra_scheduler_fleet_select` (SELECT, TO `orqentra_scheduler`, `USING (true)`), RLS enabled + forced. No application data changed. The next migration number is V044.

**Fleet coverage preflight (Runtime Event-Type H1d) read shape.** The operator tool (fleet identity: SUPERUSER or BYPASSRLS, never a runtime role; no role or grant is created) reads, in ONE `REPEATABLE READ READ ONLY` transaction, `connectors (id, organization_id, source_system, enabled, event_type_definitions, configuration)` — never `credential_ref`, `ues_mapping`, health, sync state or the fence — and, per Odoo connector, the latest `odoo_discovery_snapshots` row's `snapshot_id, status, discovered_at` plus ONLY the `model`, `accessible` and `sync_enabled_recommended` keys of its `sync_plan` models (field lists, warnings and modules are never loaded). It writes nothing and does not read the declaration history.

`orqentra_iam`'s exact surface: `organizations` SELECT · `users` SELECT,INSERT · `organization_memberships` SELECT,INSERT · `user_sessions` SELECT,INSERT,UPDATE · `session_refresh_tokens` SELECT,INSERT,UPDATE · `audit_log` INSERT only. No DELETE anywhere, no access to `invitations` or any resource table, no CREATE on `public`, no role memberships, owns nothing.

`orqentra_ingest`'s exact surface is one line: **`connectors` SELECT** (since H1c-F4 its binding statement also reads `event_type_fence_generation::text` under that same table grant — no grant change, and still nothing on `connector_event_type_declaration_generations`). Nothing else — no second table, no write verb on that one, no sequence, no function, no `CREATE` on `public`, no role memberships, owns nothing. It is deliberately narrower than `orqentra_api` because the S3 connector binding only ever asks a question: given an authenticated organization, does this connector id exist, is it enabled, and is its `source_system` the claimed one. The tenant boundary is **not** an application `WHERE organization_id = …` predicate; it is the `connectors` RLS policy reading `app.current_organization_id`, which is why the role can hold table-level `SELECT` without being able to read another tenant's row. S2 changes no schema.

**Real development (since the Item 12 S5 cutover, 2026-09-29).** `orqentra_ingest` exists there, created by `scripts/ingest-db-credential.ps1 -Action provision-role` with the posture LOGIN, NOSUPERUSER, NOBYPASSRLS, NOINHERIT, NOCREATEDB, NOCREATEROLE, NOREPLICATION, no memberships, owns nothing, and granted exactly the surface above (`CONNECT` on the database, `USAGE` on `public`, table-level `SELECT` on `connectors`, which has RLS enabled and forced under `tenant_isolation`) by the committed S2 script, unchanged since `b1d402c` and still the **only** grant authority. PostgreSQL's built-in `PUBLIC` defaults apply to it as to every role — e.g. `TEMP` on the database (PUBLIC `Tc`), `USAGE` on `public` via PUBLIC, `EXECUTE` on functions granted to PUBLIC by default — and are not Item 12 grants. No Flyway migration creates the role or owns its grants: V040 remains the head and V041 does not exist.

**The S3b binding read (Item 12, S3b — built in S3b; mounted by S5a, active in real development since 2026-09-29).** `PgConnectorBindingLookup` (`services/orqentra-ingest/src/auth/`) runs, on ONE checked-out connection: `BEGIN READ ONLY` → `SELECT set_config('app.current_organization_id', $1, true)` with the **token's** organization → `SELECT enabled, source_system FROM connectors WHERE id = $1 AND organization_id = $2` → `COMMIT`, and `ROLLBACK` on any failure after `BEGIN`. The context is transaction-local, so COMMIT or ROLLBACK removes it before the connection returns to the pool. The `organization_id` predicate carries the SAME authenticated value and is defence in depth only — RLS remains the tenant boundary, as stated above. It reads exactly the three facts the S2 grant was sized for (`id`, `enabled`, `source_system`); **the S2 surface was sufficient and was not changed**. Proved as a direct login of the literal `orqentra_ingest` role in a throwaway cluster (`scripts/test-ingest-binding-rls-harness.ps1`); at the time of S3b the role was still **not** created in real development *(superseded: created by the S5 cutover, see above)*. No schema change and no migration: V040 remains the head.

**The runtime login and its startup posture check (Item 12, S5a — pushed; active in real development since the S5 cutover, 2026-09-29).** `orqentra-ingest` now REQUIRES `POSTGRES_HOST`, `POSTGRES_PORT`, `POSTGRES_DB`, `POSTGRES_USER` (exactly `orqentra_ingest` — never the schema owner or another runtime role) and `POSTGRES_PASSWORD`, and before the application is created it runs ONE read-only catalog query over that login and refuses to start unless PostgreSQL itself reports `session_user = current_user = orqentra_ingest`, LOGIN, NOSUPERUSER, NOBYPASSRLS, NOINHERIT, NOCREATEDB, NOCREATEROLE, NOREPLICATION, zero memberships, no owned relation/schema/function, `SELECT` on `connectors` and no write verb on it. It grants nothing and never re-applies S2; a privileged login that `SET ROLE`s is refused on `session_user`. The pool is bounded (10 connections, 3 s connection wait, 3 s `statement_timeout`). The S2 grant surface is unchanged and sufficient. *(Superseded: this read "real development still has no `orqentra_ingest` role; creating it is S5b". The S5 cutover on 2026-09-29 created it with the S5b tooling, and the ingest container now starts against it with this check passing.)*

**Both services fail closed without restricted database configuration.** Neither ships a working credential: the API refuses to start without `ConnectionStrings:Postgres` and refuses any string naming `orqentra_dev`; IAM's config schema requires `POSTGRES_PASSWORD` and its launcher fixes the role to `orqentra_iam`. Local passwords live in **separate** DPAPI CurrentUser artifacts outside the repository — `~/.orqentra-pg-iam.xml` (see `scripts/iam-db-credential.ps1`) and the API's own out-of-band `ORQENTRA_PG_APP_PASSWORD`. They are deliberately not shared: compromising one service's local credential must not hand over the other's database identity.

**IAM tenant context.** Because IAM is now subject to RLS, login, registration, refresh and logout each run inside one transaction that sets `app.current_organization_id` transaction-locally, so the value cannot leak across pooled connections. Setting it from the client-supplied organization is not the same as trusting it: RLS context only ever narrows what is visible, and authority still comes from the password plus an active `organization_memberships` row found *inside* that organization.

### tenant_plans

| Column | Type | Notes |
|--------|------|-------|
| `id` | UUID PK | |
| `plan_code` | TEXT UNIQUE | Stable lookup key: `starter`, `growth`, `enterprise` |
| `name` | TEXT UNIQUE | Display name: `Starter`, `Growth`, `Enterprise` |
| `max_events_per_day` | BIGINT | |
| `graph_engine` | TEXT | `age`, `neo4j` |
| `embedding_policy` | TEXT | `selective`, `full` |
| `kafka_mode` | TEXT | `shared`, `dedicated` |
| `redis_quota_mb` | INTEGER | |
| `hot_retention_days` | INTEGER | |

### connectors

| Column | Type | Notes |
|--------|------|-------|
| `id` | UUID PK | |
| `organization_id` | UUID FK | |
| `connector_type` | TEXT | `erp`, `collaboration`, `it_infrastructure`, `industrial` |
| `source_system` | TEXT | `odoo`, `wazuh`, etc. |
| `credential_ref` | TEXT | Vault path ONLY — never credentials |
| `transport_mode` | TEXT | `polling`, `webhook`, `grpc_stream` |
| `event_type_definitions` | JSONB | Declared event types and defaults |
| `ues_mapping` | JSONB | Source field → UES mapping |
| `enabled` | BOOLEAN | |
| `health_status` | TEXT | `healthy`, `degraded`, `failed`, `disabled`. Written ONLY by `IConnectorHealthWriter` (execution: healthy/degraded/failed) and by the control plane's enable/disable (`disabled`) |
| `last_successful_sync_at` | TIMESTAMPTZ NULL | Last CLEAN sync cycle. Independent of event volume |
| `last_error` | TEXT NULL | The CURRENT unresolved problem, cleared on a successful source-reachability observation |
| `last_error_occurred_at` | TIMESTAMPTZ NULL | Companion timestamp for `last_error` |
| `consecutive_failures` | INTEGER | Consecutive SOURCE-REACHABILITY failures. Incremented ATOMICALLY in SQL, never by a C# read-modify-write. `degraded` at 3, `failed` at 10 |
| `events_ingested_today` | INTEGER | **VESTIGIAL.** Nothing increments it and nothing reads it; the API counts stored events from ClickHouse at read time |
| `updated_at` | TIMESTAMPTZ | Moved by the `set_updated_at` trigger on every UPDATE, health writes included. **DESCRIPTIVE, never a concurrency token** — configuration concurrency is `configuration_revision` |

**Health writes are column-scoped.** Each of the four health statements writes only from
{`health_status`, `last_error`, `last_error_occurred_at`, `consecutive_failures`,
`last_successful_sync_at`}, with a `(id, organization_id)` predicate plus `health_status <> 'disabled'`
and deliberately NO revision or `source_system` clause — health is not verification. A whole-row
`UPDATE` for health would revert whatever changed since the record was read, which is exactly how it
used to erase runtime hints and concurrent Manage edits. Health persistence requires no privilege
beyond the existing table-level `UPDATE` on `connectors`.

*(V017's inline comment says `last_error` and `last_error_occurred_at` are "updated by
orqentra-ingest at runtime". That claim is superseded by the field-level ownership above. Applied
migrations are never edited, so it is corrected here rather than in the migration.)*

**Uniqueness on `connectors` (V038).** `id` remains the primary key and is globally unique. V038 adds a
second, **redundant** unique index, `connectors_organization_id_id_key` on `(organization_id, id)`, whose
**only** purpose is to be a tenant-safe composite foreign-key target for tenant-owned child tables. It
adds no business uniqueness: `(organization_id, id)` is unique by implication because `id` already is.
It is a standalone unique *index* rather than an `ADD CONSTRAINT UNIQUE`: PostgreSQL permits a foreign
key to reference the columns of a non-partial unique index exactly as it permits one to reference a
unique constraint, so the index preserves the tenant-safe composite FKs with no uniqueness involving
`source_system`. Its exact shape — unique, non-partial, no expression, key columns `(organization_id, id)`
in that order, nothing included — is pinned against the catalog by test.

V038 is a normal Flyway **versioned** migration: it applies once from V037, creates this index and its
tables unconditionally (no `IF NOT EXISTS`, no `DROP`), and fails loudly if an object it owns already
exists; Flyway's schema history and checksum prevent later re-execution.

> **Binding multi-instance invariant.** No unique constraint and no unique index on `connectors` may
> contain `source_system` — in particular never `UNIQUE (organization_id, source_system)`. One
> organization owning several connectors of the same source system is architecturally valid.
> `idx_connectors_source_system` stays non-unique. Pinned against the real database by
> `ConnectorLookupRlsTests` and `ConnectorPersistenceCatalogRlsTests`, and behaviourally by a test that
> persists two same-source connectors in one organization.

### Generic connector execution persistence (V038)

Four **source-neutral** tables, the first persistence a second connector can use. Every earlier
execution store is Odoo-shaped (`odoo_sync_runs.mode IN ('mock','real')`, `odoo_model_sync_state`'s
`write_date` cursor, `odoo_discovery_snapshots`' Odoo detail columns) and is **untouched**: no rename,
no data copy, no dual write, no RLS or grant change. Convergence is a later, separately approved
decision.

**All four tables share:** `organization_id` + `connector_id`; RLS **ENABLED and FORCED** with one
`tenant_isolation` policy, `PERMISSIVE FOR ALL`, `USING` **and** `WITH CHECK` =
`organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID` (the
fail-closed V016 form — *not* the weaker V023–V025 form); no `source_system` column; no trigger; every
foreign key `ON DELETE NO ACTION ON UPDATE NO ACTION`, never `CASCADE`.

**Tenant-safe references.** PostgreSQL performs foreign-key checks outside the querying role's RLS
policies, so a `(connector_id) → connectors(id)` reference would accept another tenant's connector.
Every reference here carries the tenant: runs and discovery snapshots reference
`connectors (organization_id, id)`; checkpoints and dispatch claims reference
`connector_sync_runs (organization_id, connector_id, sync_run_id)`, and therefore reach the connector
**transitively** through the run's own composite reference.

#### connector_sync_runs

| Column | Type | Notes |
|--------|------|-------|
| `sync_run_id` | UUID PK | `DEFAULT gen_random_uuid()` |
| `organization_id`, `connector_id` | UUID NOT NULL | FK → `connectors (organization_id, id)` |
| `trigger` | TEXT NOT NULL | `manual`, `scheduled` |
| `status` | TEXT NOT NULL | `running` (default), `success`, `partial_success`, `failed`, `skipped` |
| `started_at` | TIMESTAMPTZ NOT NULL | `DEFAULT now()` — database time |
| `finished_at` | TIMESTAMPTZ NULL | database `now()` at completion; NULL **iff** `running`; `>= started_at` |
| `records_fetched`, `events_dispatched`, `duplicates_skipped`, `failed_records` | INTEGER NOT NULL | default 0, all `>= 0` |
| `error_message` | TEXT NULL | ≤ 1000 chars; sanitized connector-authored text only |
| `configuration_revision` | BIGINT NOT NULL | `>= 0` (0 is a legitimate epoch); **descriptive provenance, never authority** |

`UNIQUE (organization_id, connector_id, sync_run_id)` is the composite FK target for children. Index
`(organization_id, connector_id, started_at DESC, sync_run_id DESC)` serves keyset history paging.
**No `mode` column** — the read provider projects the legacy wire value. A run is inserted `running`
and transitions to a terminal status exactly once; terminal rows are immutable.

#### connector_sync_checkpoints

| Column | Type | Notes |
|--------|------|-------|
| `organization_id`, `connector_id`, `stream_key` | PK | `stream_key` non-empty, ≤ 200 chars, never interpreted by the framework |
| `watermark_at` | TIMESTAMPTZ NOT NULL | **source** ordering time of the last fully terminal prefix — application-supplied, never `now()` |
| `tie_breaker_key` | TEXT NULL | ≤ 200 chars; stable per-stream key of the last terminal record at `watermark_at`; NULL for timestamp-only sources |
| `version` | BIGINT NOT NULL | CAS token, `> 0`; rows start at 1 |
| `last_sync_run_id` | UUID NOT NULL | FK → `connector_sync_runs (organization_id, connector_id, sync_run_id)` |
| `updated_at` | TIMESTAMPTZ NOT NULL | database time |

**No placeholder row**: absence of a row is the only representation of "never advanced". Advancing is
one atomic compare-and-set: expected version 0 inserts version 1; expected version N advances to N+1
only while the stored version is still N **and** `watermark_at` does not move backwards. Ordering at
**equal** timestamps depends on `tie_breaker_key`, whose semantics are source-specific, so it is the
caller's decision and never generic SQL. `tie_breaker_key` is **not** a URL, `nextLink`, continuation
token or request cursor, and no consumer may dereference it — a semantic and consumer rule, not
something its length bound enforces.

#### connector_dispatch_claims

| Column | Type | Notes |
|--------|------|-------|
| `organization_id`, `connector_id`, `idempotency_key` | PK | key is SHA-256 lowercase hex `^[0-9a-f]{64}$`; scoped per connector instance, never global |
| `sync_run_id` | UUID NOT NULL | the run **currently** owning the claim; FK → `connector_sync_runs (organization_id, connector_id, sync_run_id)` |
| `status` | TEXT NOT NULL | `claimed`, `dispatched`, `failed` |
| `failure_class` | TEXT NULL | `transient`, `permanent`; non-NULL **iff** `failed` |
| `claim_token` | UUID NOT NULL | ownership credential, regenerated on every acquisition |
| `claimed_at` | TIMESTAMPTZ NOT NULL | `DEFAULT now()` — database time |
| `dispatched_at` | TIMESTAMPTZ NULL | non-NULL **iff** `dispatched`; `>= claimed_at` |
| `failed_at` | TIMESTAMPTZ NULL | non-NULL **iff** `failed`; `>= claimed_at` |

The per-record **dispatch claim ledger** — source-executor idempotency, crash/retry ownership, and
evidence of dispatch or permanent rejection. It is **not** the downstream durable dedup authority.
The organization-scoped key matters for security: under RLS an `ON CONFLICT` collision with an
invisible row surfaces as a hard error, so a global key would be a cross-tenant existence oracle
(the pre-existing `odoo_synced_records` debt).

| Found | Acquisition outcome | Terminal? |
|-------|---------------------|-----------|
| absent | `Acquired` | no — the caller now owns dispatch |
| `dispatched` | `AlreadyDispatched` | **yes** |
| `failed` / `permanent` | `PermanentlyFailed` | **yes — never reclaimed for this key** |
| `failed` / `transient` | reclaimed → `Acquired` (or `InFlight` to a losing racer) | no |
| `claimed`, lease expired | reclaimed → `Acquired` (or `InFlight` to a losing racer) | no |
| `claimed`, lease fresh, another owner | `InFlight` | **no — a stream must stop before it** |

A **new source version means a new idempotency key**, which is the only path back from a permanent
failure. The lease compares `claimed_at` against database `now()` minus a **caller-supplied** interval;
no lease duration is persisted or configured. Marks require the current `claim_token` and
`status = 'claimed'`; zero affected rows means ownership was lost. **No `attempt_count`, no retention
and no `DELETE`** — pruning a key the source could re-present would convert duplicate suppression into
a duplicate.

#### connector_discovery_snapshots

| Column | Type | Notes |
|--------|------|-------|
| `snapshot_id` | UUID PK | `DEFAULT gen_random_uuid()` |
| `organization_id`, `connector_id` | UUID NOT NULL | FK → `connectors (organization_id, id)` |
| `discovered_at` | TIMESTAMPTZ NOT NULL | `DEFAULT now()` — database time |
| `configuration_revision` | BIGINT NOT NULL | `>= 0`; descriptive provenance only |
| `source_version` | TEXT NULL | **unbounded** — the generic contract defines no limit and persistence must not be stricter |
| `entities` | JSONB NOT NULL | **no default**; `jsonb_typeof(entities) = 'array'` |

**Append-only**, success-only by construction (a failed discovery is never persisted), so there is **no
`status` and no `error` column**; the read provider projects the constants. `entities` has no default
so a missing binding fails loudly instead of persisting an empty snapshot that looks real. Index
`(organization_id, connector_id, discovered_at DESC, snapshot_id DESC)` serves the latest-snapshot read.

**Runtime grants** (`infra/docker/postgres/operator/orqentra_api_grants.sql`, never Flyway):
`connector_sync_runs`, `connector_sync_checkpoints`, `connector_dispatch_claims` — `SELECT, INSERT,
UPDATE`; `connector_discovery_snapshots` — `SELECT, INSERT`. **No `DELETE`, `TRUNCATE` or
`REFERENCES` on any of the four**, and no sequence grant (every identifier is a UUID).

### Odoo state ownership fencing (V039)

> **Status: Item 11 — O1 DONE AND PUSHED.** O1a (these ownership columns) shipped as `a98c980` and O1b (paged
> extraction, the source-derived cursor and H1 full current-state reconciliation) as `d09c962`; O1b uses this
> schema unchanged — no new migration. V039 remains **APPLIED and FROZEN** on the development database (Flyway
> checksum `-1710959514`, file SHA-256
> `517ee6b78d9e1cacdd49f9a6e94a3245b2ad41607e8bd7a0013ad10027eb619a`).
>
> **Item 11's functional work is complete.** O5 added **V040** (Odoo RLS policy normalisation), which is
> **APPLIED and FROZEN** — V040 was real development's migration head from 2026-09-24 until 2026-09-30.
> V039 is frozen applied history beneath V040.
>
> **Current real-development migration head: V041** — `V041__event_type_declaration_seed_repair.sql`,
> **data-only** (no table, column, default, constraint, index, grant or RLS-policy change), committed in
> `0523356`, SHA-256 `b28eac281beea31689aa7a8caa21b36f68e50d643cbf1296398ab91608883f38`, **applied
> 2026-09-30** through the repository Flyway path, Flyway checksum `2139402412` (installed rank 19). V040
> remains frozen applied history beneath it. V041 owns only the untouched V018 seed state; in real
> development the seed-identity connector had already been repaired by
> `tools/OrqentraEventTypeDeclarationRepair` (24 types, `VALID`), so V041 took its already-repaired **no-op**
> path — the row and every schema / grant / role / RLS fingerprint were identical before and after. Any
> future correction is V042 or higher. *(Earlier wording here said V041 was "NOT applied to real development";
> that was true between `0523356` and the 2026-09-30 application.)* See `docs/06_CONNECTOR_FRAMEWORK.md`,
> "Item 11 — FINAL CLOSEOUT", for the full slice inventory.
>
> *(This block previously read "committed locally and not pushed … Neither O1 nor Item 11 is complete." That
> was accurate at the O1a checkpoint on 2026-09-14 and became stale when O1 was pushed on 2026-09-15; it is
> corrected here rather than preserved, because it is a CURRENT-state status line, not a historical record.)*

V039 adds two ownership tokens to the Odoo-shaped durable state (V019/V022/V025) and nothing else: no
index, no policy, no data change, no grant, no rename. The shapes are the ones V038 already uses for
generic persistence (`connector_sync_checkpoints.version`, `connector_dispatch_claims.claim_token`).
Timestamps are not tokens: `updated_at` and `claimed_at` hold transaction-start `NOW()`, are not unique,
and can repeat after a database clock step.

| Table | Column | Type | Notes |
|-------|--------|------|-------|
| `odoo_model_sync_state` | `version` | BIGINT NOT NULL DEFAULT 0 | `CHECK (version >= 0)`; ownership generation; pre-existing rows are 0 |
| `odoo_synced_records` | `claim_token` | UUID NULL | per-record dispatch ownership token; pre-existing rows are NULL |

**`odoo_model_sync_state` — version-fenced, never deleted.**
- A first write is `INSERT … version 1 … ON CONFLICT DO NOTHING RETURNING version`, with **no** fallback
  update: an existing row was written by someone the caller did not see (a concurrent writer or a reset
  tombstone).
- Every later write is a compare-and-set on the version the caller read: `SET … version = version + 1
  … WHERE <primary key> AND version = @expected_version RETURNING version`. Zero rows means ownership was
  lost; the loss is logged and not retried. The run's completion write carries `last_seen_write_date`
  through unchanged; only the scan's own watermark advance moves it (see "Cursor meaning" below).
- **Reset writes a tombstone instead of deleting.** Status `reset`, `last_successful_sync_at`,
  `last_seen_write_date` and `last_run_id` NULL, version advanced (inserted at 1 when no row existed),
  **in the same transaction** as the delete of that model's `odoo_synced_records` claims. The NULL
  watermark makes the next sync a full current-state reconciliation.
- The runtime role has **no `DELETE`** on this table. A monotonic version only fences if a row is never
  deleted and re-inserted — otherwise a worker holding version 1 of a deleted row could commit against a
  brand-new version 1 (ABA).

**`odoo_synced_records` — token-fenced claims.**
- Acquisition is one statement: `INSERT … status 'claimed', claimed_at NOW(), claim_token @fresh …
  ON CONFLICT (idempotency_key) DO UPDATE … WHERE reclaimable RETURNING claim_token`. A row is reclaimable
  when it is `failed`, or `claimed` with `claimed_at < NOW() - lease` on the **database** clock. A
  dispatched row is never reclaimable. No row returned is classified by a follow-up read as
  `AlreadyDispatched` (terminal) or `InFlight`.
- The lease is **15 minutes** (application constant `OdooClaimLease.Duration`, not persisted).
- `MarkDispatched` / `MarkDispatchFailed` require `status = 'claimed' AND claim_token = @claim_token`,
  scoped by organization and connector, and clear the token. Zero rows means ownership was lost.
- Legacy claimed rows with a NULL token match no mark, are `InFlight` inside the lease and are reclaimed
  with a fresh token once it expires. **No CHECK** couples `status = 'claimed'` to a non-NULL token.
- The runtime role **keeps `DELETE`** here: reset deletes a model's claims.

**Runtime grants** (`infra/docker/postgres/operator/orqentra_api_grants.sql`, never Flyway):
`odoo_model_sync_state` — `SELECT, INSERT, UPDATE` (DELETE removed in O1a);
`odoo_synced_records` — `SELECT, INSERT, UPDATE, DELETE` (unchanged);
`odoo_sync_run_models` — `SELECT, INSERT, UPDATE` (SELECT added in O1a; no DELETE).

> **Pre-existing grant defect — corrected in O1a.** `odoo_sync_run_models`'s only writer, `SaveModelRunsAsync`,
> uses `INSERT … ON CONFLICT (sync_run_id, model_name) DO UPDATE`, which needs `SELECT` on the conflict target.
> From 2026-08-17 the runtime role held only `INSERT, UPDATE`, so every per-model write was refused and the
> model-state write after it was never reached. O1a added `SELECT` in the operator grants script; the statement
> and the table's RLS policy are unchanged. Per-model history missing for the affected runs is not
> reconstructed. Details: `docs/06_CONNECTOR_FRAMEWORK.md`, "Item 11, O1a".

**Cursor meaning (Item 11, O1b).** For an incremental model, `last_seen_write_date` is THE Sync source
watermark: Odoo's raw UTC `write_date` string, exactly `yyyy-MM-dd HH:mm:ss`, of the newest source second whose
rows were all read and all reached a terminal claim. It is advanced during the scan with the version
compare-and-set above and never moves backwards. A NULL, absent or malformed value means full current-state
reconciliation (no `write_date` lower bound); otherwise the next window starts 30 minutes below it, inclusive.
`last_successful_sync_at` is **informational only** and is never read as a cursor. A mid-run watermark advance
records status `partial_success`; the run's completion write records the final model status. Full-snapshot
models (such as `product.pricelist`) never write a watermark. Backfill never writes this row.

**Owned generation only (Item 11, O1b).** A worker mutates this row only with the generation it owns: the
version-1 insert for the absence it read, or the version its latest successful compare-and-set returned. Once a
compare-and-set is lost (to another worker or a reset tombstone), or a write's outcome is unknown, ownership is gone
for the rest of the run and is never reacquired. The run's completion write uses the owned version with **no fresh
read**, and is **skipped entirely** when ownership was lost — the loser still writes its `odoo_sync_run_models`
history row. The completion writer never reads this row, and a per-model result without an owned generation writes
history only — there is no read-latest-then-advance path. A completion compare-and-set that loses is logged as
contention and not retried. Every actual mutation still increments the version.

Not implemented: stale `running` run cleanup after a hard crash.

### entity_canonical

> **Step 13 (2026-10-05):** the two summary tables below are the original V008 / V009 intent. The exact current
> columns, the identity correction and the future V044 responsibilities are in **"Step 13 — Entity registry schema
> audit and V044 decision"** at the end of this file, which is authoritative where the two differ.

| Column | Type | Notes |
|--------|------|-------|
| `id` | TEXT PK | `ent_xxx` format |
| `organization_id` | UUID FK | |
| `name` | TEXT | Human-readable canonical name |
| `type` | TEXT | `equipment`, `team`, `location`, `system`, `person` |
| `department` | TEXT NULL | |
| `criticality` | TEXT | `critical`, `high`, `medium`, `low` |
| `created_at` | TIMESTAMPTZ | |

### entity_aliases

| Column | Type | Notes |
|--------|------|-------|
| `id` | UUID PK | |
| `canonical_id` | TEXT FK → entity_canonical | |
| `organization_id` | UUID | RLS |
| `source_system` | TEXT | |
| `source_id` | TEXT | Raw identifier from source system |
| `confidence_score` | FLOAT | 0.0–1.0 — how confident the match is |

### alert_rules

| Column | Type | Notes |
|--------|------|-------|
| `id` | UUID PK | |
| `organization_id` | UUID FK | |
| `name` | TEXT | |
| `conditions` | JSONB | Severity, category, entity filters |
| `delivery_channels` | JSONB | Channel config with recipients |
| `escalation_chain` | JSONB | Re-alert config after acknowledgment delay |
| `created_by` | UUID FK → users | |
| `enabled` | BOOLEAN | |

### audit_log

| Column | Type | Notes |
|--------|------|-------|
| `id` | UUID PK | |
| `organization_id` | UUID | |
| `actor_user_id` | UUID NULL | Null for system actions |
| `action` | TEXT | e.g., `connector.created`, `user.invited`, `event.resolved` |
| `resource_type` | TEXT | |
| `resource_id` | TEXT | |
| `changes` | JSONB NULL | Before/after for mutations. `connector.event_type_definitions.updated` (Runtime Event-Type H1c) records only `old_fence_generation`, `new_fence_generation`, `old_declaration_sha256`, `new_declaration_sha256` (SHA-256 of the canonical `event_type_definitions::text`), `old_event_type_count`, `new_event_type_count`, `added_count`, `removed_count`, the ordinal-sorted `added_event_types` / `removed_event_types` catalog identifiers and `request_id` — never the declaration JSON, `default_*` metadata, configuration, URLs or credentials. Written by `orqentra_api` under its existing INSERT-only grant, in the same transaction as the declaration change |
| `ip_address` | TEXT NULL | |
| `created_at` | TIMESTAMPTZ | Immutable — no update or delete |

---

## ClickHouse — Events Table

```sql
CREATE TABLE orqentra_events
(
    event_id                    UUID,
    correlation_id              UUID NULL,
    source_idempotency_key      String,
    organization_id             String,
    event_time                  DateTime64(3, 'UTC'),
    processing_time             DateTime64(3, 'UTC'),
    arrival_lag_sec             Float32,
    is_late_arrival             Bool,
    source_system               String,
    source_raw                  String,
    source_category             Enum8('business_system'=1, 'industrial_system'=2, 'it_infrastructure'=3),
    connector_id                UUID,
    department                  String,
    location                    String,
    category                    Enum8('operational'=1, 'infrastructure'=2, 'communication'=3, 'workforce'=4, 'financial'=5, 'customer'=6, 'security'=7, 'system'=8),
    subcategory                 String,
    preliminary_severity        Enum8('critical'=1, 'high'=2, 'warning'=3, 'info'=4),
    final_severity              Enum8('critical'=1, 'high'=2, 'warning'=3, 'info'=4, 'resolved'=5) NULL,
    severity_score              Float32 NULL,
    entities                    String,   -- JSON array
    entity_resolution_status    Enum8('resolved'=1, 'unresolved'=2, 'new'=3),
    payload                     String,   -- JSON
    business_impact             String,   -- JSON
    related_event_ids           Array(UUID),
    parent_event_id             UUID NULL,
    causal_chain_id             UUID NULL,
    ai_tags                     Array(String),
    anomaly_score               Float32 NULL,
    embedding_stored            Bool DEFAULT false,
    embedding_decided_at        DateTime64(3) NULL,
    embedding_score_at_decision Float32 NULL,
    forecast_model_ids          Array(String),
    resolution_status           Enum8('open'=1, 'acknowledged'=2, 'in_progress'=3, 'resolved'=4, 'closed'=5) DEFAULT 1,
    assigned_to                 String NULL,
    resolved_at                 DateTime64(3) NULL,
    resolution_notes            String NULL,
    time_to_detect_sec          Float32 NULL,
    time_to_resolve_sec         Float32 NULL
)
ENGINE = ReplacingMergeTree(processing_time)
PARTITION BY (organization_id, toYYYYMM(event_time))
ORDER BY (organization_id, event_time, event_id)
TTL event_time + INTERVAL 30 DAY TO VOLUME 'warm_s3';
```

---

## ClickHouse — 4-Tier Storage Policy

| Tier | Storage | Retention | Speed | Use Case |
|------|---------|-----------|-------|---------|
| Hot | NVMe SSD (local) | 0–30 days | Sub-second | Live dashboard, active RCA |
| Warm | S3 Standard | 30–180 days | 1–5 seconds | Forecast patterns, historical RCA |
| Cold | S3 Standard-IA (Athena) | 180 days–2 years | 5–30 seconds | Compliance, long-range trends |
| Archive | S3 Glacier Instant | 2+ years | Minutes | Legal holds, regulatory compliance |

---

## Redis — Key Namespace Map

```
orqentra:routing:{org_id}                    → DB routing config (TTL 300s)
orqentra:health:{org_id}                     → Org health snapshot (TTL 30s)
orqentra:events:live:{org_id}                → Live event feed sorted set (TTL 15min)
orqentra:forecasts:active:{org_id}           → Active forecasts (TTL 300s)
orqentra:session:{session_id}                → User session hash (TTL 900s sliding)
orqentra:ws:clients:{org_id}                 → Active WebSocket connection IDs
orqentra:ratelimit:{org_id}:{ep}:{win}       → API rate limit counter
orqentra:entity:{org_id}:{entity_id}         → Cached entity metadata (TTL 600s)
orqentra:entity:src:{org_id}:{connector_id}:{sha256(model,id)} → Step 13 (future) exact source identity → canonical (TTL 300s, positive only)
orqentra:graph:impact:{org_id}:{entity_id}   → Downstream impact result (TTL 300s)
orqentra:baseline:{org_id}:{entity}:{metric} → Anomaly baseline model (TTL 86400s)
orqentra:throttle:{org_id}                   → Ingestion throttle flag (TTL to midnight UTC)
orqentra:dedup:{idempotency_key}             → Event deduplication SETNX (TTL 3600s)
orqentra:rca:lock:{correlation_id}           → RCA deduplication lock
```

---

## Pinecone — Indexes

| Index | Purpose | Embedding Policy |
|-------|---------|-----------------|
| `orqentra-events` | Event semantic search for RCA | Selective (critical/high always; warning if anomaly_score > 0.5; security always) |
| `orqentra-knowledge` | Knowledge base entry search | All resolved incidents |

---

## Tenant Tier Model

| Feature | Starter | Growth | Enterprise |
|---------|---------|--------|-----------|
| Events/day | 100,000 | 2,000,000 | Unlimited |
| Graph engine | PostgreSQL + AGE | PostgreSQL + AGE | Dedicated Neo4j |
| Embedding policy | Critical/High only | Critical/High only | Full (all events) |
| Kafka | Shared partitions | Shared partitions | Dedicated topics |
| Redis quota | 512 MB | 2 GB | 8 GB |
| Hot retention | 30 days | 90 days | 365 days |
| Max concurrent CH queries | 2 | 10 | Unlimited |
| SLA uptime | 99.5% | 99.9% | 99.95% |

---

## Step 13 — Entity registry schema audit and V044 decision (design 2026-10-05; NOT IMPLEMENTED)

Full design: `docs/03_BACKEND_RULES.md` → "Build Order Step 13". *(Superseded 2026-10-06: "V044 does NOT exist".)* **V044 EXISTS IN SOURCE (S13-2, 2026-10-06), FROZEN at SHA-256 `e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c`, NOT APPLIED to real development.** See "S13-2 — V044 DELIVERED IN SOURCE" at the end of this section. S13-1 made no database change.
The tables below were read from the migrations themselves, not from prose. The `entity_canonical` / `entity_aliases`
summary tables earlier in this file are the original V008/V009 intent; where they differ, this audit is authoritative.

### Current schema (V008, V009, V010, V016; no later migration touches these tables)

**`entity_canonical` (V008)**

| Column | Type | Constraint |
|---|---|---|
| `id` | TEXT | PRIMARY KEY (application `ent_xxx`; no format CHECK) |
| `organization_id` | UUID | NOT NULL, FK → `organizations(id)` |
| `name` | TEXT | NOT NULL |
| `type` | TEXT | NOT NULL, CHECK IN (`equipment`, `team`, `location`, `system`, `person`) |
| `department` | TEXT | NULL |
| `criticality` | TEXT | NOT NULL DEFAULT `medium`, CHECK IN (`critical`, `high`, `medium`, `low`) |
| `created_at` / `updated_at` | TIMESTAMPTZ | NOT NULL DEFAULT NOW(); `set_updated_at` trigger |

Indexes: `idx_entity_canonical_organization_id (organization_id)`, `idx_entity_canonical_type (organization_id, type)`,
`idx_entity_canonical_criticality (organization_id, criticality)`. There is no status / merge column, no normalized name,
and no `(organization_id, id)` unique key.

**`entity_aliases` (V009)**

| Column | Type | Constraint |
|---|---|---|
| `id` | UUID | PRIMARY KEY DEFAULT `gen_random_uuid()` |
| `canonical_id` | TEXT | NOT NULL, FK → `entity_canonical(id)` (single-column; not organization-bound) |
| `organization_id` | UUID | NOT NULL, FK → `organizations(id)` |
| `source_system` | TEXT | NOT NULL |
| `source_id` | TEXT | NOT NULL |
| `confidence_score` | FLOAT | NOT NULL, CHECK 0.0–1.0 |
| `created_at` | TIMESTAMPTZ | NOT NULL DEFAULT NOW() |

Unique: `uq_entity_alias_source (organization_id, source_system, source_id)`. Indexes: `idx_entity_aliases_organization_id`,
`idx_entity_aliases_canonical_id`, `idx_entity_aliases_source (organization_id, source_system, source_id)` (redundant with the
unique constraint). There is no connector, source-model, link-method or history column, and no `updated_at`.

**`entity_merge_proposals` (V010)**

| Column | Type | Constraint |
|---|---|---|
| `id` | UUID | PRIMARY KEY DEFAULT `gen_random_uuid()` |
| `organization_id` | UUID | NOT NULL, FK → `organizations(id)` |
| `source_entity_id` | TEXT | NOT NULL, FK → `entity_canonical(id)` ("alias candidate") |
| `target_entity_id` | TEXT | NOT NULL, FK → `entity_canonical(id)` ("canonical target") |
| `confidence_score` | FLOAT | NOT NULL, CHECK 0.0–1.0 |
| `status` | TEXT | NOT NULL DEFAULT `pending`, CHECK IN (`pending`, `approved`, `rejected`) |
| `proposed_by` | TEXT | NOT NULL (`system` or a user UUID string) |
| `reviewed_by` | UUID | NULL, FK → `users(id)` |
| `reviewed_at` | TIMESTAMPTZ | NULL |
| `created_at` | TIMESTAMPTZ | NOT NULL DEFAULT NOW() |

CHECK `chk_different_entities (source_entity_id <> target_entity_id)`. Indexes: `(organization_id)`,
`(organization_id, status)`, `(source_entity_id)`, `(target_entity_id)`. There is **no pair uniqueness** (duplicates and
A↔B / B↔A both allowed), no evidence column, no status ↔ review-field consistency CHECK, and the FKs are not
organization-bound.

**RLS (V016), all three tables:** `ENABLE` + **`FORCE ROW LEVEL SECURITY`**, policy `tenant_isolation AS PERMISSIVE FOR ALL`
(to PUBLIC) `USING` and `WITH CHECK` `organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID`,
which fails closed when the setting is unset. No role-scoped policy exists on these tables.

**Ownership / grants:** owned by the migration identity (`orqentra_dev`). **No runtime role holds any privilege on them**:
`orqentra_api_grants.sql` lists all three under "Deliberately NOT granted", no other operator script mentions them, and there
is no `orqentra_resolve` role. **No extension beyond `pgcrypto`** (V001); pg_trgm / fuzzystrmatch are absent.

### Fitness

| Need | Current support | Future migration? |
|---|---|---|
| Exact source identity lookup | NO: the key lacks `connector_id` (multi-instance invariant) and the source model (per-model Odoo ids) | **yes** |
| Many aliases / many source systems per canonical | yes (FK many-to-one) | — |
| Fuzzy candidate search | NO: no normalized key, no trigram index, no extension | **yes** |
| Proposal deduplication (unordered pair + evidence) and evidence-versioned rejection suppression | NO | **yes** (`evidence_fingerprint` + two UNIQUE indexes) |
| Approval / rejection | partial: no `superseded`, no consistency CHECK | **yes** |
| Canonical retirement on merge / historical resolution | NO: no status / `merged_into_id` | **yes** |
| Concurrent / redelivered creation | the unique key exists but is the wrong key | **yes** (new unique key) |
| Tenant isolation | RLS + FORCE: yes. Cross-tenant references are possible at the FK level (single-column FKs) | **yes** (composite FKs) |
| ERP entity types | NO: the CHECK vocabulary has no customer / vendor / product class | **yes**: D-S13-2 APPROVED adds `party`, `product` |
| Evidence-change detection per alias | NO | **yes** (`subject_evidence_digest`) |

### Decision: **FUTURE V044 REQUIRED**

Intended responsibilities only. No SQL is written here, and V044 must not be created before slice S13-2 is authorized:

1. **Fail closed unless all three entity tables are empty.** No writer has ever existed, but V044 asserts it (the V031
   "refuses a non-empty table" precedent) rather than migrating rows it does not understand. Versioned and fail-loudly:
   no `IF NOT EXISTS` for objects it owns, `SET LOCAL lock_timeout`.
2. `entity_canonical`: add `name_key TEXT NOT NULL` (normalized in TypeScript, never in SQL), `status TEXT NOT NULL DEFAULT
   'active' CHECK IN ('active','merged')`, `merged_into_id TEXT NULL`, `merged_at TIMESTAMPTZ NULL`. A consistency CHECK
   (`merged` ⇔ both merge columns set) and `merged_into_id <> id`. An id format CHECK `^ent_` + lowercase UUID, so
   `ent_proposed_*` can never enter. A unique `(organization_id, id)` as the composite FK target, and a composite FK
   `(organization_id, merged_into_id)` → it. The `type` CHECK is replaced by the **approved D-S13-2 vocabulary**:
   `equipment`, `team`, `location`, `system`, `person`, `party`, `product`.
3. `entity_aliases`: add `connector_id UUID NOT NULL` with composite FK `(organization_id, connector_id)` →
   `connectors(organization_id, id)` (the V038 unique index already exists). Add `source_model TEXT NOT NULL`,
   `founding_canonical_id TEXT NOT NULL` (immutable history) and `link_method TEXT NOT NULL CHECK IN
   ('created','auto_linked')`, with non-empty / length CHECKs on `source_model` and `source_id`. Replace the `canonical_id` FK
   with composite `(organization_id, canonical_id)` → `entity_canonical(organization_id, id)`, and add the same for
   `founding_canonical_id`. Drop `uq_entity_alias_source` and the redundant `idx_entity_aliases_source`. Add **UNIQUE
   `(organization_id, connector_id, source_model, source_id)`**. Add `subject_evidence_digest TEXT NOT NULL` with CHECK
   `^v[1-9][0-9]*:[0-9a-f]{64}$`: the per-alias last-evaluated evidence marker (`docs/03` D-S13-16.4). It is never
   identity and never suppression authority. Add `UNIQUE (organization_id, id)` as the composite FK target for proposal
   attribution. Like the V038 connectors index, it adds no business uniqueness.
4. `entity_merge_proposals`: composite FKs for both entity columns. Status CHECK adds `superseded`. Add `evidence_type TEXT
   NOT NULL DEFAULT 'name_similarity' CHECK IN ('name_similarity')`. **Attribution and supersede metadata (correction
   2026-10-06, `docs/03` D-S13-17):**
   - `subject_alias_id UUID NOT NULL` with composite FK `(organization_id, subject_alias_id)` →
     `entity_aliases(organization_id, id)`. It names the alias whose evidence produced the proposal and is immutable.
   - `superseded_at TIMESTAMPTZ NULL`.
   - `superseded_reason TEXT NULL CHECK IN ('evidence_changed','entity_merged')`.
   - Consistency CHECKs (these replace the earlier "`pending` ⇔ `reviewed_at IS NULL`"):
     - `pending` ⇒ `reviewed_by`, `reviewed_at`, `superseded_at` and `superseded_reason` are all NULL;
     - `approved` / `rejected` ⇒ `reviewed_by` and `reviewed_at` are NOT NULL, and both superseded columns are NULL;
     - `superseded` ⇒ `superseded_at` and `superseded_reason` are NOT NULL, and both review columns are NULL.
   **Evidence (frozen by the 2026-10-05 closeout, D-S13-16):**
   - `evidence_fingerprint TEXT NOT NULL` with CHECK `^v[1-9][0-9]*:[0-9a-f]{64}$`. This is the single chosen
     representation: the policy version as a readable prefix, plus the SHA-256 of the versioned, tenant- and pair-bound
     tuple. There is no separate policy-version column and no stored pair columns; the pair is an index expression.
   - `origin TEXT NOT NULL CHECK IN ('canonical_birth','evidence_change')`, for explainability.
   - **U1** UNIQUE `(organization_id, LEAST(source_entity_id COLLATE "C", target_entity_id COLLATE "C"),
     GREATEST(… COLLATE "C"), evidence_fingerprint)` over **all statuses**: deduplication plus same-evidence suppression.
     It also serves the suppression lookup, so no separate non-unique pair index is needed.
   - **U2** partial UNIQUE `(organization_id, LEAST(…), GREATEST(…)) WHERE status = 'pending'`: at most one open
     recommendation per pair.
   - **U3** partial UNIQUE `(organization_id, subject_alias_id) WHERE status = 'pending'`: one current recommendation per
     triggering alias (2026-10-06).
   - A `BEFORE UPDATE` **transition guard** trigger, following the V042 `event_type_fence_guard_history_write` pattern:
     plpgsql, SECURITY INVOKER (never SECURITY DEFINER), `SET search_path = pg_catalog`, `REVOKE ALL … FROM PUBLIC`,
     `check_violation`. Because it runs with invoker rights, `current_user` is the calling runtime role, which lets the
     trigger bind transitions to roles:
     - `orqentra_resolve` may only perform `pending → superseded` with reason `evidence_changed`;
     - `orqentra_api` may perform `pending → approved` or `pending → rejected` (review columns), and `pending →
       superseded` with reason `entity_merged`;
     - every other role is refused.
     It also refuses any update of a terminal row, and any change to the organization, pair, `subject_alias_id`,
     fingerprint, score, origin, `evidence_type`, `proposed_by` or `created_at`. This replaces the earlier plain
     terminal-row guard: terminal decisions are immutable in the database, not only by convention.
   - The earlier "pending-only partial unique + non-unique rejected-pair index" design is superseded by U1 + U2.
5. **pg_trgm (D-S13-12 APPROVED, 2026-10-05; not installed anywhere):** `CREATE EXTENSION IF NOT EXISTS pg_trgm` (the V001
   extension precedent), then a fail-closed assertion that it is installed. GIN `(name_key gin_trgm_ops)` and btree
   `(organization_id, type, status)` on `entity_canonical`. The extension serves **candidate retrieval / bounding only**
   (`LIMIT 50`). The final score is Jaro-Winkler, computed in resolve.
6. **No GRANT, no role, no policy change.** `tenant_isolation` (FOR ALL, PUBLIC) already covers any runtime role, and
   ENABLE / FORCE stay. Roles and grants live in operator scripts, as every runtime identity does.

### Future runtime identities (operator scripts, not migrations)

| Service | Role | Posture | Approved privileges |
|---|---|---|---|
| `orqentra-resolve` | **`orqentra_resolve` (NEW, S13-2)** | LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT, no membership, owns nothing; created by an operator bootstrap that refuses any other posture | `CONNECT`, `USAGE` on `public`; column-scoped `SELECT` + `INSERT` on `entity_canonical`, `entity_aliases`, `entity_merge_proposals` (only the columns the resolver reads or writes), plus exactly two column-scoped UPDATEs: **`UPDATE (subject_evidence_digest)` on `entity_aliases`** (the marker; it also enables the alias `FOR UPDATE` lock) and **`UPDATE (status, superseded_at, superseded_reason)` on `entity_merge_proposals`** (the transition guard limits it to `pending → superseded (evidence_changed)`; correction 2026-10-06). **No right to set `reviewed_by`, `reviewed_at`, approval, rejection, pair, fingerprint, confidence or `subject_alias_id`; no UPDATE on canonicals; no DELETE, TRUNCATE or REFERENCES; no other table** (FK checks run as the owner, so `connectors` is not granted). Its proposal inserts use `ON CONFLICT DO NOTHING`, which needs no SELECT on the conflict target |
| `orqentra-api` | `orqentra_api` (existing) | unchanged | adds `SELECT` on all three entity tables; `UPDATE (status, reviewed_by, reviewed_at, superseded_at, superseded_reason)` on `entity_merge_proposals` (the transition guard limits it to approve / reject plus `superseded (entity_merged)` inside the merge transaction); `UPDATE (canonical_id)` on `entity_aliases`; `UPDATE (status, merged_into_id, merged_at)` on `entity_canonical`. **No INSERT / DELETE** on entity tables (the API never creates or deletes entities in v1). `audit_log` INSERT already granted |

Every resolver and API transaction sets `set_config('app.current_organization_id', <verified org>, true)` first. No
SECURITY DEFINER, no BYPASSRLS, no new policy.

### Redis key (future, S13-4)

```
orqentra:entity:src:{org_id}:{connector_id}:{sha256hex(source_model + U+0000 + source_id)}
    → {"v":1,"canonical_id","type","name","subject_evidence_digest"}   TTL 300 s (ENTITY_CACHE_TTL_SEC), positive entries only
```

This replaces today's `entity:{org}:{source_system}:{source_raw}`, which puts raw display text in a key. Redis is never the
identity authority: entries are written only from committed PostgreSQL state. A merge is not actively invalidated (no
cross-service cache coupling): staleness is bounded by the TTL, and a stale value names a retired id that stays resolvable
through `merged_into_id`.

### S13-2 — V044 DELIVERED IN SOURCE (2026-10-06; NOT APPLIED to real development)

**`migrations/postgresql/V044__entity_registry_authority.sql` — FROZEN, SHA-256
`e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c`** (pinned by
`EntityRegistryDatabaseAuthorityGuardTests`). It implements the design above exactly. Any correction is V045. It has not
been applied to real development, nobody has queried whether the real entity tables are empty, and pg_trgm is installed
nowhere live.

| Area | Delivered |
|---|---|
| Authority + empty guard | Refuses unless the runner is SUPERUSER or BYPASSRLS. Under FORCE RLS any other identity would see no rows and pass the check vacuously; the repository migration identity `orqentra_dev` is both. It then refuses if any of the three tables holds a row, **before any change**. Flyway's per-migration transaction rolls everything back: no column, extension, function or `flyway_schema_history` row appears |
| pg_trgm | `CREATE EXTENSION IF NOT EXISTS pg_trgm`, then a fail-closed assertion that it is in schema `public`. The container init script (`infra/docker/postgres/init/01_extensions.sql`) may already have created it; both paths are proved |
| `entity_canonical` | `name_key` NOT NULL, `status` (`active`/`merged`, default `active`), `merged_into_id`, `merged_at`. CHECKs: the type vocabulary (seven literals), the `ent_<uuid>` id format, status, lifecycle (active ⇔ no merge metadata) and no self merge. `UNIQUE (organization_id, id)` plus the self FK `(organization_id, merged_into_id)`. GIN `entity_canonical_name_key_trgm_idx (name_key gin_trgm_ops)` and btree `entity_canonical_candidate_idx (organization_id, type, status)` |
| `entity_aliases` | `connector_id`, `source_model`, `founding_canonical_id`, `link_method` (`created`/`auto_linked`) and `subject_evidence_digest` (`^v[1-9][0-9]*:[0-9a-f]{64}$`), all NOT NULL. Length CHECKs on `source_model` (1–128) and `source_id` (1–256). `UNIQUE (organization_id, id)` and **`UNIQUE (organization_id, connector_id, source_model, source_id)`**. The retired `uq_entity_alias_source` and the redundant `idx_entity_aliases_source` are dropped. Composite FKs: canonical, founding canonical and connector (`connectors (organization_id, id)`) |
| `entity_merge_proposals` | `subject_alias_id` NOT NULL (composite FK to `entity_aliases (organization_id, id)`), `evidence_type` (`name_similarity`), `evidence_fingerprint` (versioned digest CHECK), `origin` (`canonical_birth`/`evidence_change`), `superseded_at` and `superseded_reason` (`evidence_changed`/`entity_merged`). Status adds `superseded`. The four-status lifecycle CHECK (pending: no review / supersede fields; approved / rejected: review fields only; superseded: supersede fields only). Composite source and target FKs. **U1** `entity_merge_proposals_evidence_key`, **U2** `entity_merge_proposals_pending_pair_key`, **U3** `entity_merge_proposals_pending_alias_key` (pair expressions use `LEAST` / `GREATEST` under `COLLATE "C"`) |
| Transition guard | `public.entity_merge_proposal_guard_transition()`: plpgsql, SECURITY INVOKER, `SET search_path = pg_catalog`, `REVOKE ALL … FROM PUBLIC`. Bound by the BEFORE UPDATE trigger `entity_merge_proposal_guard_transition`. `current_user = 'orqentra_resolve'` may only supersede with `evidence_changed`; `current_user = 'orqentra_api'` may approve, reject, or supersede with `entity_merged`; every other role (owner and superusers included) is refused. A terminal row is never updatable, and the organization, pair, attribution, fingerprint, score, origin, evidence type, proposer and creation time are immutable. Decision times can't precede creation. No dynamic SQL |
| Unchanged | V016 `tenant_isolation` and ENABLE + FORCE on all three tables (policy text and count asserted). No role, no grant (except the guard's PUBLIC revoke), no policy, no SECURITY DEFINER, no DML |

**Operator scripts (not migrations):**

- `infra/docker/postgres/operator/orqentra_resolve_bootstrap.sql` creates or asserts `orqentra_resolve` (LOGIN
  NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT, no membership, owns nothing, **no password**).
  It refuses every dangerous drift and any privilege outside the approved surface. INHERIT is the one drift it normalizes.
- `orqentra_resolve_grants.sql` refuses without V044, the exact RLS topology and an invoker guard. It then grants exactly
  the 50-row **RESOLVER COLUMN MATRIX**, as column grants only. That block is carried byte-for-byte in both scripts. The
  script verifies the surface in both directions, with no table-level, DELETE / TRUNCATE / REFERENCES / TRIGGER,
  sequence, function, unrelated-table or schema-CREATE privilege.
- `orqentra_api_grants.sql` gains a **V044-conditional entity section**. Before V044 it grants nothing (a NOTICE). With
  V044 it grants the S13-6 column authority below, and refuses if the guard is absent or the surface exceeds the matrix.

| Role | SELECT | INSERT | UPDATE |
|---|---|---|---|
| `orqentra_resolve` | canonical (id, organization_id, name, name_key, type, status, merged_into_id); aliases (id, canonical_id, organization_id, connector_id, source_model, source_id, subject_evidence_digest); proposals (id, organization_id, source_entity_id, target_entity_id, subject_alias_id, evidence_fingerprint, status) | canonical (id, organization_id, name, name_key, type); aliases (id, canonical_id, founding_canonical_id, organization_id, connector_id, source_system, source_model, source_id, confidence_score, link_method, subject_evidence_digest); proposals (organization_id, source_entity_id, target_entity_id, subject_alias_id, confidence_score, proposed_by, evidence_type, evidence_fingerprint, origin) | aliases (subject_evidence_digest); proposals (status, superseded_at, superseded_reason) |
| `orqentra_api` | every entity column **except** `entity_aliases.subject_evidence_digest` and `entity_merge_proposals.evidence_fingerprint` | — | canonical (status, merged_into_id, merged_at); aliases (canonical_id); proposals (status, reviewed_by, reviewed_at, superseded_at, superseded_reason) |

The API's pre-existing authority on every other table is unchanged, which the harness proves.

**Proof (disposable PostgreSQL 16.14 only):** `scripts/test-entity-registry-authority-harness.ps1` and
`EntityRegistryDatabaseAuthorityGuardTests` (results in `docs/09_TESTING_RULES.md` → "S13-2"). The real-development
cutover (preflight with an empty-table check, backup, bootstrap, V044, grants, credential) belongs to S13-9.

**S13-3 (2026-10-07) — V044 STILL FROZEN AND UNMODIFIED.** The unmounted resolver core
(`services/orqentra-resolve/src/entity-registry/`) is built against V044 exactly as delivered: the SHA-256 above is
re-verified by `entity-registry-contract.spec.ts` and by the S13-3 harness pre-flight; **no V045 exists**; no column,
constraint, index, grant or policy was added or widened. The core uses only the 50-row resolver column matrix, the alias
identity UNIQUE (`entity_aliases_source_identity_key`, the only 23505 it handles), U1 / U2 / U3 through
`ON CONFLICT DO NOTHING`, and the transition guard's `pending → superseded (evidence_changed)`. It was exercised as the
literal `orqentra_resolve` on disposable PostgreSQL only (`scripts/test-resolve-registry-core-harness.ps1`). Real
development is still at V043; V044 is NOT applied, pg_trgm is installed nowhere live, and no resolver credential exists.

**S13-4 (2026-10-07) — first runtime CONSUMER of V044, mounted in source, activation checked in OFF.** With
`ENTITY_REGISTRY_PERSISTENT_ENABLED=true` (disposable harness only), orqentra-resolve connects as `orqentra_resolve` and
refuses to start unless PostgreSQL reports the frozen V044 contract and the exact S13-2 column matrix (catalog check; the
role cannot read `flyway_schema_history` by S13-2 design, and the resolver never runs Flyway). V044 is still frozen and
unmodified, no V045 exists, and nothing was applied to real development.

**S13-5 (2026-10-07) — credential tooling CONSUMES the S13-2 authority; no schema change.**
`scripts/resolve-db-credential.ps1` only sets / rotates the password of the role the committed bootstrap created and
verifies it read-only against the committed bootstrap posture, the committed grant matrix and the frozen V044 artifacts
(as the owner it CAN read `flyway_schema_history` and requires a successful V044 row; a V043 database is refused). It
never creates a role, grants, alters posture, installs an extension or runs Flyway. V044 remains frozen, source only and
NOT applied live; no V045; no real `orqentra_resolve` password exists.
**S13-6 (2026-10-08) — the entity / proposal API is the second runtime CONSUMER of V044; no schema or grant change.**
`orqentra-api` (`Entities/PostgresEntityRegistryRepository.cs`) uses exactly the S13-2 `orqentra_api` entity section as
committed: the granted read columns (never `entity_aliases.subject_evidence_digest` or
`entity_merge_proposals.evidence_fingerprint`), `UPDATE (canonical_id)` on aliases (also the alias row lock),
`UPDATE (status, merged_into_id, merged_at)` on canonicals, `UPDATE (status, reviewed_by, reviewed_at, superseded_at,
superseded_reason)` on proposals under the V044 transition guard, and its existing `audit_log` INSERT. It never inserts or
deletes an entity row. Proved as the literal `orqentra_api` on disposable PostgreSQL at V044
(`scripts/test-entity-api-harness.ps1`). V044 remains frozen (`e85b76e6…167c`), source only and NOT applied live; no V045;
real development is still at V043.

**S13-8 (2026-10-10) — no schema or grant change; V044 exercised end to end on disposable PostgreSQL only.** The frozen V044 was applied (Flyway V001 → V044) to a per-run disposable cluster, with the committed `orqentra_api` and `orqentra_resolve` bootstraps / grants unmodified; the persistent resolver wrote as `orqentra_resolve`, the API decided as `orqentra_api`, both NOSUPERUSER NOBYPASSRLS with FORCE RLS retained. V044 remains frozen (`e85b76e6…167c`), source only and NOT applied live; no V045; real development is still at V043.

**S13-9A (2026-10-11) — real-development pre-cutover state, read only; no schema, grant or role change.** Real development
is at Flyway head **043** (21 rows, 0 failed, no 044 row); `flyway validate -ignoreMigrationPatterns=*:pending` validates
45 migrations with V044 the only pending. The three entity tables exist (pre-V044 shape) with RLS enabled + FORCED and are
**empty (0 / 0 / 0)**, so V044's empty-table refusal will pass. **`pg_trgm` 1.6 is already installed in `public`** (owner
`orqentra_dev`, no dependent index) by `infra/docker/postgres/init/01_extensions.sql` at cluster creation; V044's
`CREATE EXTENSION IF NOT EXISTS` is therefore a no-op and its schema assertion holds *(this corrects earlier "pg_trgm not
installed live" status lines)*. `orqentra_resolve` does not exist; `orqentra_api` holds exactly the committed non-entity
grants and no entity privilege. **Restore-procedure amendment:** a post-V043 `pg_dump -Fc` restores into a disposable
cluster only after `CREATE ROLE orqentra_scheduler NOLOGIN` there (V043's policy names that role; V044 adds no
role-scoped policy); with it, the restore is fingerprint-identical to live. Full record and the frozen S13-9B order:
`docs/03_BACKEND_RULES.md` → "S13-9A". V044 remains frozen (`e85b76e6…167c`) and NOT applied live; no V045.

**S13-9B1 (2026-10-11) — V044 APPLIED LIVE + FROZEN.** Real development moved V043 → **V044** exactly once (Flyway OSS
10.22.0 as `orqentra_dev`, `-target=044`, 21:43:34Z; history row 044 success, checksum `865528881`; pre- and
post-`validate` 45 validated; 0 failed; no V045) after a fresh restore-proven backup
(`orqentra-pre-v044-20261011-214140.dump`, SHA-256 `750029e0…d002`). **pg_trgm PRE-EXISTED from database bootstrap**
(1.6, `public`); V044's `CREATE EXTENSION IF NOT EXISTS` logged "already exists, skipping". Verified live: FORCE RLS on
`entity_canonical` / `entity_aliases` / `entity_merge_proposals`; the SECURITY INVOKER transition guard and its trigger;
U1 / U2 / U3 unique indexes; the alias source-identity key; tenant-composite FKs; tables still 0 / 0 / 0. The committed
`orqentra_resolve_bootstrap.sql` + `orqentra_resolve_grants.sql` created the exact restricted role and its column matrix;
the committed `orqentra_api_grants.sql` re-run added only the S13-2 entity columns (its other 15 grants unchanged). Full
record: `docs/03_BACKEND_RULES.md` → "S13-9B1". V044 is forward-only: never edited, never down-migrated.

**S13-9B2B (2026-10-12) — the live entity registry holds its first rows; no schema, grant or role change.** One controlled
Odoo `res.partner` change (record 9) produced **one canonical** (`ent_818a2d02-3a12-470a-9e8f-1417d80d03cc`, `party`,
active) and **one alias** (`odoo` / `res.partner` / `9`, `created`, founding = canonical), written by `orqentra_resolve`
under FORCE RLS; a second change to the same record resolved `exact` to the same canonical (no new row); 0 merge
proposals. Rows were never inserted, edited or deleted by hand. V044 stays live and frozen; no V045.

**S12-G0 (2026-10-12) — graph-engine schema facts and gaps; no schema change.** The only graph-engine field is
`tenant_plans.graph_engine` (V002, `CHECK IN ('age','neo4j')`; V015: starter / growth → `age`, enterprise → `neo4j`),
reached through `organizations.plan_id`. Both development organizations are on `enterprise`, so their intended engine is
`neo4j`. There is no per-org routing record: the table `organization_routing_config` named in the resolver's placeholder
comment does not exist, and the resolver stamps `graph_engine = 'age'` for every org. The live PostgreSQL is the official
`postgres:16-alpine` (16.14) with no AGE package, no `ag_catalog` and no graph schema or role. Future ownership is frozen
in `docs/03_BACKEND_RULES.md` → "S12-G0": an AGE-capable server image is infrastructure; `CREATE EXTENSION age` is a
Flyway migration; per-org graph namespaces and labels are operator / provision tooling; runtime roles and grants are
operator scripts; a per-org routing record (effective engine, migration state, Neo4j endpoint + Vault credential ref) is
a future migration pending operator decision D-G4. AGE graph data would live inside PostgreSQL and therefore inside every
`pg_dump`; restore proofs would then need an AGE-capable image. Nothing is created by S12-G0; V044 stays frozen; no V045.

**S12-G1 (2026-10-12) — AGE storage facts proven in a DISPOSABLE cluster; no schema change in real development.** The
existing chain V001 → V044 applies unchanged on the AGE-capable image (fresh disposable database; Flyway exit 0, head 044,
no failed row; `flyway validate` still passes after `CREATE EXTENSION age`); locale / collation identical to real
development (`en_US.utf8`, libc provider, UTF8); the five existing extensions unchanged and working. **AGE is enabled by
`CREATE EXTENSION age` — not added as V045 in this slice** (the S12-G0 rule stands: when it reaches a real database it is a
separately authorized Flyway migration run by the migration identity; per-org graphs are provisioning, not migrations).
Per-org graph = PostgreSQL schema `orq_g_<32 hex of the org UUID>` holding `_ag_label_vertex` / `_ag_label_edge` and one
table per label (inheriting from them; `id graphid`, `properties agtype`; edges also `start_id` / `end_id`), plus their
sequences. The namespace primitive adds, on every label table, ENABLE + FORCE RLS and policy `orq_graph_tenant`
(`current_setting('app.current_organization_id', true) = '<org>'`), and on both parents (inherited) CHECK
`orq_graph_org_stamp` (element `organization_id` = the org, and the tenant context unset or the org). The stamp CHECK is
data-valid for `pg_dump` / restore (an unset context passes). V044 stays live and frozen; V045 ABSENT; real development
has no AGE extension, no `ag_catalog`, no graph schema. Record: `docs/03_BACKEND_RULES.md` → "S12-G1".

**S12-G2 (2026-10-12) — the `orq_graph` runtime schema, in SOURCE only; no schema change in real development.**
`infra/docker/postgres/graph/orqentra_graph_runtime.sql` defines schema `orq_graph`: table `label_registry (name PK,
kind vertex|edge, properties text[])` with pattern CHECKs (written only by bootstrap authority), SECURITY DEFINER wrappers
`namespace_present()`, `namespace_posture()`, `vertex_id(text, text)`, `neighbors(bigint[], bigint[], text, text,
integer)`, `upsert_vertex(text, text, jsonb)`, `upsert_edge(text, text, text, text, text, jsonb)` owned by the NOLOGIN
executors, internal helpers, `runtime_version()` = `orq_graph/s12g2.1` and the exact verifier `runtime_posture(name)`.
Every function pins `search_path = ag_catalog, pg_catalog, pg_temp`; PUBLIC EXECUTE is revoked here and on the AGE entry
points by `orqentra_graph_grants.sql`. Per-org graph tables additionally grant the executors read_exec SELECT and
write_exec SELECT / INSERT / UPDATE + sequence USAGE (provisioner) — never DELETE / TRUNCATE, never a runtime role. It
becomes a versioned Flyway migration (after the `CREATE EXTENSION age` migration) only in the authorized live-cutover
slice. **V044 live and frozen; V045 ABSENT; real development has no AGE, no `orq_graph`, no graph role.**

**S12-G3 (2026-10-13) — V045 `organization_graph_routing`, FROZEN in SOURCE only; real development stays V044 (no V045
row, no table).** Columns: `organization_id` UUID PK, FK → `organizations(id)` ON DELETE CASCADE; `effective_engine`
`age|neo4j`; `routing_state` `unprovisioned|ready|target_provisioning|dual_write|rollback_window`; `target_engine`;
`previous_engine`, `previous_retained_until`; `neo4j_uri` (`neo4j+s://<dns name>[:port]` only); `neo4j_credential_ref`
(exactly `vault:secret/orqentra/<env>/organizations/<this org>/graph/neo4j` — a reference, never a credential);
`revision` BIGINT (database-maintained); `created_at`, `updated_at`. CHECKs bind target / previous / binding to the
state (see the S12-G3 table in `docs/03_BACKEND_RULES.md`). ENABLE + FORCE RLS, canonical `tenant_isolation`. Triggers:
`organization_graph_routing_guard` (BEFORE INSERT / UPDATE / DELETE: born `unprovisioned` at the plan default, legal
transitions only, revision +1, delete only by cascade), `organization_graph_routing_guard_truncate`, `set_updated_at`,
and `organization_graph_routing_establish` (AFTER INSERT ON organizations: the route in the same statement). Both
functions SECURITY INVOKER, `search_path = pg_catalog`, PUBLIC EXECUTE revoked. Backfill: one `unprovisioned` route per
organization at its plan default; an unsupported plan engine fails the migration. No grant in the migration; the resolver
gets column SELECT (`organization_id`, `effective_engine`, `routing_state`) from `orqentra_resolve_grants.sql`.

**S12-G4 (2026-10-13) — Neo4j dedicated-instance schema (disposable only; no relational change; V044 live, V045
SOURCE-ONLY and unchanged).** Graph database `neo4j` of one Enterprise tenant's instance: binding node
`(:OrqentraInstanceBinding {singleton: 'orqentra', organization_id})` with `orq_instance_binding_singleton` (UNIQUE
`singleton`) and `orq_instance_binding_organization` (`organization_id IS NOT NULL`); per vocabulary label
`orq_key_<Label>` NODE KEY `(organization_id, key)`; relationships carry `organization_id`. V045's `neo4j_uri` and
`neo4j_credential_ref` (credential ROOT; runtime refs `<root>/reader`, `<root>/writer`) are consumed as frozen; the
adapter additionally refuses an IP-literal endpoint.

**S12-G5A (2026-10-13) — live schema verified unchanged (read-only, operator-authorized).** Real development: Flyway
head 044, no V045 row, no `organization_graph_routing`, no `age` extension, no `orqentra_graph_*` role; 2 organizations,
both `enterprise` (`graph_engine = neo4j`), which V045 would backfill as `neo4j` / `unprovisioned`. Route transitions
are one-way at `ready` (no `ready → unprovisioned`), so the live transition needs the guarded S12-G5P tool.

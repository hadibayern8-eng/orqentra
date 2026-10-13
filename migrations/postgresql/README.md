# PostgreSQL Migrations

Flyway-compatible versioned migrations for the Orqentra PostgreSQL 16 database.

## File naming

```
V{version}__{description}.sql
```

Version numbers are zero-padded to three digits. Descriptions use lowercase snake_case.

## Migration order

| File | What it creates |
|------|----------------|
| V001 | `pgcrypto` extension + `trigger_set_updated_at()` trigger function |
| V002 | `tenant_plans` — tier limits and routing config |
| V003 | `organizations` — tenant registry (top of all FK chains) |
| V004 | `org_quotas` — per-org enforced resource limits |
| V005 | `users` — accounts, roles, MFA state |
| V006 | `user_sessions` — refresh token store (orqentra-iam only) |
| V007 | `connectors` — data source registrations (Vault refs, no credentials) |
| V008 | `entity_canonical` — master canonical entity records |
| V009 | `entity_aliases` — source-side identifiers mapped to canonical entities |
| V010 | `entity_merge_proposals` — pending AI-suggested entity merges |
| V011 | `alert_rules` — notification and escalation rules |
| V012 | `forecast_models` — AI model definitions |
| V013 | `incident_reports` — auto-generated post-incident intelligence reports |
| V014 | `audit_log` — immutable 7-year action record |
| V015 | Seed data: Starter, Growth, Enterprise tenant plans |
| V016 | Row-level security policies |
| V017 | Extend `connectors` — auth_method, polling, retry/rate-limit, version, health counters |
| V018 | **Local dev seed only** — fixed-UUID dev org + Odoo ERP connector (idempotent, `ON CONFLICT DO NOTHING`) |
| V019 | `odoo_sync_runs` + `odoo_synced_records` — Odoo connector sync-run history |
| V020 | `updated_at` trigger on `odoo_sync_runs` |
| V021 | `connector_secrets` — encrypted secret storage at rest, tenant-isolated. **RETIRED at runtime (Vault Phase D)** — see below |
| V022 | Atomic idempotency-claim function for sync runs |
| V023 | `odoo_discovery_snapshots` — Odoo model discovery snapshots |
| V024 | `odoo_sync_run_models` — per-model detail for a sync run |
| V025 | `odoo_model_sync_state` — per-model incremental sync state/cursor |
| V026 | `invitations` — pending organization invitations (SHA-256 token hash) |
| V027 | Row-level security policy for `invitations` |
| V028 | `organization_memberships` — user↔org membership and organization role |
| V029 | Add `users.platform_role` (super_admin); backfill `organization_memberships` from legacy `users` |
| V030 | Row-level security policy for `organization_memberships` |
| V031 | **Drops** `connector_secrets` (Vault Phase D) - guarded: refuses to drop a non-empty table |
| V032 | Session families + `session_refresh_tokens` append-only refresh history (RLS + FORCE). Retires the single-hash session model; invalidates pre-existing sessions |
| V033 | `refresh_token_tenant_index` — selector→organization routing table (deliberately no RLS) + two SECURITY DEFINER functions, so IAM can refresh without BYPASSRLS |
| V034 | `user_mfa_factors` + `user_mfa_recovery_codes` (TOTP, Vault Transit ciphertext) and `user_sessions.mfa_method` |
| V035 | Extend `connectors` — generic configuration persistence: `configuration`, `configuration_schema_version`, `configuration_revision`, `verified_configuration_revision`, plus six CHECK constraints. Purely additive, no DML, no GRANT, no index. **Frozen** |
| V036 | Extend `connectors` — secret-mutation coordination: `pending_secret_mutation_id`, `pending_secret_mutation_started_at`, plus three CHECK constraints. The marker is claimed in the SAME statement that advances the configuration epoch, which is what stops a concurrent verification certifying an epoch whose secret is still being written. Purely additive, no DML, no GRANT, no index. **Frozen** |
| V037 | Extend `connectors` — Vault CAS baseline for a pending secret mutation: `pending_secret_mutation_vault_base_version`, plus two CHECK constraints. Records the Vault KV v2 version a secret-mutation attempt is compare-and-set-bound to, so recovery can fence a late request. Purely additive, no DML, no GRANT, no index. **Frozen** |
| V038 | Generic (source-neutral) connector execution persistence: `connector_sync_runs`, `connector_sync_checkpoints`, `connector_dispatch_claims`, `connector_discovery_snapshots` (RLS enabled + forced, fail-closed policy, composite tenant-safe foreign keys), plus a redundant unique index on `connectors (organization_id, id)` used only as the composite FK target. Versioned and fail-loudly: applies once from V037, no `IF NOT EXISTS`, no `DROP`, `SET LOCAL lock_timeout`. No DML, no GRANT, no Odoo table touched. Applied to real development 2026-09-13. **Frozen** |
| V039 | Odoo state ownership fencing (Item 11, O1a): `odoo_model_sync_state.version BIGINT NOT NULL DEFAULT 0` with `CHECK (version >= 0)`, and `odoo_synced_records.claim_token UUID NULL`, plus two column comments. Nothing else: no index, no policy, no CHECK coupling claim status to a token, no DML, no GRANT, no rename. Versioned and fail-loudly (`SET LOCAL lock_timeout`, no `IF NOT EXISTS`). The companion runtime change — removing `orqentra_api`'s `DELETE` on `odoo_model_sync_state` — lives only in the operator grants script. Applied to real development 2026-09-14 21:19:45 (database clock), Flyway checksum `-1710959514`, file SHA-256 `517ee6b78d9e1cacdd49f9a6e94a3245b2ad41607e8bd7a0013ad10027eb619a`. **Frozen** |
| V040 | **APPLIED 2026-09-24 — FROZEN.** Odoo RLS policy normalisation (Item 11, O5): `ALTER POLICY` on `odoo_discovery_snapshots`, `odoo_model_sync_state` and `odoo_sync_run_models` to the canonical `organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID` form with an explicit identical `WITH CHECK`, plus `FORCE ROW LEVEL SECURITY` on those three tables. Six catalog-only statements; policy names and OIDs preserved; no GRANT, no DML, no schema change. SHA-256 `b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`. See the status note below. |
| V041 | **APPLIED 2026-09-30 — FROZEN** (real-development head; Flyway checksum `2139402412`; already-repaired no-op path there). Event-type declaration repair for the UNTOUCHED V018 development seed (data-only: no table, column, default, constraint, grant or policy change). Owns exactly one row in one state — the V018 seed id and organization, `source_system = 'odoo'`, `credential_ref = ''`, `event_type_definitions = '[]'` — and writes the three `sale.order` definitions (the untouched seed's no-snapshot fallback) with production catalog metadata. Seed absent or already non-empty: no-op. Seed still `'[]'` but configured, re-homed or re-sourced: RAISES (repair it with `tools/OrqentraEventTypeDeclarationRepair` first). SHA-256 `b28eac281beea31689aa7a8caa21b36f68e50d643cbf1296398ab91608883f38`, pinned by `V041MigrationTests`. |
| V042 | **APPLIED 2026-10-03 (E6-P2A, Flyway checksum `-525464683`) — FROZEN** (H1c-F2). *(Superseded status: "CREATED + FROZEN IN SOURCE — NOT APPLIED to real development", true until E6-P2A.)* Event-type fence persistence: `connectors.event_type_fence_generation BIGINT NOT NULL DEFAULT 1 CHECK (>= 1)`; `connector_event_type_declaration_generations` (per-generation declaration history, RLS-forced, PK `(organization_id, connector_id, fence_generation)`, composite FK to `connectors (organization_id, id)` ON DELETE NO ACTION, one current row per connector); five `event_type_fence_*` functions owned by `orqentra_event_type_fence` and three triggers (classify / record on `connectors`, immutability guard on the history); epoch backfill at generation 1. Requires the F2a operator bootstrap first and the superuser migration identity. SHA-256 `5eca24010a0278c082f69197fee8ba7a411e31ccd169433d91da8eb6816b5225`, pinned by `EventTypeFencePersistenceGuardTests`. |
| V043 | **FROZEN IN SOURCE — APPLIED to real development 2026-10-04 09:07:47Z (SI-5B; checksum `-2097496559`, by `orqentra_dev`, after a restore-proven backup)** (Connector Scheduler Identity SI-1). Scheduler enumeration policy: `orqentra_scheduler_fleet_select ON public.connectors AS PERMISSIVE FOR SELECT TO orqentra_scheduler USING (true)` — role-scoped fleet ROW visibility for the dedicated scheduler identity only; its COLUMNS (`id`, `organization_id`, `source_system`, `enabled`) come from the operator grant script. Creates no role, grant, table, function or data; `tenant_isolation` and ENABLE / FORCE RLS untouched. **Prerequisite-first:** `infra/docker/postgres/operator/orqentra_scheduler_bootstrap.sql` must create `orqentra_scheduler` (LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT, no membership, owns nothing) BEFORE Flyway; V043 embeds its posture contract byte-for-byte and refuses otherwise; then `orqentra_scheduler_grants.sql`. Runs only as the owner of `connectors` (the migration identity). SHA-256 `bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d`, pinned by `SchedulerDatabaseAuthorityGuardTests`. **Consequence:** any database migrated to the latest version needs the scheduler bootstrap first; the five harnesses that build databases on the shared local cluster (port 5433) refuse at V043 until the separately authorized live bootstrap (SI-5), and the disposable harnesses pin `-target=042` (proved separately by `scripts/test-scheduler-authority-harness.ps1`). The full approved order — bootstrap → V043 → grants → SI-2 credential → launcher → runtime — is rehearsed end to end by `scripts/test-scheduler-e2e-harness.ps1` (SI-4, disposable only). |
| V044 | **CREATED + FROZEN IN SOURCE — NOT APPLIED to real development** (Build Order Step 13, S13-2, 2026-10-06). Entity registry database authority. It refuses unless SUPERUSER / BYPASSRLS (so the check sees every tenant under FORCE RLS) and unless `entity_canonical`, `entity_aliases` and `entity_merge_proposals` are all empty, before any change. Then: `CREATE EXTENSION IF NOT EXISTS pg_trgm` + presence assertion; canonical `name_key` / `status` / merge pointer with the seven-literal type CHECK, `ent_<uuid>` id format, lifecycle CHECKs, `(organization_id, id)` key, self FK, trigram GIN + `(organization_id, type, status)` indexes; alias exact identity UNIQUE `(organization_id, connector_id, source_model, source_id)` with `founding_canonical_id`, `link_method`, `subject_evidence_digest` and tenant-safe composite FKs (the V009 key retired); proposal `subject_alias_id`, evidence / origin / supersede columns, the four-status lifecycle CHECK, U1 / U2 / U3, and the SECURITY INVOKER role-aware transition guard trigger. RLS unchanged; no role, grant (except the guard's PUBLIC revoke), policy or DML. Roles and grants: `infra/docker/postgres/operator/orqentra_resolve_bootstrap.sql`, `orqentra_resolve_grants.sql`, and the V044-conditional entity section of `orqentra_api_grants.sql`. SHA-256 `e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c`, pinned by `EntityRegistryDatabaseAuthorityGuardTests`; proved by `scripts/test-entity-registry-authority-harness.ps1` (disposable). The scheduler-era disposable harnesses now pin `-target=043`. |
| V045 | **CREATED + FROZEN IN SOURCE — NOT APPLIED to real development** (Build Order Step 12, S12-G3, 2026-10-13; D-G4 Option A). Per-organization graph routing authority `organization_graph_routing`: one row per organization (PK + FK ON DELETE CASCADE), effective engine, the five-state provisioning / migration model, target / previous engine, Neo4j endpoint + Vault credential REFERENCE (pattern-checked; no secret possible), database-maintained revision; ENABLE + FORCE RLS with the canonical policy; the SECURITY INVOKER route guard and the AFTER INSERT ON organizations creation trigger; a 1:1 backfill at the plan default, all `unprovisioned`, refusing an unsupported plan engine. No role, no grant (the resolver's column SELECT is in `orqentra_resolve_grants.sql`). SHA-256 `f7ea0c7ff9731f914f5895697e9ec2002426d1105903b57663f0ec40e58c64f3`, Flyway checksum `108178196`, pinned by `GraphRoutingAuthorityGuardTests`; proved by `scripts/test-graph-routing-harness.ps1` (disposable). A correction is V046. |

### V040 status — APPLIED AND FROZEN

`V040__odoo_rls_policy_normalisation.sql` was rehearsed on disposable databases and then **applied to real
development on 2026-09-24**. It is **FROZEN**: a database has recorded its checksum, so editing the file
would break every future `flyway validate` against it.

| | |
|---|---|
| Repository | SHA-256 `b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440` |
| Disposable rehearsal | applied successfully; identical Flyway checksum |
| Real development (`orqentra`) | **APPLIED** — migration head was **V040** from 2026-09-24 (now V041, above it), exactly one V040 history row, checksum `1477635714`, `success = true`, 20 ms |
| Frozen | **YES — never edit this file. Any correction is V041 or higher.** |

Cutover discipline followed: fresh `pg_dump` retained outside the repository and **restore-proven into a
disposable database first**, application stack stopped, zero client sessions against `orqentra`, applied
through Flyway alone under a 5-second `lock_timeout`, `validate` clean afterwards. Verified catalog-only:
policy names and OIDs unchanged, relfilenodes unchanged, row counts unchanged, grants and owners unchanged.

**V038, V039, V040 and V041 are all FROZEN. The real-development head is V041** (applied 2026-09-30, after
the live connector's declaration was repaired by the operator tool, so V041 took its already-repaired no-op
path; V041 refuses a configured seed row that still declares `'[]'`).

**V042 (H1c-F2) — CREATED + FROZEN IN SOURCE, NOT APPLIED to real development.** Event-type fence persistence:
`connectors.event_type_fence_generation` and `connector_event_type_declaration_generations`, maintained by triggers
owned by `orqentra_event_type_fence`. **Prerequisite:** run `infra/docker/postgres/operator/orqentra_event_type_fence_grants.sql`
first — V042 refuses without the fence owner, and must run as the superuser migration identity. SHA-256
`5eca24010a0278c082f69197fee8ba7a411e31ccd169433d91da8eb6816b5225`, pinned by `EventTypeFencePersistenceGuardTests`. A correction is V043.

## Running migrations

```bash
# With Flyway CLI (host port 5433 — 5432 is the native Windows PostgreSQL service,
# which does not hold the orqentra database)
flyway -url=jdbc:postgresql://localhost:5433/orqentra \
       -user=$PGUSER \
       -password=$PGPASSWORD \
       -locations=filesystem:./migrations/postgresql \
       migrate

# With Docker
docker run --rm \
  -e FLYWAY_URL=jdbc:postgresql://db:5432/orqentra \
  -e FLYWAY_USER=$PGUSER \
  -e FLYWAY_PASSWORD=$PGPASSWORD \
  -v $(pwd)/migrations/postgresql:/flyway/sql \
  flyway/flyway:10 migrate
```

## Design rules

- **Credentials are never stored.** `connectors.credential_ref` holds a Vault path only.
- **`organization_id` on every tenant table.** Every table owned by a tenant includes `organization_id` and a composite index on it.
- **Audit log is immutable.** `audit_log` has no `updated_at` and no FK on `organization_id` (survives soft-deletes). No application layer may `UPDATE` or `DELETE` from it.
- **Soft delete only.** `organizations.deleted_at` and `users.deactivated_at` are used instead of hard deletes to preserve FK integrity and audit history.
- **`updated_at` via trigger.** All mutable tables use `trigger_set_updated_at()` defined in V001 — never rely on application code to stamp `updated_at`.
- **0 = unlimited** in numeric limit columns (`max_events_per_day`, `max_concurrent_ch_queries`, `kafka_byte_rate_bps`). Applied to the Enterprise plan.
- **Cross-database references are text, not FK.** `incident_reports.causal_chain_id` references ClickHouse and is stored as UUID without a PostgreSQL foreign key constraint.

## Adding a new migration

1. Pick the next sequential version number.
2. Create `V{NNN}__{description}.sql`.
3. Never edit a migration that has already been applied to any environment.
4. Run `flyway validate` before merging to confirm checksums match.

## Migration ownership (single shared stream)

All PostgreSQL migrations live in this one shared Flyway stream. There is no separate API or IAM migration stream.

- The session-family + append-only refresh-token-history model is **implemented in V032** within this shared stream. Remaining IAM-logical work (hardened `auth.*` `SECURITY DEFINER` functions) is still approved-but-unauthored.
- IAM-logical migrations that grant runtime privileges or create role-scoped RLS policies require the **out-of-band database-role bootstrap** (`orqentra_api`, `orqentra_iam`, `orqentra_auth`, `orqentra_migrator`, `orqentra_ingest`) to exist first. Roles are created by a privileged operator outside Flyway, before those grants and policies are applied.
- The runtime grant models live at `infra/docker/postgres/operator/orqentra_api_grants.sql` and `infra/docker/postgres/operator/orqentra_iam_grants.sql`. They are **operator scripts, not migrations**: they are not in this directory, are never run by Flyway, and are applied by hand to an already-migrated database. Both are declarative — they revoke the role's privileges first, then grant back exactly the approved matrix, so re-running removes drift — and both refuse to run if the target role is SUPERUSER or BYPASSRLS. `orqentra_api` and `orqentra_iam` are the live runtime identities for their services; `orqentra_dev` remains the schema owner and migration identity only.
- `orqentra_iam_grants.sql` also creates `orqentra_bootstrap_resolver` (NOLOGIN, non-superuser, non-BYPASSRLS) and transfers ownership of the two V033 routing functions to it, so no SECURITY DEFINER function is owned by a privileged role.
- **`orqentra_ingest` (Item 12, S2) is the third operator-created restricted runtime role**, and its grant model is `infra/docker/postgres/operator/orqentra_ingest_grants.sql`. It follows the same rules: not a migration, never run by Flyway, applied by hand to an already-migrated database, declarative and idempotent. It differs from the other two in being **strictly read-only** — `CONNECT`, `USAGE` on `public`, and `SELECT` on `connectors`, nothing else — and in refusing to run unless the pre-created role already has the full restricted posture (`LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT`), holds zero role memberships and owns nothing in the target database. **S2 adds no migration: V040 remains the frozen head and V041 does not exist.** Real development was cut over on 2026-09-29 (Item 12 S5): the role was created out-of-band by `scripts/ingest-db-credential.ps1 -Action provision-role` and granted by this same committed script, applied by hand — still not a migration, and still the only grant authority for the role.
- **`orqentra_validate` (runtime event-type enforcement, E1; F5 posture since H1c-F5)** has its grant model at `infra/docker/postgres/operator/orqentra_validate_grants.sql`, following the same rules: it is not a migration, is never run by Flyway, and is applied by hand, declaratively and idempotently. Since F5 it requires V042 (it refuses a database without `connector_event_type_declaration_generations` before changing anything) and grants `connectors(id, organization_id, source_system)` + the four history columns; no migration grants this role anything.
  - Its surface is **column-level**: `SELECT (id, organization_id, source_system, event_type_definitions)` on `connectors`, plus `CONNECT` and `USAGE`.
  - It runs as one transaction, so a failed post-grant assertion rolls everything back.
  - E1 needed **no V042**: there is no schema or data change. The role is **not provisioned in real development**.
- Do **not** reserve future migration numbers and do **not** create migration files ahead of approved, scoped work.


## Retired: `connector_secrets` (Vault Phase D)

`connector_secrets` (V021) stored AES-GCM-encrypted connector credentials in PostgreSQL. It is
**no longer used by any runtime path**. Since Phase D:

* Connector credentials are read and written **only** through HashiCorp Vault.
* `orqentra-api` contains no `PostgresSecretStore` and no AES encryptor, and accepts **no** AES
  key configuration in any form (`Secrets:EncryptionKey`, `ORQENTRA__SECRETS__ENCRYPTIONKEY`,
  or `ORQENTRA_SECRET_ENCRYPTION_KEY`).
* The API performs zero SELECT/INSERT/UPDATE/DELETE against this table.

The table was **removed by V031**. V021 remains applied history and was never rewritten - a fresh
install creates the table in V021 and drops it again in V031, which is normal forward-only
behaviour.

**V031 contains no DELETE.** It is a guarded drop:

* table absent -> deterministic no-op (NOTICE, no error)
* table present and **empty** -> `DROP TABLE`
* table present with **>= 1 row** -> `RAISE EXCEPTION`, migration aborts, table and every row left
  completely untouched

Destroying a credential that was never migrated to Vault would be unrecoverable, so the migration
refuses and tells the operator to retire rows explicitly first.

### Upgrading from a pre-Vault installation

Any deployment whose `connector_secrets` still holds unmigrated rows **must** run the standalone
operator migration tool before the retirement migration:

```
tools/OrqentraConnectorSecretMigration
```

That tool is the only remaining component that decrypts legacy ciphertext, and the only one that
understands the legacy Odoo reference shape
`vault:secret/orqentra/{organization_id}/connectors/odoo`. That shape is **migration-tool
compatibility only** — the running API rejects it. The canonical runtime reference is:

```
vault:secret/orqentra/{environment}/organizations/{organization_id}/connectors/{connector_id}
```

Retirement is performed by the tool, never by a migration:

```
retire        # dry run - verifies every row against Vault, deletes nothing
retire --yes  # destructive - deletes ONLY rows proven byte-identical to Vault
```

For each row it resolves the owning connector, requires a canonical `credential_ref`, decrypts the
legacy value, reads the corresponding Vault field with the migration identity, and compares the two
in memory using a fixed-time comparison. It refuses on any mismatch, missing reference, missing
Vault secret, ownership error or Vault outage, and validates **all** rows before deleting any, so a
set is never partially retired. No plaintext, ciphertext, key, token or fingerprint is ever printed
or persisted.

The migration tool, its legacy AES implementation, and the external DPAPI AES recovery artifact are
**retained for at least one release** as upgrade/recovery assets. They are no longer runtime
architecture.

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

- Future authentication/session schema work (the approved session-family + append-only refresh-token-history model and hardened `auth.*` `SECURITY DEFINER` functions) is **IAM-logical** but remains in this shared stream. It is **approved future work and has not been authored** — no V031/V032 files exist.
- IAM-logical migrations that grant runtime privileges or create role-scoped RLS policies require the **out-of-band database-role bootstrap** (`orqentra_api`, `orqentra_iam`, `orqentra_auth`, `orqentra_migrator`) to exist first. Roles are created by a privileged operator outside Flyway, before those grants and policies are applied.
- Do **not** reserve future migration numbers and do **not** create migration files ahead of approved, scoped work.


## Retired: `connector_secrets` (Vault Phase D)

`connector_secrets` (V021) stored AES-GCM-encrypted connector credentials in PostgreSQL. It is
**no longer used by any runtime path**. Since Phase D:

* Connector credentials are read and written **only** through HashiCorp Vault.
* `orqentra-api` contains no `PostgresSecretStore` and no AES encryptor, and accepts **no** AES
  key configuration in any form (`Secrets:EncryptionKey`, `ORQENTRA__SECRETS__ENCRYPTIONKEY`,
  or `ORQENTRA_SECRET_ENCRYPTION_KEY`).
* The API performs zero SELECT/INSERT/UPDATE/DELETE against this table.

The table is intentionally **still present** pending Phase D Step 3, which will retire it with a
**new forward migration** (V021 is applied history and is never rewritten).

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

The Step 3 retirement migration is **guarded**: it must fail with operator guidance if
unmigrated rows remain, rather than destroying credentials that were never moved to Vault.

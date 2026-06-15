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

## Running migrations

```bash
# With Flyway CLI
flyway -url=jdbc:postgresql://localhost:5432/orqentra \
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

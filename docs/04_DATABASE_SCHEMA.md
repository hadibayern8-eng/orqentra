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
| `orqentra-api` | `orqentra_api` | false | false | Resource API. Grants in `infra/docker/postgres/operator/orqentra_api_grants.sql` |
| `orqentra-iam` | `orqentra_iam` | false | false | Identity. Grants in `infra/docker/postgres/operator/orqentra_iam_grants.sql` |
| (function owner) | `orqentra_bootstrap_resolver` | false | false | NOLOGIN. Owns the two routing functions only |
| Flyway / operator | `orqentra_dev` | true | true | Schema owner and migration identity **only** — never an application runtime identity |

`orqentra_iam`'s exact surface: `organizations` SELECT · `users` SELECT,INSERT · `organization_memberships` SELECT,INSERT · `user_sessions` SELECT,INSERT,UPDATE · `session_refresh_tokens` SELECT,INSERT,UPDATE · `audit_log` INSERT only. No DELETE anywhere, no access to `invitations` or any resource table, no CREATE on `public`, no role memberships, owns nothing.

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

### entity_canonical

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
| `changes` | JSONB NULL | Before/after for mutations |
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

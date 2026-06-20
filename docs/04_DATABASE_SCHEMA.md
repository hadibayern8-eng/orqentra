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
- **Approved future session / refresh-token model (not yet applied).** A session family (`user_sessions`) plus an append-only refresh-token history table keyed by a `selector` with an Argon2id `secret` verifier — with replay detection, idle expiry, and absolute expiry. The current schema through V030 stores a single per-session Argon2id hash in `user_sessions.refresh_token_hash`. The new tables/columns are **approved future migration work; not present in the database** and no migration file has been created for them.

All of the above future changes remain in the single shared Flyway stream (`migrations/postgresql/`).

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
| `health_status` | TEXT | `healthy`, `degraded`, `failed`, `disabled` |
| `last_successful_sync_at` | TIMESTAMPTZ NULL | |
| `last_error` | TEXT NULL | |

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

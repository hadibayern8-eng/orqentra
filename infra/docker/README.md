# infra/docker — Local Development Infrastructure

Docker Compose stack for local development. Starts all infrastructure
dependencies. Application services are run separately during development.

---

## Contents

```
infra/docker/
  docker-compose.yml              Full stack — infra + pipeline services
  docker-compose.override.yml     Developer port overrides (auto-merged)
  .env.example                    Safe placeholder env vars — copy to .env
  Dockerfile.pipeline-service     Single reusable Dockerfile for all NestJS pipeline services
  postgres/
    init/
      01_extensions.sql           pg_trgm, uuid-ossp, citext, pgcrypto
      02_schema_placeholder.sql   Comment-only — schema is owned by Flyway migrations
    age/
      Dockerfile                  S12-G1: postgres:16-alpine (pinned digest) + Apache AGE 1.6.0 — disposable proof only, NOT used by compose
  clickhouse/
    init/
      01_events_table.sql         orqentra.events ReplacingMergeTree + severity MV
    config/
      users.xml                   Dev user profile and quotas
  kafka/
    init-topics.sh                Creates all Kafka topics after broker starts
```

---

## Prerequisites

- Docker Desktop ≥ 4.25 (or Docker Engine + Compose v2)
- 8 GB RAM recommended (ClickHouse + Kafka are memory-hungry)
- Ports 5433, 6379, 29092, 8123, 9000 must be free on the Windows host (port 5432 is reserved by the native Windows PostgreSQL service; Docker postgres maps to 5433)

---

## Quick Start

```bash
# 1. Copy environment variables
cp .env.example .env

# 2. Edit .env — set passwords (placeholder values are fine for local dev)
#    Never use real production credentials

# 3. First time only (or after changing pipeline service code): build the images
docker compose --profile vault-persistent build

# 4. Start and VERIFY the stack — canonical entry point (run from anywhere)
powershell -ExecutionPolicy Bypass -File ..\..\scripts\start-local-stack.ps1

# 5. (Optional) Start browser UIs
docker compose --profile tools up -d
#   Kafka UI  → http://localhost:8080
#   pgAdmin   → http://localhost:5050
```

**Use `scripts/start-local-stack.ps1` rather than a bare `docker compose up -d`.** A plain
`up -d` is not sufficient for two reasons:

1. It does **not** start `orqentra-vault-persistent` — the durable Vault sits behind the
   `vault-persistent` profile, and since the Phase C cutover it is the connector-runtime
   Vault. A bare `up -d` starts only the disposable dev-mode `vault`.
2. Compose can leave a container in the `created` state when a `depends_on` condition is
   never satisfied. Because `restart: unless-stopped` only restarts containers that
   previously **ran**, such a container is never recovered — not by a restart and not by a
   reboot. This is how `orqentra-validate` and `orqentra-resolve` stayed silently down
   after a Docker Desktop restart while every other health check stayed green.

### Connector credentials (Vault only)

Connector credentials live **only in HashiCorp Vault** at runtime. `orqentra-api` has no
PostgreSQL/AES secret path: there is no `PostgresSecretStore`, no AES encryptor, and no AES key
configuration is accepted. All three historical forms are ignored and the API starts without
them:

```
Secrets:EncryptionKey
ORQENTRA__SECRETS__ENCRYPTIONKEY
ORQENTRA_SECRET_ENCRYPTION_KEY
```

A Vault failure fails the affected connector operation **closed** with
`503 SECRET_STORE_UNAVAILABLE` - it never falls back to a legacy store.

Canonical credential reference:

```
vault:secret/orqentra/{environment}/organizations/{organization_id}/connectors/{connector_id}
```

The legacy Odoo reference shape is **migration-tool compatibility only**; the running API rejects
it. The legacy `connector_secrets` table was **removed from the schema by migration V031**, and the
AES crypto survives only inside the standalone operator migration tool
(`tools/OrqentraConnectorSecretMigration`), retained for upgrading pre-Vault installations.

V031 is a **guarded** drop: it never deletes credentials and aborts if any legacy row remains. An
upgrading deployment must retire its rows first with the tool's `retire --yes` mode, which only
deletes rows proven byte-identical to Vault. See `migrations/postgresql/README.md`.

### Health endpoints

| Endpoint | Auth | Meaning |
|---|---|---|
| `GET /health` | anonymous | **Liveness** — the API process is running. Stays 200 even when PostgreSQL, Vault, ClickHouse or Kafka are down. Never use it to decide whether the API can serve requests. |
| `GET /health/ready` | anonymous | **Readiness** — 200 ready / 503 not ready. Checks PostgreSQL, Vault (unreachable/uninitialized/**sealed** all fail) and ClickHouse. Kafka and Redis are excluded: the API has no client for either. |
| `GET /v1/platform/health` | **platform operator** | Infrastructure + pipeline health. Requires the `platform_role=super_admin` claim issued by orqentra-iam; an organization admin without it gets 403. |

Failure responses carry a fixed reason code only (`unreachable`, `timeout`, `auth_failed`,
`sealed`, `uninitialized`, `query_failed`, `no_active_consumer`, `lag_above_warning`,
`lag_above_critical`, `service_unhealthy`) — never exception text, hosts, ports,
connection strings, credentials or Vault paths.

Platform health reports the pipeline in true data-flow order:

```
ingest -> validate -> resolve -> classify -> enrich -> store
```

A consumer stage is **down** when its Kafka consumer group has **zero active members**,
even when lag is 0 — that combination is precisely how `orqentra-validate` and
`orqentra-resolve` sat dead while every container healthcheck stayed green. `ingest` is an
HTTP producer with no consumer group, so its consumer metrics are reported as `null`
rather than a misleading `0`. An idle pipeline (live consumer, no backlog, no new events)
is **healthy** with `freshness: idle` — a quiet tenant is not a broken one.

### The script is state-first: startup is not reconciliation

`docker compose up` is a **converge** verb — it compares each container against the current
normalized configuration and **recreates** it when they differ. Used as a "start" verb it
will destructively replace healthy infrastructure. The script therefore inspects state
first and does the least possible:

| Existing state | Action |
|---|---|
| running + healthy | **nothing at all** — no `start`, no `up` |
| running, no healthcheck | treated as satisfied |
| running + starting | bounded wait |
| running + **unhealthy** | **reported and failed — never auto-restarted** |
| created | `docker start` the existing container (config preserved) |
| exited / stopped | `docker start` the existing container |
| absent | `docker compose up -d --no-recreate <service>` |

One-shot init containers (`kafka-init`, `clickhouse-init`) that already ended `exited(0)`
are left alone.

It never unseals Vault, never manages the disposable dev Vault, and never starts the API or
frontend.

Exit codes: `0` ready · `1` a required service failed or Vault is uninitialized ·
`2` stack is up but Vault is sealed (operator unseal required).

> **Never pass `-f docker-compose.yml` to Compose here.** Doing so suppresses automatic
> discovery of `docker-compose.override.yml`, which changes the normalized configuration and
> makes Compose recreate `postgres`, `kafka` and `clickhouse` — postgres silently losing the
> override's extra `5432` publish. Always run Compose from `infra/docker` with no `-f`, which
> is exactly what the script does.

---

## Service Details

### Infrastructure

| Service | Image | Port(s) | Purpose |
|---------|-------|---------|---------|
| `postgres` | `postgres:16-alpine` | 5433 (host) | Relational store — tenants, users, connectors, entity registry |
| `redis` | `redis:7-alpine` | 6379 | Cache, pub/sub, quota counters, session state |
| `kafka` | `confluentinc/cp-kafka:7.6.1` | 29092 (host) | Event streaming backbone (KRaft, no Zookeeper) |
| `kafka-init` | (same) | — | One-shot: creates all Kafka topics after broker is healthy |
| `clickhouse` | `clickhouse/clickhouse-server:24.3-alpine` | 8123, 9000 | Event store — `orqentra.events` ReplacingMergeTree |
| `clickhouse-init` | (same) | — | One-shot: applies `01_events_table.sql` after ClickHouse is healthy |
| `kafka-ui` | `provectuslabs/kafka-ui` | 8080 | Optional — inspect topics and messages |
| `pgadmin` | `dpage/pgadmin4` | 5050 | Optional — PostgreSQL browser UI |

> **S12-G1 (Build Order Step 12):** `postgres/age/Dockerfile` builds `orqentra-postgres-age:16.14-age1.6.0` — the exact
> live `postgres:16-alpine` digest plus Apache AGE 1.6.0 compiled from the SHA-512-pinned Apache source release. It is
> used only by `scripts/test-graph-age-harness.ps1` (disposable). The compose `postgres` service is **not** switched to it;
> that live cutover is a separate, operator-authorized slice. See `docs/03_BACKEND_RULES.md` → "S12-G1".

### Pipeline Services (built from source)

All six services are built using `Dockerfile.pipeline-service` from the repo root.

| Service | Port | Kafka topics consumed | Kafka topics published / sink |
|---------|------|-----------------------|-------------------------------|
| `orqentra-ingest` | 3001 | — (HTTP ingest only) | `orqentra.raw.events.{erp\|collaboration\|security\|infrastructure\|industrial}` |
| `orqentra-validate` | 3002 | `orqentra.raw.events.*` | `orqentra.pipeline.validated`, `orqentra.dlq.pipeline` |
| `orqentra-resolve` | 3003 | `orqentra.pipeline.validated` | `orqentra.pipeline.resolved` |
| `orqentra-classify` | 3004 | `orqentra.pipeline.resolved` | `orqentra.pipeline.classified` (header: `classified_route=priority\|bulk`) |
| `orqentra-enrich` | 3005 | `orqentra.pipeline.classified` | `orqentra.normalized.events` |
| `orqentra-store` | 3006 | `orqentra.normalized.events`, `orqentra.ai.anomalies` | ClickHouse `orqentra.events` (ReplacingMergeTree) |

Ingest is the only service with an externally reachable HTTP endpoint — `POST http://localhost:3001/v1/events`.
It requires an IAM organization-scoped service token (`Authorization: Bearer`, acquired by
`orqentra-api`'s connector dispatcher); an anonymous request is refused with `401` (Item 12).
The base `docker-compose.yml` alone does **not** configure that authentication, and ingest refuses to
start without it: the authenticated configuration is applied through the
`docker-compose.ingest-auth.yml` overlay by `scripts/ingest-runtime.ps1 -Action activate`, which is
the only supported way to (re)create the ingest container. There is no auth-bypass mode.
Likewise the validate image built from current source (E3) refuses to start without its contract
database: its configuration is applied only through the `docker-compose.validate-db.yml` overlay (never
auto-merged) by `scripts/validate-runtime.ps1 -Action activate`, after
`scripts/validate-db-credential.ps1 -Action provision-role` has created `orqentra_validate`. Neither has
been run against real development (that is the E6 cutover, BLOCKED until H1); do not rebuild the
real-development validate container from current source.
All other pipeline services communicate exclusively via Kafka.

**Scheduler database credential (Connector Scheduler Identity, SI-2 — NOT provisioned in real development).**
`scripts/scheduler-db-credential.ps1` gives the SI-1 role `orqentra_scheduler` its password and keeps it DPAPI-encrypted
at `%USERPROFILE%\.orqentra-pg-scheduler.xml` (`-Action provision-credential | rotate-password | verify-role |
verify-login | status [-IncludeDatabase] | load`). It never creates the role and refuses a database without V043 or a
drifted role. `scripts/run-api-local.ps1` uses it only when `Odoo__PollingEnabled` is effectively `true` (inherited
environment, else `appsettings.json` / `appsettings.Development.json`; `-DisableOdooPolling` wins): it runs
`verify-login`, refuses to start the API on any failure, and passes `ConnectionStrings__Scheduler` to the API process
only. With polling off (the committed default) the scheduler credential is not needed and not read.

**Tail logs:**

```bash
docker compose logs -f orqentra-ingest
docker compose logs -f orqentra-validate
docker compose logs -f orqentra-resolve
docker compose logs -f orqentra-classify
docker compose logs -f orqentra-enrich
docker compose logs -f orqentra-store
```

**Watch normalized output (end-to-end verification):**

```bash
docker exec orqentra-kafka kafka-console-consumer \
  --bootstrap-server kafka:9092 \
  --topic orqentra.normalized.events \
  --property print.headers=true \
  --property print.key=true
```

### Kafka listener addresses

Kafka runs two listeners so that Docker containers and the Windows host both get a working advertised address:

| Context | Bootstrap server | When to use |
|---------|-----------------|-------------|
| **Docker containers** (kafka-init, pipeline services, kafka-ui) | `kafka:9092` | INTERNAL listener — Docker DNS resolves `kafka` correctly |
| **Windows host** (kcat, kafka CLI, Node/Python dev scripts) | `localhost:29092` | EXTERNAL listener — mapped to host port 29092 |

Port 9092 (INTERNAL) is bound inside the Docker network only and is **not** exposed to the Windows host.

The six pipeline services run inside Docker and therefore use `kafka:9092` (set via `KAFKA_BROKERS=kafka:9092` in docker-compose.yml).

Optional services (`kafka-ui`, `pgadmin`) only start with `--profile tools`.

---

## Kafka Topics Created

| Topic | Retention | Purpose |
|-------|-----------|---------|
| `orqentra.raw.events.erp` | 7 days | Raw connector events — ERP systems |
| `orqentra.raw.events.collaboration` | 7 days | Raw connector events — collaboration tools |
| `orqentra.raw.events.security` | 7 days | Raw connector events — security systems |
| `orqentra.raw.events.infrastructure` | 7 days | Raw connector events — infrastructure |
| `orqentra.raw.events.industrial` | 7 days | Raw connector events — industrial systems |
| `orqentra.pipeline.validated` | 3 days | Schema-validated events |
| `orqentra.pipeline.resolved` | 3 days | Entity-resolved events |
| `orqentra.pipeline.classified` | 3 days | Classified events — `classified_route` header carries `priority` or `bulk` |
| `orqentra.normalized.events` | 30 days | Canonical UES stream — consumed by all downstream |
| `orqentra.ai.anomalies` | 90 days | Anomaly scores from orqentra-anomaly |
| `orqentra.ai.anomaly_score_updates` | 30 days | Retroactive anomaly score updates |
| `orqentra.ai.correlations` | 90 days | Causal chain correlations |
| `orqentra.ai.forecasts` | 365 days | Predictive forecasts |
| `orqentra.notifications.dispatch` | 7 days | Outbound notification dispatch |
| `orqentra.realtime.broadcast` | 7 days | WebSocket / SSE push events |
| `orqentra.enrich.backfill` | 7 days | Retroactive graph enrichment requests |
| `orqentra.connector.health` | 7 days | Connector heartbeats and health status |
| `orqentra.system.audit` | 7 years | Immutable system audit trail — S3 sink |
| `orqentra.dlq.ingest` | 30 days | Ingest failures |
| `orqentra.dlq.pipeline` | 30 days | Pipeline stage failures (validate / resolve / classify / enrich) |
| `orqentra.dlq.ai` | 30 days | AI pipeline failures |
| `orqentra.embedding.dlq` | 30 days | Embedding failures |

---

## Kafka KRaft Cluster ID

The `confluentinc/cp-kafka` image requires `CLUSTER_ID` to be set as a
**base64url-encoded UUID without padding** (exactly 22 characters).

`KAFKA_CLUSTER_ID` in `.env` is passed into the container as both `CLUSTER_ID`
(checked by the image startup script) and `KAFKA_CLUSTER_ID` (used by Kafka config).

The value in `.env.example` (`0HiIGPWVTGef2LFn6Qw9Gg`) is a valid pre-generated
dev ID. If you need to generate a fresh one:

```bash
docker run --rm confluentinc/cp-kafka:7.6.1 kafka-storage random-uuid
```

**If Kafka is stuck unhealthy after a volume wipe**, the stored cluster ID in the
volume will conflict with the one in `.env`. Full reset:

```bash
# Wipe Kafka volume and restart with the existing cluster ID
docker compose down
docker volume rm docker_kafka_data
docker compose up -d
```

Or generate a new cluster ID, update `KAFKA_CLUSTER_ID` in `.env`, then restart.

---

## Common Commands

```bash
# Tail logs for a specific service
docker compose logs -f kafka

# Restart a single service
docker compose restart postgres

# Stop everything (keep volumes)
docker compose down

# Stop and wipe all data volumes (destructive — resets all local data)
docker compose down -v

# Connect to PostgreSQL from your machine (port 5433 — native Windows postgres holds 5432)
psql -h localhost -p 5433 -U orqentra_dev -d orqentra

# Connect to Redis
redis-cli -h localhost -p 6379 -a <your_REDIS_PASSWORD>

# List Kafka topics (from inside the container — uses INTERNAL listener)
docker exec orqentra-kafka kafka-topics --bootstrap-server kafka:9092 --list

# List Kafka topics (from Windows host — uses EXTERNAL listener)
docker exec orqentra-kafka kafka-topics --bootstrap-server localhost:29092 --list

# Run a ClickHouse query
curl -s "http://localhost:8123/?user=orqentra_dev&password=<pw>" \
  --data "SELECT count() FROM orqentra.events"

# Verify ClickHouse schema
docker exec orqentra-clickhouse clickhouse-client \
  --user orqentra_dev --password "<CLICKHOUSE_PASSWORD>" \
  --database orqentra --query "SHOW TABLES"
```

### ClickHouse schema management

The `clickhouse-init` one-shot service (same pattern as `kafka-init`) applies `01_events_table.sql` via `clickhouse-client --multiquery` every time the stack starts. All statements use `CREATE … IF NOT EXISTS`, so re-runs are safe. The `orqentra-store` service waits for `clickhouse-init` to complete before starting.

To reset all local ClickHouse data (destructive):

```bash
docker compose down
docker volume rm docker_clickhouse_data
docker compose up -d
```

---

## External Services (Not in Docker Compose)

These are used from sandboxed dev accounts — never from local containers:

| Service | Purpose | How to use locally |
|---------|---------|-------------------|
| Pinecone | Vector store | Free-tier dev index — set `PINECONE_API_KEY` in `.env` |
| Neo4j AuraDB | Graph database | Free-tier dev instance — set `NEO4J_URI` + credentials in `.env` |
| Claude API | AI (RCA, enrichment) | Personal dev API key — set `CLAUDE_API_KEY` in `.env` |

---

## Security Notes

- All passwords in `.env` are local-dev only. Never use production values.
- `.env` is in `.gitignore`. Never commit it.
- The `:?` syntax in `docker-compose.yml` causes Docker to fail-fast if a
  required variable is missing from `.env` — this is intentional.
- Connector credentials are stored in Vault references in production.
  Vault is not in the local dev stack — use `.env` variables for dev only.

---

## Build Step

This is **Build Step 2** per `/docs/02_BUILD_ORDER.md`.

Next step: **Build Step 3** — IAM service, organizations, roles, tenant plans, quotas.

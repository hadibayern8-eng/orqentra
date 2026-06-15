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

# 3. Build and start the full stack (infra + pipeline services)
docker compose up -d --build

# 4. Verify all services are healthy
docker compose ps

# 5. (Optional) Start browser UIs
docker compose --profile tools up -d
#   Kafka UI  → http://localhost:8080
#   pgAdmin   → http://localhost:5050
```

The first `--build` compiles all six NestJS pipeline services inside Docker.
Subsequent restarts without code changes can use `docker compose up -d` (no rebuild needed).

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
All other pipeline services communicate exclusively via Kafka.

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

# Local Pipeline Integration Test Guide

Verified end-to-end path: Odoo ERP mock event → orqentra-ingest → orqentra-validate → orqentra-resolve → orqentra-classify → orqentra-enrich → `orqentra.normalized.events` → orqentra-store → ClickHouse `orqentra.events`

---

## 1. Prerequisites

- Docker Desktop running
- Node.js 20+ and pnpm installed
- Working directory: `e:\orqentra`
- All service `.env` files populated (copy from `.env.example` and set the values below)

---

## 2. Start the Full Stack

Build and start the full stack (infra + all six pipeline services). The canonical script
resolves its own paths, so it can be run from any directory:

```powershell
# First time only (or after changing pipeline service code): build the images
docker compose --profile vault-persistent -f <repo>\infra\docker\docker-compose.yml build

# Start and verify the stack
<repo>\scripts\start-local-stack.ps1
```

Use the script rather than a bare `docker compose up -d`: a plain `up -d` does not start the
durable `orqentra-vault-persistent` (it is behind the `vault-persistent` profile and is the
connector-runtime Vault since the Phase C cutover), and it cannot detect a service left in the
`created` state — which `restart: unless-stopped` will never recover, because that policy only
restarts containers that previously ran.

> **`orqentra-ingest` is authenticated (Item 12).** Its container is created only by
> `.\scripts\ingest-runtime.ps1 -Action activate`, which applies the
> `infra/docker/docker-compose.ingest-auth.yml` overlay and injects IAM's public key, the issuer and
> the `orqentra_ingest` database password (from its DPAPI store) — the base compose file alone does
> not configure authentication, and ingest refuses to start without it. `start-local-stack.ps1`
> `docker start`s an existing ingest container with its recorded configuration; if the container is
> absent, or must be recreated, run `-Action activate` (check with `-Action status`).

The script is **state-first**: it inspects each container and does the least possible. A
service that is already running and healthy receives **no** command at all; a `created` or
stopped container is brought up with `docker start`, preserving its existing configuration;
only a genuinely absent service is created, via `docker compose up -d --no-recreate`. An
**unhealthy** container is reported and fails the run — it is never auto-restarted. This
matters because `docker compose up` is a converge verb that recreates containers whose
configuration has drifted; using it as a start verb destructively replaced healthy
infrastructure during testing.

It reports the durable Vault's seal state without ever unsealing it, and never manages the
disposable dev-mode Vault.

Exit codes: `0` ready · `1` a required service failed or Vault is uninitialized · `2` stack is
up but Vault is sealed (run the operator unseal workflow).

Wait for all containers to be healthy:

```powershell
docker compose ps
```

Expected running containers:

| Container | Purpose | Port |
|---|---|---|
| `orqentra-postgres` | PostgreSQL 16 | 5433 (host) |
| `orqentra-redis` | Redis 7 (password required) | 6379 |
| `orqentra-kafka` | KRaft Kafka broker | 29092 (external) |
| `orqentra-kafka-init` | Topic initialiser — exits 0 after run | — |
| `orqentra-clickhouse` | ClickHouse 24 | 8123, 9000 |
| `orqentra-ingest` | HTTP ingest endpoint | 3001 |
| `orqentra-validate` | Raw event validator | 3002 |
| `orqentra-resolve` | Entity resolver | 3003 |
| `orqentra-classify` | Event classifier | 3004 |
| `orqentra-enrich` | Graph enrichment | 3005 |
| `orqentra-store` | Normalized event → ClickHouse sink | 3006 |

Optional UI containers (start with `--profile tools`):

```powershell
docker compose --profile tools up -d
# Kafka UI  → http://localhost:8080
# pgAdmin   → http://localhost:5050
```

**Tail service logs:**

```powershell
docker compose logs -f orqentra-ingest
docker compose logs -f orqentra-validate
docker compose logs -f orqentra-resolve
docker compose logs -f orqentra-classify
docker compose logs -f orqentra-enrich
docker compose logs -f orqentra-store
```

---

## 2a. Starting IAM, API and the Dashboard (Daily Development)

`start-local-stack.ps1` above brings up Docker infrastructure only. For day-to-day work on the
API, IAM, or the dashboard, the canonical procedure is one command:

```powershell
# Start Docker Desktop first if it is not already running
cd e:\orqentra
.\scripts\start-local-dev.ps1
```

This checks Docker, unseals Vault if needed, starts IAM, starts the API, and starts the
dashboard dev server — in that order, each with only the credentials it needs. Stop everything
it started with:

```powershell
.\scripts\stop-local-dev.ps1
```

**The one remaining human action.** Whenever a fresh Vault IAM runtime token is needed —
practically, whenever Vault was sealed *or* the previous token is no longer held in this
session's environment (it is deliberately never cached to disk) — the script pauses at a real
`Type CONFIRM to proceed` prompt from `bootstrap-local.ps1 -Action mfa-transit`. Nothing else in
this procedure requires interactive input. If the session is non-interactive (declined, or stdin
closed), the script fails closed and prints the exact command to run by hand.

**Logs.** Each service writes to `logs\local-dev\<name>.out.log` and `<name>.err.log` (`iam`,
`api`, `frontend`). Tail one with:

```powershell
Get-Content logs\local-dev\iam.out.log -Tail 20 -Wait
```

**What `stop-local-dev.ps1` does NOT touch.** Only the three processes `start-local-dev.ps1`
launched (IAM, API, dashboard). Docker infrastructure — Postgres, Redis, Vault, Kafka,
ClickHouse, the pipeline services — keeps running; stop it separately if you actually want it
down.

**If Vault is sealed or uninitialized**, `start-local-dev.ps1` reports it and points at the exact
operator command (`-Action unseal` / `-Action init`) rather than guessing. A durable
(Raft-backed) Vault always restarts sealed — there is no auto-unseal — so this is expected after
a machine restart or a Vault container restart.

**The API's legacy PostgreSQL credential** (`%USERPROFILE%\.orqentra-pg-api.xml`) is now loaded
automatically by the startup script; it is no longer necessary to decrypt it by hand.

**Normal local development always targets exactly the `orqentra` database.** The script refuses
to start against anything else — see `scripts/lib/db-target-guard.ps1`.

**`run-iam-local.ps1` and `run-api-local.ps1` are lower-level, single-service launchers**, still
useful for starting one service in isolation or against a deliberate disposable/test database
(via their own `-AllowNonDevDatabase` switch — never used by `start-local-dev.ps1`). They are not
the canonical daily procedure; `start-local-dev.ps1` is.

---

## 3. Required Kafka Topics

`kafka-init` now creates all pipeline topics automatically as part of `docker compose up -d`. No manual topic creation is required.

### 3.1 Topics created automatically by `kafka-init`

All topics below exist after `docker compose up -d` and `orqentra-kafka-init` exits 0:

- `orqentra.raw.events.erp` / `.collaboration` / `.security` / `.infrastructure` / `.industrial`
- `orqentra.pipeline.validated`
- `orqentra.pipeline.resolved`
- `orqentra.pipeline.classified`
- `orqentra.normalized.events`
- `orqentra.dlq.ingest` / `orqentra.dlq.pipeline` / `orqentra.dlq.ai`
- `orqentra.ai.anomalies` / `.correlations` / `.forecasts`
- `orqentra.notifications.dispatch` / `orqentra.realtime.broadcast`
- `orqentra.connector.health` / `orqentra.system.audit`

`kafka-init` uses `--if-not-exists` — re-running it is safe and idempotent.

To re-run `kafka-init` after a volume wipe (`docker compose down -v`):

```powershell
cd e:\orqentra\infra\docker
docker compose up kafka-init
```

### 3.2 Verify all required topics exist

```powershell
docker exec orqentra-kafka kafka-topics --bootstrap-server kafka:9092 --list
```

Minimum required topic set for the pipeline test:

```
orqentra.raw.events.erp
orqentra.pipeline.validated
orqentra.pipeline.resolved
orqentra.pipeline.classified
orqentra.normalized.events
orqentra.dlq.pipeline
```

If any are missing, check the init log and re-run:

```powershell
docker logs orqentra-kafka-init
docker compose up kafka-init
```

---

## 4. Service Environment Variables

All five pipeline services are now Dockerized. Their environment variables are configured in `infra/docker/docker-compose.yml` — no per-service `.env` files are needed when running via Docker Compose.

The `REDIS_PASSWORD` is the only value injected from `infra/docker/.env` at runtime. It must match `REDIS_PASSWORD` in that file.

**Exception — `orqentra-ingest`:** its mandatory `JWT_PUBLIC_KEY`, `JWT_ISSUER` and `POSTGRES_*` settings (`POSTGRES_USER` is always `orqentra_ingest`) are NOT in `docker-compose.yml` or `.env`; `scripts/ingest-runtime.ps1 -Action activate` supplies them through `docker-compose.ingest-auth.yml` (see §2).

**Kafka broker address inside Docker:** The pipeline services use `KAFKA_BROKERS=kafka:9092` (Docker internal listener). They do **not** use `localhost:29092`.

---

### Alternative: running services on the Windows host

If you want to run any service with `pnpm run start:dev` instead of Docker (e.g. for fast iteration with hot-reload), create a `.env` in the service directory with the host-facing values:

```env
# Use this only when running the service on the Windows host (not in Docker)
KAFKA_BROKERS=localhost:29092   # EXTERNAL listener — only valid on the Windows host
REDIS_HOST=localhost            # Redis port 6379 mapped to Windows host
```

All other vars (PORT, NODE_ENV, KAFKA_CLIENT_ID, topic names, thresholds) are identical to what docker-compose.yml sets. See Section 4 in the previous version of this guide for the full per-service listing, or inspect `infra/docker/docker-compose.yml` directly.

---

## 5. Service Startup

All pipeline services start automatically as part of the stack start in Section 2 (`start-local-stack.ps1`; `orqentra-ingest` in its authenticated configuration from `ingest-runtime.ps1 -Action activate`). No separate terminals are needed.

Expected startup log per service (visible via `docker compose logs -f`):

| Service | Port | Log line |
|---|---|---|
| orqentra-ingest | 3001 | `orqentra-ingest listening on port 3001` |
| orqentra-validate | 3002 | `orqentra-validate listening on port 3002` |
| orqentra-resolve | 3003 | `orqentra-resolve listening on port 3003` |
| orqentra-classify | 3004 | `orqentra-classify listening on port 3004` |
| orqentra-enrich | 3005 | `orqentra-enrich listening on port 3005` |
| orqentra-store | 3006 | `NormalizedConsumer subscribed to orqentra.normalized.events` |

Services depend on `kafka-init` completing (`service_completed_successfully`) before starting, so topics are guaranteed to exist when consumers connect. `orqentra-validate` and `orqentra-resolve` additionally wait for Redis to be healthy. `orqentra-store` additionally waits for ClickHouse to be healthy.

**Alternative: on-host start (hot-reload dev mode)**

`orqentra-ingest` is not part of the on-host option: it refuses to start without `JWT_PUBLIC_KEY`,
`JWT_ISSUER` and `POSTGRES_HOST/PORT/DB/USER/PASSWORD` (`POSTGRES_USER` must be `orqentra_ingest`),
and the supported way to supply them is the container started by
`.\scripts\ingest-runtime.ps1 -Action activate` (§2). IAM and the API (which dispatches connector
events to ingest) are started with `.\scripts\start-local-dev.ps1` (§2a).

```powershell
# Terminal 1 — validate
cd e:\orqentra
pnpm --filter "./services/orqentra-validate" run start:dev

# Terminal 2 — resolve
pnpm --filter "./services/orqentra-resolve" run start:dev

# Terminal 3 — classify
pnpm --filter "./services/orqentra-classify" run start:dev

# Terminal 4 — enrich
pnpm --filter "./services/orqentra-enrich" run start:dev
```

When running on-host, set `KAFKA_BROKERS=localhost:29092` and `REDIS_HOST=localhost` in each service `.env`.

---

## 6. Open a Normalized Events Consumer

Open a terminal watching the final output topic **before** sending the test event so you capture it live:

```powershell
docker exec -it orqentra-kafka kafka-console-consumer `
  --bootstrap-server kafka:9092 `
  --topic orqentra.normalized.events `
  --from-beginning `
  --property print.timestamp=true
```

> **Note on `--from-beginning`:** This replays all messages ever written to the topic, which may include events from previous test runs. For a clean live watch, omit `--from-beginning` (only new messages will appear). Alternatively keep `--from-beginning` and identify your event by searching for the `event_id` returned by orqentra-ingest in the HTTP response.

Leave this running throughout the test. Each successfully processed event prints one JSON line.

---

## 7. Send an Odoo ERP Test Event (through a connector sync)

### 7.1 What this request represents

The body sent to orqentra-ingest is a **raw connector event** — it is not yet normalized. It represents what the Odoo connector produces after reading and mapping a `sale.order` record from the Odoo API:

1. The **Odoo connector** reads a `sale.order` from the Odoo API.
2. The connector maps and cleans the record into a flat payload.
3. The connector's raw-event dispatcher in `orqentra-api` obtains an organization-scoped service token from `orqentra-iam` and sends the mapped event to `POST http://localhost:3001/v1/events` with `Authorization: Bearer <token>`.
4. **orqentra-ingest** verifies the token, checks that the body's `organization_id` equals the token's organization and that the connector exists in that organization, is enabled and has the same `source_system`, then assigns an `event_id` and `source_idempotency_key`, and publishes to `orqentra.raw.events.erp`.
5. The pipeline then validates, resolves, classifies, and enriches the event across four stages.
6. The final normalized UES event is produced on `orqentra.normalized.events`.

The `payload` field contains two kinds of data:

- **Mapped Odoo fields** — business data from the `sale.order` record (`order_name`, `amount_total`, `partner_name`, `state`, `date_order`).
- **Connector metadata** — underscore-prefixed hint fields the Odoo connector adds to guide downstream classification (`_source_event_type`, `_source_record_id`, `_source_record_model`, `_category`, `_subcategory`, `_preliminary_severity`, `_entities`). Pipeline stages may read these as hints. They are preserved inside `payload` for auditability.

orqentra-ingest does **not** inspect or normalize the payload — it passes it through opaquely.

### 7.2 Run a connector sync through orqentra-api (the supported path)

`orqentra-ingest` accepts an event only with an IAM service token for the event's organization, and
that token is acquired by `orqentra-api`'s raw-event dispatcher — never by hand. So the test event is
produced by running a real connector sync, not by posting to ingest directly. Prerequisites: IAM and
the API running (`.\scripts\start-local-dev.ps1`, §2a), the authenticated ingest container running
(`.\scripts\ingest-runtime.ps1 -Action status`, §2), and a registered, **enabled** connector in your
organization (for example an Odoo connector with its credential configured).

Sign in through the dashboard (or IAM's `/auth/login`) as a user with connector **operate**
permission to obtain a user access token, exactly as in §10.2, then:

```powershell
$headers     = @{ Authorization = "Bearer $accessToken" }
$connectorId = "<your connector id>"   # from GET http://localhost:5000/v1/connectors

$sync = Invoke-RestMethod `
    -Uri "http://localhost:5000/v1/connectors/$connectorId/sync" `
    -Method POST `
    -Headers $headers

$sync | ConvertTo-Json -Depth 5
```

The organization comes from your access token and `source_system` from the persisted connector row;
the request carries neither. Only new or changed source records are dispatched, so a second run with
no upstream change publishes nothing.

### 7.3 Expected result

The sync response reports `run_id`, `records_fetched`, `events_published`, `duplicates_skipped` and
`failed_records`. Each published event was acknowledged by ingest with exactly `202 Accepted`
(`event_id` + `source_idempotency_key`), which the dispatcher consumes. Identify your events in the
consumer output (Section 6) by `organization_id`, `source_system` and `event_time`.

**Negative check — anonymous ingest is refused.** A direct request without a token must fail:

```powershell
try {
    Invoke-WebRequest -Uri "http://localhost:3001/v1/events" -Method POST `
        -ContentType "application/json" -Body '{}' -UseBasicParsing | Out-Null
    Write-Host "UNEXPECTED: anonymous request was accepted" -ForegroundColor Red
}
catch {
    $r = $_.Exception.Response
    "{0} / WWW-Authenticate: {1}" -f [int]$r.StatusCode, $r.Headers['WWW-Authenticate']
}
# Expected: 401 / WWW-Authenticate: Bearer   (body: {"statusCode":401,"message":"Unauthorized"})
```

Never copy a service-principal secret or a service token into a shell, script or document to call
ingest directly; there is no supported manual path and no auth-bypass setting. The full
`POST /v1/events` status contract (401 authentication, 400 validation, 403 binding refusal, 503
binding database unavailable, 202 acknowledgement) is in `docs/05_API_SPEC.md`.

---

## 8. Expected Normalized Event on `orqentra.normalized.events`

After ~1–3 seconds the consumer terminal should print a JSON message. Identify it by `organization_id`, `source_system` and `event_time` (Section 7.3). Key fields to verify — the values below illustrate an Odoo `sale.order` event; yours reflect your organization and the records your connector fetched:

| Field | Expected value |
|---|---|
| `event_id` | the UUID orqentra-ingest assigned (returned to the dispatcher in its 202) |
| `schema_version` | `"1.0.0"` |
| `organization_id` | `"00000000-0000-0000-0000-000000000001"` |
| `source_category` | `"erp"` |
| `source_system` | `"odoo"` |
| `source_raw` | `"SO/2026/<orderNo>"` |
| `category` | `"operational"` |
| `subcategory` | `"logistics"` |
| `preliminary_severity` | `"info"` |
| `classified_route` | `"bulk"` |
| `entity_resolution_status` | `"resolved"` / `"new"` / `"unresolved"` |
| `entities` | array — populated if Acme Corp matched a canonical entity |
| `payload.order_name` | `"SO/2026/<orderNo>"` — the raw Odoo field, passed through |
| `payload._entities[0].canonical_id` | `"odoo:partner:42"` — preserved from connector metadata |

> **What the normalized event is NOT:** The `payload` in the UES event still contains the raw Odoo fields (`order_name`, `partner_name`, etc.) and the connector metadata (`_category`, `_entities`, etc.) as-is — they are preserved for auditability and downstream AI processing. Pipeline stages may read the underscore-prefixed fields as hints but do not strip them. The UES envelope fields (`category`, `preliminary_severity`, `entities`) are what the pipeline stages assigned during normalization.

The event is valid as long as it appears on `orqentra.normalized.events` with `source_category: "erp"` and no AJV errors in the orqentra-enrich log.

---

## 9. Verify Event Written to ClickHouse

After sending the test event (Section 7), the normalized event appears on `orqentra.normalized.events`. orqentra-store consumes it, holds it in its 60-second join window (waiting for an anomaly score that won't arrive in a plain pipeline test), then writes it to ClickHouse after the join window expires.

**Wait ~60–65 seconds** after the normalized event appears, then run:

```powershell
# Count rows written by this test run
curl -s "http://localhost:8123/" `
  --get `
  --data-urlencode "user=orqentra_dev" `
  --data-urlencode "password=<your CLICKHOUSE_PASSWORD from infra/docker/.env>" `
  --data-urlencode "database=orqentra" `
  --data-urlencode "query=SELECT count() FROM orqentra.events"
```

Or using a Docker exec directly (no credentials needed from the host):

```powershell
docker exec orqentra-clickhouse clickhouse-client `
  --user orqentra_dev `
  --password "<your CLICKHOUSE_PASSWORD>" `
  --database orqentra `
  --query "SELECT count() FROM orqentra.events"
```

Expected output: `1` (or more if you have sent multiple test events).

**Inspect the stored event:**

```powershell
docker exec orqentra-clickhouse clickhouse-client `
  --user orqentra_dev `
  --password "<your CLICKHOUSE_PASSWORD>" `
  --database orqentra `
  --query "SELECT event_id, organization_id, source_system, source_category, category, subcategory FROM orqentra.events ORDER BY ingestion_time DESC LIMIT 5 FORMAT PrettyCompact"
```

Expected values: `source_system=odoo`, `source_category=erp`, `category=operational`, `subcategory=logistics`.

> **Note:** `join_complete` is a `StoredEvent` interface field used internally by orqentra-store during the join window. It is intentionally excluded from the `orqentra.events` ClickHouse schema — do not include it in SELECT queries.

**Verify orqentra-store logs show the batch write:**

```powershell
docker compose logs orqentra-store | Select-String "Batch inserted"
```

Expected log line (JSON):
```json
{"msg":"Batch inserted to ClickHouse","table":"orqentra_events","count":1}
```

---

## 10. Query Events via orqentra-api (Optional)

Once an event is stored in ClickHouse, you can read it through the .NET REST API.

### 10.1 Start orqentra-api

Use the canonical startup procedure — see [§2a](#2a-starting-iam-api-and-the-dashboard-daily-development):

```powershell
.\scripts\start-local-dev.ps1
```

This also starts IAM, which the queries below need for a Bearer token anyway. A bare
`dotnet run` against the project will NOT work: the API refuses to start without its Vault
runtime token and JWT verification key, neither of which `dotnet run` supplies (see
`scripts/run-api-local.ps1`, which `start-local-dev.ps1` calls). The API binds to
`http://localhost:5000` by default; Swagger UI is available at `http://localhost:5000/swagger` in
Development mode.

### 10.2 List recent events

Tenant endpoints require a Bearer token from `orqentra-iam` — in local dev too. There is no
anonymous read path and no `?organization_id=` parameter; the organization comes from the token's
`org` claim. Sign in through the dashboard (or call IAM's `/auth/login`) to obtain one.

```powershell
$headers = @{ Authorization = "Bearer $accessToken" }
Invoke-RestMethod "http://localhost:5000/v1/events?limit=10" -Headers $headers
```

Or with curl:

```bash
curl -s -H "Authorization: Bearer $ACCESS_TOKEN" \
  "http://localhost:5000/v1/events?limit=10" | python -m json.tool
```

> **Note:** ClickHouse rows written before the V018 seed migration (when `organization_id` was the string `org-integration-test-001`) will not appear in this query. The UUID `00000000-0000-0000-0000-000000000001` is now the canonical local dev org identifier. Old rows can be found via direct ClickHouse queries filtering on `organization_id = 'org-integration-test-001'`.

**Expected response shape:**
```json
{
  "data": [
    {
      "event_id": "8ef1c1d5-0c05-4253-a48b-e7eb3d21fdbf",
      "organization_id": "00000000-0000-0000-0000-000000000001",
      "source_system": "odoo",
      "source_category": "erp",
      "category": "operational",
      "subcategory": "logistics",
      "payload": { "order_name": "S00001" },
      "entities": []
    }
  ],
  "meta": { "request_id": "...", "timestamp": "...", "api_version": "1", "organization_id": null },
  "pagination": null,
  "errors": []
}
```

### 10.3 Get a single event by ID

```powershell
$eventId = "8ef1c1d5-0c05-4253-a48b-e7eb3d21fdbf"
Invoke-RestMethod "http://localhost:5000/v1/events/$eventId" -Headers $headers
```

`payload` and `entities` are returned as parsed JSON objects/arrays, not strings.

### 10.4 Run orqentra-api tests

```powershell
dotnet test services/orqentra-api/OrqentraApi.sln
```

Tests use an in-memory event repository — no Docker or ClickHouse connection needed.

---

## 11. Common Errors and Fixes

### 10.1 `Get-Date -AsUTC` not supported

**Error:** PowerShell 5.1 (Windows PowerShell) does not have the `-AsUTC` flag on `Get-Date`.

**Fix:** Use `[System.DateTime]::UtcNow` instead:

```powershell
# Wrong (PowerShell 7+ only)
$eventTime = (Get-Date -AsUTC).ToString("yyyy-MM-ddTHH:mm:ss.fffZ")

# Correct (works on PowerShell 5.1)
$eventTime = [System.DateTime]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ")
```

---

### 10.2 Missing pipeline inter-stage topics

**Error in service log:** `KafkaJSProtocolError: This server does not host this topic-partition` or consumer hangs silently after startup.

**Root cause (historical):** Earlier versions of `kafka-init` created `orqentra.validated.events`, `orqentra.resolved.events`, and split classified topics instead of the pipeline-namespaced names the services consume. This mismatch has been corrected — `kafka-init` now creates the full accepted topic set automatically.

**Fix:** Verify `orqentra-kafka-init` exited 0. If topics are missing after a volume wipe, re-run init:

```powershell
cd e:\orqentra\infra\docker
docker logs orqentra-kafka-init
docker compose up kafka-init
```

---

### 10.3 `source_category` enum mismatch in orqentra-enrich

**Error in orqentra-enrich log:** `/source_category must be equal to one of the allowed values`

**Root cause (historical):** `contracts/universal-event-schema.json` had stale enum values `["business_system", "industrial_system", "it_infrastructure"]`. This was fixed in the session that produced this guide.

**Current correct enum in `contracts/universal-event-schema.json`:**

```json
"enum": ["erp", "collaboration", "security", "infrastructure", "industrial"]
```

**If you see this error now:** Verify the schema file has the correct enum and rebuild shared-types:

```powershell
pnpm --filter "./packages/shared-types" build
pnpm --filter "./services/orqentra-enrich" run start:dev
```

---

### 10.4 NestJS module DI error on startup

**Error:** `Nest can't resolve dependencies of KafkaConsumerService (?). Please make sure that the argument <ServiceName> at index [0] is available in the KafkaModule context.`

**Root cause:** `KafkaModule` in each service provides `KafkaConsumerService` (which injects the feature business service) but was not importing the feature module. NestJS DI is module-scoped — declaring a provider in `AppModule` does not make it visible inside a separate module.

**Fix pattern** (applied to all four pipeline services):

```typescript
// services/<service>/src/kafka/kafka.module.ts
@Global()
@Module({
  imports: [FeatureModule],   // <-- this import was missing
  providers: [KafkaProducerService, KafkaConsumerService],
  exports: [KafkaProducerService],
})
export class KafkaModule {}
```

| Service | Feature module to import |
|---|---|
| orqentra-validate | `ValidationModule` |
| orqentra-resolve | `ResolutionModule` |
| orqentra-classify | `ClassificationModule` |
| orqentra-enrich | `EnrichModule` |

---

### 10.5 Redis `WRONGPASS` or `NOAUTH` on orqentra-validate startup

**Error:** `ReplyError: WRONGPASS invalid username-password pair` or `NOAUTH Authentication required`

**Root cause:** The Redis container is started with `--requirepass` (password from `.env`). The service `.env` must set `REDIS_PASSWORD` to the same value.

**Fix:** Ensure `services/orqentra-validate/.env` and `services/orqentra-resolve/.env` both have:

```env
REDIS_PASSWORD=12345
```

The value must match `REDIS_PASSWORD` in `infra/docker/.env`.

---

### 10.6 Event silently deduped on repeat runs

**Symptom:** the sync reports events published (orqentra-ingest acknowledged them with `202 Accepted`) but nothing appears on `orqentra.normalized.events`.

**Root cause:** orqentra-validate deduplicates events by `source_idempotency_key` (SHA-256 of source fields + payload). If `event_time` and `payload` are identical to a recent event, it is dropped.

**Fix:** Change or create a record in the source system before re-running the sync in Section 7, so the connector dispatches an event with a new `event_time` and payload — and therefore a different `source_idempotency_key`. (A sync with no upstream change dispatches nothing at all; its `duplicates_skipped` count shows this.)

---

## 11. Quick Reference

| What | Value |
|---|---|
| **Local dev org UUID** | `00000000-0000-0000-0000-000000000001` |
| **Local dev org slug** | `org-integration-test-001` (display name only — not a valid `organization_id`) |
| **Local dev connector UUID** | `a1b2c3d4-e5f6-7890-abcd-ef1234567890` |
| PostgreSQL host port | `5433` (native Windows postgres occupies 5432 — Docker maps to 5433) |
| Kafka external broker | `localhost:29092` |
| Kafka internal broker (Docker only) | `kafka:9092` |
| orqentra-api HTTP | `http://localhost:5000` (default dev port; exact port shown at startup) |
| orqentra-api Swagger | `http://localhost:5000/swagger` |
| orqentra-ingest HTTP | `http://localhost:3001/v1/events` (IAM service token required; anonymous → `401`) |
| Redis password (local dev) | set in `infra/docker/.env` → `REDIS_PASSWORD` |
| ClickHouse HTTP | `http://localhost:8123` |
| ClickHouse user | `orqentra_dev` (password from `infra/docker/.env` → `CLICKHOUSE_PASSWORD`) |
| ClickHouse events table | `orqentra.events` |
| Raw ERP topic | `orqentra.raw.events.erp` |
| Validated topic | `orqentra.pipeline.validated` |
| Resolved topic | `orqentra.pipeline.resolved` |
| Classified topic | `orqentra.pipeline.classified` |
| Normalized output topic | `orqentra.normalized.events` |
| DLQ topic | `orqentra.dlq.pipeline` |
| UES source_category values | `erp`, `collaboration`, `security`, `infrastructure`, `industrial` |
| UES schema file | `contracts/universal-event-schema.json` |
| UES TypeScript types | `packages/shared-types/src/universal-event.types.ts` |

---

## 12. Full Test Run Checklist

```
[ ] start-local-stack.ps1  — all containers started (never a bare `docker compose up -d --build`: it would recreate orqentra-ingest without its authenticated configuration, and ingest then refuses to start)
[ ] docker compose ps  — all 11 containers running or exited-0 (kafka-init)
[ ] kafka-init exited 0  — verify with: docker logs orqentra-kafka-init
[ ] Pipeline topics present (Section 3.2 verify command)
[ ] orqentra-ingest healthy  — curl http://localhost:3001/health
[ ] orqentra-validate healthy  — curl http://localhost:3002/health
[ ] orqentra-resolve healthy  — curl http://localhost:3003/health
[ ] orqentra-classify healthy  — curl http://localhost:3004/health
[ ] orqentra-enrich healthy  — curl http://localhost:3005/health
[ ] orqentra-store healthy  — curl http://localhost:3006/health
[ ] orqentra-store log shows: NormalizedConsumer subscribed to orqentra.normalized.events
[ ] kafka-console-consumer running on orqentra.normalized.events
[ ] ingest-runtime.ps1 -Action status — authenticated ingest configuration running
[ ] Anonymous POST :3001/v1/events refused — 401 + WWW-Authenticate: Bearer
[ ] Connector sync run via POST :5000/v1/connectors/{id}/sync — events_published >= 1
[ ] Normalized event appears on orqentra.normalized.events within 3 seconds
[ ] source_category = "erp" in normalized event
[ ] No AJV errors in orqentra-enrich log
[ ] Wait ~65 seconds for join window timeout
[ ] orqentra-store log shows: Batch inserted to ClickHouse count=1
[ ] ClickHouse query (Section 9) returns count >= 1
```

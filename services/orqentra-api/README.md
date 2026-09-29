# orqentra-api

**Layer:** Delivery  
**Language:** C# / .NET 8 (ASP.NET Core)  
**Replicas:** 3–20

## Responsibility

The primary REST API server. Serves all 112 tenant-facing REST endpoints plus 2 super-admin/provisioning endpoints (114 total). Also serves SSE streaming for the Executive AI Console via `Anthropic.SDK`.

WebSocket, SSE, and Agent gRPC are separate protocols served alongside the REST API and are not counted in the 114 REST endpoint total.

## Endpoint Groups

| Group | Count |
|-------|-------|
| Auth | 14 |
| Events | 13 |
| Dashboard & Health | 11 |
| AI & Intelligence | 15 |
| Connectors & Agents | 15 |
| Organizations & Users | 18 |
| Alerts & Notifications | 18 |
| Entities | 8 |
| **Total REST** | **112** |

## Key Behaviors

- Cache-aside on all reads: Redis → ClickHouse/PostgreSQL fallback
- All responses use the standard envelope: `{ data, meta, pagination, errors }`
- Cursor-based pagination for all list endpoints
- All POST requests accept `Idempotency-Key` header
- SSE streaming for Executive Console via `POST /v1/ai/query` with `stream: true`
- RBAC enforced on every endpoint via OPA policy at the gateway

## Primary Dependencies

- ClickHouse (event queries)
- PostgreSQL (org config, users)
- Redis (cache, health snapshots)
- Pinecone (semantic search, knowledge base)
- Anthropic SDK (Executive AI Console SSE)

## API Base URL

```
https://api.{region}.orqentraiq.io/v1
```

Regions: `me-south` (Bahrain) · `eu-west` (Frankfurt) · `us-east` (Virginia)

---

## Implemented Endpoints

### Events

| Method | Route | Auth | Description |
|--------|-------|------|-------------|
| `GET` | `/v1/events` | Optional (see below) | List recent events ordered by ingestion_time DESC |
| `GET` | `/v1/events/recent` | Optional (see below) | Alias for GET /v1/events |
| `GET` | `/v1/events/{id}` | Optional (see below) | Get single event by event_id (UUID) |

**Query parameters:**

| Parameter | Default | Max | Description |
|-----------|---------|-----|-------------|
| `limit` | 50 | 200 | Number of events to return. Values outside 1–200 are clamped. |
| `organization_id` | — | — | Dev/local fallback when no JWT Bearer token is present (see Auth below). |

**Response fields:**

| Field | Type | Notes |
|-------|------|-------|
| `event_id` | string (UUID) | |
| `organization_id` | string | |
| `event_time` | string | ClickHouse DateTime64 format: `"YYYY-MM-DD HH:mm:ss.SSS"` |
| `ingestion_time` | string | Same format; set automatically by ClickHouse at write time |
| `source_system` | string | e.g. `odoo`, `teams`, `crowdstrike` |
| `source_category` | string | `erp`, `collaboration`, `security`, `infrastructure`, `industrial` |
| `source_raw` | string \| null | Not stored in current schema — always null |
| `connector_id` | string (UUID) | |
| `department` | string \| null | Not stored in current schema — always null |
| `location` | string \| null | Not stored in current schema — always null |
| `category` | string | |
| `subcategory` | string | |
| `preliminary_severity` | string | |
| `final_severity` | string \| null | |
| `entity_resolution_status` | string \| null | Not stored in current schema — always null |
| `payload` | object | JSON-parsed ClickHouse String column |
| `entities` | array | JSON-parsed ClickHouse String column |

### Connectors

9 endpoints for connector registration, management, health, and logs. See source for details.

---

## Auth / Org Isolation

**Every tenant endpoint requires authentication**, reads and writes alike. An unauthenticated request is rejected with **401 before any tenant database work happens**. `/health` and `/health/ready` are the only deliberately anonymous endpoints.

The `org` claim in the token is the `organization_id`, and it is the **only** source of tenant identity. No endpoint accepts an `?organization_id=` parameter — a token holder cannot switch tenants by editing a URL, because there is nothing in the URL to edit. Results are filtered to the caller's org, with PostgreSQL RLS enforcing the boundary underneath.

There is **no development mode, environment, or configuration value** that relaxes this. The transitional `Auth:BypassSignatureValidation` escape hatch and the `?organization_id=` fallback were both deleted in IAM Batch C2 rather than defaulted off, so no configuration mistake can bring them back.

### JWT verification

Tokens are issued exclusively by **orqentra-iam** (RS256) and verified here with the matching **public** key. This service never holds private signing material and never mints tokens.

The API **refuses to start** without `Jwt:PublicKey` and `Jwt:Issuer` — an API that boots without usable authentication configuration is worse than one that will not boot, because it looks healthy while authenticating nobody correctly.

`scripts/run-api-local.ps1` supplies both from the local operator key store:

```powershell
. .\scripts\iam-jwt-keys.ps1 -Action status    # inspect (never prints key material)
. .\scripts\iam-jwt-keys.ps1 -Action init      # only if no key exists yet
.\scripts\run-api-local.ps1                    # loads the PUBLIC key automatically
```

---

## Running Locally

```powershell
# 1. Make sure the Docker pipeline stack is running (for ClickHouse)
#    cd e:\orqentra\infra\docker && docker compose up -d

# 2. Set required environment variables (or rely on appsettings.Development.json defaults)
$env:CLICKHOUSE_URL      = "http://localhost:8123"
$env:CLICKHOUSE_USERNAME = "orqentra_dev"
$env:CLICKHOUSE_PASSWORD = "12345"   # match CLICKHOUSE_PASSWORD in infra/docker/.env
$env:CLICKHOUSE_DATABASE = "orqentra"

# 3. Run the API
dotnet run --project services/orqentra-api/src/OrqentraApi/OrqentraApi.csproj

# Default port: https://localhost:7xxx / http://localhost:5xxx
# Swagger UI: http://localhost:<http-port>/swagger
```

### Environment Variables

| Variable | Default | Description |
|----------|---------|-------------|
| `CLICKHOUSE_URL` | `http://localhost:8123` | ClickHouse HTTP endpoint |
| `CLICKHOUSE_USERNAME` | `default` | ClickHouse user |
| `CLICKHOUSE_PASSWORD` | _(empty)_ | ClickHouse password |
| `CLICKHOUSE_DATABASE` | `orqentra` | ClickHouse database |
| `CLICKHOUSE_EVENTS_TABLE` | `events` | Events table name |
| `IamServiceToken__BaseUrl` | _(none — required)_ | `orqentra-iam` base address the connector dispatcher obtains ingest service tokens from (`POST /v1/auth/service-token`). Accepted: `https`, `http` to a loopback host, or `http` to exactly `orqentra-iam.<namespace>.svc.cluster.local` (Item 12) |
| `IamServiceToken__ClientId` | _(none — required)_ | The service principal's non-secret client id (local dev: `orqentra-api-connector-dispatch`) |
| `IamServiceToken__ClientSecret` | _(none — required)_ | The service principal's raw secret. **Environment only — never a tracked file**, never logged |

The three `IamServiceToken__*` values are validated at startup with no default: the API does not start
without them, because the connector dispatcher cannot reach `orqentra-ingest` without a service token.
Locally they are loaded from the out-of-repository DPAPI store (`scripts/ingest-service-principal.ps1`)
by `scripts/run-api-local.ps1`, which `scripts/start-local-dev.ps1` calls — so start the API through
those scripts rather than a bare `dotnet run`.

---

## Running Tests

```powershell
dotnet test services/orqentra-api/OrqentraApi.sln
```

Tests use `InMemoryEventRepository` (no ClickHouse connection needed). The `ApiWebApplicationFactory` wires the in-memory repository in place of the ClickHouse-backed one.

---

## Example API Calls

Every example needs a Bearer token from orqentra-iam. The organization comes from that token's
`org` claim, so no call names a tenant.

**List recent events:**
```powershell
$headers = @{ Authorization = "Bearer <access-token-from-iam>" }
Invoke-RestMethod "http://localhost:5000/v1/events?limit=10" -Headers $headers
```

**Get single event:**
```powershell
Invoke-RestMethod "http://localhost:5000/v1/events/8ef1c1d5-0c05-4253-a48b-e7eb3d21fdbf" -Headers $headers
```

**Without a token** every one of these returns `401` — there is no anonymous read path.

**Example response shape:**
```json
{
  "data": [
    {
      "event_id": "8ef1c1d5-0c05-4253-a48b-e7eb3d21fdbf",
      "organization_id": "org-integration-test-001",
      "event_time": "2026-06-10 17:04:48.604",
      "ingestion_time": "2026-06-10 17:05:00.123",
      "source_system": "odoo",
      "source_category": "erp",
      "source_raw": null,
      "connector_id": "a1b2c3d4-...",
      "department": null,
      "location": null,
      "category": "operational",
      "subcategory": "logistics",
      "preliminary_severity": "warning",
      "final_severity": null,
      "entity_resolution_status": null,
      "payload": { "order_name": "S00001", "order_id": "42" },
      "entities": [{ "type": "product", "canonical_id": "p-001" }]
    }
  ],
  "meta": {
    "request_id": "uuid",
    "timestamp": "2026-06-10T17:05:01Z",
    "api_version": "1",
    "organization_id": null
  },
  "pagination": null,
  "errors": []
}
```

---

## Status

**Build Step 4** (partial). Connectors and Events read are implemented. Remaining endpoints return `501 Not Implemented`.

Next: IAM service, organizations, roles, tenant plans, quotas (Build Step 3).

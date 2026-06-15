# 05 — API Specification

REST API design conventions and endpoint inventory for the Orqentra platform.

Full OpenAPI spec: `/contracts/openapi.yaml` (structural placeholder — complete spec generated from `orqentra-api` at Build Step 25).

Source: Section 13 of `/docs/Orqentra_Master_Documentation.md`.

---

## Protocols

| Protocol | Purpose | Base URL |
|----------|---------|---------|
| REST (HTTPS/JSON) | Synchronous request-response | `https://api.{region}.orqentraiq.io/v1` |
| WebSocket (WSS) | Bidirectional real-time | `wss://realtime.{region}.orqentraiq.io/v1` |
| SSE (HTTPS) | Server-to-client streaming | `https://stream.{region}.orqentraiq.io/v1` |
| Webhook Receiver (HTTPS POST) | Inbound events from source systems | `https://webhooks.{region}.orqentraiq.io/v1` |
| Agent gRPC (mTLS) | High-throughput infrastructure events | `orqentra-agent.{region}.orqentraiq.io:443` |

Regions: `me-south` (Bahrain) · `eu-west` (Frankfurt) · `us-east` (Virginia)

---

## Standard Response Envelope

Every REST response:

```json
{
  "data": {},
  "meta": {
    "request_id":      "req_uuid",
    "timestamp":       "2026-05-13T14:32:00.000Z",
    "api_version":     "1",
    "organization_id": "org_abc123"
  },
  "pagination": {
    "total": 1847, "limit": 50, "cursor": "eyJ...", "has_more": true
  },
  "errors": []
}
```

---

## Design Conventions

| Convention | Rule |
|-----------|------|
| Resource naming | Plural nouns, lowercase, hyphens: `/v1/alert-rules` |
| Pagination | Cursor-based only — stable for time-series data. Never offset-based. |
| Timestamps | ISO 8601 UTC always |
| IDs | UUID v4 lowercase with hyphens |
| Idempotency | All POST requests accept `Idempotency-Key` header |
| Versioning | Path-based `/v1/...` + `X-Orqentra-API-Version: 1` header |
| Error codes | Machine-readable codes from `/contracts/error-codes.md` |

---

## Authentication

| Token | Format | Expiry | Storage |
|-------|--------|--------|---------|
| Access Token | JWT RS256 | 15 minutes | Memory only — never localStorage |
| Refresh Token | Opaque (SHA-256 hashed) | 7 days sliding | HttpOnly Secure cookie |
| Machine Token | JWT RS256 | 1–730 days | Environment variable / Key Vault |
| Agent Certificate | X.509 mTLS | 1 year | Agent binary (pinned) |

---

## Endpoint Inventory

| Group | Count | Key Endpoints |
|-------|-------|--------------|
| Auth | 14 | `POST /v1/auth/login`, `POST /v1/auth/refresh`, `POST /v1/auth/logout`, MFA endpoints, SSO initiation |
| Events | 13 | `GET /v1/events`, `GET /v1/events/{id}`, `GET /v1/events/{id}/causal-chain`, `GET /v1/events/{id}/similar`, `PATCH /v1/events/{id}/resolve`, `GET /v1/events/stream` (SSE) |
| Dashboard & Health | 11 | `GET /v1/dashboard/health`, `GET /v1/dashboard/kpis`, `GET /v1/dashboard/forecasts`, `WSS /v1/realtime` |
| AI & Intelligence | 15 | `POST /v1/ai/rca` (202 async), `GET /v1/ai/forecasts`, `POST /v1/ai/query` (SSE streaming), `GET /v1/ai/knowledge` |
| Connectors & Agents | 15 | `POST /v1/connectors`, `GET /v1/connectors`, `POST /v1/connectors/{id}/test`, `GET /v1/connectors/{id}/logs`, `POST /v1/agents` |
| Organizations & Users | 18 | `POST /v1/users/invite`, `PATCH /v1/users/{id}/role`, `GET /v1/organizations/me`, `PATCH /v1/organizations/me/settings`, `POST /v1/organizations/me/plan/upgrade` |
| Alerts & Notifications | 18 | `POST /v1/alert-rules`, `GET /v1/alert-rules`, `POST /v1/alert-rules/{id}/test`, escalation chain management, delivery log |
| Entities | 8 | `GET /v1/entities`, `GET /v1/entities/{id}`, `GET /v1/entities/proposals`, `POST /v1/entities/proposals/{id}/approve`, `POST /v1/entities/proposals/{id}/reject` |
| **Total REST** | **112** | + 2 super-admin = 114 total |

---

## Role Permission Matrix

| Endpoint Group | Admin | Executive | Manager | Analyst | Employee |
|---------------|:-----:|:---------:|:-------:|:-------:|:--------:|
| GET /v1/events (all depts) | ✓ | ✓ | Own dept | ✓ | ✗ |
| POST /v1/ai/rca | ✓ | ✓ | ✓ | ✓ | ✗ |
| POST /v1/ai/query (console) | ✓ | ✓ | ✗ | ✗ | ✗ |
| GET /v1/dashboard/kpis | ✓ | ✓ | ✗ | ✗ | ✗ |
| POST /v1/connectors | ✓ | ✗ | ✗ | ✗ | ✗ |
| POST /v1/alert-rules | ✓ | ✗ | ✓ | ✗ | ✗ |
| GET /v1/audit-log | ✓ | ✓ | ✗ | ✗ | ✗ |

---

## Rate Limits by Tier

| Endpoint Group | Starter | Growth | Enterprise |
|---------------|---------|--------|-----------|
| General API (GET) | 100/min | 500/min | 2,000/min |
| Write operations | 20/min | 100/min | 500/min |
| AI endpoints | 5/min | 20/min | 100/min |
| Dashboard/health | 60/min | 300/min | Unlimited |
| WebSocket connections | 2 | 10 | 50 |

---

## WebSocket — Server to Client Messages

```json
{ "type": "event.new",          "payload": { /* OrqentraEvent */ }}
{ "type": "health.updated",     "payload": { /* OrgHealth */ }}
{ "type": "anomaly.detected",   "payload": { "entity_name": "Machine 3", "anomaly_score": 0.76 }}
{ "type": "correlation.formed", "payload": { "root_cause": "WAN1 failure", "confidence": 0.94 }}
{ "type": "forecast.updated",   "payload": { "probability": 0.74, "timeframe_days": 12 }}
```

---

## Gateway Flow

```
Client Request
    │
    ▼
API Gateway (Kong)
    ├── TLS 1.3 termination
    ├── JWT RS256 validation (15-min tokens)
    ├── OPA authorization (role + org + resource)
    ├── Rate limit check (per org, per endpoint, per tier)
    ├── Request ID injection
    ├── Audit log write (Kafka audit.log topic)
    └── Route to target microservice
```

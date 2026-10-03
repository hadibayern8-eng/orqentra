# Error Codes

Standard machine-readable error codes used across all Orqentra API responses and internal systems.

---

## Authentication & Authorization

| Code | HTTP Status | Description |
|------|------------|-------------|
| `AUTH_TOKEN_MISSING` | 401 | No Authorization header or cookie present |
| `AUTH_TOKEN_INVALID` | 401 | JWT signature invalid or malformed |
| `AUTH_TOKEN_EXPIRED` | 401 | Access token has expired — use refresh endpoint |
| `AUTH_REFRESH_INVALID` | 401 | Refresh token invalid or revoked |
| `AUTH_MFA_REQUIRED` | 403 | MFA not completed — TOTP required for this role |
| `AUTH_INSUFFICIENT_ROLE` | 403 | User role does not have permission for this resource |
| `AUTH_ORG_MISMATCH` | 403 | Request organization_id does not match token claims |

---

## Tenant & Quota

| Code | HTTP Status | Description |
|------|------------|-------------|
| `QUOTA_EVENT_LIMIT_EXCEEDED` | 429 | Daily event ingestion quota exhausted |
| `QUOTA_API_RATE_LIMIT` | 429 | API rate limit exceeded for this endpoint and tier |
| `QUOTA_CONNECTOR_LIMIT` | 402 | Connector count limit reached for current plan |
| `QUOTA_USER_LIMIT` | 402 | User seat limit reached for current plan |
| `ORG_NOT_FOUND` | 404 | Organization does not exist or has been deleted |
| `ORG_SUSPENDED` | 403 | Organization account is suspended |

---

## Connector & Ingestion

| Code | HTTP Status | Description |
|------|------------|-------------|
| `CONNECTOR_NOT_FOUND` | 404 | Connector ID does not exist for this org |
| `CONNECTOR_DISABLED` | 409 | A NEW emitting execution (sync, or a rebuild / force-republish backfill) was refused at admission because the connector's `enabled` is `false` — before any credential read, source call, run row or dispatch. D-SI-1 (APPROVED 2026-10-03; produced by `orqentra-api` since SI-3, 2026-10-04 — sync, legacy sync-now and both backfill routes; fixed message "This connector is disabled. Enable it before running a sync or backfill."). Status re-aimed from the never-produced 422: the request is well-formed and the connector's STATE conflicts with it, exactly like its H1b sibling `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE`. Never returned for another tenant's connector (that is 404). Ingest's internal `connector_disabled` binding refusal stays an opaque 403 and is unaffected. |
| `CONNECTOR_UNKNOWN_EVENT_TYPE` | 422 | Event type not declared in connector's event type contract |
| `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE` | 409 | A sync / backfill RUN was refused at admission, before any source work: the connector's stored `event_type_definitions` do not cover every event type the frozen run plan can emit (reason `missing_types`, `declaration_unusable` or `coverage_undeterminable`; the message lists only the missing catalog identifiers). Runtime Event-Type H1b. Since H1c also a `PUT /v1/connectors/{id}` whose supplied `event_type_definitions` would not cover what the connector's CURRENT NORMAL plan can emit: nothing is written (no field, generation, history, audit or health change). A concurrent declaration writer that committed first is the existing `CONFLICT` (409), not this code. Distinct from the per-event pipeline refusal `CONNECTOR_UNKNOWN_EVENT_TYPE`. |
| `CONNECTOR_CREDENTIAL_INVALID` | 422 | Vault credential reference failed to resolve or authenticate |
| `CONNECTOR_TEST_FAILED` | 422 | test_connection check returned unreachable or auth failure |
| `UNSUPPORTED_CONNECTOR_SOURCE` | 409 | Connector's persisted source_system has no registered adapter |
| `CONNECTOR_OPERATION_NOT_SUPPORTED` | 422 | Adapter exists but does not support the requested operation |
| `ODOO_LEGACY_CONFIGURATION_RETIRED` | 410 | Retired legacy Odoo configuration route (`GET /v1/connectors/odoo/config`, `POST /v1/connectors/odoo/configure`); configuration moved to `PUT /v1/connectors/{connectorId}/configuration`. Reads and writes nothing. |
| `INGEST_SCHEMA_INVALID` | 400 | Inbound event fails schema validation |
| `INGEST_DUPLICATE` | 200 | Event accepted but already processed (idempotent — returns 200, not error) |

---

## Entity Resolution

| Code | HTTP Status | Description |
|------|------------|-------------|
| `ENTITY_NOT_FOUND` | 404 | Canonical entity ID does not exist |
| `ENTITY_MERGE_CONFLICT` | 409 | Merge proposal conflicts with existing approved merge |
| `ENTITY_PROPOSAL_NOT_FOUND` | 404 | Merge proposal ID does not exist |

---

## AI & Intelligence

| Code | HTTP Status | Description |
|------|------------|-------------|
| `AI_RCA_NOT_READY` | 202 | RCA is still being generated — poll or subscribe via WebSocket |
| `AI_RCA_FAILED` | 500 | RCA generation failed — Claude API error or timeout |
| `AI_FORECAST_NOT_AVAILABLE` | 404 | No active forecast exists for the requested resource |
| `AI_CONSOLE_STREAM_ERROR` | 500 | Executive console SSE stream interrupted |

---

## Events

| Code | HTTP Status | Description |
|------|------------|-------------|
| `EVENT_NOT_FOUND` | 404 | Event ID does not exist for this org |
| `EVENT_RESOLVE_ALREADY_CLOSED` | 422 | Event is already in resolved or closed state |

---

## Validation

| Code | HTTP Status | Description |
|------|------------|-------------|
| `VALIDATION_REQUIRED_FIELD` | 400 | Required field is missing |
| `VALIDATION_INVALID_FORMAT` | 400 | Field value is in an invalid format |
| `VALIDATION_OUT_OF_RANGE` | 400 | Numeric value is outside the allowed range |
| `VALIDATION_INVALID_ENUM` | 400 | Value is not a valid member of the expected enum |

---

## System

| Code | HTTP Status | Description |
|------|------------|-------------|
| `INTERNAL_ERROR` | 500 | Unexpected internal error — request_id should be provided for investigation |
| `SERVICE_UNAVAILABLE` | 503 | Dependency unavailable (ClickHouse, Kafka, etc.) |
| `IDEMPOTENCY_KEY_CONFLICT` | 409 | Idempotency-Key used in a previous request with different body |
| `ENDPOINT_RETIRED` | 410 | Authenticated endpoint intentionally retired; the message names the documented replacement where one exists. Returned only after authentication and authorization succeed, and identically regardless of tenant data. |

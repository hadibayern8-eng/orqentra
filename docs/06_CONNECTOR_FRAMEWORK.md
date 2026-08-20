# 06 — Connector Framework

Every connector in Orqentra must implement the standard connector framework. No exceptions.

Source: Section 19.5 of `/docs/Orqentra_Master_Documentation.md`.

---

## The Core Rule

> New data sources must be added through the connector framework — not by changing the core ingestion, AI, dashboard, notification, or storage layers.

A new connector never requires changes to:
- AI engines
- Dashboard logic
- ClickHouse event table schema
- Notification engine
- Forecast engine
- Root cause correlation engine
- Universal Event Schema core fields
- Tenant lifecycle logic
- Existing connector implementations

If a new source has unique fields, those fields live inside the connector-specific `payload` object. The UES envelope is fixed.

---

## How to Add a New Data Source

1. Create a connector package in `/connectors/{system-name}/`
2. Register the connector for a tenant via `POST /v1/connectors`
3. Define connector type and category
4. Configure authentication — store credentials in Vault only
5. Declare all supported event types in `event_type_definitions`
6. Define source-to-UES field mappings in `ues_mapping`
7. Define entity mapping rules
8. Configure transport mode: `polling`, `webhook`, or `grpc_stream`
9. Publish raw events only to `orqentra.raw.events.*` Kafka topics
10. The existing validation, normalization, enrichment, AI, and delivery pipeline handles everything else

---

## Required Framework Fields

See `/contracts/connector-contract.schema.json` for the full JSON Schema.

| Field | Required | Description |
|-------|---------|-------------|
| `connector_id` | Auto-assigned | UUID at registration |
| `connector_type` | Yes | `erp`, `collaboration`, `it_infrastructure`, `industrial` |
| `source_system` | Yes | Human-readable name (e.g., `odoo`, `siemens_s7`) |
| `auth_method` | Yes | `oauth2`, `api_key`, `basic`, `mtls`, `saml` |
| `credential_ref` | Yes | Vault path — never the credential value |
| `transport_mode` | Yes | `polling`, `webhook`, `grpc_stream` |
| `polling_interval_sec` | If polling | Seconds between polls |
| `event_type_definitions` | Yes | Array of declared event types |
| `ues_mapping` | Yes | Source field → UES field mapping |
| `retry_policy` | Yes | Max retries, backoff, DLQ topic |
| `rate_limit_policy` | Yes | Max requests/min, burst ceiling |
| `organization_id` | Yes | Tenant that owns this connector |
| `enabled` | Yes | Boolean — can be disabled without deleting |

---

## Runtime Health Fields (maintained by orqentra-ingest)

| Field | Description |
|-------|-------------|
| `last_successful_sync_at` | Timestamp of last clean sync cycle |
| `last_error` | Last error message and timestamp |
| `health_status` | `healthy` / `degraded` / `failed` / `disabled` |
| `events_ingested_today` | Counter reset at midnight UTC |
| `consecutive_failures` | Triggers `degraded` at 3, `failed` at 10 |

---

## Connector Invariants

1. **Publish only to `orqentra.raw.events.*`** — never to normalized, AI, or delivery topics.
2. **Credentials retrieved from Vault at runtime** — never cached in memory beyond the current request.
3. **Implement `test_connection`** — validates credentials and reachability without producing events.
4. **Event types must be declared** before events of that type are accepted by `orqentra-validate`.
5. **Unique fields go in `payload`** — the UES envelope fields are fixed for all connectors.

---

## Transport Modes

### Polling

```
Timer fires every {polling_interval_sec}
  → Retrieve new records from source API (incremental where supported)
  → Map each record to UES via ues_mapping
  → Attach source_idempotency_key
  → POST to orqentra-ingest
```

### Webhook

```
Source system sends HMAC-signed HTTP POST to:
  https://webhooks.{region}.orqentraiq.io/v1/connectors/{connector_id}

orqentra-ingest:
  → Validates HMAC signature
  → Maps payload to UES
  → Publishes to raw.events
```

### gRPC Stream (Native Agent only)

```
Native Agent (Go binary, mTLS) opens bidirectional gRPC stream to orqentra-ingest
  → Streams events continuously
  → Backpressure managed at gRPC layer
  → mTLS certificate validated per agent registration
```

---

## Event Type Contract Declaration

Each event type must declare:

```json
{
  "event_type": "inventory_threshold",
  "default_category": "operational",
  "default_subcategory": "inventory",
  "default_severity": "warning",
  "default_ai_tags": ["inventory_risk"]
}
```

Events of types not in this list are rejected by `orqentra-validate` with `CONNECTOR_UNKNOWN_EVENT_TYPE` and written to the connector sync log.

---

## Generic Execution Contract (Phase A — implemented)

The framework fields above describe what a connector *is*. This section describes what a connector
can be *asked to do*, independent of source system. Implemented in
`services/orqentra-api/src/OrqentraApi/Connectors/Framework/`.

```
IConnectorAdapter                      generic execution surface
        ↑
OdooConnectorAdapter                   thin translation layer (reference adapter)
        │
        ├── OdooConnectorService       test connection, sync, config, history
        ├── OdooDiscoveryService       discovery, sync plan
        └── OdooBackfillService        backfill / rebuild events
```

### Adapter responsibility

An adapter exposes five operations — `TestConnectionAsync`, `DiscoverAsync`, `SyncAsync`,
`BackfillAsync`, `GetHealthAsync` — and declares which of them it genuinely implements. It owns
translation between the generic contract and its source system, and nothing else. It does not own
persistence, transport, or UES mapping.

### Capabilities

`ConnectorCapabilities` is a declared set, not an aspiration: `TestConnection`, `Discovery`, `Sync`,
`IncrementalSync`, `Backfill`, `Polling`, `Webhook`, `GrpcStreaming`. An operation whose capability
is not declared throws `ConnectorOperationNotSupportedException`. It never returns an empty success,
because a silent no-op is indistinguishable from "there was nothing to do".

A capability declared but not implemented also throws, naming the adapter — that combination is a
wiring bug, not a source-system limitation, and is reported as such.

Health is not capability-gated. Every connector has health.

### Adapter resolution

Identity is `connectors.source_system`, matched **exactly** (ordinal, case-sensitive). This is not a
new identity model — it is the one `OdooConnectorService`, `OdooBackfillService` and
`OdooSchedulerService` already dispatch on with `SourceSystem == "odoo"`.

- Unknown source system → `ConnectorAdapterNotFoundException`. There is no default adapter.
- Two adapters claiming one identity → `ConnectorAdapterRegistrationException`, so dispatch never
  depends on DI ordering.
- The registry holds adapters only. It holds no tenant data.

> **Known gap, recorded not worked around.** `source_system` is free text: no PostgreSQL CHECK
> constraint, and only `[Required][MinLength(1)]` on `RegisterConnectorRequest`, unlike
> `connector_type` / `auth_method` / `transport_mode` which carry `[AllowedValues]`. A registration
> storing `"Odoo"` or `"odoo "` would therefore match no adapter. Resolution fails explicitly rather
> than guessing; constraining registration against the registered adapter identities is Phase B work.

### Tenant context

Every operation takes a `ConnectorExecutionContext` carrying `OrganizationId`. That value must come
from an already-trusted source — a validated JWT `org` claim via `HttpContext.RequireOrganizationId()`,
or a trusted internal execution context. It must never be model-bound from a request body; the type
carries no binding attributes and is not part of any public request DTO. An empty organization throws.

There is no all-tenant execution path, and the framework offers no route around the cross-tenant
scheduler fence on `ListAllEnabledBySourceSystemAsync`.

### Credential boundary

Adapters receive tenant and connector identity — never credentials. Secrets are resolved inside the
adapter's own services through `connectors.credential_ref` → `ISecretStore` → Vault. No generic
contract carries a plaintext credential field, enforced by reflection in
`ConnectorContractSafetyTests`.

### Raw-event invariant

Unchanged and non-negotiable: adapters publish through the orqentra-ingest raw-event API. No adapter
produces to Kafka directly, writes ClickHouse, or bypasses UES validation. The Odoo adapter's only
constructor dependencies are the three Odoo services, so it has no independent path to either.

### Phase A limitations — what this does NOT yet provide

- **No generic persistence.** The `odoo_*` state/sync/discovery tables are unchanged and still
  Odoo-specific. Generic connector state comes after the abstraction is proven.
- **No generic API routes.** `/v1/connectors/odoo/*` remains the only connector surface and still
  returns the rich Odoo DTOs by calling the Odoo services directly, bypassing the adapter entirely.
- **No generic frontend.** The dashboard's connector screens remain Odoo-specific.
- **No data-driven mapping.** `event_type_definitions` and `ues_mapping` remain metadata/contracts;
  Odoo mapping stays code-driven. There is no DSL or interpreter.
- **No second connector.** The contract is proven against Odoo alone.
- **No cursor/checkpoint and no sync time range.** Deliberately omitted: the only existing adapter
  dedups on `(record id, write_date)` rather than a cursor, and takes no time range on sync. Backfill
  does take a time range, because that is genuinely supported.

---

## UES Field Mapping Example (Odoo)

```json
{
  "inventory_threshold": {
    "event_time":       "$.write_date",
    "source_raw":       "$.product_id.name",
    "department":       "$.location_id.name",
    "payload.metric":   "virtual_available",
    "payload.value":    "$.virtual_available",
    "payload.threshold":"$.reordering_id.product_min_qty",
    "payload.unit":     "units"
  }
}
```

Fields not in the mapping fall into the generic `payload` object.

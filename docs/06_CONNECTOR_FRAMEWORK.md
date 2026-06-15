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

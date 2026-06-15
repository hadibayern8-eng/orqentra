# orqentra-ingest

**Layer:** Ingestion  
**Language:** TypeScript / NestJS  
**Replicas:** 3–20 (scales on inbound event volume)

## Responsibility

Accepts raw events from all data source connectors and the Native Agent. Attaches the `source_idempotency_key`, validates org quotas, determines Kafka topic routing, and publishes to `orqentra.raw.events.*`.

This service is the single entry point for all event data. It does not validate, normalize, or enrich events — it queues them.

## Input Transport Modes

| Mode | Used By |
|------|---------|
| HTTP POST | Polling connectors (ERP, email, Jira) |
| HMAC-signed webhooks | Push connectors (Slack, Jira webhooks) |
| Bidirectional gRPC stream (mTLS) | Native Agent (high-throughput infrastructure events) |

## Key Behaviors

- Attaches `source_idempotency_key` = SHA-256 of `(source_system, connector_id, event_time, payload_hash)`
- Checks `orqentra:throttle:{org_id}` Redis flag — rejects with 429 if quota exceeded for the day
- Routes to org-specific or shared Kafka partitions based on tenant tier
- Does **not** write to any database; publishes to Kafka only
- Maintains `events_ingested_today` counter in Redis per connector

## Published Topics

- `orqentra.raw.events.*`

## Primary Dependencies

- Kafka (publish raw events)
- Redis (quota throttle flags, ingestion counters)
- PostgreSQL (connector registry read — event type contracts)

## Status

Structure placeholder. Implementation begins at Build Step 6 (connector framework) per `/docs/02_BUILD_ORDER.md`.

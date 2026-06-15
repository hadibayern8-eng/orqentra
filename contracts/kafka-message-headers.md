# Kafka Message Headers

Every Kafka message produced by any Orqentra service must include the following required headers.

---

## Required Headers

| Header | Type | Description | Example |
|--------|------|-------------|---------|
| `schema_version` | string | Version of the message schema | `"1.0"` |
| `organization_id` | string | Tenant identifier — enforced for isolation | `"org_abc123"` |
| `request_id` | UUID string | Injected at the gateway; traces through all services | `"req_550e8400-e29b-41d4-a716-446655440000"` |
| `service_name` | string | Name of the producing service | `"orqentra-ingest"` |
| `produced_at` | ISO 8601 UTC | Timestamp when this message was produced | `"2026-05-13T14:32:00.100Z"` |

---

## Optional Headers

| Header | Type | Description |
|--------|------|-------------|
| `event_type` | string | Event type for routing (e.g., `"order_created"`) |
| `connector_id` | UUID string | Connector that produced the original event |
| `correlation_id` | UUID string | Causal chain identifier |
| `retry_count` | integer string | Number of times this message has been retried (e.g., `"0"`) |

---

## Rules

1. `organization_id` must be present in every message. Services must enforce isolation on every database query using this header.
2. `request_id` is injected by the API gateway on inbound requests and propagated through all services in the same request path.
3. `schema_version` allows consumers to handle schema evolution — services should check and reject messages with incompatible versions.
4. Services discover each other via Kubernetes DNS — URLs are never hardcoded in message headers.
5. Kafka offset commits happen only after confirmed downstream processing — never pre-commit.

---

## Topic Naming Convention

```
orqentra.{stage}.{sub-topic}[.{qualifier}]
```

`{qualifier}` is used for:
- Connector type in raw event topics: `erp`, `collaboration`, `security`, `infrastructure`, `industrial`
- Classifier split in classified events: `priority` (full graph enrichment), `bulk` (no graph)
- Tenant dedication in Enterprise tier: `org_{id}` replaces `shared`

### Canonical topic list

```
# Ingestion
orqentra.raw.events.erp
orqentra.raw.events.collaboration
orqentra.raw.events.security
orqentra.raw.events.infrastructure
orqentra.raw.events.industrial
orqentra.raw.events.org_abc123        (Enterprise dedicated — replaces shared partition)

# Normalization pipeline
orqentra.validated.events
orqentra.resolved.events
orqentra.classified.events.priority
orqentra.classified.events.bulk

# Canonical UES stream
orqentra.normalized.events

# Intelligence
orqentra.ai.anomalies
orqentra.ai.anomaly_score_updates
orqentra.ai.correlations
orqentra.ai.forecasts

# Delivery
orqentra.alerts.outbound
orqentra.realtime.broadcast

# Internal / system
orqentra.enrich.backfill
orqentra.connector.health
orqentra.audit.log

# Dead letter queues
orqentra.ingest.dlq
orqentra.validate.dlq
orqentra.pipeline.dlq
orqentra.ai.dlq
orqentra.embedding.dlq
```

---

## Retention Policies

| Topic pattern | Retention | Notes |
|---------------|-----------|-------|
| `orqentra.raw.events.*` | 7 days | Per connector type |
| `orqentra.validated.events` | 3 days | |
| `orqentra.resolved.events` | 3 days | |
| `orqentra.classified.events.*` | 3 days | priority + bulk |
| `orqentra.normalized.events` | 30 days | |
| `orqentra.ai.anomalies` | 90 days | |
| `orqentra.ai.anomaly_score_updates` | 30 days | |
| `orqentra.ai.correlations` | 90 days | |
| `orqentra.ai.forecasts` | 365 days | |
| `orqentra.alerts.outbound` | 7 days | |
| `orqentra.realtime.broadcast` | 7 days | |
| `orqentra.enrich.backfill` | 7 days | |
| `orqentra.connector.health` | 7 days | |
| `orqentra.audit.log` | 7 years | Compliance — S3 sink required |
| `orqentra.*.dlq` | 30 days | All dead letter queues |

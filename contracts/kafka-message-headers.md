# Kafka Message Headers

Every Kafka message produced by any Orqentra service must include the following required headers.

---

## Required Headers

| Header | Type | Description | Example |
|--------|------|-------------|---------|
| `schema_version` | string | Version of the Kafka **envelope** (this header set) — exactly `"1"`. Not the UES body version: the final Universal Event body carries its own `schema_version` `"1.0.0"`. Never `"1.0"`. | `"1"` |
| `organization_id` | string | Tenant identifier — enforced for isolation. The header is `organization_id`, never `org_id`. | `"org_abc123"` |
| `request_id` | UUID string | Injected at the gateway; traces through all services | `"req_550e8400-e29b-41d4-a716-446655440000"` |
| `service_name` | string | The service that published **this record** — never a previous hop's name | `"orqentra-ingest"` |
| `produced_at` | ISO 8601 UTC | The time **this publication** was produced, minted by the publisher — never copied from event, source, processing or an earlier hop's time | `"2026-05-13T14:32:00.100Z"` |

---

### Pipeline producers (delivered)

The five normalization-pipeline producers emit all five required headers on their pipeline publication:

| Hop | Producer (`service_name`) | Service-specific optional headers |
|-----|---------------------------|-----------------------------------|
| raw | `orqentra-ingest` | `event_id` |
| validated | `orqentra-validate` | `event_id` |
| resolved | `orqentra-resolve` | `event_id`, `entity_resolution_status` |
| classified | `orqentra-classify` | `event_id`, `preliminary_severity`, `classified_route` |
| normalized | `orqentra-enrich` | `event_id`, `preliminary_severity`, `classified_route` |

This is pinned per producer by each service's producer spec and across all five by `scripts/test-pipeline-producer-headers.ps1`.

**Not yet delivered** (tracked debt — do not assume it):

- **Consumer verification.** No pipeline consumer yet verifies these headers: consumers read only `request_id` (with a generated fallback) and do not reject a missing or incompatible `schema_version` (Rule 3 below is the target, not current behaviour).
- **Header/body authority.** Downstream stages take `organization_id` from the message body; a header/body `organization_id` mismatch is not yet detected or rejected.
- **Request-ID hygiene.** `request_id` is not yet validated or normalized at the HTTP boundary, and its propagation from the API connector dispatcher is not yet guaranteed (Rule 2 below is the target, not current behaviour).
- **DLQ publications** do not yet carry `service_name`/`produced_at`.
- **Topics.** The pipeline still publishes one classified topic; the `priority`/`bulk` split below is not yet implemented.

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

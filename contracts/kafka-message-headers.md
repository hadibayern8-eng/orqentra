# Kafka Message Headers

Every Kafka message produced by any Orqentra service must include the following required headers.

---

## Required Headers

| Header | Type | Description | Example |
|--------|------|-------------|---------|
| `schema_version` | string | Version of the Kafka **envelope** (this header set) — exactly `"1"`. Not the UES body version: the final Universal Event body carries its own `schema_version` `"1.0.0"`. Never `"1.0"`. | `"1"` |
| `organization_id` | string | Tenant identifier — enforced for isolation. The header is `organization_id`, never `org_id`. | `"org_abc123"` |
| `request_id` | string, `^[A-Za-z0-9._:-]{1,128}$` | The request id of the OPERATION that produced this event — tracing metadata only (see "Request id" below). A bounded opaque ASCII token; a UUID when minted. | `"req_550e8400-e29b-41d4-a716-446655440000"` |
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

- **Consumer verification beyond validate and resolve.** `orqentra-classify` and `orqentra-enrich` do not yet verify these headers: they read only `request_id` (minting a UUID when the header is missing) and do not reject a missing or incompatible `schema_version` (Rule 3 below is their target, not current behaviour). Each needs its own offset/failure audit before it may refuse.
- **Header/body authority beyond validate and resolve.** Classify and enrich take `organization_id` from the message body and do not compare it with the header.
- **DLQ record alignment beyond validate.** `orqentra-classify` and `orqentra-enrich` still publish their legacy DLQ record (body `organization_id` as key and header, free-form `failure_details`, a copied `raw_event`, no `service_name`/`produced_at`); they do NOT yet conform to the canonical pipeline DLQ record below.
- **Topics.** The pipeline still publishes one classified topic; the `priority`/`bulk` split below is not yet implemented.

### Raw-ingress verification in `orqentra-validate` (delivered)

`orqentra-validate` is the first consumer after `orqentra-ingest`, and it verifies every raw record STRUCTURALLY before any body work — before the dedup check, the connector-contract lookup and any tenant-scoped dependency. Each of the five headers must be present exactly once (a repeated key, a null value or a non-UTF-8 value is malformed) and already canonical; nothing is normalized or filled in from the body:

| Header | Required | Refusal |
|---|---|---|
| `schema_version` | exactly `"1"` | a well-formed other version (`"1.0"`, `"1.0.0"`, `"2"`) → `ENVELOPE_VERSION_UNSUPPORTED`; anything else → `ENVELOPE_HEADER_MALFORMED` |
| `organization_id` | canonical lowercase UUID text, and exactly equal to the body's `organization_id` | malformed → `ENVELOPE_HEADER_MALFORMED`; two valid identities that differ → `ENVELOPE_ORGANIZATION_MISMATCH` |
| `request_id` | `^[A-Za-z0-9._:-]{1,128}$` | `ENVELOPE_HEADER_MALFORMED` — validate never mints a replacement for the event |
| `service_name` | exactly `orqentra-ingest` | a well-formed other name → `ENVELOPE_PRODUCER_UNEXPECTED` |
| `produced_at` | `YYYY-MM-DDTHH:mm:ss.sssZ` naming a real instant | `ENVELOPE_HEADER_MALFORMED` (no skew or age policy) |

A missing header is `ENVELOPE_HEADER_MISSING`. A null Kafka value is `MESSAGE_VALUE_MISSING` (never read as `{}`), and a value that is not UTF-8 JSON is `MESSAGE_NOT_JSON` (no longer silently skipped). A body `organization_id` that is absent or not a string is the body failure `SCHEMA_VALIDATION_FAILED`, never a mismatch.

- **`service_name` is an integrity and misrouting assertion, NOT producer authentication.** Anyone permitted to write a raw topic can set any header.
- **A refusal is loss-safe.** It is an awaited publication of the canonical pipeline DLQ record (below) with a closed reason, a closed detail code and the source coordinates — never a submitted value, the malformed text, the payload or either organization of a mismatch. The handler returns, and the offset commits, only once that publication succeeded; a failed DLQ publish throws, the offset stays uncommitted and Kafka redelivers. A refused record reaches no dedup check, no lookup, no validated publication and no dedup mark.
- **DLQ-only request id.** The DLQ record reuses the inbound `request_id` when that header alone is canonical, otherwise it gets its own minted id. That id belongs to the DLQ publication only; it never repairs the refused event.
- **Proved against a real broker** by `scripts/test-validate-structural-harness.ps1` (headers as KafkaJS actually delivers them, a DLQ outage that loses nothing, sentinels behind every poison record).

### Validated-topic verification in `orqentra-resolve` (delivered)

`orqentra-resolve` verifies every record from `orqentra.pipeline.validated` with the same five-header rules as validate's raw ingress, except that `service_name` must be exactly **`orqentra-validate`** (the topic's only producer — again an integrity and misrouting assertion, NOT authentication). A null value, invalid UTF-8 or non-JSON, a broken envelope, a body that fails its schema (`organization_id`, `source_system` and `source_raw` must also be strings — they form the tenant and entity cache keys) and a header/body `organization_id` mismatch are TERMINAL: refused to the pipeline DLQ as the canonical record (`refused_by`/`service_name` `orqentra-resolve`), awaited, BEFORE any entity-registry or routing lookup — no tenant-scoped Redis read or write ever runs under an unverified organization. Resolve never mints a request id for an event. A Redis, registry, routing-cache or resolved-topic failure is TRANSIENT: it throws and is never DLQ'd, so the record is redelivered. Proved against a real broker and Redis by `scripts/test-resolve-structural-harness.ps1`.

**Rollout order (not backward-compatible with un-enveloped records):** deploy an `orqentra-validate` that emits the five-header envelope FIRST and drain the validated topic of older records BEFORE deploying resolve's enforcement — otherwise every older record is refused to the DLQ.

### The pipeline DLQ (canonical record delivered for `orqentra-validate` and `orqentra-resolve`)

**Topic: `orqentra.dlq.pipeline`** — the one pipeline dead-letter topic (30-day retention, created by `infra/docker/kafka/init-topics.sh`). It is tenant-mixed. Its producers today are `orqentra-validate`, `orqentra-resolve`, `orqentra-classify` and `orqentra-enrich`; it has NO consumer, and no review or replay tooling exists.

**Body:** `contracts/pipeline-dlq-record.schema.json` (`dlq_schema_version` 1) — METADATA AND SOURCE COORDINATES ONLY. There is no raw event, payload, `source_raw`, malformed bytes or free-form detail: the DLQ is tenant-mixed and outlives the raw topics, so it must not copy business or personal data. A refused record is located again by `source_topic` / `source_partition` / `source_offset` (the offset a decimal STRING, never a number) while its source topic still retains it; replay beyond that retention is not guaranteed. Reasons and `failure_detail_code`s are closed per refusing service; `organization_id` is carried only when verified (`organization_verified: true`), and `connector_id` / `source_event_id` / `source_idempotency_key` only once the body passed its schema and its organization was verified.

**Kafka envelope of a DLQ record — the documented exception to the five-header data-record rule:**

| Header | Value |
|---|---|
| `schema_version` | `"1"` — the one Kafka envelope version (the body has its own `dlq_schema_version`) |
| `request_id` | THIS record's id: the source's canonical `request_id` when there was one (also recorded as `source_request_id`), otherwise one minted for the DLQ record only — never a repair of the refused event |
| `service_name` | the service that REFUSED the source record and produced this DLQ record — never the source's producer |
| `produced_at` | when THIS DLQ record was published |
| `organization_id` | ONLY when verified; otherwise the header is OMITTED — never `"unknown"`, never either side of a conflict |
| `failure_reason` | the closed reason (a filter convenience) |

**Key:** `${source_topic}:${source_partition}:${source_offset}` — no tenant claim.

**Duplicates:** a DLQ publish can succeed and the process stop before the source offset commits, so a bounded duplicate DLQ record is possible. Its identity is `source_topic` + `source_partition` + `source_offset` (and therefore the same key); bounded duplicate terminal records are preferred to silent loss. There is no exactly-once DLQ production. Tooling must never authorize from a DLQ record whose organization is not verified.

Pinned by `scripts/test-pipeline-dlq-contract.ps1`, the schema's contract vectors in each service's `dlq-record.spec.ts`, and the real-broker proofs in `scripts/test-validate-structural-harness.ps1` and `scripts/test-resolve-structural-harness.ps1`. The schema carries one closed reason/detail-code branch per refusing service; adding a service's branch is additive and does not change `dlq_schema_version`.

### Request id (delivered)

`request_id` is **tracing metadata only**. It never authenticates, authorizes, names a tenant or connector, identifies an event (that is `event_id`) or takes part in idempotency (that is `source_idempotency_key`).

- **Format.** `^[A-Za-z0-9._:-]{1,128}$` — ASCII, 1–128 characters, no whitespace, commas or tabs. UUIDs, `req_<uuid>` and opaque ids such as `my-trace-id-123` are valid. A valid value is never trimmed, case-folded or rewritten. The same rule is enforced in `orqentra-api` (`RequestIdFormat`) and `orqentra-ingest` (`request-id.ts`), pinned together by `scripts/test-request-id-format.ps1`.
- **Invalid is replaced, never rejected.** A tracing defect must not fail a request or permanently fail a source event, so an absent, duplicated or non-canonical value is replaced by a newly minted UUID and processing continues unchanged.
- **One operation, one id.** `orqentra-api`'s `RequestIdMiddleware` is the authority for an HTTP request: a caller's `X-Request-ID` is honoured only when exactly one value arrived and it is canonical. A connector operation started by that request carries the id in its `ConnectorRequestProvenance`, and **every event the operation dispatches carries the same id**; each event keeps its own `event_id`. A later operation carries its own id — a re-dispatched record is not given an earlier run's id.
- **Transport.** The generic dispatcher sends the operation's id to `orqentra-ingest` as the `X-Request-Id` HTTP header — never in the event body, so the event bytes and their idempotency are unchanged — and never sends the provenance address. A non-HTTP (`System`) operation sends no header.
- **Ingest canonicalizes before Kafka.** `orqentra-ingest` keeps a canonical `X-Request-Id` verbatim and otherwise (absent, empty, two headers joined as `"A, B"`, overlong, …) mints one UUID; that value is the raw event's `request_id` header. Validate, resolve, classify and enrich forward the value they received unchanged.
- **Not delivered here:** consumer rejection of a missing `request_id` beyond validate (see above), OpenTelemetry / W3C trace context (none exists; `request_id` is the only correlation mechanism), and three `orqentra-api` sites that still use `HttpContext.TraceIdentifier` as a request id (one log line, two configuration-audit actor ids) — carried debt with its own review.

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
2. `request_id` is the operation's canonical request id, carried from `orqentra-api` to `orqentra-ingest` as `X-Request-Id` and forwarded unchanged through the pipeline (see "Request id" above).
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
orqentra.dlq.ingest
orqentra.dlq.pipeline      (the pipeline DLQ — see "The pipeline DLQ" above)
orqentra.dlq.ai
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
| `orqentra.dlq.ingest`, `orqentra.dlq.pipeline`, `orqentra.dlq.ai`, `orqentra.embedding.dlq` | 30 days | All dead letter queues |

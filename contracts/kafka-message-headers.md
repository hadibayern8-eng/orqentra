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
| raw | `orqentra-ingest` | `event_id`, `event_type_fence_generation` (H1c-F4 stamps it; H1c-F5 validate requires it — committed source, not deployed) |
| validated | `orqentra-validate` | `event_id` |
| resolved | `orqentra-resolve` | `event_id`, `entity_resolution_status` |
| classified | `orqentra-classify` | `event_id`, `preliminary_severity`, `classified_route` |
| normalized | `orqentra-enrich` | `event_id`, `preliminary_severity`, `classified_route` |

This is pinned per producer by each service's producer spec and across all five by `scripts/test-pipeline-producer-headers.ps1`.

**Not yet delivered** (tracked debt — do not assume it):

- **Topics.** The pipeline still publishes ONE classified topic, `orqentra.pipeline.classified`; priority/bulk is the body's `classified_route` plus the `classified_route` header. The `priority`/`bulk` topic split below is not implemented.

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

### Resolved-topic verification in `orqentra-classify` (delivered)

`orqentra-classify` verifies every record from `orqentra.pipeline.resolved` with the same five-header rules as validate and resolve, except that `service_name` must be exactly **`orqentra-resolve`** (the topic's only producer — an integrity and misrouting assertion, NOT authentication). Message values and header Buffers are decoded as strict UTF-8; nothing is coerced with `Buffer#toString`, `String()` or `Array#toString`.

- **Order.** Value → strict UTF-8 JSON → five headers → body schema → header/body organization equality → the rule engine → the route → the one classified publication. No rule evaluation or classified publication runs before the two organizations agree. (E4 retired classify's event-type contract check: declaration is enforced once, by orqentra-validate.)
- **Body schema.** The existing required fields and `arrival_lag_sec` (a number), plus: `organization_id`, `connector_id`, `event_id`, `source_raw`, `source_system` and `source_category` must be strings, and `routing_config` must be an object whose `kafka_topic_mode` is exactly `priority` or `bulk` (`body.routing_config` names that failure). `payload` stays optional. This is not full UES validation.
- **TERMINAL, refused to the pipeline DLQ as the canonical record** (`refused_by`/`service_name` `orqentra-classify`), awaited: a null value (`MESSAGE_VALUE_MISSING`, never read as `{}`), invalid UTF-8 or non-JSON (`MESSAGE_NOT_JSON`), a primitive or array body (`SCHEMA_VALIDATION_FAILED` / `body`), a body schema failure, a broken envelope, and a header/body mismatch (`ENVELOPE_ORGANIZATION_MISMATCH` — neither organization wins, neither is written). Classify has no declaration refusal: the former synonym `CONNECTOR_UNDECLARED_EVENT_TYPE` is retired (E4).
- **Organization is verified only after** the body passed its schema AND header and body named the same organization. Every classify refusal is structural, so every one carries no organization (`null` / `false`, no `organization_id` header).
- **Request id.** Classify never mints one for an event: a canonical inbound `request_id` is forwarded verbatim; a missing or malformed one is a terminal envelope refusal.
- **TRANSIENT, never DLQ'd:** a top-level rule-engine throw, a classified publish failure (priority- and bulk-routed alike — one topic, one delivery path) or any unexpected failure throws; the offset stays uncommitted and Kafka redelivers. A DLQ publish failure also throws.
- **Classify is not a declaration authority (E4).** Declaration enforcement happens once, in orqentra-validate (`CONNECTOR_UNKNOWN_EVENT_TYPE` / `event_type_contract`); classify performs no lookup. Its rule set reads the carrier `payload._source_event_type` (never `source_raw`) only to classify.
- Proved against a real broker by `scripts/test-classify-structural-harness.ps1` (Kafka only — classify has no Redis and no PostgreSQL).

**Rollout order (not backward-compatible):** a five-header NAME set is not enough — resolve builds before `185295b` could emit all five header names while still accepting, minting or coercing an invalid inbound envelope. So: (1) deploy a resolve build containing `185295b` (or later, with its guarantees); (2) identify and drain EVERY `orqentra.pipeline.resolved` record produced by an OLDER resolve deployment — the boundary is that strict-resolve deployment/cutover, not a commit date, and the topic's retention alone proves nothing unless the cutover time is known; (3) only then deploy strict classify. Otherwise older records are refused to the DLQ.

### Classified-topic verification in `orqentra-enrich` (delivered)

`orqentra-enrich`, the final normalization stage, verifies every record from `orqentra.pipeline.classified` with the same five-header rules as validate, resolve and classify, except that `service_name` must be exactly **`orqentra-classify`** (the topic's only producer — an integrity and misrouting assertion, NOT authentication). Message values and header Buffers are decoded as strict UTF-8; nothing is coerced with `Buffer#toString`, `String()` or `Array#toString`. The Kafka envelope `schema_version` `"1"` is NOT the UES body version (`"1.0.0"`) enrich writes into the normalized event.

- **Order.** Value → strict UTF-8 JSON → five headers → ingress body schema → header/body organization equality → the graph step (priority only) → graph-result check → `event_time` normalization → UES assembly → the REAL UES validation (`contracts/universal-event-schema.json`, Ajv + ajv-formats) → the one normalized publication. No graph call and no normalized publication runs before the two organizations agree.
- **Ingress body schema.** The existing 14 required fields, plus four structural checks: `organization_id` a string, `classified_route` exactly `priority` or `bulk` (the BODY route is the authority — the `classified_route` header is not read), `entities` an array of objects, and `payload` an object. Everything else is left to the final UES validation. This is not a second UES validation.
- **TERMINAL, refused to the pipeline DLQ as the canonical record** (`refused_by`/`service_name` `orqentra-enrich`), awaited: a null value (`MESSAGE_VALUE_MISSING`, never read as `{}`), invalid UTF-8 or non-JSON (`MESSAGE_NOT_JSON`), a primitive or array body (`SCHEMA_VALIDATION_FAILED` / `body`), an ingress body failure (a malformed `entities` no longer poison-loops; a string or array `payload` is no longer spread into an object), a broken envelope, a header/body mismatch (`ENVELOPE_ORGANIZATION_MISMATCH` — neither organization wins, neither is written), and a final Universal Event that fails the UES schema (`UES_VALIDATION_FAILURE`, kept distinct from the ingress `SCHEMA_VALIDATION_FAILED`).
- **Organization is verified only after** the ingress schema passed AND header and body named the same organization. Every structural and ingress refusal carries no organization (`null` / `false`, no `organization_id` header); `UES_VALIDATION_FAILURE` carries the verified organization and, re-checked canonical, `connector_id` / `source_event_id` / `source_idempotency_key`. Its `failure_detail_code` is `ues.<top-level UES property>` for the first failing property, or `ues` — never validator text, a deeper path or a value.
- **Request id.** Enrich never mints one for an event: a canonical inbound `request_id` is forwarded verbatim; a missing or malformed one is a terminal envelope refusal.
- **TRANSIENT, never DLQ'd:** the graph step throwing or returning anything but an array of strings (enrich's own dependency output, never blamed on the source record), a normalized publish failure (priority and bulk alike) or any unexpected failure throws; the offset stays uncommitted and Kafka redelivers. A DLQ publish failure also throws.
- **The graph step is a placeholder today** (`GraphTraversalService` returns `[]`): enrich has no Redis, no Neo4j, no AGE/PostgreSQL and no backfill consumer. Graph traversal, its cache and backfill are TARGET architecture.
- Proved against a real broker by `scripts/test-enrich-structural-harness.ps1` (Kafka only; the graph faults are injected at the placeholder seam, not a real graph store).

**Rollout order (not backward-compatible):** a five-header NAME set is not enough — classify builds before `3ec26eb` emitted all five headers without verifying their own input. So: (1) deploy a classify build containing `3ec26eb` (or later, with its guarantees); (2) identify and drain EVERY `orqentra.pipeline.classified` record produced by an OLDER classify deployment — the boundary is that strict-classify deployment/cutover, not a commit date, and neither retention age nor the presence of five headers proves a record canonical unless the cutover time is known; (3) only then deploy strict enrich. Otherwise older records are refused to the DLQ.

### The pipeline DLQ (canonical record delivered for `orqentra-validate`, `orqentra-resolve`, `orqentra-classify` and `orqentra-enrich`)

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

**Duplicates:** a DLQ publish can succeed and the process stop before the source offset commits, so a bounded duplicate DLQ record is possible. Its identity is `source_topic` + `source_partition` + `source_offset` (and therefore the same key); bounded duplicate terminal records are preferred to silent loss. There is no exactly-once DLQ production. Tooling must never authorize from a DLQ record whose organization is not verified. The same holds for a data publication: a classified publish that succeeds before a crash, ahead of the source commit, is redelivered and republished — the same `event_id` and the same deterministic classification, with a new `classification_time` and `produced_at`.

Pinned by `scripts/test-pipeline-dlq-contract.ps1`, the schema's contract vectors in each service's `dlq-record.spec.ts`, and the real-broker proofs in `scripts/test-validate-structural-harness.ps1`, `scripts/test-resolve-structural-harness.ps1`, `scripts/test-classify-structural-harness.ps1` and `scripts/test-enrich-structural-harness.ps1`. The schema carries one closed reason/detail-code branch per refusing service; adding a service's branch is additive and does not change `dlq_schema_version`.

### Request id (delivered)

`request_id` is **tracing metadata only**. It never authenticates, authorizes, names a tenant or connector, identifies an event (that is `event_id`) or takes part in idempotency (that is `source_idempotency_key`).

- **Format.** `^[A-Za-z0-9._:-]{1,128}$` — ASCII, 1–128 characters, no whitespace, commas or tabs. UUIDs, `req_<uuid>` and opaque ids such as `my-trace-id-123` are valid. A valid value is never trimmed, case-folded or rewritten. The same rule is enforced in `orqentra-api` (`RequestIdFormat`) and `orqentra-ingest` (`request-id.ts`), pinned together by `scripts/test-request-id-format.ps1`.
- **Invalid is replaced, never rejected.** A tracing defect must not fail a request or permanently fail a source event, so an absent, duplicated or non-canonical value is replaced by a newly minted UUID and processing continues unchanged.
- **One operation, one id.** `orqentra-api`'s `RequestIdMiddleware` is the authority for an HTTP request: a caller's `X-Request-ID` is honoured only when exactly one value arrived and it is canonical. A connector operation started by that request carries the id in its `ConnectorRequestProvenance`, and **every event the operation dispatches carries the same id**; each event keeps its own `event_id`. A later operation carries its own id — a re-dispatched record is not given an earlier run's id.
- **Transport.** The generic dispatcher sends the operation's id to `orqentra-ingest` as the `X-Request-Id` HTTP header — never in the event body, so the event bytes and their idempotency are unchanged — and never sends the provenance address. A non-HTTP (`System`) operation sends no header.
- **Ingest canonicalizes before Kafka.** `orqentra-ingest` keeps a canonical `X-Request-Id` verbatim and otherwise (absent, empty, two headers joined as `"A, B"`, overlong, …) mints one UUID; that value is the raw event's `request_id` header. Validate, resolve, classify and enrich forward the value they received unchanged.
- **Not delivered here:** OpenTelemetry / W3C trace context (none exists; `request_id` is the only correlation mechanism), and three `orqentra-api` sites that still use `HttpContext.TraceIdentifier` as a request id (one log line, two configuration-audit actor ids) — carried debt with its own review.

### Event-type fence on the raw hop (H1c-F4 — committed source, NOT DEPLOYED)

- **Request header.** `orqentra-api` → `orqentra-ingest` carries exactly one `X-Orqentra-Event-Type-Fence: <generation>`
  (H1c-F3). It is an HTTP request header, not a Kafka header.
- **Raw Kafka header.** `orqentra-ingest` verifies it, after authentication and connector binding, against the
  connector's current `event_type_fence_generation`. Every accepted raw message then carries exactly one
  `event_type_fence_generation` header holding the generation ingest VERIFIED. Its value is canonical base-10 ASCII
  digits, `1` … `9223372036854775807`, with no sign, no padding and no JSON. It is never a JavaScript number, so values
  above 2^53 are exact.
- **Header inventory.** Raw messages produced by F4 carry seven headers: the five mandatory ones, `event_id`, and
  `event_type_fence_generation`. The body is unchanged.
- **Refusal.** A missing, repeated, malformed, stale or future fence is one fixed HTTP 409 and nothing is published.
- **Validate (H1c-F5 — committed source, NOT DEPLOYED).** `event_type_fence_generation` is validate's SIXTH mandatory
  raw-hop header. Missing → `ENVELOPE_HEADER_MISSING`; repeated (KafkaJS decodes two record headers of one key as an
  array), empty or not a canonical positive BIGINT decimal → `ENVELOPE_HEADER_MALFORMED`; both carry detail code
  `event_type_fence_generation` and are refused before dedup and before any contract lookup. The value is kept as
  its exact decimal string and selects the IMMUTABLE declaration history row of that generation; a generation with no
  row is `CONNECTOR_UNKNOWN_EVENT_TYPE` / `connector_contract` (closed cause `fence_generation_unknown`). The value is
  never logged, never written to a DLQ record and never forwarded: validated, classify and store hops keep their
  existing header inventories (the five mandatory headers + `event_id`).
- **F5 activation gate (mandatory, fail-closed).** Raw messages accepted before F4 activation carry no fence, and F5
  validate refuses them structurally by design (no "missing means generation 1", no current-declaration fallback).
  The pre-F4 backlog is therefore drained BEFORE F5 activates, proved from Kafka offsets: with legacy ingest quiesced,
  `scripts/validate-runtime.ps1 -Action barrier-capture` records every raw partition's log-end offset; F4 ingest then
  becomes authoritative; the pre-F5 validate keeps consuming; `-Action activate` is refused until the
  `orqentra-validate` group's committed offset is ≥ that barrier on every raw partition (exact BigInt comparison; a
  partition with no record below its barrier needs none).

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

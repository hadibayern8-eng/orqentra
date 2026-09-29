# orqentra-validate

**Layer:** Normalization Pipeline — Stage 1 of 4  
**Language:** TypeScript / NestJS  
**Replicas:** 3–20 (scales on `raw.events` consumer lag)

## Responsibility

The first normalization stage. Validates, deduplicates, and detects late arrivals for every raw event before it enters the normalization pipeline.

## Processing Steps

0. **Structural verification** — every raw record, before anything reads its body. A null value (`MESSAGE_VALUE_MISSING`), a value that is not UTF-8 JSON (`MESSAGE_NOT_JSON`) or a broken five-header envelope (`ENVELOPE_HEADER_MISSING`, `ENVELOPE_HEADER_MALFORMED`, `ENVELOPE_VERSION_UNSUPPORTED`, `ENVELOPE_PRODUCER_UNEXPECTED`, and `ENVELOPE_ORGANIZATION_MISMATCH` when the header and body organizations differ) is refused to the DLQ with a closed reason and its source coordinates, before dedup, the contract lookup or any tenant-scoped work. `service_name` must be `orqentra-ingest` — an integrity check, not authentication. The offset commits only after that DLQ publish succeeds; a failed one throws and the record is redelivered. The event's `request_id` is never minted here. See `src/validation/raw-envelope.ts` and "Raw-ingress verification" in `contracts/kafka-message-headers.md`; proved against real Kafka by `scripts/test-validate-structural-harness.ps1`.
1. **Schema validation** — validates event against the connector's registered event type contract. Events of undeclared types are rejected with `CONNECTOR_UNKNOWN_EVENT_TYPE` and written to the connector's sync log.
2. **Deduplication** — Redis `EXISTS` on `dedup:<source_idempotency_key>`; if present the event is a true duplicate and is skipped. The key is written (`SET … EX 3600`, no NX) only AFTER the event has been published to its next Kafka destination — the validated topic, or the DLQ for a contract rejection. A failed publish, a Redis failure or a crash therefore leaves the source offset uncommitted and Kafka redelivers the record; it is never skipped as a "duplicate". At-least-once, not exactly-once: an ambiguous publish or a failed mark may add one copy with the SAME `event_id`. Proved against real Kafka by `scripts/test-validate-delivery-harness.ps1`.
3. **Late arrival detection** — computes `arrival_lag_sec = processing_time - event_time`. Sets `is_late_arrival = true` if `arrival_lag_sec > 300`. Events with `arrival_lag_sec > 86400` are stored but excluded from anomaly scoring.

## Consumed Topics

- `orqentra.raw.events.*`

## Published Topics

- `orqentra.pipeline.validated`
- `orqentra.dlq.pipeline` — refused records, as the canonical metadata-only record of `contracts/pipeline-dlq-record.schema.json`: closed reason and detail code, source coordinates (offset as a string), key `topic:partition:offset`, `organization_id` only when verified (header omitted otherwise), no raw event. No consumer exists.

## Primary Dependencies

- Kafka
- Redis (deduplication: `EXISTS`, then `SET … EX` after a successful publish)
- PostgreSQL (connector event type contracts — read-only)

## Status

Structure placeholder. Implementation begins at Build Step 11 per `/docs/02_BUILD_ORDER.md`.

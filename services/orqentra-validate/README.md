# orqentra-validate

**Layer:** Normalization Pipeline — Stage 1 of 4  
**Language:** TypeScript / NestJS  
**Replicas:** 3–20 (scales on `raw.events` consumer lag)

## Responsibility

The first normalization stage. Validates, deduplicates, and detects late arrivals for every raw event before it enters the normalization pipeline.

## Processing Steps

1. **Schema validation** — validates event against the connector's registered event type contract. Events of undeclared types are rejected with `CONNECTOR_UNKNOWN_EVENT_TYPE` and written to the connector's sync log.
2. **Deduplication** — Redis `EXISTS` on `dedup:<source_idempotency_key>`; if present the event is a true duplicate and is skipped. The key is written (`SET … EX 3600`, no NX) only AFTER the event has been published to its next Kafka destination — the validated topic, or the DLQ for a contract rejection. A failed publish, a Redis failure or a crash therefore leaves the source offset uncommitted and Kafka redelivers the record; it is never skipped as a "duplicate". At-least-once, not exactly-once: an ambiguous publish or a failed mark may add one copy with the SAME `event_id`. Proved against real Kafka by `scripts/test-validate-delivery-harness.ps1`.
3. **Late arrival detection** — computes `arrival_lag_sec = processing_time - event_time`. Sets `is_late_arrival = true` if `arrival_lag_sec > 300`. Events with `arrival_lag_sec > 86400` are stored but excluded from anomaly scoring.

## Consumed Topics

- `orqentra.raw.events.*`

## Published Topics

- `orqentra.pipeline.validated`
- `orqentra.dlq.pipeline` (rejected events)

## Primary Dependencies

- Kafka
- Redis (deduplication: `EXISTS`, then `SET … EX` after a successful publish)
- PostgreSQL (connector event type contracts — read-only)

## Status

Structure placeholder. Implementation begins at Build Step 11 per `/docs/02_BUILD_ORDER.md`.

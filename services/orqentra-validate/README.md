# orqentra-validate

**Layer:** Normalization Pipeline — Stage 1 of 4  
**Language:** TypeScript / NestJS  
**Replicas:** 3–20 (scales on `raw.events` consumer lag)

## Responsibility

The first normalization stage. Validates, deduplicates, and detects late arrivals for every raw event before it enters the normalization pipeline.

## Processing Steps

1. **Schema validation** — validates event against the connector's registered event type contract. Events of undeclared types are rejected with `CONNECTOR_UNKNOWN_EVENT_TYPE` and written to the connector's sync log.
2. **Deduplication** — Redis `SETNX` on `source_idempotency_key` (TTL 3600s). ClickHouse `ReplacingMergeTree` provides secondary safety net.
3. **Late arrival detection** — computes `arrival_lag_sec = processing_time - event_time`. Sets `is_late_arrival = true` if `arrival_lag_sec > 300`. Events with `arrival_lag_sec > 86400` are stored but excluded from anomaly scoring.

## Consumed Topics

- `orqentra.raw.events.*`

## Published Topics

- `orqentra.pipeline.validated`
- `orqentra.dlq.pipeline` (rejected events)

## Primary Dependencies

- Kafka
- Redis (deduplication SETNX)
- PostgreSQL (connector event type contracts — read-only)

## Status

Structure placeholder. Implementation begins at Build Step 11 per `/docs/02_BUILD_ORDER.md`.

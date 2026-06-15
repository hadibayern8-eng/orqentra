# orqentra-store

**Layer:** Processing  
**Language:** TypeScript / NestJS  
**Replicas:** 3–15

## Responsibility

The durable event writer. Consumes `normalized.events` and `ai.anomalies`, joins them on `event_id` within a 60-second Redis window, then writes the complete enriched event row to ClickHouse.

Also stores RCA results and forecast evaluations from their respective Kafka topics.

## Join Window

Events arrive on `normalized.events` with `anomaly_score = null`. The anomaly score arrives separately on `ai.anomalies` within ~60ms under normal conditions. `orqentra-store` waits up to 60 seconds for the join to complete before writing the row — ensuring the stored record has `final_severity` and `anomaly_score` populated.

## Write Behavior

- Batch writes: 500 events or every 100ms, whichever comes first
- Kafka offsets committed **only after** successful ClickHouse write — safe to replay on failure
- ClickHouse `ReplacingMergeTree` on `source_idempotency_key` provides idempotent deduplication on replay

## Consumed Topics

- `orqentra.normalized.events.*`
- `orqentra.ai.anomalies.*`
- `orqentra.ai.correlations.*` (RCA results)
- `orqentra.ai.forecasts.*` (forecast evaluations)

## Primary Dependencies

- Kafka
- ClickHouse (primary event store — 4-tier tiered storage)
- Redis (60-second join window state)

## Status

Structure placeholder. Implementation begins at Build Step 12 per `/docs/02_BUILD_ORDER.md`.

# orqentra-store

**Layer:** Processing  
**Language:** TypeScript / NestJS  
**Replicas:** 3–15

## Responsibility

The durable event writer. Consumes `normalized.events` and `ai.anomalies`, joins them on `event_id` within a 60-second Redis window, then writes the complete enriched event row to ClickHouse.

Also stores RCA results and forecast evaluations from their respective Kafka topics.

## Join Window

Events arrive on `normalized.events` with `anomaly_score = null`. The anomaly score arrives separately on `ai.anomalies` within ~60ms under normal conditions. `orqentra-store` waits up to 60 seconds for the join to complete before writing the row — ensuring the stored record has `final_severity` and `anomaly_score` populated. An event whose anomaly does not arrive in time is written with null anomaly fields.

**Orphan anomalies.** An anomaly whose normalized event has not arrived waits 60 seconds from its OWN arrival. If the event arrives in that window, they join normally. Otherwise the anomaly is deliberately skipped: no row and no retroactive update, even if its event was already stored after its own timeout. Its offset is marked done so it cannot hold the anomaly partition's commit forever. The skip is logged by `event_id` and organization only, and remains recorded data-quality and DLQ debt.

The window is currently in-process memory; a restart loses it, but nothing in it was committed, so every such record is replayed from Kafka.

## Write Behavior

- Batch writes: 500 events or every 100ms, whichever comes first.
- **At-least-once, not exactly-once.** A replay may write the SAME `event_id` again; silent loss is not accepted.
- **Contiguous commit watermark per partition.** Each Kafka record is registered when received and becomes DONE only when its ClickHouse row is durably written (or it is a deliberate skip, below). A partition's offset is committed only across a contiguous run of DONE records — never per record, never in completion order. A later record that finishes first (for example a joined event overtaking one still in the 60-second window) cannot move the commit past an earlier one.
- **Epoch-fenced across rebalances.** `GROUP_JOIN` starts a new epoch for the assigned partitions; `REBALANCING`, `STOP`, `CRASH` and `DISCONNECT` invalidate them. A completion from an older epoch marks and commits nothing; the new owner replays the record instead.
- **A failed write is retained and retried**, with backoff from 200 ms doubling to a 30 s cap, indefinitely. It is never dropped: a batch that keeps failing stalls persistence visibly. Only one write is in flight at a time.
- **A failed Kafka commit after a successful write** keeps the DONE state and retries the latest watermark; a restart before it succeeds replays (same `event_id`), never loses.
- **Deduplication truth.** `orqentra.events` is `ReplacingMergeTree(processing_time) ORDER BY (organization_id, category, event_time, event_id)`: replayed copies converge by `event_id` on merge and under `FINAL` (the API reads with `FINAL`). It does **not** deduplicate on `source_idempotency_key`.
- **Deliberate skips (existing policy, DLQ is separate debt):** an empty record, unparseable JSON, a record without `event_id`, a row the writer skips for a bad timestamp, and an orphan anomaly (below) are marked done without a row, so they cannot hold a commit forever.
- **Known limits (recorded, not solved here):** no consumer backpressure — memory can grow during a long ClickHouse outage, but no row is ever discarded to bound it; no poison-row isolation or DLQ; with equal `processing_time` versions a replayed copy without its anomaly can replace a joined one.

Proof: unit specs under `src/store/` and the real Kafka + ClickHouse harness `scripts/test-store-delivery-harness.ps1`.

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

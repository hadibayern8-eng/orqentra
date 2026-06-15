# orqentra-anomaly

**Layer:** Processing  
**Language:** C# / .NET 8  
**Replicas:** 2–10

## Responsibility

The sole anomaly scoring authority. Computes `anomaly_score` for every event using per-entity behavioral baselines. Sets `final_severity`. No other service computes or stores anomaly scores.

## Scoring Algorithm

1. Retrieve per-entity baseline for the relevant metric from Redis (`orqentra:baseline:{org_id}:{entity}:{metric}`)
2. Apply time-of-day and day-of-week multipliers from the baseline — events are scored against their `event_time` hour, not the current time
3. Compute Z-score: `(observed_value - adjusted_mean) / stddev`
4. Map Z-score to `anomaly_score` (0.0–1.0)
5. Compute `final_severity = max(preliminary_severity, derived_from_anomaly_score)`

## Baseline Lifecycle

- Built from 90 days of ClickHouse event history
- Rebuilt every 24 hours into Redis (TTL 86400s)
- On baseline rebuild, publishes score deltas > 0.15 to `ai.anomaly_score_updates` for retroactive embedding evaluation

## Example

```
Machine 3 vibration baseline: mean=62.3 Hz, stddev=8.1 Hz
event_time: 14:32 (peak hour multiplier=1.18): adjusted_mean=73.5 Hz
Observed: 87.0 Hz
Z-score: (87.0 - 73.5) / 8.1 = 1.67 → anomaly_score = 0.76
preliminary_severity: warning → final_severity: high (max wins)
```

## Consumed Topics

- `orqentra.normalized.events.*`

## Published Topics

- `orqentra.ai.anomalies.*`
- `orqentra.ai.anomaly_score_updates.*`

## Primary Dependencies

- Kafka
- ClickHouse (baseline queries)
- Redis (baseline cache, TTL 86400s)

## Status

Structure placeholder. Implementation begins at Build Step 17 per `/docs/02_BUILD_ORDER.md`.

# orqentra-realtime

**Layer:** Delivery  
**Language:** TypeScript / NestJS  
**Replicas:** 3–20 (scales on active WebSocket connections)

## Responsibility

Manages all WebSocket connections and SSE streams for the live dashboard. Pushes events to connected clients with per-client filtering applied.

## Architecture

- Subscribes to Redis pub/sub channels for every org with active connections
- Maintains `orqentra:ws:clients:{org_id}` registry in Redis for horizontal scaling
- No sticky sessions required — any pod can serve any client because connection state lives in Redis
- Per-client filters (severity, department, source system) applied in-process before push

## WebSocket Endpoint

```
wss://realtime.{region}.orqentraiq.io/v1
```

## Server → Client Message Types

```json
{ "type": "event.new",          "payload": { /* OrqentraEvent */ }}
{ "type": "health.updated",     "payload": { /* OrgHealth */ }}
{ "type": "anomaly.detected",   "payload": { "entity_name": "Machine 3", "anomaly_score": 0.76 }}
{ "type": "correlation.formed", "payload": { "root_cause": "WAN1 failure", "confidence": 0.94 }}
{ "type": "forecast.updated",   "payload": { "probability": 0.74, "timeframe_days": 12 }}
```

## Dashboard Display Timeline (target)

- T+318ms — preliminary event visible on dashboard (rule-based severity, anomaly_score pending)
- T+380ms — dashboard updates with `final_severity` and `anomaly_score` after anomaly join completes
- T+4.4s — RCA panel updates with root cause analysis

## Consumed Topics

- `orqentra.normalized.events.*`
- `orqentra.ai.anomalies.*`
- `orqentra.ai.correlations.*`
- `orqentra.ai.forecasts.*`

## Primary Dependencies

- Kafka
- Redis (pub/sub, connection registry, live event sorted sets)

## Status

Structure placeholder. Implementation begins at Build Step 15 per `/docs/02_BUILD_ORDER.md`.

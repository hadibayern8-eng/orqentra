# orqentra-classify

**Layer:** Normalization Pipeline — Stage 3 of 4  
**Language:** TypeScript / NestJS  
**Replicas:** 3–20 (scales on `resolved.events` consumer lag)

## Responsibility

Enforces connector event type contracts and runs the rule engine to assign classification fields and routing priority to every event.

## Processing Steps

1. **Contract enforcement** — events of types not declared in the connector's event type contract are rejected with `CONNECTOR_UNKNOWN_EVENT_TYPE`. Unknown events are tagged `unclassified` and routed to the admin review queue rather than dropped.
2. **Rule engine** — assigns `category`, `subcategory`, `preliminary_severity`, and `ai_tags` based on connector contract defaults and org-level override rules.
3. **Priority routing** — determines whether the event goes to the priority or bulk pipeline:
   - **Priority:** critical/high severity, or any event touching an entity with an active forecast
   - **Bulk:** all other events

## Routing Decision Table

| Condition | `classified_route` header |
|-----------|--------------------------|
| `preliminary_severity` = critical or high | `priority` |
| Event entity has active forecast | `priority` |
| All other events | `bulk` |

All events publish to the single topic `orqentra.pipeline.classified`. The `classified_route` header carries `priority` or `bulk` so downstream consumers can filter by header.

## Consumed Topics

- `orqentra.pipeline.resolved`

## Published Topics

- `orqentra.pipeline.classified` (header: `classified_route = priority | bulk`)

## Primary Dependencies

- Kafka
- Redis (active forecast index per entity)
- PostgreSQL (connector event type contracts, org alert rules)

## Status

Structure placeholder. Implementation begins at Build Step 11 per `/docs/02_BUILD_ORDER.md`.

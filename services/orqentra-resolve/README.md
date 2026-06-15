# orqentra-resolve

**Layer:** Normalization Pipeline — Stage 2 of 4  
**Language:** TypeScript / NestJS  
**Replicas:** 3–20 (scales on `validated.events` consumer lag)

## Responsibility

Entity resolution — maps every source-side identifier to a canonical entity in the org's entity registry. Also resolves the org's routing configuration (which graph engine to use, Kafka topic mode).

## Entity Resolution Logic

| Match Result | Action |
|-------------|--------|
| Exact match on `(org_id, source_system, source_id)` | Cache hit → resolve immediately |
| Jaro-Winkler similarity > 0.92 | Auto-link to existing canonical entity |
| Similarity 0.75–0.92 | Create merge proposal for admin review |
| Similarity < 0.75 | Create new canonical entity |

Resolution status is set on `entity_resolution_status`: `resolved`, `unresolved`, or `new`.

## Key Behaviors

- Entity cache in Redis (TTL 600s); PostgreSQL is the fallback source of truth
- On cache miss, runs fuzzy matching against `entity_canonical` + `entity_aliases` tables
- Looks up org routing config (`graph_engine`, `kafka_topic_mode`) from `orqentra:routing:{org_id}` (Redis, TTL 300s)

## Consumed Topics

- `orqentra.pipeline.validated`

## Published Topics

- `orqentra.pipeline.resolved`

## Primary Dependencies

- Kafka
- Redis (entity cache, routing config)
- PostgreSQL (`entity_canonical`, `entity_aliases`, `entity_merge_proposals`)

## Status

Structure placeholder. Implementation begins at Build Step 11 per `/docs/02_BUILD_ORDER.md`.

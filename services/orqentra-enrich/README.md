# orqentra-enrich

**Layer:** Normalization Pipeline — Stage 4 of 4  
**Language:** TypeScript / NestJS  
**Replicas:** 3–20 (scales on `classified.events.priority` consumer lag)

## Responsibility

The final normalization stage. Runs graph traversal to compute downstream entity impact for priority events, then assembles and publishes the complete Universal Event Schema event to `normalized.events`.

## Processing Logic

| Event Type | Graph Traversal | `downstream_entities` |
|------------|----------------|----------------------|
| Priority (critical/high) | Full graph traversal — up to 5 hops via Neo4j or AGE | Populated |
| Bulk (info/warning) | Skipped | `[]` (empty) |

Bulk events are enriched retroactively only if they are later promoted into a causal chain by `orqentra-correlate`. A backfill message on `orqentra.enrich.backfill` triggers retroactive enrichment for that specific event.

## Key Behaviors

- Uses `orqentra:graph:impact:{org_id}:{entity_id}` Redis cache (TTL 300s) before hitting the graph DB
- Assembles the complete UES event with all fields populated
- Publishes to `normalized.events` — the topic consumed by all downstream services

## Consumed Topics

- `orqentra.pipeline.classified` (all routes — filters by `classified_route` header)
- `orqentra.enrich.backfill`

## Published Topics

- `orqentra.normalized.events.*`

## Primary Dependencies

- Kafka
- Redis (graph impact cache)
- Neo4j (Enterprise tier) / PostgreSQL + AGE (Starter/Growth tier)

## Status

Structure placeholder. Implementation begins at Build Step 11 per `/docs/02_BUILD_ORDER.md`.

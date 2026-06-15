# orqentra-graph

**Layer:** Processing  
**Language:** TypeScript / NestJS  
**Replicas:** 2–10

## Responsibility

Builds and maintains the entity dependency graph. Discovers which systems, teams, processes, and people depend on each other — automatically, without manual configuration.

## Three-Phase Graph Bootstrapping

| Phase | Trigger | Action |
|-------|---------|--------|
| 1. Declarative seed | Connector registration | Seed direct dependencies declared in the connector's entity mapping |
| 2. Co-occurrence inference | Every 6 hours | Query ClickHouse for entity pairs whose high-severity events co-occur within 5 minutes |
| 3. Retroactive backfill | New edges discovered | Back-fill confidence scores for newly discovered relationships |

All inferred edges carry `confidence_score` and `evidence_count`. The org-level `graph_maturity_score` (0.0–1.0) reflects overall graph reliability and is read by `orqentra-correlate` to weight graph context in RCA prompts.

## Graph Engine by Tier

| Tier | Graph Engine |
|------|-------------|
| Starter / Growth | PostgreSQL + Apache AGE extension |
| Enterprise | Dedicated Neo4j AuraDB |

## Key Relationship Type

`DEPENDS_ON` — written between entity pairs with `confidence_score`, `evidence_count`, and `avg_lag_sec` (how quickly one entity's event follows the other's).

## Primary Dependencies

- Kafka (`normalized.events` — for co-occurrence inference)
- PostgreSQL + AGE (Starter/Growth)
- Neo4j (Enterprise)
- ClickHouse (co-occurrence batch queries)

## Status

Structure placeholder. Implementation begins at Build Step 13 per `/docs/02_BUILD_ORDER.md`.

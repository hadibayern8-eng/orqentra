# orqentra-correlate

**Layer:** Intelligence  
**Language:** TypeScript / NestJS  
**Replicas:** 2–10

## Responsibility

The AI root cause correlation engine. Triggered by every `final_severity = critical/high` event. Traces the full causal chain across all connected systems and produces a structured Root Cause Analysis (RCA) within 5 seconds.

**SLA: RCA available within 5 seconds of `final_severity = critical/high` event detection.**

## RCA Generation Steps

1. New critical/high event triggers correlation (deduplicated via Redis lock per `correlation_id`)
2. Query `event_with_context` ClickHouse view — all significant events in a ±2-hour window
3. Traverse Neo4j/AGE dependency graph — entity neighborhood up to 5 hops
4. Search Pinecone `orqentra-events` index for semantically similar past incidents
5. Call Claude (`claude-sonnet-4-20250514`) with structured prompt including all context above
6. Parse and publish structured RCA result to `orqentra.ai.correlations.*`

## Graph Context Weighting

Graph context is downweighted when `graph_maturity_score < 0.5` — the AI prompt explicitly communicates graph reliability to Claude so it can appropriately hedge its confidence.

## Backfill Trigger

When a bulk-tier event is referenced in a causal chain, triggers retroactive enrichment on `orqentra.enrich.backfill`.

## AI Grounding Rules

Claude receives only:
- Normalized event history from ClickHouse
- Entity dependency graph from Neo4j/AGE
- Semantically similar past incidents from Pinecone
- Knowledge base entries from Pinecone `orqentra-knowledge` index

Claude must not invent entity names, event details, or recommendations not traceable to a specific event ID, KB entry, or graph relationship. Every factual claim must carry a citation. This is enforced by prompt design and verified by AI auditability logging.

## Consumed Topics

- `orqentra.normalized.events.*` (trigger on `final_severity = critical/high`)
- `orqentra.ai.anomalies.*` (join for final anomaly context)

## Published Topics

- `orqentra.ai.correlations.*`
- `orqentra.enrich.backfill`

## Primary Dependencies

- Kafka
- ClickHouse (`event_with_context` view)
- Neo4j / AGE (graph traversal)
- Pinecone (similar incident search, KB search)
- Claude API (`claude-sonnet-4-20250514`)
- Redis (deduplication lock per `correlation_id`)

## Status

Structure placeholder. Implementation begins at Build Step 18 per `/docs/02_BUILD_ORDER.md`.

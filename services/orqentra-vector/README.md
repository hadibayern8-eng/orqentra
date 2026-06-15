# orqentra-vector

**Layer:** Processing  
**Language:** TypeScript / NestJS  
**Replicas:** 2–10

## Responsibility

Makes the final embedding decision for each event and manages the Pinecone vector index. The selective embedding policy reduces embedding costs by ~91% compared to embedding all events.

## Embedding Policy

| Condition | Action |
|-----------|--------|
| `severity == 'critical'` | Always embed |
| `severity == 'high'` | Always embed |
| `severity == 'warning'` AND `anomaly_score > 0.5` | Embed |
| `severity == 'warning'` AND `anomaly_score ≤ 0.5` | Skip |
| `category == 'security'` | Always embed (regardless of severity) |
| `org.embedding_policy == 'full'` (Enterprise override) | Embed all events |
| `severity == 'info'` | Never embed |

## Join Window

Like `orqentra-store`, this service waits for the `ai.anomalies` join (max 60s Redis window) to get the final `anomaly_score` before making the embedding decision. The embedding decision is made with the final score — not the preliminary score.

## Retroactive Embedding

Listens to `ai.anomaly_score_updates`. When a baseline rebuild changes a stored score by >0.15 and the new score crosses the embedding threshold, the event is retroactively embedded.

## Pinecone Indexes

- `orqentra-events` — normalized event embeddings for RCA similarity search
- `orqentra-knowledge` — knowledge base entry embeddings for similar incident retrieval

## Consumed Topics

- `orqentra.normalized.events.*`
- `orqentra.ai.anomalies.*`
- `orqentra.ai.anomaly_score_updates.*`

## Primary Dependencies

- Kafka
- Pinecone (vector upsert)
- OpenAI (embedding generation — text-embedding-3-small)
- ClickHouse (update `embedding_stored` flag after upsert)
- Redis (60-second join window state)

## Status

Structure placeholder. Implementation begins at Build Step 12–14 per `/docs/02_BUILD_ORDER.md`.

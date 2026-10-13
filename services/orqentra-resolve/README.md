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

## Safe Refusal and Structural Verification

Every record from `orqentra.pipeline.validated` is verified BEFORE any entity-registry or routing (Redis) work:
the five-header envelope (`schema_version` exactly `"1"`, canonical lowercase `organization_id`, canonical
`request_id`, `service_name` exactly `orqentra-validate` — an integrity check, not authentication — and a canonical
`produced_at`), a strictly UTF-8 JSON object body with the required fields, `organization_id` / `source_system` /
`source_raw` as strings, and the header organization equal to the body's. A TERMINAL defect is refused to
`orqentra.dlq.pipeline` as the canonical record (`contracts/pipeline-dlq-record.schema.json`, `refused_by`
`orqentra-resolve`, no raw event, source coordinates, organization only when verified); the offset commits only after
that publish succeeds, and a DLQ failure throws so the record is redelivered. A Redis, registry, routing-cache or
resolved-topic failure is TRANSIENT: it throws and is never DLQ'd. The event's `request_id` is never minted here. See
`src/resolution/validated-envelope.ts`, `src/resolution/dlq-record.ts`; proved against real Kafka and Redis by
`scripts/test-resolve-structural-harness.ps1`.

**Rollout:** deploy an `orqentra-validate` that emits the five-header envelope first and drain older validated-topic
records before deploying this enforcement; it is NOT backward-compatible with records lacking the envelope.

**Carried debt (not fixed by the safe-refusal slice):**
- **Replay is not byte-identical.** If a resolved publish succeeds and the process dies before the source offset
  commits, the redelivered record is resolved again with the SAME `event_id`, but a new-entity proposal gets a NEW
  `ent_proposed_<uuid>`. Resolve is at-least-once, not exactly-once.
- **`source_raw` in a log line.** The entity-registry cache-hit log includes `source_raw`.
- **Corrupt cache entries** make `JSON.parse` throw on every redelivery (a transient-class livelock), by design not DLQ'd.

## Key Behaviors

- Entity cache in Redis (TTL 600s); PostgreSQL is the fallback source of truth
- On cache miss, runs fuzzy matching against `entity_canonical` + `entity_aliases` tables
- **S12-G3:** `routing_config.graph_engine` comes ONLY from the per-organization route (`organization_graph_routing`, V045), read from PostgreSQL on every event under the event organization's transaction-local tenant context, before any registry write. No Redis routing cache, no default engine: a missing / invalid / unprovisioned / unsupported route throws `GraphRoutingError` and nothing is published (TRANSIENT, redelivered). `kafka_topic_mode` keeps its `bulk` placeholder. The database (`POSTGRES_*` as `orqentra_resolve`) is required in both entity-registry modes. **Deploy only after V045, the updated grants and serve-ready routes exist (S12-G5).**

## Consumed Topics

- `orqentra.pipeline.validated`

## Published Topics

- `orqentra.pipeline.resolved`
- `orqentra.dlq.pipeline` — terminal refusals only, as the canonical pipeline DLQ record

## Primary Dependencies

- Kafka
- Redis (entity cache, routing config)
- PostgreSQL (`entity_canonical`, `entity_aliases`, `entity_merge_proposals`)

## Status

Structure placeholder. Implementation begins at Build Step 11 per `/docs/02_BUILD_ORDER.md`.

**Build Order Step 13 (design 2026-10-05; NOT implemented).** The approved registry design, in the
`docs/03_BACKEND_RULES.md` section "Build Order Step 13", supersedes the identity row of the table above. Exact identity is
`(organization_id, connector_id, source_model, source_id)`, read from catalog-owned payload carriers, never from
`source_raw`. Auto-link applies only at `> 0.92` (so exactly 0.92 is a proposal), and only for a unique, cross-source,
same-type candidate. The thresholds become constants, not the env overrides above. Today this service still mints
non-persisted `ent_proposed_*` ids and has no PostgreSQL access.

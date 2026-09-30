# orqentra-enrich

**Layer:** Normalization Pipeline — Stage 4 of 4
**Language:** TypeScript / NestJS
**Replicas:** 3–20 (scales on `orqentra.pipeline.classified` consumer lag)

## Responsibility

The final normalization stage. Verifies every classified record, runs the graph step for priority events, assembles
the Universal Event (`contracts/universal-event-schema.json`, body `schema_version` `1.0.0`), validates it against
that schema and publishes it to the normalized stream.

## Topics (CURRENT)

| Direction | Topic | Notes |
|---|---|---|
| Consumes | `orqentra.pipeline.classified` | the ONE classified topic; only producer `orqentra-classify` |
| Publishes | `orqentra.normalized.events` | the one normalized topic |
| Refusals | `orqentra.dlq.pipeline` | the canonical pipeline DLQ record (`contracts/pipeline-dlq-record.schema.json`) |

## Dependencies (CURRENT)

- Kafka — the only runtime dependency.
- The graph step (`GraphTraversalService`) is a **placeholder**: it returns `downstream_entities: []`.
- No Redis, no Neo4j, no AGE/PostgreSQL, no backfill consumer.

**TARGET (not implemented):** priority events get graph traversal (up to 5 hops, Neo4j or AGE per tier) with a
Redis impact cache (`orqentra:graph:impact:{org_id}:{entity_id}`), and `orqentra.enrich.backfill` triggers
retroactive enrichment of a bulk event later promoted into a causal chain. None of this runs today; each will need
its own delivery evidence when built.

## Processing order

1. **Value** — a null Kafka value is refused (`MESSAGE_VALUE_MISSING`); it is never read as `{}`.
2. **JSON** — strict UTF-8 decode and parse; invalid UTF-8, empty or malformed JSON is refused (`MESSAGE_NOT_JSON`).
3. **Five-header envelope** (`contracts/kafka-message-headers.md`) — each exactly once, already canonical:
   `schema_version` exactly `"1"` (the Kafka envelope — NOT the UES body version `1.0.0`) · `organization_id`
   canonical lowercase UUID · `request_id` `^[A-Za-z0-9._:-]{1,128}$` · `service_name` exactly `orqentra-classify`
   (an integrity and misrouting check, NOT authentication) · `produced_at` `YYYY-MM-DDTHH:mm:ss.sssZ` naming a real
   instant (no skew or age policy).
4. **Ingress body schema** — the 14 required fields, plus `organization_id` a string, `classified_route` exactly
   `priority` or `bulk`, `entities` an array of objects and `payload` an object. A primitive or array body is
   `SCHEMA_VALIDATION_FAILED` / `body`. Everything else is left to step 8.
5. **Organization agreement** — header and body must name the same organization, otherwise
   `ENVELOPE_ORGANIZATION_MISMATCH` and neither wins. Nothing below runs before this point.
6. **Graph step** — priority only (the BODY `classified_route` is the authority; the header is not read). Its result
   must be an array of strings.
7. **Event time and assembly** — `event_time` is normalized defensively (non-RFC-3339 input adds
   `_event_time_normalization` diagnostics to the payload); the Universal Event is assembled.
8. **UES validation** — the real schema (Ajv + ajv-formats). A failure is `UES_VALIDATION_FAILURE`.
9. **Publish** — to `orqentra.normalized.events`, key `${organization_id}:${connector_id}`, with the five-header
   envelope (`service_name` `orqentra-enrich`, the inbound `request_id` verbatim) plus `event_id`,
   `preliminary_severity` and `classified_route`.

## Failure handling

| Kind | Cases | Behaviour |
|---|---|---|
| TERMINAL | steps 1–5 refusals; a final UES failure (step 8) | the canonical DLQ record is published and AWAITED; only then does the handler return and the offset commit |
| TRANSIENT | the graph step throwing or returning a malformed result; a normalized publish failure (priority and bulk alike); any unexpected failure | throws; never DLQ'd; the offset stays uncommitted and Kafka redelivers (the partition waits) |
| DLQ outage | the DLQ publish itself fails | throws; the refused record is redelivered — never a silent loss |

`UES_VALIDATION_FAILURE` and `SCHEMA_VALIDATION_FAILED` are deliberately distinct: the first means the classified
input passed its ingress checks but the assembled Universal Event did not pass the UES schema; the second means the
classified input itself was structurally invalid. A malformed graph result is enrich's own failure and is never
reported as either.

**The DLQ record** is metadata and source coordinates only: no copy of the event, payload, `source_raw`, entities,
graph data, classification values or validator text. Key `${source_topic}:${source_partition}:${source_offset}` (the
offset a string); `source_key` is null. Its `request_id` header is the inbound canonical id, or one minted for the
DLQ record only. The organization is **verified** only after the ingress schema passed AND header and body agreed —
so structural and ingress refusals carry no organization, while `UES_VALIDATION_FAILURE` carries the verified
organization and the re-checked `connector_id` / `source_event_id` / `source_idempotency_key`, with the closed
detail code `ues.<top-level UES property>` (or `ues`).

**Duplicates, not exactly-once.** A normalized publish that succeeds before a crash ahead of the source commit is
redelivered and republished: the body is deterministic for the same input and graph result; only `produced_at`
differs. A DLQ publish followed by such a crash leaves a bounded duplicate DLQ record with the same source
coordinates (and key).

## Rollout order

Strict enrich refuses classified records whose envelope is not canonical. Having all five header NAMES is not
enough: classify builds before `3ec26eb` emitted all five without verifying their own input. So:

1. deploy a classify build containing `3ec26eb` (or later, with its guarantees);
2. identify and drain EVERY `orqentra.pipeline.classified` record produced by an OLDER classify deployment — the
   boundary is the strict-classify deployment/cutover, not a commit date, and neither retention age nor the presence
   of five headers proves a record canonical unless the cutover time is known;
3. only then deploy strict enrich.

## Tests

- `npx jest` — unit specs (envelope, DLQ builder against the shared schema, service; the canonical assembly is
  pinned against the REAL UES validator).
- `scripts/test-enrich-structural-harness.ps1` — real-broker proof in a DISPOSABLE Kafka (offsets, sentinels, DLQ and
  normalized-topic outages, injected graph faults at the placeholder seam).
- `scripts/test-pipeline-dlq-contract.ps1` — the canonical DLQ contract across all four pipeline producers.

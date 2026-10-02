# orqentra-validate

**Layer:** Normalization Pipeline — Stage 1 of 4  
**Language:** TypeScript / NestJS  
**Replicas:** 3–20 (scales on `raw.events` consumer lag)

## Responsibility

The first normalization stage. Validates, deduplicates, and detects late arrivals for every raw event before it enters the normalization pipeline.

## Processing Steps

0. **Structural verification** — every raw record, before anything reads its body. A null value (`MESSAGE_VALUE_MISSING`), a value that is not UTF-8 JSON (`MESSAGE_NOT_JSON`) or a broken six-header raw envelope — the five pipeline headers plus, since H1c-F5, the mandatory raw-hop `event_type_fence_generation` (canonical positive BIGINT decimal, carried as an exact string; a pre-F4 unfenced record is refused by design) — (`ENVELOPE_HEADER_MISSING`, `ENVELOPE_HEADER_MALFORMED`, `ENVELOPE_VERSION_UNSUPPORTED`, `ENVELOPE_PRODUCER_UNEXPECTED`, and `ENVELOPE_ORGANIZATION_MISMATCH` when the header and body organizations differ) is refused to the DLQ with a closed reason and its source coordinates, before dedup, the contract lookup or any tenant-scoped work. `service_name` must be `orqentra-ingest` — an integrity check, not authentication. The offset commits only after that DLQ publish succeeds; a failed one throws and the record is redelivered. The event's `request_id` is never minted here. See `src/validation/raw-envelope.ts` and "Raw-ingress verification" in `contracts/kafka-message-headers.md`; proved against real Kafka by `scripts/test-validate-structural-harness.ps1`.
1. **Schema validation** — the required body fields and the header/body organization equality (closed `SCHEMA_VALIDATION_FAILED` / `ENVELOPE_ORGANIZATION_MISMATCH` refusals).
2. **Deduplication** — Redis `EXISTS` on `dedup:<source_idempotency_key>`; if present the event is a true duplicate and is skipped. The key is written (`SET … EX 3600`, no NX) only AFTER the event has been published to its next Kafka destination — the validated topic, or the DLQ for a contract rejection. A failed publish, a Redis failure or a crash therefore leaves the source offset uncommitted and Kafka redelivers the record; it is never skipped as a "duplicate". At-least-once, not exactly-once: an ambiguous publish or a failed mark may add one copy with the SAME `event_id`. Proved against real Kafka by `scripts/test-validate-delivery-harness.ps1`.
3. **Event-type contract enforcement (E3; generation-bound since H1c-F5)** — the ONE declaration decision point in the pipeline. `PgConnectorContractLookup` reads, in ONE statement as the `orqentra_validate` role, the connector's `source_system` and the IMMUTABLE declaration of exactly the record's fencing generation (`connector_event_type_declaration_generations`, V042) — never the current declaration and never the current generation — under the VERIFIED organization's RLS context plus explicit organization predicates on both tables; a generation with no history row is refused as `connector_contract` (closed cause `fence_generation_unknown`); `readSourceEventTypeCarrier` reads `payload._source_event_type` verbatim (no `source_raw` fallback); `decideEventTypeContract` decides. A refusal is `CONNECTOR_UNKNOWN_EVENT_TYPE` on the canonical DLQ with detail `connector_contract` (not found — missing and foreign are indistinguishable — or an empty / malformed stored declaration), `body.source_system` (stored source system differs) or `event_type_contract` (carrier absent, malformed or undeclared), and the dedup key is marked only after that DLQ publish. A database failure THROWS: no DLQ record, no mark, no offset commit — the record is redelivered. No sync-log or other database write (approved D2). Proved end to end by `scripts/test-validate-enforcement-harness.ps1`.
4. **Late arrival detection** — computes `arrival_lag_sec = processing_time - event_time`. Sets `is_late_arrival = true` if `arrival_lag_sec > 300`. Events with `arrival_lag_sec > 86400` are stored but excluded from anomaly scoring.

## Consumed Topics

- `orqentra.raw.events.*`

## Published Topics

- `orqentra.pipeline.validated`
- `orqentra.dlq.pipeline` — refused records, as the canonical metadata-only record of `contracts/pipeline-dlq-record.schema.json`: closed reason and detail code, source coordinates (offset as a string), key `topic:partition:offset`, `organization_id` only when verified (header omitted otherwise), no raw event. No consumer exists.

## Primary Dependencies

- Kafka
- Redis (deduplication: `EXISTS`, then `SET … EX` after a successful publish)
- PostgreSQL (connector event type contracts — read-only): MANDATORY. Startup requires `POSTGRES_HOST`, `POSTGRES_PORT`, `POSTGRES_DB`, `POSTGRES_USER` (exactly `orqentra_validate`) and `POSTGRES_PASSWORD`, then verifies the role's F5 posture (`infra/docker/postgres/operator/orqentra_validate_grants.sql`: `connectors(id, organization_id, source_system)` + the four declaration-history columns; V042 required) before the consumer exists; any failure refuses start. Pool: 5 connections, 3 s connect timeout, 3 s statement timeout. The credential is never tracked. E5 delivers it: `scripts/validate-db-credential.ps1` provisions the role (committed F5 grant script) and keeps its password DPAPI-encrypted outside the repository; `scripts/validate-runtime.ps1 -Action activate` refuses unless the pre-F4 raw-backlog barrier (`-Action barrier-capture` / `barrier-status`, `tools/raw-backlog-barrier/`) is proven DRAINED from Kafka offsets, then verifies the role and recreates ONLY this container with the non-auto-merged overlay `infra/docker/docker-compose.validate-db.yml` (literal `orqentra_validate`, fail-closed password), the secret reaching only that one `docker compose` child's environment. Rollback restores the snapshotted pre-E3 IMAGE; there is no permissive mode. A permanent allowlist test (`src/config/runtime-environment.guard.spec.ts`) pins every environment variable this service reads. **Not run against real development** — provisioning and activation there is the E6 cutover, BLOCKED until H1.

## Operator tooling (not in the image)

`tools/raw-backlog-barrier/` — the H1c-F5 pre-F4 raw-backlog activation barrier (pure core `barrier.ts`, read-only
Kafka reader `kafka-source.ts`, CLI `cli.ts`). Excluded from `tsconfig.build.json`; driven by
`scripts/validate-runtime.ps1`; proved on a disposable broker by `scripts/test-validate-fence-harness.ps1`.

## Status

Implemented in committed source: structural verification, delivery integrity, E3 event-type enforcement and H1c-F5
generation-bound enforcement. **NOT DEPLOYED**: real-development `orqentra_validate`, its grants and credential are not
provisioned, and no live raw-backlog barrier has been captured.

# orqentra-classify

**Layer:** Normalization Pipeline — Stage 3 of 4
**Language:** TypeScript / NestJS
**Replicas:** 3–20 (scales on `orqentra.pipeline.resolved` consumer lag)

## Responsibility

Verifies every resolved record, runs the event-type contract check and the rule engine, and assigns the
classification fields and the priority/bulk route to every event.

## Topics

| Direction | Topic | Notes |
|---|---|---|
| Consumes | `orqentra.pipeline.resolved` | only producer: `orqentra-resolve` |
| Publishes | `orqentra.pipeline.classified` | the ONE classified topic; priority/bulk is the body's `classified_route` plus the `classified_route` header |
| Refusals | `orqentra.dlq.pipeline` | the canonical pipeline DLQ record (`contracts/pipeline-dlq-record.schema.json`) |

There are no separate priority and bulk Kafka topics.

## Dependencies

- Kafka — the only runtime dependency.
- No Redis. No PostgreSQL. The event-type contract lookup and the per-organization rules are in-process
  placeholders (see "Carried debt").

## Processing order

1. **Value** — a null Kafka value is refused (`MESSAGE_VALUE_MISSING`); it is never read as `{}`.
2. **JSON** — the value is decoded as strict UTF-8 and parsed; invalid UTF-8, empty or malformed JSON is refused
   (`MESSAGE_NOT_JSON`). The text is never copied or logged.
3. **Five-header envelope** (`contracts/kafka-message-headers.md`) — each exactly once, already canonical, strictly
   UTF-8 decoded, never normalized or filled from the body:
   `schema_version` exactly `"1"` · `organization_id` canonical lowercase UUID ·
   `request_id` `^[A-Za-z0-9._:-]{1,128}$` · `service_name` exactly `orqentra-resolve` (an integrity and misrouting
   check, NOT authentication) · `produced_at` `YYYY-MM-DDTHH:mm:ss.sssZ` naming a real instant (no skew or age policy).
4. **Body schema** — the existing required fields and `arrival_lag_sec` (a number); `organization_id`,
   `connector_id`, `event_id`, `source_raw`, `source_system` and `source_category` must be strings; `routing_config`
   must be an object whose `kafka_topic_mode` is exactly `priority` or `bulk`. `payload` is optional. This is not
   full UES validation. A primitive or array body is `SCHEMA_VALIDATION_FAILED` / `body`.
5. **Organization agreement** — header and body must name the same organization; otherwise
   `ENVELOPE_ORGANIZATION_MISMATCH` and neither wins. Nothing below runs before this point.
6. **Rule engine** — assigns `category`, `subcategory`, `preliminary_severity` and `ai_tags` (first match wins;
   `system.unclassified` when nothing matches). ERP rules key on the canonical carrier `payload._source_event_type`,
   read verbatim through classify's one reader (`event-type-carrier.ts`) — never `source_raw`. This is
   CLASSIFICATION, not a declaration check: an event type no connector declares is classified like any other.
7. **Route** — `priority` when the organization's `kafka_topic_mode` is `priority`, or the severity is
   critical/high/warning; `bulk` otherwise.
8. **Publish** — the classified event (the resolved body plus the seven classification fields) to
   `orqentra.pipeline.classified`, key `${organization_id}:${connector_id}`, with the five-header envelope
   (`service_name` `orqentra-classify`, the inbound `request_id` verbatim) plus `event_id`, `preliminary_severity`
   and `classified_route`.

## Failure handling

| Kind | Cases | Behaviour |
|---|---|---|
| TERMINAL | steps 1–5 refusals | the canonical DLQ record is published and AWAITED; only then does the handler return and the offset commit |
| TRANSIENT | a top-level rule-engine throw; a classified publish failure (priority- and bulk-routed alike); any unexpected failure | throws; never DLQ'd; the offset stays uncommitted and Kafka redelivers (the partition waits) |
| DLQ outage | the DLQ publish itself fails | throws; the refused record is redelivered — never a silent loss |

**The DLQ record** is metadata and source coordinates only: no copy of the event, no payload, no `source_raw`, no
event type, no free-form text. Key `${source_topic}:${source_partition}:${source_offset}` (the offset a string);
`source_key` is null. Its `request_id` header is the inbound canonical id, or one minted for the DLQ record only
(never a repair of the event). The organization is **verified** only once the body passed its schema AND header
and body agreed — and every classify refusal is structural, so every one carries no organization (null / false, no
`organization_id` header). The DLQ builder still supports a verified organization, but no classify reason uses it
since E4.

**Duplicates, not exactly-once.** A classified publish that succeeds before a crash ahead of the source commit is
redelivered and republished: the same `event_id` and the same deterministic classification, with a new
`classification_time` and `produced_at`. A DLQ publish followed by such a crash leaves a bounded duplicate DLQ
record with the same source coordinates (and key).

## Classify is NOT a declaration authority (E4)

Event-type declaration is enforced ONCE, by `orqentra-validate` (`CONNECTOR_UNKNOWN_EVENT_TYPE`, before the event is
resolved). Classify has no contract lookup, no membership check, no database and no declaration refusal: the former
permissive `EventTypeContractService` placeholder and the classify-only synonym `CONNECTOR_UNDECLARED_EVENT_TYPE`
(with classify's `event_type_contract` detail code) were retired in E4. A second check here would re-judge an event
validate already accepted against a possibly narrowed declaration, because no contract version travels with events.
`src/classification/declaration-authority.guard.spec.ts` and `scripts/test-pipeline-dlq-contract.ps1` fail if any of
that returns, or if classify gains a PostgreSQL client.

## Carried debt (NOT closed by this service's hardening)

- **Rule-level exceptions are swallowed.** `RuleEngineService.evaluate` catches an exception from an individual
  `rule.match` and skips that rule, so a broken rule can silently MISCLASSIFY an event (a later rule matches). Only
  a throw from `evaluate` itself is transient and redelivered.
- **Rule-engine logs include `source_raw`**, which can carry customer-facing text.
- **The permissive contract placeholder logs** the organization, connector and event type on every event.
- **Global registered-event enforcement** (a real contract lookup) remains a separate, later slice.
- Org-level rule overrides and the active-forecast priority signal are not implemented.

## Rollout order

Strict classify refuses resolved records whose envelope is not canonical. Having all five header NAMES is not
enough: resolve builds before `185295b` could emit all five while still accepting, minting or coercing an invalid
inbound envelope. So:

1. deploy a resolve build containing `185295b` (or later, with its guarantees);
2. identify and drain EVERY `orqentra.pipeline.resolved` record produced by an OLDER resolve deployment — the
   boundary is the strict-resolve deployment/cutover, not a commit date, and retention age proves nothing unless
   the cutover time is known;
3. only then deploy strict classify.

## Tests

- `npx jest` — unit specs (envelope, DLQ builder against the shared schema through classify's own Ajv, service).
- `scripts/test-classify-structural-harness.ps1` — real-broker proof in a DISPOSABLE Kafka (offsets, sentinels,
  DLQ and classified-topic outages, injected rule-engine failure, the stubbed undeclared-event branch).
- `scripts/test-pipeline-dlq-contract.ps1` — the canonical DLQ contract and the enforcement-OFF guard.

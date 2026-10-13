# 03 — Backend Rules

Engineering rules for all Orqentra backend services (TypeScript/NestJS and C#/.NET 8).

---

## Service Design Rules

| Rule | Detail |
|------|--------|
| Single responsibility | Every service owns one domain and one domain only. `orqentra-store` writes to ClickHouse. `orqentra-correlate` does RCA. Never both in one service. |
| Stateless services | All service state lives in databases. Pods can be replaced or scaled horizontally without data loss. |
| Fail fast | Services crash on unrecoverable errors. Kubernetes restarts them. Kafka retains messages — no events are lost during restarts. |
| Independent deployability | Each service has its own Docker image, deployment spec, and release cycle. Services share no code except via the `/packages` libraries. |
| Observable by default | Every service emits structured JSON logs (pino / Serilog), Prometheus metrics on `:9090/metrics`, and OpenTelemetry traces. |

---

## Communication Rules

| Pattern | When to Use |
|---------|-------------|
| Kafka (async) | Default, and still the only event TRANSPORT. All event flow, AI results, notifications. `orqentra-ingest` — not the connector — is what publishes a submitted raw event to Kafka. |
| HTTP (sync) | Gateway → orqentra-api and orqentra-iam, when a response is required in the same request path. ALSO connector execution inside `orqentra-api` → `orqentra-ingest`: a connector must know its event was accepted before it may mark a dispatch claim and advance a checkpoint, so that acknowledgement has to arrive in the same request path. This is the ONLY additional synchronous internal boundary, it carries exactly one raw event per request, and it does not make HTTP a general substitute for Kafka. |
| Redis Pub/Sub | orqentra-realtime pushing to WebSocket clients. |
| gRPC (mTLS) | Native Agent → orqentra-ingest for high-throughput infrastructure events only. |

Services discover each other via Kubernetes DNS. URLs are never hardcoded.

---

## Kafka Rules

- Every Kafka message must include: `schema_version`, `organization_id`, `request_id`, `service_name`, `produced_at`. See `/contracts/kafka-message-headers.md`.
  - `schema_version` header = the Kafka **envelope** version `"1"`. It is not the UES body `schema_version` `"1.0.0"` set by `orqentra-enrich`; never write `"1.0"`.
  - The tenant header is `organization_id`, never `org_id`.
  - `request_id` = the canonical request id (`^[A-Za-z0-9._:-]{1,128}$`) of the OPERATION that produced the event: one id per HTTP connector operation, the same on every event it dispatches, never the event's identity (`event_id`) and never part of idempotency. Tracing metadata only — an invalid or missing id is replaced, never rejected. See the "Request id" section of `/contracts/kafka-message-headers.md`.
  - `service_name` = the service that published **this record** (never the previous hop's); `produced_at` = ISO-8601 UTC minted at **this publication** (`new Date().toISOString()`), never copied from the event.
  - Delivered for the five pipeline producers (ingest, validate, resolve, classify, enrich), pinned by their producer specs and `scripts/test-pipeline-producer-headers.ps1`.
  - **Verified at raw ingress by `orqentra-validate`**: all five headers, `service_name` exactly `orqentra-ingest` (an integrity assertion, not authentication), header `organization_id` exactly equal to the body's, and a null or non-JSON value — each refused BEFORE dedup and any tenant-scoped work, as an awaited DLQ publication with a closed reason; a failed DLQ publish throws so the record is redelivered. Validate never mints a request id for an event. See "Raw-ingress verification" in `/contracts/kafka-message-headers.md`.
  - **Verified at the validated topic by `orqentra-resolve`**: the same five headers with `service_name` exactly `orqentra-validate`, header `organization_id` equal to the body's, and `organization_id` / `source_system` / `source_raw` as strings — each terminal defect refused to the canonical DLQ BEFORE any entity-registry or routing (Redis) work; Redis, registry and publish failures throw and are never DLQ'd. Deploy the enveloping validate first and drain before enabling it. See "Validated-topic verification" in `/contracts/kafka-message-headers.md`.
  - **Verified at the resolved topic by `orqentra-classify`** (`3ec26eb`) and **at the classified topic by `orqentra-enrich`** (`948d2bf`): the same five headers with `service_name` exactly `orqentra-resolve` / `orqentra-classify` respectively, strict UTF-8, and header `organization_id` equal to the body's — each terminal defect refused to the canonical pipeline DLQ as an awaited publication; transient failures throw and redeliver. See "Resolved-topic verification" and "Classified-topic verification" in `/contracts/kafka-message-headers.md`.
  - **The canonical DLQ record is delivered for all four consumers** (validate, resolve, classify, enrich) — see "The pipeline DLQ" in `/contracts/kafka-message-headers.md`. *(This replaced a line saying classify/enrich verification and their DLQ record were not yet delivered — true before `3ec26eb` / `948d2bf`.)*
  - **Still NOT live:** connector event-type **declaration** enforcement. The validate and classify connector-contract lookups are permissive placeholders, so an undeclared `_source_event_type` is not rejected at runtime yet; its data gate — an authorized real-data run of the read-only declaration preflight exiting `0` (docs/06 → "Event-type declaration preflight — read-only operator tool") — was SATISFIED on 2026-09-30 by the post-repair fleet run. The enforcement DESIGN is done and approved (docs/06 → "Runtime event-type enforcement — design and implementation plan": enforce once at `orqentra-validate` with `CONNECTOR_UNKNOWN_EVENT_TYPE`; database failures throw and are never DLQ'd; the record is the canonical DLQ plus closed logs, with no sync-log write). E1 delivered only its non-activating database authority (the `orqentra_validate` grant script, NOT provisioned in real development); E2 delivered the contract lookup (`PgConnectorContractLookup`), the strict stored-declaration parser, the `payload._source_event_type` carrier reader and the pure decision core in `services/orqentra-validate/src/contract/` — and E3 MOUNTED them in validate's source: startup requires the `POSTGRES_*` configuration (user exactly `orqentra_validate`) and a passing E1 posture check before the consumer exists (fail closed, no fallback); the permissive placeholder is deleted; a refusal is `CONNECTOR_UNKNOWN_EVENT_TYPE` on the canonical DLQ (`event_type_contract`, `connector_contract`, `body.source_system`) with the dedup mark only after the DLQ publish; a database failure THROWS (no DLQ, no mark, no commit). A permanent guard (`contract-mounted.spec.ts`) fails if the placeholder returns or the path is bypassed. E3 is DONE + PUSHED + VERIFIED (`f699bfd`; closeout gate PASS). E4 retired classify's permissive contract placeholder and the `CONNECTOR_UNDECLARED_EVENT_TYPE` synonym: **validate is the sole declaration authority**; classify must never look a declaration up, hold database authority for one, decide membership or emit a declaration refusal (guarded by `declaration-authority.guard.spec.ts` and `test-pipeline-dlq-contract.ps1`), and it reads the carrier only for rule selection. **E3 is NOT DEPLOYED:** real-development enforcement is NOT ACTIVE, `orqentra_validate` is not provisioned there, and the real-development cutover is BLOCKED until a discovery-coverage guard exists (D4).
- **Do not assume idempotent or transactional producers.** `orqentra-validate` uses the default
  kafkajs producer (non-idempotent, non-transactional, `acks=-1`). An acknowledgement is not
  exactly-once, and a failed send is ambiguous: the record may have been written anyway, so a retry or
  a redelivery can publish the SAME `event_id` again. The pipeline therefore accepts a bounded
  at-least-once duplicate in preference to silent loss (see the dedup rule below).
- Kafka offsets are committed **only after** successful downstream processing — never pre-commit.
- **There is NO generic bounded Kafka retry engine** (no retry topic, no `retry_count`, no attempt counter). A dependency or publish failure THROWS, the offset stays uncommitted and KafkaJS redelivers the record. A record a consumer TERMINALLY refuses may be published to the pipeline DLQ `orqentra.dlq.pipeline` (canonical record: `/contracts/pipeline-dlq-record.schema.json`); the consumer must never return normally from a terminal refusal until that durable write has succeeded, so a DLQ outage blocks the partition rather than losing the record.
- Consumers scale on Kafka consumer lag via HPA.
- **A dedup key records a COMPLETED handoff, never a started attempt.** A stage that suppresses
  duplicates (today `orqentra-validate`, keyed on `source_idempotency_key`) checks the key first and
  writes it only after the publish to its next Kafka destination has succeeded. Claiming it before the
  publish turns a failed publish into a redelivery that is skipped as a "duplicate" — silent loss.
  Every failure before the mark propagates, so the source offset is not committed. The guarantee is
  at-least-once: an ambiguous publish or a failed mark may yield one extra copy with the SAME
  `event_id`; that bounded duplicate is accepted, silent loss is not, and nothing here is exactly-once.
- **Commit a partition only across a CONTIGUOUS run of completed records.** Kafka keeps one position
  per partition, and committing N means everything below N is done. A consumer that finishes records
  out of order (batching, a join window, retries) must never commit a record's own `offset + 1` as it
  completes: that carries the position past earlier records still pending, and a restart then skips them
  forever. Register each record on receipt; commit only the position after the highest contiguous run of
  records that are durable or deliberately skipped; keep one commit in flight per partition; fence
  completions by consumer-group epoch so a record from a revoked assignment can never mark or commit
  anything in the new one. A failed write is retained and retried, not dropped. `orqentra-store` is the
  reference (`src/store/partition-commit-tracker.ts`).

---

## Database Rules

### Write Order

When a single operation touches multiple databases, always follow this order:
1. Kafka — delivery guarantee before any database write
2. ClickHouse — primary event store confirmed
3. Neo4j/AGE — graph enrichment (references event_ids that must exist)
4. Pinecone — semantic index (rebuildable if missing)
5. PostgreSQL — operational metadata
6. Redis — always derived from confirmed durable data

### Query Rules

- Every database query on tenant data must include `WHERE organization_id = $org_id`.
- PostgreSQL: Row-Level Security (RLS) policies enforced per tenant.
- ClickHouse: Per-org users with row policies.
- Redis: All keys namespaced as `orqentra:{domain}:{org_id}:{key}`.
- Neo4j/AGE: All graph queries scoped to org namespace.
- Pinecone: All queries filtered by `organization_id` metadata.

### No Direct DB-to-DB Communication

Databases never talk to each other directly. Only services communicate with databases.

---

## API Response Rules

- All REST responses use the standard envelope — see `/contracts/standard-api-response.json`.
- All errors use machine-readable codes from `/contracts/error-codes.md`.
- All timestamps are ISO 8601 UTC.
- All IDs are UUID v4 lowercase with hyphens.
- All list endpoints use cursor-based pagination.
- All POST requests accept `Idempotency-Key` header.

---

## Configuration Rules

- All configuration loaded from environment variables.
- Environment variables validated at startup with zod (TypeScript) or `IOptions<T>` (C#) — service fails to start if required config is missing.
- Never hardcode: service URLs, database connection strings, API keys, tenant IDs.
- Kubernetes DNS for service discovery: `http://orqentra-iam.orqentra-prod.svc.cluster.local`.

**Scope of the "never hardcode URLs" rule.** It governs INTERNAL Orqentra service locations, which
differ per environment and are resolved by configuration and service discovery. It does **not** govern
a security-pinned EXTERNAL vendor origin: where a SaaS vendor publishes one global endpoint and that
endpoint is part of the source's security contract, the origin belongs in adapter code as a constant,
and making it configurable would hand a tenant or an operator the ability to redirect the connector's
credential to a host of their choosing. Business Central is the worked example — its configuration
schema deliberately has no URL field of any kind, and `login.microsoftonline.com` /
`api.businesscentral.dynamics.com` are constants in one file. See
`docs/08_SECURITY_RULES.md` → "Connector outbound integrations".

## Inter-service runtime edges

**`orqentra-api` validates human tokens offline** with IAM's public key; it never calls IAM to
authenticate a user. **Since Item 12 its ONE runtime call to `orqentra-iam` is organization-scoped
service-token acquisition** for the connector dispatcher (`IamServiceToken__*`, required at startup) —
active in real development since the S5 cutover (2026-09-29):

> **SUPERSEDED (Item 12 S5 cutover, 2026-09-29):** the pre-Item-12 statement "`orqentra-api` does NOT call `orqentra-iam` at runtime … holds no IAM URL, no IAM HTTP client and no IAM credential" no longer holds; the edge table below is current.

| Edge | State |
|---|---|
| `orqentra-iam` `POST /v1/auth/service-token` | Capability present in code. **Configured, and therefore mapped, in real development since the S5 cutover (2026-09-29)** for the one principal `orqentra-api-connector-dispatch` — reachable only once an API containing the `aud`/`token_use` enforcement (`f34bad0`) had been restarted alongside IAM (see the activation gate below). **REQUIRED: it must stay unconfigured in every other deployed environment until the API validates `aud` and `token_use` there.** See the activation gate below |
| `orqentra-api` → `orqentra-iam` token acquisition | **WIRED (Item 12, S5a) and ACTIVE in real development since the S5 cutover (2026-09-29).** Registered and REQUIRED at startup (`IamServiceToken__*`); the generic dispatcher acquires a per-organization token before every send. See "Authenticated ingest (Item 12, S5a)" below |
| `orqentra-api` → `orqentra-ingest` event dispatch | Exists (`Connectors:IngestBaseUrl`), **authenticated with `Authorization: Bearer <service token>`** since S5a |
| `orqentra-ingest` bearer validation | **MOUNTED IN CODE (Item 12, S5a)** on `POST /v1/events` only: the S3a verifier in a route guard, then the S3b binder. `/health` and `/health/ready` stay anonymous. **ACTIVE in real development since the S5 cutover (2026-09-29)**; an anonymous `POST /v1/events` answers 401. |

**SERVICE-PRINCIPAL ACTIVATION GATE.** Shipping the token endpoint is not the same as turning it
on, and the order matters in one direction only. **`orqentra-api` now validates the audience
(`orqentra-api`) and the principal class (`token_use = user`) during authentication**, so a token
addressed elsewhere, or minted for a machine, is a 401 before it can become an authenticated tenant
caller. **That closes the code-level gap — but it is a repository fact, not an environment fact.**
Git containing the validator does not prove any environment is running it. The deployment rule is
therefore unchanged: **provisioning the service-principal configuration in an environment remains
prohibited until this API enforcement has been deployed AND verified in that same environment.**
With the configuration absent the issuing route is never mapped, so the safe state is also the
default state and requires no flag. **Real development satisfied the gate by ordering** at the S5
cutover (2026-09-29): the issuing route became reachable only when IAM was restarted in cutover step 3,
together with an API restarted from a tree containing the S1b enforcement (`f34bad0`, pinned by
`CrossResourceTokenIsolationTests`), and the cutover gate refused to go further until both restarts had
happened. It was not a separate runtime probe of the running API. Full rule and rationale, with observed state kept separate from
the deployment requirement, in `docs/08_SECURITY_RULES.md` → "Service-principal activation gate".

This is **separate from** the human-token promotion soak, which concerns only the 401 burst when
API enforcement begins. Waiting out that soak does not authorize enabling the service principal;
only a verified API validator does.

> **SUPERSEDED (Item 12 S5 cutover, 2026-09-29):** the caller now exists — S5a wired acquisition into the connector dispatcher and `IamServiceToken__*` is required `orqentra-api` configuration. The paragraph below is the pre-S4 record; its no-dead-configuration principle still holds.

The endpoint is deliberately built before its caller so the claim model, the audience vocabulary
and the API-side validator can land as separate deployable units in the required order. **The
`orqentra-api` → `orqentra-iam` edge becomes live only when the connector dispatcher acquires
tokens** — that work is not in this change, and no configuration for it exists anywhere in
`orqentra-api`. Do not add a dead IAM URL in anticipation: unused configuration is indistinguishable
from a misconfiguration, and the fail-closed startup validation that governs internal service URLs
cannot tell the difference either.

**Transport rule for the API → IAM caller — approved, and enforced by `IamServiceTokenDestination`
since S4 (frozen D4).** The client secret and the minted token are both bearer material, so the IAM
base URL must take one of exactly three shapes: `https`; `http` to a **loopback** host; or `http` to
exactly `orqentra-iam.<namespace>.svc.cluster.local`, where Istio mesh mTLS protects pod-to-pod
transport. The Kubernetes exception is for the `orqentra-iam` service name only — a sibling
`.svc.cluster.local` service is not an accepted plain-HTTP destination. Every shape refuses userinfo,
query, fragment, a path of its own, dot-segments and backslashes. It is a property of the address,
not of an environment name, so there is no variable an operator can set wrongly, and the check lives
with the client that dials out. *(Before S4 this rule allowed only https and loopback; D4 added the
mesh-protected service-DNS shape.)*

### The API → IAM service-token provider (Item 12, S4) — built, NOT registered

> **SUPERSEDED BY S5a** — the provider is now registered and wired; see "Authenticated ingest (Item 12, S5a)". The S4 text below is the S4 checkpoint.

`services/orqentra-api/src/OrqentraApi/Connectors/Framework/Dispatch/IngestAuthentication/`:

| Type | Role | Lifetime in S5 |
|---|---|---|
| `IIngestServiceTokenProvider` / `CachingIngestServiceTokenProvider` | Per-organization cache, single flight, credential back-off | Singleton, `TimeProvider` injected |
| `IIamServiceTokenExchange` / `IamServiceTokenClient` | ONE bounded HTTP exchange with `POST /v1/auth/service-token` | Singleton over `IHttpClientFactory` |
| `IamServiceTokenHttp` | The named client's primary handler (redirects, cookies, proxy, decompression off) and infinite `HttpClient.Timeout` | — |
| `IamServiceTokenOptions` + validator, `IamServiceTokenDestination` | Platform configuration (`IamServiceToken__BaseUrl`, `__ClientId`, `__ClientSecret`) and the D4 address rule | bound + ValidateOnStart in S5 |
| `IngestServiceToken`, `IngestServiceTokenResult`, `IngestServiceTokenFailure` | Redacted token wrapper; closed result; closed failure kinds | — |
| `CanonicalOrganizationId` | The one spelling check (`"D"`, lowercase, round-trips ordinally) — refuses, never rewrites | — |

**Nothing is wired.** The composition root registers none of it, binds no `IamServiceToken` section and
requires none at startup, and `ConnectorRawEventDispatcher` takes no provider and still sends no
`Authorization` header — pinned by `IngestServiceTokenUnwiredTests`. **S5** registers it, places
acquisition inside the existing 15-second dispatch deadline (the exchange has its own 5-second
sub-deadline, so the Odoo claim lease is not enlarged), sends the bearer token, and maps a failure
before the send: transient kinds → `TransientFailed + DefinitelyNotSent`; every other kind → a new,
narrowly named `ProtocolFailedBeforeSend` factory whose pairing is FIXED at
`ProtocolFailed + DefinitelyNotSent` (frozen D5 — no general `ProtocolFailed(message, certainty)`);
caller cancellation → `ConnectorDispatchCanceledException(DefinitelyNotSent)`. Nothing maps to
`Accepted`. Security semantics are in `docs/08_SECURITY_RULES.md` → "The API → IAM service-token
provider".

### The ingest service-token verifier (Item 12, S3a) — built, NOT mounted

> **SUPERSEDED BY S5a** — the verifier is now mounted in `ServiceTokenGuard` and fed by the S5a configuration loader; see "Authenticated ingest (Item 12, S5a)". The S3a text below is the S3a checkpoint.

`services/orqentra-ingest/src/auth/` holds `ServiceTokenVerifier`, the component S5 will mount
fail-closed on `POST /v1/events`. **Today nothing on the request path uses it**: `AppModule` does
not import it, no guard, interceptor or middleware consumes it, and the service needs no key or
issuer configuration to start. `service-token-unmounted.spec.ts` pins all three, and pins that an
unauthenticated `POST /v1/events` is still a 202 — a test S5 must INVERT, not delete.

| | |
|---|---|
| Verification material | IAM's RS256 **public** key as a static PEM plus the exact issuer, passed to the constructor — the same static-PEM model `orqentra-api` uses. No JWKS. Private key material is refused at construction, because `createPublicKey` silently derives a public key from a private PEM. RSA only, ≥ 2048 bits. |
| Configuration source | **Not decided in S3a.** The verifier takes explicit options; which environment variables feed them is an S5 decision, made when something actually needs them. No variable is read and none is added to any launcher or compose file. |
| Library | `jsonwebtoken` (^9.0.3, already in the lockfile as the verifier inside IAM's `passport-jwt`). It establishes only the signature and `algorithms: ['RS256']`; every other check is the verifier's own code, so each refusal is classified by our code rather than by parsing a library message. |
| Contract copy | `service-token.contract.ts` keeps an ingest-local copy of the audience, `token_use` and scope values, as IAM does, rather than depending on `@orqentra/shared-auth`: no service consumes that package, its entry point is its built `dist/`, and the pipeline image builds only one service. A spec pins the copy against both shared-auth and IAM's own vocabulary. |
| Result | A closed `ServiceTokenVerification`: either a frozen principal (`organizationId`, `subject`, `tokenId`, `expiresAt`) or a closed `ServiceTokenRejection` class. It is **internal** — not an HTTP status, not an error code, not a client contract. Public failure semantics are S5's decision. |
| Never throws, never logs | Every input, including non-strings and garbage, returns a result. No claim value and no library message leaves `verify()`. |

The exact claim contract is in `docs/08_SECURITY_RULES.md` → "The ingest service-token verifier".

### The ingest connector binding (Item 12, S3b) — built, NOT mounted

> **SUPERSEDED BY S5a** — the binder is now mounted after the guard, over the S5a pool; see "Authenticated ingest (Item 12, S5a)". The S3b text below is the S3b checkpoint.

`ConnectorBinder` takes a verified S3a principal plus the three identity values the existing
`IngestEventDto` already carries (`organization_id`, `connector_id`, `source_system`) — no new
request field and no public contract. It is not reachable from `POST /v1/events`; S5 mounts it after
the verifier.

| | |
|---|---|
| Driver | `pg` (^8.12.0, the version already in the lockfile for `orqentra-iam`) — raw, no ORM. `PgConnectorBindingLookup` needs only `connect()` from a pool and never builds one |
| Configuration | **None in S3b.** The pool, its connection settings and their environment variables are S5's decision; the application starts with no PostgreSQL configuration, pinned by `service-token-unmounted.spec.ts` |
| Split | `ConnectorBinder` decides (order, equality, persisted-state checks, closed outcomes) and holds no SQL. `PgConnectorBindingLookup` owns the one transaction and its SQL, exported as `CONNECTOR_BINDING_SQL` so a test pins the exact text |
| Failure | Never throws, never logs. Any lookup failure becomes `unavailable`; `ConnectorBindingLookupFailed` carries fixed text and no cause |

The security contract — authority, order, RLS, foreign-equals-missing — is in
`docs/08_SECURITY_RULES.md` → "The ingest connector binding".

### Authenticated ingest (Item 12, S5a) — ACTIVE in real development

S5a (`74f2030`) wires S3a, S3b and S4 into the live code path. S5b (`a92e7f7`) added the operator
tooling, and the **runtime-only S5 cutover (2026-09-29, no commit) activated it in real development**:
the service principal is configured, `orqentra_ingest` is provisioned, and the ingest container runs
the S5 image. No auth-bypass or optional-auth mode exists.

> **SUPERSEDED (Item 12 S5 cutover, 2026-09-29):** the S5a checkpoint read "It is committed locally only and activated by S5b: no deployed or real-development environment runs it until the S5b operator activation … is reviewed and done." That activation is done; see above.

**Local start-up (S5b tooling; used by the cutover and by every later start).**
- `start-local-dev.ps1` loads the service principal's IAM half (the verifier) into the IAM phase only,
  and its API half (the raw secret) into the API phase only.
- It forwards `-IamBaseUrl http://127.0.0.1:<IamPort>` to `run-api-local.ps1`.
- Both launchers fail closed on a missing or partial principal, and each refuses the other service's
  half.
- The ingest container gets its S5 settings only through `scripts/ingest-runtime.ps1` and the
  `docker-compose.ingest-auth.yml` overlay.

The ordered, gated real-development sequence was `scripts/ingest-auth-cutover.ps1` — retained as a
one-shot historical cutover tool whose frozen-origin guard (origin/main must be S4 `f941b3a`) now
refuses by design and must not be weakened. Container recreation, rotation and disable use
`ingest-runtime.ps1`, `ingest-db-credential.ps1` and `ingest-service-principal.ps1`. See "Authenticated
ingest activation tooling (Item 12, S5b)" in `docs/08_SECURITY_RULES.md`.

**Validate runtime (E5 tooling; NOT run against real development).** The validate container gets its
contract-database configuration only through `scripts/validate-runtime.ps1` and the
`docker-compose.validate-db.yml` overlay (never auto-merged); the `orqentra_validate` role and its DPAPI
credential come only from `scripts/validate-db-credential.ps1`. The real-development cutover (E6) is
BLOCKED until H1. See "Validate credential and runtime tooling (E5)" in `docs/08_SECURITY_RULES.md`.

**Event-type coverage (Runtime Event-Type H1 — DONE + VERIFIED 2026-10-03, committed source only, NOT DEPLOYED — run admission ACTIVE in committed source since H1b; declaration replacement guard, audit and discovery coverage report H1c DONE in committed source, NOT DEPLOYED; the fence's NOLOGIN owner bootstrap, H1c-F2a, is DONE as operator tooling).** A migration never creates a SECURITY DEFINER owner role or leaves a definer function owned by the migration identity: the owner is an operator prerequisite that the migration asserts and refuses without (H1c-F2a). **Since V042 (H1c-F2) the database maintains `connectors.event_type_fence_generation` and `connector_event_type_declaration_generations` itself:** no application code may write either (a write that sets the generation is refused), no repository writes the history, and a connector can no longer change `organization_id` or `id`. Code that deletes a connector (tests, operator tools) must delete its history rows first (`ON DELETE NO ACTION`). Since H1c-F3 the API reads the generation ONLY in the H1b ownership statement, beside the declaration; the eligibility service alone turns it into a `ConnectorEventTypeFence` (a null / non-positive value is corruption: `ConnectorEventTypeFenceStateException`, never "assume 1"), and every emitting executor must pass its run's frozen fence to every `DispatchAsync` — never re-read, refreshed or rebuilt mid-run. A new emitting executor must take the fence from `ExecuteAsync` and be added to the dispatch-site inventory guard. Since H1c-F4, `orqentra-ingest` requires it on every `POST /v1/events`, verifies it — only after authentication and a successful binding — against `event_type_fence_generation::text` read in the existing binding statement (no second query, no cache, no history, never a JavaScript Number), answers every fence defect with one fixed 409 before any Kafka call (409 is reserved for this on that endpoint), and stamps accepted raw events with the verified generation as `event_type_fence_generation`. Since H1c-F5 `orqentra-validate` REQUIRES that raw header (missing / repeated / non-canonical is a structural envelope refusal before dedup and lookup — never "generation 1", never the current declaration), carries it as an exact decimal string, and judges membership against the immutable `connector_event_type_declaration_generations` row of exactly that generation in its ONE generation-bound statement — never `connectors.event_type_definitions` and never a comparison with the current generation (an old generation stays valid for events ingest already accepted). It consumes the header and never forwards, logs or DLQs its value. Activating an F5 validate is gated on the pre-F4 raw-backlog barrier (`scripts/validate-runtime.ps1`); there is no dual-mode parser. Since H1c a PUT that SUPPLIES `event_type_definitions` goes only through `IConnectorDeclarationReplacement`: the existing 422 validation first, then coverage against the connector's CURRENT NORMAL plan (each adapter's `IConnectorCurrentPlanCoverageSource`, resolved by the persisted `source_system` — generic code never branches on a source), then ONE transaction in `PostgresConnectorRepository.TryReplaceDeclarationAsync` (tenant-scoped row lock, CAS on the observed declaration text AND fence generation, an UPDATE of the declaration plus only the supplied descriptive fields, V042's triggers, the resulting generation verified against the change's classification, the `connector.event_type_definitions.updated` audit, COMMIT — an audit failure rolls back everything). Nothing else may write the declaration: the whole-row `UpdateAsync` no longer names `event_type_definitions`, so a declaration-free PUT, enable or disable can never carry a stale declaration back. The declaration path never queries runs, leases or schedulers, never waits for a run, takes no advisory lock, never writes health, and never increments the generation or touches the history itself (V042 is the single authority). A new adapter must register a current-plan source (pinned by a composition test). Discovery executors may implement `IConnectorNextRunPlanReporter` to report the next run's coverage observationally; they never admit, refuse, widen or write anything because of it. Since H1d the read-only operator tool `tools/OrqentraEventTypeDeclarationPreflight fleet-coverage` asks the same question for the whole fleet, from persisted state only: one `REPEATABLE READ READ ONLY` transaction as the fleet operator identity, the PRODUCTION plan sources bound to that transaction (`ConnectorCurrentPlanReadOnlyScan`; Odoo through `OdooDiscoveryReadOnlyScanReader`, which shares the production "latest snapshot" filter and loads only the plan keys), and the H1a authority. A new adapter must register its plan source in BOTH the host and that scan composition (pinned by a composition test). No connector run may begin
source work (Vault, vendor call, run row, dispatch) unless the event types its FROZEN plan can produce are a subset of
the stored `event_type_definitions`. The check lives at execution admission — every emitting executor behind
`ConnectorOperationOrchestrator` — never per event; a coverage defect is a deterministic configuration fault, never
event-DLQ traffic. Declaration replacement will be locked and audited. There is no bypass. H1a (DONE, NOT WIRED)
provides the pure authority in `Connectors/Framework/EventTypeCoverage/` and the per-adapter producible-set
calculations; a new Odoo mapper branch must update that adapter's `EmittableEventTypes` or CI fails. See docs/06 →
"Runtime Event-Type H1 — Discovery / Declaration Coverage Guard".

**E6 cutover discipline (E6-P1 preflight PASSED 2026-10-03; nothing deployed).** The fenced chain is activated in real development only through the committed tools and in the E6-P1 order (docs/06, "E6-P1"): legacy emission frozen (API stopped, `orqentra-ingest` stopped) → fence owner → V042 → inert validate role → barrier → F4 ingest → F3 API → pre-F5 drain → F5 validate. A component is never activated alone or out of that order; the API is launched from the working tree, so ANY API launch after `34f4f4a` is the F3 API and must not be paired with a pre-F4 ingest once a barrier exists. `scripts/ingest-runtime.ps1 -Action rollback` restores the pre-AUTHENTICATION image and is forbidden for E6. **Since E6-P2A (2026-10-03) real development runs V042** with the API down, legacy ingest stopped and the pre-F5 validate running: the database now maintains the fence generation and the per-generation history for every writer, but NO deployed service reads or verifies the fence yet. Until E6-P2B, do not start the API (it would be F3) or the ingest (it would be the pre-F4 image) outside an authorized step. **Since E6-P2B (2026-10-03) the fenced ingress is live:** the barrier is captured and drained, F4 ingest and the F3 API run (started in that order), and every API → ingest dispatch now carries and is verified against the run's frozen fence; the old pre-F5 validate still judges events permissively until P2C. The pre-F4 ingest must never run again in this cutover, and any local restart of ingest must go through `ingest-runtime.ps1 -Action activate` (which builds the fenced source), never `docker compose up` without its overlay and never `-Action rollback`. **Since E6-P2C / R1 (2026-10-03) the whole chain is live: E6 is DONE + VERIFIED.** F5 validate runs as `orqentra_validate` and refuses any raw record without `event_type_fence_generation`, so a raw producer other than the F4 ingest is now a correctness defect, not just a policy breach. A validate restart or rebuild goes through `validate-runtime.ps1 -Action activate` (never a plain `compose up`, which lacks the database overlay and would refuse to start). A connector smoke that must prove the event path needs a source record whose `write_date` advanced since its last dispatch: the Odoo claim key is `…:recordId:eventType:writeDate`, so an unchanged source yields only duplicates.

**Connector Scheduler Identity (DESIGN COMPLETE 2026-10-03; NOT IMPLEMENTED — docs/06, "Connector Scheduler Identity").** Until SI-3 lands: `ListAllEnabledBySourceSystemAsync` stays an unconditional throw and `Odoo:PollingEnabled` stays `false`; no code may add another cross-tenant read to `IConnectorRepository` or any `orqentra_api` path. The approved shape is: a separate scheduler identity reads ONLY `(organization_id, connector_id)` candidates over its own pool, then hands each one to the EXISTING `SyncNowAsync` → gate → H1b funnel under that organization as `orqentra_api`; the scheduler never evaluates eligibility, reads configuration or secrets, calls Vault or a source, or dispatches. `ConnectorSyncTrigger.Scheduled` is minted by scheduler infrastructure only. Multi-replica scheduling is coordinated by a session-level advisory leader lock, never by the process-local overlap lock alone. An enumeration failure fails the tick; it is never an empty fleet. **SI-1 (DONE 2026-10-03) delivered only the database authority** — the operator bootstrap, V043's role-scoped policy and the four-column grant script; no runtime code reads through it yet. A database migrated to the latest version now needs `orqentra_scheduler_bootstrap.sql` BEFORE Flyway (V043 refuses otherwise), exactly as V042 needs the fence-owner bootstrap; test harnesses that do not prove V043 pin `-target=042`. **SI-2 (DONE 2026-10-03) delivered only operator tooling:**
`scripts/scheduler-db-credential.ps1` and the Polling-aware launcher, which sets `ConnectionStrings__Scheduler` for the
API child ONLY when `Odoo:PollingEnabled` is effectively true and `verify-login` has passed. **No C# code reads
`ConnectionStrings:Scheduler` yet** (SI-3); a backend change must never fall back from that connection to
`ConnectionStrings:Postgres` (or the reverse) — the two identities and pools stay separate. **D-SI-1 (APPROVED
2026-10-03, implemented in SI-3): a disabled connector cannot begin a new emitting execution.** The rule lives in the
generic operational orchestrator, never in a source service, a controller or the scheduler: `enabled` is projected from
the SAME `GetOwnershipRowAsync` observation as every other admission fact (no second read, no cache, no pre-check), and
an emitting plan of a disabled connector is refused after the read-only plan freeze and BEFORE coverage, Vault, the run
row, source calls and dispatch, with a typed exception that does NOT derive from `InvalidOperationException` (so no
route-level `CONFLICT` / `BACKFILL_FAILED` catch can swallow it) mapped to 409 `CONNECTOR_DISABLED`. Non-emitting plans
(discovery, `reset_sync_state`) and test-connection never consult `enabled`. No health write, no run row, no new audit
action on the refusal; no mid-run `enabled` polling. **SI-3 (DONE 2026-10-04) implemented all of this** and the scheduler
runtime: the fleet is read ONLY through `Connectors/Scheduling` (`PostgresSchedulerFleetAuthority`, the dedicated
`orqentra_scheduler` data source that is deliberately NOT registered in DI — only the connection-free
`SchedulerRuntimeStatus` verdict is); `IConnectorRepository` has no cross-tenant method; the scheduler holds no secret
store, eligibility service, executor, dispatcher or resolver and reaches execution only through
`IOdooConnectorService.SyncNowAsync` with `ConnectorSyncTrigger.Scheduled`; candidates run sequentially under one
session-level leader lock held for the whole tick. Never add a second `enabled` read, a scheduler-side eligibility check,
a pooled scheduler connection, or a request-graph path to the scheduler authority. **SI-4 (DONE 2026-10-04) rehearsed
exactly this composition end to end** — the registered `OdooSchedulerService`, configured only by the launcher, against a
disposable V043 database — without any source change; deterministic ticks use the instance's own `StopAsync` +
`InitializeAsync` / `TickAsync`. Do not add a debug tick endpoint, a timer seam or a scheduler-specific test hook to
production code: the public instance methods are the seam. **SI-5B (2026-10-04) put it live** unchanged: Polling is enabled operationally by the launcher's
`Odoo__PollingEnabled=true` override, never by a checked-in default; the first scheduled run (enumerated by the
scheduler identity, executed through the ordinary H1b funnel as `orqentra_api`) succeeded.

**`orqentra-api`.** `ConnectorDispatchRegistration.AddIngestServiceTokenAcquisition` binds
`IamServiceToken` (`IamServiceToken__BaseUrl`, `__ClientId`, `__ClientSecret`) with `ValidateOnStart` —
the service does not start without a valid value, and there is no default. `TimeProvider.System`, the
`iam-service-token` named client (the reviewed S4 handler, no timer, no extra handlers),
`IIamServiceTokenExchange → IamServiceTokenClient` and `IIngestServiceTokenProvider →
CachingIngestServiceTokenProvider` are singletons; the dispatcher stays scoped and now takes the
provider. The test host supplies explicit TEST values (`ApiWebApplicationFactory`).

**The dispatch sequence.** One 15-second deadline covers everything: the provider is asked for a token
for `rawEvent.OrganizationId` (≤ 5 s of it); a transient failure → `TransientFailed(DefinitelyNotSent)`,
any other → `ProtocolFailedBeforeSend()`, caller cancellation → the typed cancellation with
`DefinitelyNotSent`, the deadline firing before the send → `TransientFailed(DefinitelyNotSent)`. Only then
is the request built, `Authorization: Bearer` set, and `SendAsync` entered; after that, classification is
exactly as before. One token and one POST per dispatch — no refresh-and-replay.

**`orqentra-ingest`.** `main.ts` → `prepareIngestRuntime` (`bootstrap.ts`) runs BEFORE Nest exists: the
zod loader (`config/ingest-env.ts`: `JWT_PUBLIC_KEY`, `JWT_ISSUER`, `POSTGRES_HOST`, `POSTGRES_PORT`,
`POSTGRES_DB`, `POSTGRES_USER` = exactly `orqentra_ingest`, `POSTGRES_PASSWORD`), the binding pool
(`database/binding-database.ts`: direct login, max 10, 3 s connection wait, 3 s `statement_timeout`), and a
read-only catalog posture check of that login. Any failure exits the process with a requirement-only
message. `AppModule.forRoot(runtime)` composes `IngestAuthModule` (the verifier, `ServiceTokenGuard`, the
binder over `PgConnectorBindingLookup`, the pool's shutdown). `configureIngestApp` is the one global pipe
setup, shared with the E2E harness.

**The request order** on `POST /v1/events`: `ServiceTokenGuard` (401) → the global `ValidationPipe`
(400) → the handler binds with the VERIFIED principal and the DTO's three identity values → on success
`EventsService.ingest(binding, dto, requestId)` publishes with the BINDING's organization, connector
and persisted source system. Nothing reaches Kafka unless all three steps succeeded.

**Readiness is unchanged.** `/health` and `/health/ready` stay anonymous, and `/health/ready` remains the
established Kafka/runtime readiness probe. It is NOT an attestation of PostgreSQL, JWT or service-token
security posture: that posture is enforced at STARTUP (the process does not start without it), and a
runtime binding-database outage answers 503 on `/v1/events`.

---

## Logging Rules

- All logs are structured JSON (pino for TypeScript, Serilog for .NET).
- Every log line includes: `timestamp`, `level`, `service`, `request_id`, `organization_id`.
- Never log: credentials, tokens, refresh tokens, Vault secrets, raw event payloads containing PII.
- Log levels: `error`, `warn`, `info`, `debug` — never `trace` in production.

---

## Error Handling Rules

- Use typed error classes — never `throw new Error("string")` for domain errors.
- Unhandled promise rejections crash the process — Kubernetes will restart.
- Kafka consumer errors are never silently discarded: a transient failure throws and is redelivered (there is no max-retry engine); a terminal refusal returns only after its DLQ write succeeded. See the Kafka rules above.
- HTTP errors always include the machine-readable `code` from `error-codes.md`.

---

## TypeScript-Specific Rules

- Strict TypeScript — `strict: true` in all `tsconfig.json` files.
- No `any` — use `unknown` and type guards.
- No `!` non-null assertions without a comment explaining the invariant.
- Shared types come from `/packages/shared-types` — never redefine in service code.

---

## C# / .NET-Specific Rules

- `#nullable enable` in all `.cs` files.
- No `dynamic` type.
- Use `Dapper` for ClickHouse/PostgreSQL queries — no raw string SQL without parameter binding.
- `MassTransit` with Kafka transport for all Kafka consumer/producer patterns.

---

## Connector Runtime Verification Rules

| Rule | Detail |
|------|--------|
| One writer for ordinary verification | `verified_configuration_revision` may be written for an ordinary runtime test ONLY by the generic Test Connection orchestration layer. Source adapters, source services and connection testers must not call the verification compare-and-set. The separately Manage-gated legacy activation path is the one other permitted caller. |
| Certify only what was tested | The epoch and schema version passed to the compare-and-set must be captured BEFORE the external call, from the same resolution that produced the tested configuration. Never read the connector after a successful test and certify what is current. |
| A rejected verification is discarded | Stale, secret-mutation-in-progress and not-found all mean nothing was certified. No retry, no re-read, no second compare-and-set on any path. |
| Audit is owned by the framework | The mandatory request/outcome audit pair for an audited generic operation is a constructor dependency of the orchestrating layer, never something each connector author wires. |

### Connector Operational Execution Rules

| Rule | Detail |
|------|--------|
| Operational eligibility is owned by the framework | **Once an operation is migrated to generic operational execution**, its eligibility is owned by the generic operational orchestration layer, never by the source service being gated. A source service must not be the thing trusted to call the eligibility gate: holding the gate means being able to not call it. |
| Source executors receive an already-approved configuration | A source operation executor receives a trusted execution context, an ALREADY-APPROVED typed runtime configuration, and the operation's already-validated request. Never a connector id, never an ownership row, never a connector record. |
| Source executors cannot resolve or construct their own eligibility | An executor may hold no configuration repository, no eligibility service, no runtime-configuration builder and no source-specific execution resolver. It cannot obtain a runtime configuration except from the orchestrator, so the failure mode of a mis-wired connector is "nothing runs", never "something unadmitted runs". |
| An executor is consumed only by the orchestrator | Production code other than the generic orchestrator must not inject or invoke an operation executor. A service holding one could build a configuration itself and execute an unadmitted connector, which would make the admission boundary decorative. |
| No post-gate ownership or configuration re-read | Exactly one ownership row version backs an operational run. Nothing re-reads the connector or its configuration after the gate, before or after execution. Ownership derived across two reads can describe a state the database was never in. |
| A privileged requested-action audit precedes the gate | Where an operation records the privileged action a caller REQUESTED — backfill's `backfill_started` — that audit is written fail-closed BEFORE operational eligibility, by the source service, never inside the executor. A request the gate then refuses is still recorded; an audit that cannot be written stops the request before the gate reads anything; and a connector that disappears after its request was audited answers 404 while the audit row stays. No connector read may be added merely to suppress that row. |
| Operational execution is start-time admission | Admission is decided once, before execution. A post-operation revision fence is required ONLY where an operation writes a durable claim that a configuration epoch has been proven — as ordinary test-connection verification does. Operational runs write observations, not claims, so they need no such fence. An existing claim-like write, such as a runtime detection hint, remains responsible for its own revision compare-and-set. |

**Current migration state — the rules above are no longer only a target: every ordinary Odoo
operation meets them.** Discovery, sync and backfill all run through the generic operational
orchestrator; the scheduler reaches sync only through the shared sync funnel; and
`IOdooExecutionConfigurationResolver.ResolveOperationalAsync` has been **RETIRED** — removed from the
interface and its implementation, not merely left without callers. The resolver survives only for the
two legacy questions the operational gate deliberately does not answer: `ResolveDesiredAsync` (what an
ordinary legacy test-connection should test) and `ResolveCandidateForActivationAsync` (what first
activation may certify). Every new connector is bound by the rules above from its first line.

**Why start-time admission is not a weaker rule.** A verification compare-and-set exists because `verified_configuration_revision` is itself what unblocks all future execution: a claim written after the epoch moved would unblock work nobody proved. A sync that runs to completion under a configuration that has since changed has published events genuinely fetched under the configuration that was approved, and the connector is already ineligible for the NEXT operation. Re-reading mid-run to build a fence would reintroduce the two-row-version hazard the eligibility foundation exists to remove.

### Operational execution migration state

| Operation | Admission | Notes |
|-----------|-----------|-------|
| Discovery | **MIGRATED** — generic operational orchestrator | `OdooDiscoveryExecutor` |
| Sync | **MIGRATED** — generic operational orchestrator | `OdooSyncExecutor` |
| Scheduler execution BELOW enumeration | **MIGRATED** — through the shared Sync funnel | Holds no orchestrator, no executor, no eligibility service, no resolver and no secret store |
| Scheduler ENUMERATION | **STILL FENCED — DEFERRED TO THE CONNECTOR SCHEDULER IDENTITY FRONTIER** | `ListAllEnabledBySourceSystemAsync` throws `NotSupportedException`, and `Odoo:PollingEnabled` is off by default. **Cross-tenant connector enumeration stays forbidden** until the dedicated Connector Scheduler Identity frontier defines an authorized service identity and a tenant-routing model. It is not a side effect of connector-framework generalization, and the fence must not be widened to make a scheduler work (Phase C+2, decision C, docs/06) |
| Backfill | **MIGRATED** — generic operational orchestrator | `OdooBackfillExecutor`; every mode is gated, including `reset_sync_state`; the `backfill_started` audit is written BEFORE the gate |
| Old operational resolver (`ResolveOperationalAsync`) | **RETIRED** | Removed from `IOdooExecutionConfigurationResolver` and its implementation; `ResolveDesiredAsync` and `ResolveCandidateForActivationAsync` remain for legacy test-connection and legacy activation |
| Generic Execution-Eligibility Abstraction | **DONE** | No ordinary Odoo operational consumer resolves its own eligibility; the only holders of the gate, the builder and the executors are the framework and the composition root |

**The trigger of an operational run is a CLOSED type, never a string.** `ConnectorSyncTrigger` is
minted by the server at each entry point — Manual on both HTTP routes, Scheduled only by the poller —
and converted to its persisted history label at the persistence boundary, inside the executor, by an
exhaustive switch. No route reads a trigger from a body, query or header. The previous
`string trigger = "manual"` parameter let any caller persist any text into the column sync history
uses to distinguish automated runs from user-initiated ones.

**Vault is reached only AFTER admission and after the overlap lock is held.** The scheduler used to
resolve a credential reference and check secret presence for every enumerated connector on every tick,
before anything had decided the connector was eligible — so a connector blocked by a pending secret
mutation, an unverified epoch or an unsupported schema had its secret read anyway, on a timer,
forever. The ordering is now: eligibility → executor → overlap lock → Vault.

**The per-connector overlap lock belongs to the executor, and there is exactly one.** It is a `static`
dictionary keyed on connector id on a `scoped` executor: static because the guard must span every
request and every scheduler tick in the process, scoped because a singleton would capture a scoped
secret store, history repository and health writer for the application's lifetime. Cross-instance
correctness is not this lock's job — that belongs to the atomic per-record claim.

**A refused operational run writes nothing.** Blocked by state, or losing the overlap race, means
Vault 0, network 0, sync-history 0, health 0, ingest 0. A history row per refused tick would bury real
sync history, and a connector waiting for an operator is not an unhealthy connector.

**NotFound is never an ordinary block.** A missing or cross-tenant connector is rethrown as
`KeyNotFoundException` → HTTP 404, recovered from the gate's own ownership read with no second read.
Mapping it onto the skipped result would turn a deletion race — and every cross-tenant id — into HTTP
200 with a failure body, silently replacing a security-relevant 404.

### Retiring a compatibility route

| Rule | Detail |
|------|--------|
| A retired route is an inert authenticated tombstone, or it is deleted | **Tombstone** (410) when a client can plausibly still call it — it had a live caller recently, so a cached bundle or an open tab may. **Delete** when no client ever called it: a tombstone would inform nobody. Never a third, "deprecated but still working" state. |
| Authorization still runs first | A tombstone keeps its controller's policy and is never `[AllowAnonymous]`: 401 anonymous, 403 wrong role, then 410. A deleted route relies on the fallback authorization policy, so it still answers 401 anonymous and 404 authenticated — a retirement must never become an anonymous oracle for which routes exist. |
| A tombstone is inert and constant | It may parse the caller's claims and log; nothing else. No connector lookup, no sole-instance resolution, no service, repository, Vault or network access, no audit row. Its answer is identical across every tenant state, so neither its status, its body nor its timing can disclose connector existence or count. Enforced structurally: the action is synchronous and delegates to one helper that references none of those. |
| No obsolete behaviour survives behind it | Service and repository members that served only the retired route are deleted from the contract AND the implementation — not kept for test convenience. Test observations move to the live read that replaced them. |
| One reusable error code | Retired routes answer `ENDPOINT_RETIRED` (410), with a message naming the replacement using literal placeholders — never a real id. No per-route retirement codes. The pre-existing `ODOO_LEGACY_CONFIGURATION_RETIRED` is registered and left unchanged. |

### Connector registration consistency

| Rule | Detail |
|------|--------|
| Registration metadata must agree with the adapter | `connector_type` must EQUAL the registered adapter descriptor's type; `auth_method` and `transport_mode` must be values the descriptor declares; `backfill_supported` / `incremental_sync_supported` may be `true` only when the adapter declares the LIVE `Backfill` / `IncrementalSync` capability. Enforced in `ConnectorService` before any row is written — a refused request persists nothing. |
| Descriptor-driven, never source-driven | The rule reads `ConnectorAdapterDescriptor` and nothing else. Generic registration code must never branch on a `source_system` value; a structural test pins that `ConnectorService` names none. A second connector obeys literally the same rule as the first. |
| Transport modes are not capabilities | `SupportedTransportModes` says how a connector's data ARRIVES (registration truth, fixed by what the source is). `Capabilities` says what the adapter can EXECUTE today (rollout truth, growing slice by slice). `transport_mode = polling` neither requires nor implies the `Polling` capability, which means scheduled execution exists. Never declare an unimplemented capability to get past registration. |
| Null means unchecked | A descriptor that leaves `SupportedAuthMethods` / `SupportedTransportModes` null keeps the pre-existing behaviour for that field; only the shared contract vocabulary applies. Odoo uses this default, so its registration behaviour is unchanged. Sets are compared ORDINALLY whatever comparer they were built with. |
| Update judges supplied fields only | `PUT /v1/connectors/{id}` validates only the fields the request carries: first against the shared contract vocabulary — so an unknown `transport_mode` is 422, never a database 500 — then against the descriptor. A stored value the request does not touch is never re-judged, so a row written before a rule existed stays editable. |
| Capability booleans never over-claim | `false` / `null` is always accepted; `true` for an operation the adapter does not implement is refused. A new connector registers `false` until the slice that implements the capability ships. |
| Validation messages name fields, not values | A registration or update refusal names the field and the accepted values. It never echoes the submitted value, which on the update path is unconstrained caller input. |
| An adapter may publish a declarable catalog | A descriptor may publish `DeclarableEventTypes`: the CLOSED catalog of event types a registration of that adapter may declare. Every declared `event_type` must then be a member, compared ORDINALLY (no trimming, case folding or normalization). It is a permitted vocabulary, not a minimum: a registration may declare any SUBSET. Only `event_type` is constrained — the declaration's `default_*` metadata stays caller-configurable. Null means unchecked. The catalog is the adapter's ONE production source: its mapper stamps each event's identifier and classification hints from the selected entry, so the permitted and emitted vocabularies cannot drift. Invariants, enforced when the descriptor is built: identifiers are unique and every required type is a catalog member. |
| An adapter may require event-type declarations | A descriptor may declare `RequiredEventTypes`: the event families its own execution emits for every tenant. `event_type_definitions` must then contain every one of them, compared ORDINALLY — wrong case is a different identifier, never a spelling. It is a MINIMUM set, independent of the catalog; an extra declaration is accepted only when it is another catalog member. Null or empty means no minimum. Odoo publishes its 32-type catalog and deliberately NO minimum (which models emit is decided per connector by discovery); Business Central publishes a catalog equal to its two-type minimum. |
| A required declaration cannot be dropped by an update | `PUT` still judges supplied fields only: an update that omits `event_type_definitions` leaves the stored declarations untouched and is not re-judged. An update that SUPPLIES them REPLACES the set, so the replacement must declare only catalog members and still declare every required type. Nothing is merged in or repaired on the caller's behalf. |

**Why this rule exists, and why it lives at registration.** The connector contract requires an event
type to be declared before events of that type are accepted, but both downstream enforcement points —
`orqentra-validate`'s connector contract lookup and `orqentra-classify`'s event-type contract lookup —
are permissive placeholders today, so nothing downstream would refuse an undeclared type. A source
whose emitted families are fixed in code is exactly the case where "declared" can be PROVEN instead of
hoped for. It cannot be enforced at dispatch: an operation executor may hold no connector or
registration repository, so it cannot legitimately read the declaration at the moment it emits.
Enforcing at registration means a connector that reaches execution has already been proven to declare
what it will emit. This does not claim global event-contract enforcement is complete; the permissive
downstream stubs remain recorded platform debt. A narrower-than-catalog declaration is an intentional
allowlist restriction: execution is not blocked by it (no execution-side lookup exists), and once
downstream enforcement lands an emitted-but-undeclared type will be refused there by design.

**Event-contract logic consumes the canonical event-type carrier, never `source_raw`.** An event's
source event type travels as `payload._source_event_type`: every adapter emits it there, the ingest
boundary passes the payload through untouched, and every pipeline stage preserves it. `source_raw` is a
raw-source record reference or display label (it can hold customer- or vendor-facing text) and must
never be read as an event type, logged to report a type mismatch, or used as a fallback when the carrier
is missing. Read the carrier through ONE source-neutral reader (`readSourceEventType` in
`orqentra-classify`): verbatim, no trimming or case folding, and null when absent, non-string or empty.
Match it ORDINALLY, as registration does. That reader names no connector and no connector's event
family. CURRENT truth: classify now consumes the carrier correctly, but both the validate and the
classify contract lookups are still permissive placeholders, so no undeclared type is refused yet.

### Connector raw-event dispatch

| Rule | Detail |
|------|--------|
| One source-neutral boundary owns the ingest call | `IConnectorRawEventDispatcher` owns the internal destination (from APPLICATION configuration, never a connector's), the `/v1/events` path, deterministic serialization, an explicit timeout, the send, the classification and disposal. It owns no claims, no checkpoints, no source mapping, no vendor URL, no vendor retry policy and no health — those need the record's context, which the boundary deliberately does not have. |
| Acceptance is the ONE status the service documents as durable | `orqentra-ingest` awaits its Kafka publish before answering **202**, so 202 — and only 202 — evidences a durably queued event. Any other 2xx is a protocol surprise: treating it as success would mark a record dispatched that may never have been published. |
| Failures are classified by BLAME, not by range | The event's content (400, 413) is terminal for that exact source version. The DEPLOYMENT (401, 403, 404, an unexpected 2xx) is transient and aborts the run: a claim ledger with no delete must never be poisoned permanently by a misconfigured endpoint. Everything else is a temporary service condition. |
| No response body crosses the boundary | A caller receives a closed outcome and fixed connector-authored text. A service- or vendor-controlled string must never reach a run's error message, a log line or an operator's screen through this path. |
| A connector reaches the platform only through this boundary | No connector may produce to Kafka, write ClickHouse, or call a dedup cache directly. |

**Ingest authentication — delivered by Item 12 as platform work, not connector work.** The dispatcher
sends an organization-scoped IAM service token on every send, and `orqentra-ingest` verifies it and
binds the connector before anything reaches Kafka; see "Authenticated ingest (Item 12, S5a)". No
connector handles the token.

> **SUPERSEDED (Item 12 S5 cutover, 2026-09-29):** this previously recorded "the ingest service enforces no authentication today, and no connector sends one" as a current limitation.

### Connector health persistence

| Rule | Detail |
|------|--------|
| Connector execution persists health ONLY through `IConnectorHealthWriter` | Four distinct observations — source reachable, source unreachable, configuration fault, clean sync completed. Never a `MarkHealthy`/`MarkFailed` pair, which would push "which columns does a failure touch" back onto every caller. |
| A health write is COLUMN-SCOPED | It names only `health_status`, `last_error`, `last_error_occurred_at`, `consecutive_failures` and `last_successful_sync_at`. A statement that cannot name `ues_mapping` cannot revert it. |
| Connector execution never uses `IConnectorRepository.UpdateAsync` | That whole-row statement names twenty-two columns and rewrites them from a `ConnectorRecord` read before the operation's slow external work, so it reverts anything that changed meanwhile. It belongs to the CONTROL PLANE (Manage edit, enable/disable), which genuinely performs whole-record writes. |
| No `ConnectorRecord` crosses the health boundary | A record parameter is the read-modify-write shape itself; a record return would make a health write a source of configuration facts. Tenant and connector arrive as identifiers from an already-trusted execution context. |
| Counters are incremented in SQL, never in C# | `consecutive_failures = consecutive_failures + 1` with the threshold evaluated in the SAME `UPDATE`. A read-then-write counter loses concurrent increments and passes every single-threaded test. |
| `updated_at` is DESCRIPTIVE | The `set_updated_at` trigger moves it on every write, health included. Nothing compares it and no ETag derives from it; configuration concurrency is `configuration_revision`. |
| A health write that matches no row is NOT-APPLIED, not an error | It cannot tell missing from cross-tenant from disabled, and must not add a read to try: tenant access was decided upstream and lifecycle is the control plane's. |

**Health is OBSERVABILITY, never AUTHORITY.** No eligibility, verification, tenancy or source-identity
decision reads `health_status` or `consecutive_failures`, and no health statement touches a revision
or the pending marker. Coupling them would make a transient network blip render a correctly
configured connector ineligible, and would let an operator "fix" eligibility by pressing Test until a
counter reset. Both directions are enforced structurally.

### Request provenance on execution contexts

| Rule | Detail |
|------|--------|
| HTTP-originated execution carries the request's own provenance | Every controller that builds a connector `ConnectorExecutionContext` populates its provenance from the request it is serving: the **middleware** request id (not `HttpContext.TraceIdentifier`, which the caller never receives) and the immediate socket peer, with an IPv4-mapped IPv6 peer normalised back to IPv4 and an absent peer recorded as NULL. |
| `System` provenance means an actual non-HTTP caller | It is the truthful value for background, scheduled and in-process execution, which has no request to describe. An HTTP request must never record it — that would make a real call describe itself as internal execution, and the mistake is invisible precisely because the field is descriptive. |
| One extraction, shared by every HTTP entry point | The HttpContext → provenance conversion lives in one controller-boundary helper. Two copies would let the same request look different in the audit trail depending on which route it arrived through. |
| The operation's request id reaches ingest as `X-Request-Id` | `IConnectorRawEventDispatcher.DispatchAsync` takes the operation's `ConnectorRequestProvenance` as a REQUIRED argument. Odoo Sync, Odoo Backfill and Business Central Sync thread the execution context's provenance unchanged to every row they dispatch; the dispatcher forwards only a canonical `RequestId` as `X-Request-Id`, omits a null or invalid one (ingest then mints), never mints per event and never sends `IpAddress`. The request id is never placed in `ConnectorRawEvent` or its body. |
| Provenance never crosses below the controller | `HttpContext` stops at the controller boundary and there is no `IHttpContextAccessor` in the service. Forwarded headers (`X-Forwarded-For`, `Forwarded`, `X-Real-IP`) are not read — see `docs/08_SECURITY_RULES.md` for the gateway limitation that follows from that. |

**Carried debt.** Three sites still use `HttpContext.TraceIdentifier` as a request id — the retired legacy Odoo configuration route's log line and the audit actor of the configuration `adopt-legacy` and `activate-legacy` routes. They are unchanged, out of the request-id hygiene slice, because two alter persisted configuration-audit semantics and need their own review.

**Provenance is DESCRIPTIVE ONLY.** It must never influence authentication, authorization, tenant identity, connector identity, source identity or operational eligibility. This is enforced structurally, not by convention: a guard proves neither the request id nor the address appears in the eligibility service, the verification candidate, the approved facts, any runtime builder or any connection tester. Being wrong about an address is a reporting defect, never an access decision.

### Audit ordering and cancellation

- A `*_requested` audit is written BEFORE any side effect and **fails closed**. It may honour the request cancellation token, because nothing has happened yet.
- A `*_completed` audit is **best effort** and must never replace the caller's result or exception.
- **Once a fail-closed requested audit has succeeded and side effects may have occurred, the best-effort completion attempt must NOT be suppressed because the originating HTTP request token was cancelled.** A client that disconnects mid-operation is precisely the case where the trail must not be empty. Use a token independent of the request and rely on the driver's bounded connection/command timeouts; do not start background work.

**Existing debt:** the connector-configuration, secret-recovery and backfill audit writers predate this cancellation rule and pass the request token to their completion writes. They are not yet compliant, and that is recorded rather than hidden.

---

## Build Order Step 13 — Entity registry, alias matching and merge proposals (design 2026-10-05; implementation NOT STARTED)

**Status: DESIGN ONLY.** Build Order Step 13 (`docs/02_BUILD_ORDER.md`, unchanged) is the current named frontier
(operator selection "Option A", 2026-10-05). This section is the authoritative design for its registry / alias / proposal
part. **Operator decisions D-S13-2 (vocabulary) and D-S13-12 (pg_trgm) were APPROVED on 2026-10-05**, and the
evidence-versioned proposal design (D-S13-16) is frozen, as corrected on 2026-10-06 by the pending-proposal staleness,
attribution and authority-separation design (D-S13-17). **S13-1 (entity subject contract) is DONE + PUSHED
(2026-10-06)**: Odoo stamps adapter-owned, catalog-driven `_source_entity_type` / `_source_entity_name` for
`res.partner` → `party` and `product.template` → `product` only (record: `docs/06_CONNECTOR_FRAMEWORK.md` → "S13-1").
**S13-3 (resolver registry core) is DONE + PUSHED (2026-10-07) and NOT MOUNTED**: the persistent core lives in
`services/orqentra-resolve/src/entity-registry/`, is proved on disposable PostgreSQL only, and nothing in the running service
reaches it (record: "S13-3 — resolver registry core, as delivered" below the slice table).
**S13-4 (resolver mount) is DONE + PUSHED (2026-10-07)**: the core is MOUNTED IN SOURCE behind the explicit activation gate
`ENTITY_REGISTRY_PERSISTENT_ENABLED`, whose checked-in value is **false** (record: "S13-4 — resolver mount, as delivered").
Nothing is deployed: the running real-development resolver still RUNS the placeholder registry (live output unchanged).
**S13-5 (credential + runtime tooling) is DONE + VERIFIED (implementation pushed 2026-10-07; verification closeout
2026-10-08 — grant-verification non-vacuity DIRECTLY PROVED)**: `scripts/resolve-db-credential.ps1`,
`scripts/resolve-runtime.ps1` and `infra/docker/docker-compose.resolve-db.yml` exist and are proved on disposable
infrastructure only; no real credential was created and nothing was activated (record: "S13-5 — resolver credential +
runtime tooling, as delivered").
**S13-6 (entity / proposal API) is DONE + PUSHED (2026-10-08)**: the five frozen `/v1/entities` routes are IMPLEMENTED IN
SOURCE and DISPOSABLE-PROVEN as the literal `orqentra_api` over the frozen V044 / S13-2 grant surface; NOT DEPLOYED (record:
"S13-6 — entity / proposal API, as delivered"). *(Superseded: "`EntitiesController` still returns 501".)*
**S13-7 (merge review UI) is DONE + PUSHED (2026-10-09)**: the Entities page and merge-review surface consume these five routes unchanged (frontend only, NOT deployed; record: `docs/07_UI_UX_SPEC.md` → "S13-7 — as delivered"). *(Superseded: "`EntitiesPage` is still a placeholder (S13-7)".)* Everything else here is still unimplemented. **V044 exists in source since S13-2 (2026-10-06; frozen SHA-256 `e85b76e6…167c`, NOT applied to real development)**, and `orqentra_resolve` is bootstrap / grant tooling only (not provisioned, no credential). **Dependency-graph bootstrapping is
DEFERRED until the Step 12 graph engine (PostgreSQL+AGE / Neo4j) exists**: no graph engine is provisioned and
`services/orqentra-graph` holds a README only. Schema detail is in `docs/04_DATABASE_SCHEMA.md`, routes in
`docs/05_API_SPEC.md`, UX in `docs/07_UI_UX_SPEC.md`, authority / privacy in `docs/08_SECURITY_RULES.md`, and tests in
`docs/09_TESTING_RULES.md`, each under a "Step 13" heading.

### Audited reality (pinned at `1c6abb7`)

| Area | Current truth |
|---|---|
| Resolver input | Kafka `orqentra.pipeline.validated` (`KAFKA_VALIDATED_TOPIC`), consumer group `orqentra-resolve`, `fromBeginning: false`, KafkaJS `eachMessage` with auto-commit: the offset commits only after `handleRecord` returns, and any throw means redelivery |
| Resolver output | `orqentra.pipeline.resolved` (key `${organization_id}:${connector_id}`, five-header envelope plus `event_id` and `entity_resolution_status` headers); terminal refusals go to `orqentra.dlq.pipeline` as the canonical record, and the DLQ publish is awaited before return |
| Registry | `src/entity/entity-registry.service.ts` `EntityRegistryService.lookup(org, source_system, source_raw)`: Redis `GET entity:{org}:{source_system}:{source_raw}`, then `queryPostgres()`, a **placeholder that always returns null**, then `fuzzyMatch()`, a **placeholder that always returns null**. The merge-proposal write is a TODO. Thresholds come from env with `>=` comparisons (`FUZZY_AUTO_LINK_THRESHOLD` 0.92, `FUZZY_MERGE_PROPOSAL_THRESHOLD` 0.75); cache TTL `ENTITY_CACHE_TTL_SEC` defaults to 300 |
| Entity result | `ResolutionService.buildEntities()`: on null it mints `ent_proposed_${uuidv4()}`, type `unknown`, name = `source_raw`, role `affected`, method `proposed`, status `new`. **Nothing is persisted, and a redelivered record gets a different id** (README carried debt) |
| PostgreSQL | **None.** No `pg` dependency, no pool, no `POSTGRES_*` configuration in compose, no database role. `orqentra_api` holds **no** grant on any entity table (`orqentra_api_grants.sql`, "Deliberately NOT granted") |
| Redis | `RedisService.get/set`; a failure throws, so it counts as transient and the record is redelivered. The routing config (`routing:{org}`, TTL 60) is also Redis-backed with a placeholder PostgreSQL fallback |
| Logging | The cache-hit log line includes `source_raw` (carried debt) |
| Graph | `RoutingConfig.graph_engine` defaults to `age`; there is no AGE/Neo4j anywhere; `orqentra-graph` is README-only; enrich's graph step returns `downstream_entities: []` |

**The audit finding still holds:** database exact lookup and fuzzy lookup are both placeholders, so every event receives
a non-persisted `ent_proposed_*` id.

### D-S13-1 — Entity input contract: GAP (design blocker resolved by a prerequisite slice)

`source_raw` **is not an identifier.** The Odoo adapters build it as a display label (`"Customer: {name}"`,
`"Sale Order: {name}"`, …) and Business Central uses `SourceRawFor(row)`. A rename changes it, two different records can
share it, and it carries customer-facing text. It must never be an identity key or a cache key. Today it is both.

What the CURRENT validated event offers:

| Input | Present? | Trust |
|---|---|---|
| `organization_id` | yes | **server-trusted**: ingest binding, verified again by resolve (header == body) |
| `connector_id` | yes | **server-trusted**: ingest binding |
| `source_system` | yes | **server-trusted** (binding), but NOT instance-unique: the V038 multi-instance invariant allows several connectors with the same `source_system` in one organization |
| source record id | `payload._source_record_id` (Odoo `BuildBaseEvent`, Business Central `ToRawEvent`) | connector-asserted carrier; not part of the validated contract; read by nobody |
| source model | `payload._source_record_model` (Odoo model name; Business Central stream key) | connector-asserted carrier; same status |
| entity type | **absent**: no adapter, catalog (`DeclarableEventType`) or contract carries it | — |
| entity display name | **absent** as a dedicated field: `source_raw` / `_display_title` are prefixed labels, and `_payload.name` is vendor payload | — |

Two further facts block a naive design:

- **Odoo record ids are per-model integers**: `res.partner` 7 and `sale.order` 7 are different records. The source model
  must therefore be part of the identity.
- **Most emitted events have no master-data subject.** Sale orders, invoices, payments, stock moves and Business Central's
  `salesOrders` / `itemLedgerEntries` are transactions. Registering each transaction as a canonical entity would flood the
  registry and fuzzy-match document numbers ("S00012" ~ "S00021").

**Verdict: STEP 13 DESIGN BLOCKER — ENTITY INPUT CONTRACT GAP.** The current contract is enough for safe exact
identity once the source model and record id carriers are read (both production adapters already stamp them). It is NOT
enough for entity typing, entity eligibility or name-based fuzzy matching.

**Smallest prerequisite (slice S13-1, separately authorized connector change — IMPLEMENTED 2026-10-06; see `docs/06_CONNECTOR_FRAMEWORK.md` → "S13-1"):**

1. **Catalog-owned entity subject.** Each adapter declares, per source model, an entity class from the approved
   vocabulary (D-S13-2) or *none*. The declaration is keyed by source model, NOT by event type: `res.partner` emits
   customer / vendor / partner snapshot types for the same record, and the entity class must not flip with the event type.
   **Approved map (D-S13-2, 2026-10-05):** Odoo `res.partner` → `party`; Odoo `product.template` → `product`. Every other
   Odoo model gets *none*, meaning no entity-subject carriers, unless a separate approval says otherwise. **Odoo
   `product.product` → *none*.** Variants share their template's name and would otherwise produce one proposal per variant;
   variant-level identity is deferred. Business Central `salesOrders` and `itemLedgerEntries` → *none*: there is no
   Business Central mapping under S13-1 and the adapter is unchanged. This mapping must not be widened without a new
   decision.
2. **Two new adapter-stamped carriers, only on entity-eligible events:** `payload._source_entity_type` (the catalog class)
   and `payload._source_entity_name` (the record's plain display name, without the `source_raw` prefix). These sit next to
   the existing `_source_record_model` / `_source_record_id`. They follow the `_category` / `_source_event_type` precedent:
   adapter-owned metadata stamped from the catalog the real mapper reads, with a guard test proving catalog ↔ mapper
   agreement.
3. Resolve reads all four through **one carrier reader** (same rules as validate's `source-event-type-carrier.ts`: own
   property, string, non-empty, verbatim, no fallback). Bounds: `_source_record_id` 1–256 chars, `_source_record_model`
   1–128, `_source_entity_name` 1–256 code points, `_source_entity_type` ∈ the approved vocabulary. If the type carrier is
   missing, or any carrier is invalid, the event takes the **no-entity path** (below). It is **not** a DLQ refusal: resolve
   has no domain refusal, and pre-S13-1 events legitimately lack the carriers.

Trust: the carriers are connector-asserted, but they only take effect inside `(organization_id, connector_id)`, which the
server binds. A connector can therefore only affect its own aliases, never another connector's and never another
tenant's. Adding carriers changes the payload bytes that ingest hashes into `source_idempotency_key`. S13-1 must record
that one-time key change for re-emitted unchanged records (validate dedup TTL 3600 s; ClickHouse converges on `event_id`
only).

### D-S13-2 — Entity type vocabulary — **APPROVED (operator, 2026-10-05)**

The V008 CHECK allows `equipment, team, location, system, person`. That is the only persisted vocabulary, and the UES
`entities[].type` is a free string whose examples repeat it. **None of these fits an ERP customer / vendor company or a
product.** Mapping partners to `person` would be wrong for companies, and it would let fuzzy matching compare customer
companies against employee people.

**Approved vocabulary:** `equipment`, `team`, `location`, `system`, `person` (retained) plus **`party`** (an external
business party — customer, vendor or contact, company or individual; Odoo exposes no reliable company/individual split in
the fetched fields) and **`product`**. There is **no** customer/vendor split, **no** `company` type and no free-form adapter
string. Ownership: the vocabulary is platform-owned, and the future V044 CHECK enforces it. Each adapter's catalog maps
source models onto it. A future adapter must map to this vocabulary or obtain a separate vocabulary decision.
`unknown` is **NOT** a persisted type. Rules: the type is **catalog-owned** (never resolver-derived and never
guessed from names); a canonical entity's type is **immutable** in v1; **fuzzy matching never crosses types**; a merge
requires equal types. If an exact hit's registry type differs from the event's carrier type (catalog drift), the registry
type wins and the mismatch is logged with the closed code `entity_type_drift`.

### D-S13-3 — Canonical identity (documented correction of the master key)

| Term | Frozen meaning |
|---|---|
| `organization_id` | the verified tenant (header == body); the outermost key of every identity, cache key and query |
| `connector_id` | the source **instance**: the server-bound connector that observed the record |
| `source_system` | the adapter identity (`odoo`, …); stored for display and filtering only, **NOT part of the identity** (it is not instance-unique, and it is never normalized or aliased) |
| `source_model` | `_source_record_model`, verbatim |
| `source_id` | `_source_record_id`, verbatim (no trim, case fold or numeric parse) |
| canonical id | `ent_` + lowercase UUIDv4, generated by the resolver, never derived from a name, never reused; retired ids stay resolvable forever |
| alias identity | `(organization_id, connector_id, source_model, source_id)`: **the exact source identity, UNIQUE** |

The master's `(org_id, source_system, source_id)` is corrected because of two pieces of source truth: the binding V038
multi-instance invariant (two Odoo connectors in one organization would collide), and per-model Odoo ids. The display name
is **never** identity. A source name is never a canonical id. The same `source_id` in another organization or another
connector is a different identity by construction. One canonical entity may hold many aliases across many connectors and
source systems. A re-registered connector for the same external instance produces new aliases; fuzzy matching and merge
review converge them. Connectors are never hard-deleted, so an alias's connector reference never dangles.

### D-S13-4 — Resolution algorithm

For each structurally verified validated event:

1. **Read the carriers.** If they are absent or invalid, take the no-entity path: `entities: []`,
   `entity_resolution_status` **omitted**, no Redis or PostgreSQL entity call, closed log code `no_entity_subject` or
   `entity_subject_invalid`.
2. **Cache.** `GET orqentra:entity:src:{org}:{connector_id}:{sha256hex(source_model + U+0000 + source_id)}`. A
   well-formed hit becomes **exact** (status `resolved`). The cached value also carries the alias's
   `subject_evidence_digest` (D-S13-16). If the digest computed from this event differs, the event takes step 3 in order to
   run the evidence-change re-evaluation. A malformed or corrupt value counts as a miss and is overwritten later; this
   closes the carried JSON-parse livelock. A Redis error also counts as a miss (logged `entity_cache_unavailable`)
   and falls through to PostgreSQL. **Negative caching is forbidden.**
3. **PostgreSQL exact lookup**, in one transaction as `orqentra_resolve` with
   `set_config('app.current_organization_id', org, true)`. The alias is looked up by the unique key and joined to its
   canonical. If the canonical is `merged`, the result is its `merged_into_id` target, which is always active and exactly
   one hop away (D-S13-8). A hit → **exact**, status `resolved`. If the stored `subject_evidence_digest` differs from the
   one computed from this event, run the **evidence-change re-evaluation** (D-S13-16) in the same transaction. Then
   populate the cache after commit.
4. **Exact miss → bounded fuzzy candidates** in the same transaction. The query is
   `organization_id = org AND type = carrier type AND status = 'active' AND name_key % key`, ordered by
   `similarity(name_key, key) DESC, id ASC`, `LIMIT 50`, with `SET LOCAL pg_trgm.similarity_threshold = 0.3` (pg_trgm, see
   D-S13-12). This **pre-filters**; it never decides. Skip fuzzy matching entirely when the normalized key is empty.
5. **Score** every candidate in TypeScript with Jaro-Winkler on normalized keys (D-S13-5). Rank by `score DESC`, then
   `canonical id ASC`. SQL row order is never relied on.
6. **Decide** (thresholds frozen in D-S13-6):
   - **auto-link** only when **exactly one** candidate scores `> 0.92` **and** that candidate has no alias from the same
     `connector_id`. Insert the alias → candidate (`link_method = 'auto_linked'`, `confidence_score` = score). Status
     `resolved`, method `fuzzy`.
   - **otherwise, if the best candidate scores `>= 0.75`** (a 0.75–0.92 score, a tie above 0.92, or a same-connector
     candidate above 0.92): **create** a new canonical + alias (`link_method = 'created'`, `confidence_score` 1.0) **and**
     a pending merge proposal: source = the new canonical, target = the top-ranked candidate, score = that candidate's
     score, `origin = 'canonical_birth'`, `evidence_fingerprint` per D-S13-16, inserted with `ON CONFLICT DO NOTHING`.
     Status `unresolved`, method `proposed`.
   - **otherwise** (`< 0.75`, or no candidate): **create** a new canonical + alias. Status `new`, method `proposed`.
   Every created alias stores its initial `subject_evidence_digest`.
7. **Commit**, then write the cache (best effort), then publish the resolved event, then return. Returning is what lets
   the offset commit.

**Same-source distinctness (auto-link safety).** Two different records from the SAME connector are, by that source's own
authority, distinct. They are never auto-linked, however similar their names. Such a pair can at most become a proposal,
which a human then reviews; real ERP duplicates do exist. **Auto-link exists only to converge identities ACROSS sources.**
Every auto-link additionally requires the same organization (RLS + an explicit predicate), the same type, an active
target, a score strictly above 0.92 and a unique top candidate.

**`entity_resolution_status` semantics (UES-consistent):** `resolved` means the source identity is mapped to a persisted
canonical, either through an existing alias or an auto-link made by this event. `new` means this event created the
canonical. `unresolved` means this event created the canonical AND opened a merge proposal. The status describes this
event's resolution decision; a later exact hit on the same identity is `resolved`. `resolution_method` keeps its closed
vocabulary (`exact | fuzzy | proposed`). `proposed` now means "a NEW persisted canonical was created". The event's entity is
`{canonical_id, type, name: <canonical name>, role: 'affected', resolution_method[, similarity]}`. `similarity` is carried
only for fuzzy auto-links. Canonical names (and `name_key`) are taken from the founding source name and are **not**
updated from later source renames in v1. The resolver's UPDATE rights are exactly the column-scoped
`entity_aliases.subject_evidence_digest` marker (D-S13-16) and the guarded `pending → superseded (evidence_changed)`
transition on its own attributed proposals (D-S13-17). An evidence-change re-evaluation never changes the event's
status: it stays `resolved`.

### D-S13-5 — Normalization and similarity

The name key is the **existing company-name normalizer, reused unchanged**: NFKC → `İ`→`i` → collapse the explicit
whitespace set → trim → locale-invariant `toLowerCase()` → `ς`→`σ` (`services/orqentra-iam/src/common/company-name.ts`).
Resolve keeps a service-local copy pinned by the SAME `contracts/company-name-normalization.vectors.json`; no new contract
file is needed. It does **not** strip punctuation, legal suffixes, diacritics or digits. Stripping them would collapse
distinct entities ("Acme Ltd" / "Acme", "Müller" / "Muller", "Pump 1" / "Pump 7"), and digits are often the meaningful part.
The key is computed **in TypeScript** and stored as `entity_canonical.name_key`. It is never recomputed in SQL, because
SQL `lower()` follows the database collation.

Jaro-Winkler: the standard definition over **Unicode code points** (not UTF-16 units), prefix scale 0.1, maximum prefix 4,
no boost threshold. The result is a double in [0, 1], compared unrounded. It is pinned by classic vectors (MARTHA/MARHTA
0.9611…, DWAYNE/DUANE 0.84, DIXON/DICKSONX 0.8133…) and by the boundary tests below. Fuzzy matching compares against
**canonical names only** (aliases carry no name column). This is a documented narrowing of the master's "against existing
aliases".

**Trust limit:** names are connector-asserted display text, good enough for proposing and for cross-source auto-links under
the safety rules. They are never good enough for identity, never used across entity types, and never auto-linked within
one source.

### D-S13-6 — Thresholds and boundaries (frozen)

The master text is authoritative: auto-link at similarity **> 0.92**, proposal for **0.75–0.92**, new entity **< 0.75**.
**The current code contradicts it at 0.92** (`sim >= this.autoLinkThreshold`); the implementation corrects the code.

| Score `s` | Outcome |
|---|---|
| `s > 0.92` (unique, eligible) | auto-link |
| `s == 0.92` exactly | **proposal** (strict `>`) |
| `0.75 <= s <= 0.92` | proposal |
| `s == 0.75` exactly | **proposal** (inclusive) |
| `s < 0.75` | new canonical, no proposal |

The thresholds become **constants**. The `FUZZY_*` environment overrides are removed, because an identity rule must not be
widened by configuration. The duplicated threshold logic in `ResolutionService` is removed too: status derives from the
registry decision, not a second comparison.

### D-S13-7 — Creation, concurrency and redelivery

One PostgreSQL transaction per miss: candidate read, canonical INSERT, alias INSERT and optional proposal INSERT all
**commit atomically**. An alias can therefore never point to an uncommitted canonical; both the composite FK and the
transaction guarantee this. Redis is written only **after** commit.

The **unique alias key is the authority.** Two workers that miss on the same identity both try to commit. The loser's
alias INSERT fails with `23505`, its whole transaction rolls back (its canonical and proposal included), and it retries
**once** from the exact lookup, which now finds the winner's alias. A second `23505` throws, and the record is redelivered.
There is no advisory lock: a lock would only save work, and the roadmap already rejected lock-based authority (a dropped
connection releases it). **A duplicate canonical for one exact source identity is impossible by construction.**

Redelivery after a committed transaction but an ambiguous publish: the replay takes the exact path and gets the **same**
canonical id. The replayed event is resolved again with the same `event_id` and the same entity; this closes the carried
`ent_proposed` replay-divergence debt for entity-eligible events. Status may legitimately read `resolved` on the replay
where the original read `new` or `unresolved`. Resolve stays **at-least-once; exactly-once is NOT claimed.** The
evidence-change re-evaluation follows the same pattern. It commits its proposal insert and its alias-marker update
atomically, so a replay finds the marker already current and does nothing (D-S13-16).

### D-S13-8 — Merge proposals, approval and rejection

- **Creation** *(corrected by the 2026-10-05 closeout; the earlier "only at canonical birth" rule is superseded)*: only the
  resolver creates proposals, at exactly two evaluation points (D-S13-16): (a) **canonical birth** (`origin =
  'canonical_birth'`), and (b) the **evidence-change re-evaluation** of an existing alias whose subject evidence digest
  changed (`origin = 'evidence_change'`). Each point creates at most one proposal, against the top-ranked candidate, inside
  the same transaction as the decision. `proposed_by = 'system'`, `evidence_type = 'name_similarity'`. Each proposal
  carries an `evidence_fingerprint` and the `subject_alias_id` of the alias whose evidence produced it (D-S13-17).
- **Identity:** the **unordered pair** within the organization (`LEAST` / `GREATEST` of the two canonical ids under
  `COLLATE "C"`), plus the evidence fingerprint. Two future V044 UNIQUE indexes are the authority, and the resolver inserts
  with `ON CONFLICT DO NOTHING`. **U1** `(organization_id, pair_low, pair_high, evidence_fingerprint)` covers all statuses:
  one row per pair per effective evidence, ever. This is both the deduplication and the same-evidence suppression. **U2**
  `(organization_id, pair_low, pair_high) WHERE status = 'pending'`: at most one open recommendation per pair. A↔B and B↔A
  under the same evidence are the same row. **U3** `(organization_id, subject_alias_id) WHERE status = 'pending'`
  allows one current recommendation per triggering alias (D-S13-17).
- **Status machine:** `pending` → `approved` | `rejected` | `superseded` (all three terminal and immutable; a terminal row
  is never edited back). `superseded` is new (V044) and has exactly two reasons. `evidence_changed`: the resolver, when the
  attributed alias's material evidence changes, so a stale recommendation is never left approvable. `entity_merged`: the
  API approval transaction of a different proposal that retired one of its entities. *(Corrected 2026-10-06: the earlier
  "newer evidence never supersedes a pending row" rule is REJECTED; see D-S13-17.)* No proposal history is ever deleted.
- **Approve** (admin, API): **the target survives** (V010 semantics: source = alias candidate, target = canonical target).
  The operator does not pick the survivor in v1. To reverse the direction, reject. In ONE transaction as `orqentra_api`:
  read the proposal (missing → 404), lock its `subject_alias_id` alias `FOR UPDATE`, then lock the proposal row
  (`FOR UPDATE`; not pending → 409 `ENTITY_MERGE_CONFLICT`), which is the D-S13-17 lock order; lock both canonicals in
  id order and require both active and of equal type (else 409); insert the audit row; move the loser's aliases to the
  survivor (`canonical_id` only; `founding_canonical_id` is immutable); repoint any entity already `merged_into` the loser
  to the survivor, which keeps every retired id exactly one hop from an active one; mark the loser
  `status = 'merged', merged_into_id, merged_at`; mark the proposal `approved, reviewed_by, reviewed_at`; mark every other
  pending proposal touching the loser `superseded`, with `superseded_at = now()` and `superseded_reason =
  'entity_merged'` (never `reviewed_by` / `reviewed_at`). The loser's UUID is **never reused or deleted** and remains resolvable
  as merged. **Stored events are NOT rewritten.** Graph edges will need rewiring once a graph exists (recorded for the
  graph slice, not designed now).
- **Late alias tolerance:** a resolver transaction that commits an alias → X after an approval retired X still resolves
  correctly. Every reader follows `merged_into_id`, and entity detail lists aliases of the entity and of everything merged
  into it.
- **Reject** (admin): lock, require pending, set `rejected, reviewed_by, reviewed_at`, insert audit, all in one transaction.
  **Suppression is evidence-versioned** *(corrects the earlier "never re-proposed" wording, which was too strong)*. The
  same unordered pair with the same effective evidence fingerprint after a rejection is **suppressed** (U1). If the
  evidence materially changes and the current match falls in the proposal band, **exactly one** new pending proposal may
  be created. The rejected row stays immutable and auditable, with its reviewer and review time untouched. Neither
  permanent suppression nor reopen-on-every-event is possible (D-S13-16).
- **Approved pairs are never reopened.** After approval the two ids are one active entity (the loser is `merged`, and
  readers follow `merged_into_id`). The resolver only evaluates distinct **active** canonicals, never a canonical against
  itself or its merged ancestors, so no evidence change can produce a proposal between them.
- Proposals that reference an entity retired after the proposal was created (a late proposal) are shown flagged. Approving
  one returns 409; rejecting one is always allowed.

### D-S13-9 — Failure semantics (infrastructure failure is NEVER "no match")

| Failure | Behaviour |
|---|---|
| Redis read error / timeout | treated as a cache miss; PostgreSQL decides (correct, slower); logged `entity_cache_unavailable` |
| Redis write error after commit | logged, ignored; the record continues (the database already holds the truth) |
| PostgreSQL unavailable, connection error, `set_config` / RLS-context failure, exact-lookup error, candidate-query error, transaction or proposal-insert error | **throw** → offset uncommitted → redelivery. **Never** treated as a miss, **never** creates a canonical, **never** DLQ'd |
| `23505` on the alias key | rollback, one retry from exact lookup; a second `23505` throws |
| resolved-topic publish failure | throws → redelivery → exact path → same canonical (idempotent) |
| invalid / absent carriers | no-entity path (a success, not a refusal) |

The resolver is bounded by explicit Redis command and PostgreSQL statement timeouts, so an outage surfaces as an error
rather than a hang. The routing-config lookup keeps its current Redis-dependent behaviour; changing it is not in scope.

### D-S13-10 — At-least-once and offset ordering (pinned)

The order is: PostgreSQL commit → Redis write (best effort) → `await` the resolved publish → return → the KafkaJS
auto-commit may commit the offset. **This reverses the current "Kafka before any DB write" comment, deliberately:** the
event must carry the committed canonical id. An ambiguous publish is replayed, and every registry operation above is
idempotent under replay. Nothing commits the offset early, and no new Kafka barrier is needed.

### D-S13-11 — Output wire contract (implementation prerequisite)

Unchanged fields: the five-header envelope, key, topic and `ResolvedEvent` shape. The changes:

1. **`entities` may be an empty array** (no-entity path; the UES requires the array, not a member).
2. **`entity_resolution_status` may be ABSENT**, never `null`: the UES makes it optional with a string enum. The
   `entity_resolution_status` Kafka header is likewise omitted. Classify's and enrich's TypeScript interfaces must make the
   field optional. Their required-field lists already omit it, and enrich's UES validation accepts its absence.
   Tolerance tests in both stages are part of S13-4.
3. `canonical_id` values are `ent_<uuid>`, never `ent_proposed_*`. The type comes from the approved vocabulary, never
   `unknown`.

`event_type`, the declaration, H1/H1b, the fence, F3/F4/F5 and the raw barrier are untouched.

### D-S13-12 — Candidate bounding with pg_trgm — **APPROVED (operator, 2026-10-05)**

An org-wide Jaro-Winkler scan per event is **forbidden**. The bound is a pg_trgm GIN index on `name_key` plus the
`(organization_id, type, status = 'active')` predicate, ordered `similarity DESC, id ASC`, with **`LIMIT 50`** (the approved
upper bound). **pg_trgm is approved for the future V044 only.** V044 creates it (`CREATE EXTENSION IF NOT EXISTS pg_trgm`, the
V001 extension precedent, followed by a fail-closed assertion that the extension is present). It is installed nowhere
today, and the approval does not authorize creating V044 or installing it anywhere.

**pg_trgm is CANDIDATE RETRIEVAL / BOUNDING ONLY.** The flow is: bounded pg_trgm candidate retrieval → deterministic
Jaro-Winkler scoring (D-S13-5) → the approved thresholds (D-S13-6). The trigram `similarity()` value only orders and
limits candidates. It is never the match score, never stored as `confidence_score`, never compared to 0.75 / 0.92, and never
part of an evidence fingerprint.
Recall is best effort by design: trigram similarity is not Jaro-Winkler, so a pair that would have scored ≥ 0.75 can be
missed. The miss is safe, because the consequence is a new canonical (reviewable and mergeable later), never a wrong link.
A cross-tenant GIN index is filtered by organization after the trigram probe; whether a `btree_gin` composite index is
needed is a load-testing question (Step 27), not a v1 requirement.

### D-S13-13 — Logging and PII

Resolver logs carry ids, counts and closed codes only: `event_id`, `organization_id`, `connector_id`, `canonical_id`,
`proposal_id`, the decision code (`exact_cache | exact_db | auto_linked | created | created_with_proposal |
no_entity_subject | entity_subject_invalid | entity_type_drift | reevaluated_proposal | reevaluated_proposal_not_inserted |
reevaluated_autolink_band | reevaluated_new_band | reevaluated_superseded`), and the score at debug level. **Never** an entity name, a normalized
key, `source_id`, `source_raw`, a payload, an evidence fingerprint or a subject evidence digest. The existing `source_raw` cache-hit log line is removed with S13-4.
The Redis key hashes `source_model + source_id`, so no identifier or name appears in a key.

### D-S13-14 — Historical `ent_proposed_*` events: FORWARD ONLY

ClickHouse `orqentra.events` is a `ReplacingMergeTree(processing_time)` keyed by `event_id`; `entities` is a JSON string. A
backfill would re-emit or rewrite stored events with new entity identity, re-trigger every downstream consumer and rewrite
history. No current consumer joins on entity id: anomaly, graph, correlate and forecast are not implemented. The proposed
ids were also random per delivery, so they cannot be mapped reliably anyway. **Decision: FORWARD ONLY.** Remaining
limitation: events stored before the S13 runtime cutover keep `ent_proposed_*` / `unknown` entities that never resolve to
the registry. Entity APIs never return them (the id pattern rejects them), and event detail shows them as stored. Any future
remediation is an explicit, separately designed Step 13 or Step 18 backfill, made only when a consumer needs it.

### D-S13-15 — Dependency graph boundary: DEFER GRAPH BOOTSTRAPPING UNTIL STEP 12 GRAPH ENGINE

There is no source-proven graph engine; an in-memory substitute is forbidden. The registry hands a later graph slice:
stable canonical ids, the entity type, the alias set (connector + model + source id), merge outcomes
(`merged_into_id`, `merged_at`, approved proposals) and the audit trail. Relationship evidence (for example a sale order's
partner reference) is **not** extracted in Step 13 v1. It would need further catalog-owned relationship carriers and belongs
to the graph slice. No `orqentra-graph`, AGE, Neo4j or edge work is authorized.

### D-S13-16 — Evidence-versioned merge proposals (design closeout 2026-10-05; frozen)

This section supersedes every earlier statement that proposals are created "only at canonical birth" or that a rejected
pair is "never re-proposed".

**16.1 What actually drives a recommendation (audit).** The decision (D-S13-4 … D-S13-6) depends on exactly five things:

- the organization (the scope);
- the entity type (the candidate filter);
- the **subject's normalized name**: the observed `_source_entity_name` after D-S13-5 normalization. At birth this is
  also the new canonical's `name_key`;
- the **candidate's `name_key`**;
- the **matching policy**: normalizer, Jaro-Winkler parameters, thresholds, eligibility rules, candidate bound.

The Jaro-Winkler score is a pure function of the two names and the policy. The source identity picks the subject canonical
and triggers evaluation, but it does not affect similarity. `event_id`, Kafka offset / partition, `request_id`,
`event_time` / `processing_time`, `source_raw`, `source_idempotency_key` and every payload field other than the carriers
are **not** inputs. The pg_trgm `similarity()` value only orders candidates, so it is not an input either.

**16.2 Matching policy version.** A single resolver constant `MATCHING_POLICY_VERSION`, starting at **`1`**, names the whole
policy: the company-name normalization rules and vectors, Jaro-Winkler over code points (p = 0.1, maximum prefix 4),
thresholds `> 0.92` / `0.75–0.92` / `< 0.75`, same-type, same-organization, active-only, the same-connector and tie rules,
the carrier bounds, and the `LIMIT 50` candidate bound. **Any change to any of these increments the version.** The version
participates in every digest, so a new policy can never collide with an old fingerprint.

**16.3 Pair evidence fingerprint** (`entity_merge_proposals.evidence_fingerprint`, future V044).

- **Stored value:** `v<policy>:` + 64 lowercase hex characters, e.g. `v1:3f…`. V044 CHECKs it against
  `^v[1-9][0-9]*:[0-9a-f]{64}$`.
- **Algorithm:** SHA-256, unkeyed.
- **Serialization:** each field is UTF-8 encoded and length-prefixed as `<decimal byte length>:<bytes>;`, and the fields
  are concatenated in this fixed order. The length prefix leaves no escaping or delimiter ambiguity, and no runtime JSON
  serializer is involved.
  1. domain tag `orqentra.entity-merge-evidence`
  2. policy version (decimal, e.g. `1`)
  3. `organization_id` (canonical lowercase UUID): **tenant binding**
  4. entity type (approved vocabulary literal)
  5. `pair_low`, the ordinally smaller canonical id (`LEAST` under `COLLATE "C"`; ids are ASCII `ent_<uuid>`)
  6. `pair_high`, the larger canonical id
  7. normalized name evidence of the `pair_low` side
  8. normalized name evidence of the `pair_high` side
- **Name evidence per side:** the subject side uses the normalized current subject name from this event's carrier; the
  candidate side uses its stored `name_key`. The names are bound to the pair *positions* (low / high), never to the
  direction of the proposal, so A→B and B→A under the same evidence produce the same fingerprint.
- **Included:** tenant, pair, entity type, normalized names and policy version.
- **Excluded:** source identity (otherwise a second alias with an identical name would reopen a rejected pair on
  identical evidence), the score (derived and float-fragile), all message identity, all timestamps and all payload.

**16.4 Subject evidence digest** (`entity_aliases.subject_evidence_digest`, future V044). This is a per-alias "last
evaluated evidence" marker with the same construction and stored form, using the domain tag
`orqentra.entity-subject-evidence`. Its fields, in order: policy version, `organization_id`, `connector_id`, `source_model`,
`source_id`, the alias's **registry** entity type (the registry type wins on drift, so drift alone never changes it), and the
normalized subject name. It is an evaluation trigger only. It is never identity and never suppression authority (U1 / U2 are).
It is written at alias creation and then only by the conditional re-evaluation update (16.7). It lives in PostgreSQL, the
existing authority, and is copied into the Redis cache value only as an optimization. **No new store is introduced.**

**16.5 Privacy threat check.** SHA-256 of a name alone would be dictionary-guessable. Here the hashed material always
includes the tenant UUID and either two random 122-bit canonical UUIDs (fingerprint) or the connector UUID plus source
identity (digest). An outsider cannot even form a guess without those identifiers. Anyone who does hold them already holds,
in the same database, the plaintext canonical `name` / `name_key` the fingerprint is built from. The only value the
digests cover that is not stored elsewhere is a later-renamed subject name. Confirming a guess about it requires
same-database access to that tenant's own master data, which is a marginal and accepted residual.

An HMAC would require a new runtime secret for resolve (Vault or env material, rotation, and fingerprint instability on
rotation) for no meaningful gain over that residual, so **HMAC is rejected**. Storing normalized names on aliases or
proposals is rejected (data minimization). **Frozen:** unkeyed SHA-256 over the versioned, tenant- and identifier-bound
length-prefixed tuple.

Neither digest, and none of its inputs, is ever logged, returned by the API, placed in Kafka headers or bodies, written
to the DLQ or written to `audit_log`.

**16.6 Material change.** Evidence is materially changed exactly when its digest changes:

- the subject's normalized name changes (a source rename that survives normalization; a change in case or whitespace alone
  does not);
- the candidate's `name_key` changes (impossible in v1, since canonical names are immutable, but covered for future
  slices);
- the effective entity type changes (impossible in v1, since types are immutable; covered);
- the pair itself changes (a different top candidate gives a different pair);
- `MATCHING_POLICY_VERSION` changes.

Evidence does **not** change on: a new `event_id`, Kafka offset, timestamp, redelivery of the same record, `source_raw`
wording, or changes to any payload field other than the entity carriers.

**16.7 Evaluation timing (hard gate resolved).** The resolver evaluates proposal eligibility at exactly two points.

- **(a) Canonical birth:** an exact miss (D-S13-4 step 6), unchanged except that it stamps the fingerprint and
  `origin = 'canonical_birth'`.
- **(b) Evidence-change re-evaluation:** an exact hit (cache or database) whose computed subject digest differs from the
  alias's stored digest. *(Steps 1–8 below are superseded by the exact D-S13-17.7 transaction, which adds the alias lock,
  the attributed stale-pending supersede and the final digest update.)* In ONE transaction as `orqentra_resolve`, under
  organization context:
  1. Re-read the alias and follow `merged_into_id`. The subject is the active canonical.
  2. If the normalized subject name is empty, only update the marker.
  3. Otherwise run the same bounded candidate retrieval (same type, active, excluding the subject canonical, `LIMIT 50`),
     the same Jaro-Winkler scoring and ranking, and the **same classifier** as birth.
  4. Classifier **PROPOSAL** band (best ≥ 0.75 and not an eligible auto-link, which covers 0.75–0.92, a tie above 0.92, or
     a same-connector candidate above 0.92): `INSERT` one proposal (source = subject, target = top candidate,
     `origin = 'evidence_change'`, fingerprint) `ON CONFLICT DO NOTHING`.
  5. Classifier **AUTO-LINK** band: **no action**. A re-evaluation never re-points an existing alias or makes any other
     automatic identity change; it is logged `reevaluated_autolink_band`.
  6. Classifier **NEW** band (< 0.75): no action.
  7. `UPDATE entity_aliases SET subject_evidence_digest = <new> WHERE id = <alias> AND subject_evidence_digest = <old>`.
     Zero rows means another worker already did it, which is harmless.
  8. Commit, then refresh the cache.

  The event itself still publishes as `resolved` with its existing canonical; re-evaluation never changes the event's
  entity. A changed fingerprint therefore creates a proposal **only if** the current match is in the proposal band. There
  is no second "changed enough" threshold.

**16.8 Suppression / reopen truth table** (P = the unordered pair, F = the current fingerprint):

| State of P | New evaluation result | Outcome |
|---|---|---|
| no row | proposal band | one pending row (P, F) |
| pending row attributed to the **same** alias, older evidence | any | *(corrected 2026-10-06)* the old row → `superseded (evidence_changed)`; a replacement only for a proposal-band result (D-S13-17.10) |
| pending row attributed to **another** alias | proposal band | no insert (U2); the other alias's current recommendation stands |
| rejected (P, F) | proposal band, same F | **suppressed** (U1) |
| rejected (P, F) only | proposal band, changed F′ | **exactly one** new pending (P, F′); the rejected row stays immutable |
| rejected (P, F′), evidence later reverts to F with a rejected (P, F) row | proposal band | suppressed (U1: F was already rejected) |
| any | auto-link band or < 0.75 | no proposal |
| approved (merged) | — | never evaluated: not two active entities |

*(Corrected 2026-10-06.)* The resolver never DELETEs a proposal and never sets approval or rejection. Its only proposal UPDATE
is the guarded `pending → superseded (evidence_changed)` of the proposal attributed to the alias being re-evaluated
(D-S13-17.6).

**16.9 Concurrency and redelivery.** *(Refined by D-S13-17.9: the alias row lock serializes workers.)* Two workers that
observe the same changed evidence are serialized by the alias `FOR UPDATE`. The second finds the digest current and does
nothing, and U1–U3 remain the backstop. **The database UNIQUE indexes are the final
authority**, and there is no advisory lock. Redelivery with unchanged evidence matches the digest, so no evaluation runs.
Redelivery after a committed re-evaluation finds the marker current, so nothing happens. An ambiguous publish replays the
same decision idempotently. **Exactly-once is NOT claimed.**

**16.10 Score.** `confidence_score` stores the unrounded Jaro-Winkler double for display and audit only. It never takes
part in uniqueness or suppression, so a floating-point difference cannot cause a proposal storm, and no quantization is
needed.

**16.11 Known, accepted limits.**

- An auto-link-band result on re-evaluation is recorded only as a log code. It is a safe miss: no wrong link is made. A
  later decision may turn it into a proposal.
- Canonical names do not follow source renames in v1.
- An increment of `MATCHING_POLICY_VERSION` causes one bounded re-evaluation per alias, on that alias's next observation.
- The reviewer sees current canonical names. A proposal with `origin = 'evidence_change'` is labelled as triggered by a
  source-name change, and the triggering observed name is deliberately not stored.

### D-S13-17 — Pending-proposal staleness, attribution and authority separation (design correction 2026-10-06; frozen)

This section corrects D-S13-8 and D-S13-16. It supersedes the earlier statements that a pending proposal is never replaced
by newer evidence, that `superseded` is set only by an API approval, and that the resolver holds no proposal UPDATE right.
**Still approved and unchanged:** the alias digest UPDATE, terminal-row immutability, no silent re-link on re-evaluation,
the D-S13-16 fingerprint construction, D-S13-2 and D-S13-12.

**17.1 Why attribution is needed.** Re-evaluation runs per `entity_aliases` row, but a proposal was identified only by
(canonical pair, fingerprint). Take alias X with an old pending P1 (subject ↔ A). If X's evidence changes and its top
candidate becomes B, nothing on P1 says that X produced it. A pair-based lookup cannot find P1 safely. It would also wrongly
match a proposal another alias Y produced for the same pair. **No existing relation identifies the alias:**
`source_entity_id` is a canonical id, a canonical can hold many aliases, and aliases move on merge.

**17.2 Attribution relation (future V044).** `entity_merge_proposals.subject_alias_id UUID NOT NULL`, the alias whose
evidence produced the proposal:

- **Tenant-safe FK:** composite `(organization_id, subject_alias_id)` → `entity_aliases(organization_id, id)`, which needs a
  new `UNIQUE (organization_id, id)` on `entity_aliases`. This follows the V038 composite-FK-target precedent: it adds no
  business uniqueness, because `id` is already the primary key.
- **NOT NULL** (V044 runs only on empty tables, so there is no nullable transition). It is set for **canonical-birth**
  proposals (the alias created in the same transaction) and for **evidence-change** proposals (the re-evaluated alias).
- **Immutable** under the guard trigger. A merge moves an alias's `canonical_id` but never its row id, so attribution
  survives merges historically.
- It holds an identifier only: no payload, secret, configuration or name. It is **not exposed by the API** in v1.

**17.3 Status machine (exact).** `pending → approved`, `pending → rejected`, `pending → superseded`. There is no transition
out of `approved`, `rejected` or `superseded`. A terminal row is immutable and never deleted; `superseded` is history.

**17.4 Supersede metadata (future V044).**

- `superseded_at TIMESTAMPTZ NULL`.
- `superseded_reason TEXT NULL CHECK IN ('evidence_changed','entity_merged')`:
  - `evidence_changed`: the attributed alias's material evidence changed. The resolver sets it.
  - `entity_merged`: another approved merge retired one of the pair's entities. The API approval transaction sets it.
- `reviewed_by` / `reviewed_at` remain **operator-review metadata only** and are never set on a superseded row.

Consistency CHECKs:

| Status | `reviewed_by` | `reviewed_at` | `superseded_at` | `superseded_reason` |
|---|---|---|---|---|
| `pending` | NULL | NULL | NULL | NULL |
| `approved` / `rejected` | NOT NULL | NOT NULL | NULL | NULL |
| `superseded` | NULL | NULL | NOT NULL | NOT NULL |

These replace the earlier "`pending` ⇔ `reviewed_at IS NULL`" CHECK.

**17.5 Uniqueness (exact future set).** Pair expressions use `LEAST` / `GREATEST` of the two entity ids under
`COLLATE "C"`.

| | Index | Statuses | Purpose |
|---|---|---|---|
| **U1** | UNIQUE `(organization_id, pair_low, pair_high, evidence_fingerprint)` | all | evidence history: deduplication and same-evidence suppression |
| **U2** | UNIQUE `(organization_id, pair_low, pair_high) WHERE status = 'pending'` | pending | one current recommendation per pair, so two aliases cannot both hold one for the same pair |
| **U3** | UNIQUE `(organization_id, subject_alias_id) WHERE status = 'pending'` | pending | one current recommendation per triggering alias, so one alias cannot hold simultaneous recommendations against different candidates |

U3 also serves as the "current pending of this alias" lookup.

**17.6 Database-enforced transition guard (future V044).** One `BEFORE UPDATE` trigger on `entity_merge_proposals`, following
the V042 `event_type_fence_guard_history_write` pattern: plain plpgsql, **SECURITY INVOKER** (no SECURITY DEFINER), `SET
search_path = pg_catalog`, `REVOKE ALL … FROM PUBLIC`, refusals raised as `check_violation`. Because it runs with invoker
rights, `current_user` is the calling runtime role. Runtime roles are NOINHERIT with no memberships, so they cannot
`SET ROLE`, and the trigger can bind each transition to an identity:

| Caller (`current_user`) | Only permitted UPDATE |
|---|---|
| `orqentra_resolve` | `pending → superseded` with `superseded_reason = 'evidence_changed'`, setting only `status`, `superseded_at`, `superseded_reason` |
| `orqentra_api` | `pending → approved` or `pending → rejected`, setting only `status`, `reviewed_by`, `reviewed_at`; and `pending → superseded` with `superseded_reason = 'entity_merged'` (inside the merge transaction only) |
| any other role | refused |

For every caller, the trigger also refuses:

- an update of a row whose `OLD.status` is terminal;
- any change to `organization_id`, `source_entity_id`, `target_entity_id`, `subject_alias_id`, `evidence_fingerprint`,
  `confidence_score`, `origin`, `evidence_type`, `proposed_by` or `created_at`.

There is no DELETE grant for anyone. Column-scoped grants provide a second, independent layer:

- **Resolver:** `UPDATE (status, superseded_at, superseded_reason)`.
- **API:** `UPDATE (status, reviewed_by, reviewed_at, superseded_at, superseded_reason)`.

The resolver therefore cannot approve or reject, and the API cannot impersonate an evidence-change supersede. RLS stays the
tenant boundary. There is no BYPASSRLS and no SUPERUSER.

**17.7 Evidence-change transaction (exact order).** An exact hit (cache or database) whose computed `subject_evidence_digest`
differs from the stored one runs:

1. `BEGIN`; `set_config('app.current_organization_id', org, true)`.
2. `SELECT … FROM entity_aliases WHERE organization_id = $org AND id = $alias FOR UPDATE`. This alias row lock serializes
   every worker for this alias.
3. **Re-check the digest.** If it already equals the computed digest, `COMMIT` (no-op) and refresh the cache.
4. Follow the alias's canonical through `merged_into_id` to the **active subject**.
5. If the normalized subject name is non-empty: bounded pg_trgm retrieval (same type, active, excluding the subject and its
   merged ancestors, `LIMIT 50`) → deterministic Jaro-Winkler → the same classifier as birth → a decision (PROPOSAL with
   the top candidate and the new fingerprint, or AUTO-LINK band, or NEW band). An empty name gives the NEW band.
6. `SELECT … FROM entity_merge_proposals WHERE organization_id = $org AND subject_alias_id = $alias AND status = 'pending'
   FOR UPDATE` (at most one row, by U3).
7. If such a row exists and is **not** identical to the new decision (a different pair, a different fingerprint, or the
   decision is no longer PROPOSAL): `UPDATE … SET status = 'superseded', superseded_at = now(), superseded_reason =
   'evidence_changed' WHERE id = $p AND status = 'pending'`. Zero rows under the lock is impossible, so it throws. An
   identical row stays as it is, and the insert in step 8 is skipped.
8. If the decision is PROPOSAL (and no identical pending row was kept): `INSERT` one row (source = subject, target = top
   candidate, `subject_alias_id = $alias`, `origin = 'evidence_change'`, `evidence_fingerprint`, `confidence_score`) `ON
   CONFLICT DO NOTHING`. The possible conflicts are both correct outcomes: U1 means this evidence was already decided for
   the pair (suppressed), and U2 means another alias holds the current recommendation for the pair. U3 cannot conflict,
   because step 7 already terminated this alias's pending row.
   **AUTO-LINK band:** nothing is inserted and the alias is not re-pointed (logged `reevaluated_autolink_band`).
   **NEW band:** nothing is inserted.
9. **Last:** `UPDATE entity_aliases SET subject_evidence_digest = $new WHERE organization_id = $org AND id = $alias AND
   subject_evidence_digest = $old`. Exactly one row is expected under the lock; anything else throws.
10. `COMMIT`. Only then is Redis refreshed (best effort). Then publish the event (still `resolved`, existing canonical), and
    only then may the offset commit.

The stale pending row is always terminal **before** a replacement is inserted. The digest is written only after every
proposal decision in the transaction has been made, and in the same transaction. Any failure rolls back everything,
leaving the digest unchanged so that redelivery retries.

**17.8 Canonical-birth transaction.** It stays one transaction: canonical + alias + optional proposal. The proposal's
`subject_alias_id` is the alias inserted in that same transaction. The new canonical has no pending pairs, so only U1 (a
replay) can conflict, and a replay takes the exact path anyway. The alias UNIQUE key plus U1–U3 keep replay and concurrency
idempotent.

**17.9 Concurrency.**

- **Two resolver workers, same alias change.** The alias `FOR UPDATE` serializes them. The first supersedes once, inserts at
  most one replacement, writes the digest and commits. The second re-reads the digest (step 3), finds it current and does
  nothing.
- **Same pair, different aliases.** U2 keeps a single pending row. The second alias's insert is a no-op, and its own stale
  pending row (if any) is still superseded.
- **Approve versus supersede.** The API approval locks in a fixed order: read the proposal (no lock) to learn
  `subject_alias_id` → lock that alias `FOR UPDATE` → lock the proposal `FOR UPDATE` and re-check `pending` → lock both
  canonicals in id order. This matches the resolver's alias → proposal order, so exactly one terminal transition wins.
  - If the supersede wins, the API re-check sees `superseded` and returns 409 `ENTITY_MERGE_CONFLICT`.
  - If the approval wins, the merge commits. The resolver then re-reads the alias (now under the survivor), finds no
    pending row attributed to it, and evaluates against active candidates only, excluding the subject's merged ancestors.
    The merged pair is never reopened.
  - Reject locks the proposal row only, so the same exactly-one outcome holds.
  - A residual deadlock (`40P01`) or serialization failure is handled as follows: the resolver throws (Kafka redelivers);
    the API rolls back and returns 409 `ENTITY_MERGE_CONFLICT` (re-read, no automatic retry).
- **Redelivery.** The digest is current, so nothing happens. **Exactly-once is NOT claimed.**

**17.10 Truth table** (alias X with current pending P1):

| New evidence decision | P1 | New row |
|---|---|---|
| PROPOSAL, same pair, new fingerprint | `superseded (evidence_changed)` | exactly one P2 (`subject_alias_id = X`) |
| PROPOSAL, different candidate B | `superseded (evidence_changed)` | exactly one P2 for (subject, B), unless U2 (Y already holds the pair's pending) or U1 (evidence already decided) suppresses it |
| AUTO-LINK band | `superseded (evidence_changed)` | none; no alias re-point |
| NEW band | `superseded (evidence_changed)` | none |
| rejected P1 (not pending), PROPOSAL, same pair, new fingerprint | stays rejected and immutable | exactly one P2 (D-S13-16 reopen) |
| any | a proposal produced by another alias Y | **untouched** |

**17.11 Known, accepted limit.** If U2 suppresses X's replacement because Y holds the pair's pending row, and Y's row is later
superseded, X's recommendation reappears only when X's evidence next changes. This is a safe miss, never a wrong link.

### Implementation slices (all under Build Order Step 13; none started)

| Slice | Purpose | Prerequisites | Production scope | Success gate |
|---|---|---|---|---|
| **S13-1** entity subject contract — **DONE + PUSHED 2026-10-06** | catalog entity class per source model + `_source_entity_type` / `_source_entity_name` carriers on eligible Odoo events | D-S13-2 approved; separate connector authorization | `orqentra-api` Odoo adapter catalog / mappers only (Business Central unchanged) | catalog ↔ mapper guard, adapter mock-source tests, payload/idempotency impact recorded |
| **S13-2** database authority — **DONE + PUSHED 2026-10-06** | V044 + `orqentra_resolve` bootstrap + grants scripts + `orqentra_api` entity grants | S13-1 vocabulary; D-S13-12 approved | migration + operator SQL only | disposable-cluster RLS / authority harness (09) green; no runtime uses it |
| **S13-3** resolver registry core (NOT MOUNTED) — **DONE + PUSHED 2026-10-07** | carrier reader, normalizer, Jaro-Winkler, decision core, `PgEntityRegistry` as `orqentra_resolve` | S13-2 | new resolve modules behind a permanent not-mounted guard | unit + disposable-PostgreSQL tests, threshold / tie / concurrency proofs |
| **S13-4** resolver mount (source) — **DONE + PUSHED 2026-10-07** (activation gate checked in OFF) | wire into `ResolutionService`; mandatory `POSTGRES_*` (literal `orqentra_resolve`); startup posture check; output contract; classify / enrich tolerance | S13-3 | resolve (+ classify / enrich interface optionality) | disposable Kafka + Redis + PostgreSQL harness: redelivery, ambiguous publish, outages, concurrent workers |
| **S13-5** resolver credential + runtime tooling — **DONE + VERIFIED** (pushed 2026-10-07; verification closeout 2026-10-08; disposable-proven; not provisioned or activated live) | credential script, compose overlay, runtime activate / rollback | S13-4 | scripts + overlay only | disposable compose rehearsal |
| **S13-6** entity / proposal API — **DONE + PUSHED 2026-10-08** (disposable-proven; not deployed) | list, detail, proposals, approve, reject; EntityRead / EntityManage; merge transaction; audit | S13-2 | `orqentra-api` | API validation / RBAC / tenant / race / audit tests on disposable PostgreSQL |
| **S13-7** admin merge-review UI — **DONE + PUSHED 2026-10-09** (frontend only; not deployed) | `EntitiesPage` list, detail drawer, proposal queue | S13-6 | web-dashboard | Vitest + Playwright (existing harness) |
| **S13-8** disposable end-to-end — **DONE + VERIFIED + PUSHED 2026-10-10** (nothing live) | whole chain from adapter to UI | S13-1…7 | tests / harness only | full rehearsal green (`docs/09` → "S13-8") |
| **S13-9** real-development cutover — **S13-9A preflight: PRE-CUTOVER READINESS GO 2026-10-11** (read only); **S13-9B1 database + resolver: DONE + VERIFIED 2026-10-11** (V044 live, persistent resolver active); **S13-9B2A API + IAM + frontend: DONE + VERIFIED 2026-10-12**; **S13-9B2B smoke + Polling restore: DONE + VERIFIED 2026-10-12** — **S13-9 DONE + VERIFIED** | preflight (read only), then execution | S13-8; separate authorization | operational | "S13-9A" below (frozen order supersedes "Live cutover") |
| **S13-G** graph bootstrapping | DEPENDS_ON seeding / inference | **BLOCKED on the Step 12 graph engine** (gap audited + design frozen in S12-G0; AGE foundation in S12-G1; runtime security + health in S12-G2 — all 2026-10-12, source + disposable proof; live engine NOT cut over) | — | "S12-G0" / "S12-G1" / "S12-G2" below |

### S13-3 — resolver registry core, as delivered (2026-10-07; NOT MOUNTED)

**Scope.** New resolver-local code in `services/orqentra-resolve/src/entity-registry/` plus tests, a disposable harness
(`scripts/test-resolve-registry-core-harness.ps1`), the `pg` driver dependency and docs. **V044 is unchanged and frozen**
(`e85b76e6…167c`); no V045. **Nothing is mounted**: AppModule, `ResolutionService`, the placeholder `EntityRegistryService`,
the Kafka consumer / producer, offsets, DLQ, topics, Redis wiring and configuration are byte-identical, and the live path
still emits `ent_proposed_<uuid>`. No connection string, environment variable, credential or compose change exists.

**Audited runtime call graph (unchanged):** `main.ts` → `AppModule` → `KafkaConsumerService.eachMessage` →
`ResolutionService.handleRecord` → `resolve` → `EntityRegistryService.lookup(org, source_system, source_raw)` (Redis, then
two placeholders that always miss) → `buildEntities` (`ent_proposed_<uuid>`, type `unknown`) → `RoutingConfigService` →
`KafkaProducerService.publish`; the offset commits only after `handleRecord` returns.

| File | What it is |
|---|---|
| `entity-vocabulary.ts` | the seven D-S13-2 literals (pinned equal to V044's CHECK) |
| `subject-carrier.ts` | the ONE subject reader: `subject` / `no_entity_subject` / `entity_subject_invalid` |
| `name-key.ts` | service-local copy of IAM's `normalizeCompanyName`, pinned by the shared vectors and a byte-parity test |
| `jaro-winkler.ts` | Jaro-Winkler over code points, p = 0.1, max prefix 4, no boost threshold |
| `matching-policy.ts` | `MATCHING_POLICY_VERSION = 1`, the threshold constants, `rankCandidates`, `classifyMatch` |
| `evidence-digest.ts` | D-S13-16.3 fingerprint and D-S13-16.4 subject digest |
| `canonical-id.ts` | `ent_<lowercase uuidv4>` |
| `registry-errors.ts` | `EntityRegistryFailure` (closed code + SQLSTATE only) |
| `registry-result.ts` | the typed result for S13-4 (existing `resolved | unresolved | new`, `exact | fuzzy | proposed`) |
| `pg-entity-registry.ts` | `PgEntityRegistry`: exact lookup, bounded candidates, birth / auto-link / proposal, evidence change |
| `entity-cache.ts` | positive cache key / value codec and `CachedEntityRegistry` over an injected store (no Redis client) |

**Implementation decisions inside the frozen design (recorded so S13-4 does not re-derive them):**

- **Subject reader.** Identity is exactly `(verified organization, body connector_id, _source_record_model,
  _source_record_id)`; `source_system` is metadata only. Both entity carriers absent (or no payload object) →
  `no_entity_subject`; anything else that is not a full valid set → `entity_subject_invalid`. In addition to the D-S13-1
  bounds (code points), a carrier holding U+0000 or a lone surrogate is invalid (PostgreSQL text cannot store it, so it
  would otherwise be a permanently redelivered statement failure), a name whose normalized key is empty is blank, and a
  `connector_id` that is not a canonical lowercase UUID is invalid. A non-canonical verified organization, or a body that
  names another organization, is a caller defect and throws.
- **Subject digest field order** is the 16.3 construction applied to the 16.4 field list: domain tag
  `orqentra.entity-subject-evidence`, policy version, organization, connector, model, source id, registry type, normalized
  name. Organization and connector are the canonical lowercase UUID text. Pinned vectors in `evidence-digest.spec.ts`.
- **Candidates.** `set_config('pg_trgm.similarity_threshold', '0.3', true)` per transaction; the query filters
  organization, type, `status = 'active'`, `name_key % key`, `id IS DISTINCT FROM <subject>` (NULL at birth), orders by
  `similarity DESC, id COLLATE "C" ASC`, `LIMIT 50`, and returns only `id, name_key`. Merged ancestors are excluded by the
  active filter.
- **Classifier.** The same-connector EXISTS query runs only for the unique `> 0.92` candidate. The proposal target is
  always the top-ranked candidate (Jaro-Winkler DESC, id ASC).
- **Birth status.** A proposal-band birth reports `unresolved` / `created_with_proposal` (D-S13-4 step 6) and
  `proposal: created | suppressed`; at birth only a replay could suppress, and a replay takes the exact path first.
- **Evidence change** runs inside the exact-hit transaction in the D-S13-17.7 order: alias `FOR UPDATE` → digest re-check →
  active subject → candidates → pending `FOR UPDATE` → supersede (row count must be 1) → at most one replacement →
  conditional digest update LAST (row count must be 1) → COMMIT. A pending row identical to the decision (same pair, same
  fingerprint) is kept.
- **Concurrency.** Only SQLSTATE 23505 on `entity_aliases_source_identity_key` is handled: rollback (the loser's canonical
  and proposal disappear with it), exactly one retry from exact lookup, a second loss throws `alias_conflict_unresolved`.
- **Transactions.** One checked-out client per operation; the tenant context is transaction-local and its echo is
  verified; a client whose BEGIN, COMMIT or ROLLBACK failed is destroyed, never returned to the pool.
- **Cache.** Key `orqentra:entity:src:{org}:{connector}:{sha256(model U+0000 id)}`; value `{v, canonical_id, type, name,
  digest}`; a corrupt value or a read error is a miss; a write happens only after the committed outcome and its failure
  is swallowed (observed as a closed code); no negative entry. **Recorded for S13-4:** a cached canonical id can be retired
  by a later merge until its TTL expires; every reader follows `merged_into_id` (D-S13-8), so the mount must either do so for
  cache hits or keep the TTL bounded.
- **Public read surface** for tests and S13-4: `findExact(subject)` (throws on failure; `null` only for "no alias") and
  `findCandidates(org, type, key, exclude?)`.

*(Superseded by S13-4 below: "What S13-4 must still do".)*

### S13-4 — resolver mount, as delivered (2026-10-07; source mount, activation checked in OFF)

**Scope.** `services/orqentra-resolve` mount, configuration, readiness, tests and the disposable full-stack harness
(`scripts/test-resolve-mount-harness.ps1`); docs; one C# guard advanced. The S13-3 core algorithms are unchanged. V044
frozen; no V045; no classify / enrich / validate / ingest change; no credential, compose or launcher change; nothing
deployed.

**Audited active path (before the mount, re-pinned at `be8d71e`):** `main.ts` → `AppModule` (static) →
`KafkaConsumerService.eachMessage` → `ResolutionService.handleRecord` → `resolve` → placeholder
`EntityRegistryService.lookup(org, source_system, source_raw)` → `buildEntities` (`ent_proposed_<uuid>`, `unknown`) →
`RoutingConfigService` (Redis) → `KafkaProducerService.publish` (awaited) → return → KafkaJS auto-commit. Readiness =
Kafka connected AND Redis connected.

**The mount:**

| Piece | File | Behaviour |
|---|---|---|
| Activation gate + config | `src/config/resolve-env.ts` | `ENTITY_REGISTRY_PERSISTENT_ENABLED` absent / `false` → DISABLED (default); exactly `true` → ENABLED; anything else → startup refusal. Only when enabled: `POSTGRES_HOST/PORT/DB/USER/PASSWORD` (user exactly `orqentra_resolve`) and `ENTITY_CACHE_TTL_SEC`. Refusals name variables, never values |
| Startup | `src/bootstrap.ts`, `src/main.ts` | `prepareResolveRuntime(env)` runs BEFORE Nest exists. Disabled → no pool, no database variable read. Enabled → bounded pool + PostgreSQL-reported posture check; any failure closes the pool and exits (fail closed, requirement-only message) |
| Pool + posture | `src/entity-mount/registry-database.ts` | `max 5`, connect 3 s, `statement_timeout` 5 s, `application_name orqentra-resolve`, idle errors swallowed. The check requires `session_user` = `current_user` = `orqentra_resolve`, LOGIN, NOSUPERUSER, NOBYPASSRLS, NOINHERIT, no membership, no schema CREATE, EXACTLY the S13-2 50-column matrix (pinned equal to the grant script), no DELETE / TRUNCATE / TRIGGER / REFERENCES, no other relation, plus the frozen V044 artifacts (14 columns, the alias identity key, the trigram + U1 / U2 / U3 indexes, the invoker transition guard, pg_trgm, FORCE RLS on all three tables) |
| DI | `src/entity-mount/entity-mount.module.ts`, `src/app.module.ts` | `AppModule.forRoot(runtime)`; `EntityMountModule.register(runtime)` provides `PERSISTENT_ENTITY_RESOLVER` (`null` when disabled) and ends the pool on shutdown (shutdown hooks only when enabled) |
| Orchestrator | `src/entity-mount/persistent-entity-resolver.ts` | PostgreSQL (`PgEntityRegistry.resolve`) decides EVERY eligible subject; the cache is a hint that is confirmed (`exact_cache`) or refreshed |
| Cache store | `src/entity-mount/redis-entity-cache-store.ts` | the S13-3 `EntityCacheStore` over the EXISTING `RedisService`, every command bounded to 1 s |
| Routing | `src/resolution/resolution.service.ts` | persistent resolver mounted AND `readEntitySubject` = `subject` → persistent path; otherwise the legacy code, untouched |
| Readiness | `src/health/health.controller.ts` | disabled: byte-identical response. Enabled: adds `entity_registry_persistent: true` and `entity_registry_database_healthy` (in-process outcome of the latest registry operation); `ready` requires it |

**Decisions recorded (S13-4):**

- **Eligible infrastructure failure never degrades.** The persistent call throws → `resolve` throws before routing and
  publish → no resolved event, no DLQ, offset uncommitted, redelivery. There is no try / catch around it.
- **Ineligible events keep the legacy path** (no carriers, invalid carriers, every non-subject Odoo model, Business
  Central) — no PostgreSQL entity call, no registry row. Consequently D-S13-11's optionality (empty `entities`, absent
  `entity_resolution_status`) is **not exercised** by S13-4: every resolved event still carries one entity and a status, so
  **classify and enrich need no change** (their interfaces type `type` / `canonical_id` as free strings; the UES schema
  constrains neither). Proved by a resolver-side check against the UES `entities` / status sub-schemas.
- **Wire contract unchanged.** Persistent entities use exactly the existing fields: `canonical_id` (`ent_<uuid>`), `type`
  (approved vocabulary), `name` (the canonical's founding display name), `role: 'affected'`, `resolution_method`
  (`exact | fuzzy | proposed`), `similarity` only for auto-links; the status comes from the registry decision. A proposal-band
  birth emits the NEW subject canonical, never the proposed merge target.
- **Merged-canonical cache correctness (hard gate).** The S13-3 `CachedEntityRegistry` trusts a matching hit and is
  therefore NOT mounted. The mounted orchestrator always asks PostgreSQL (one-hop survivor, committed digest) and then
  confirms or overwrites the cache. **Cost:** the positive cache no longer saves the PostgreSQL round trip; it is retained
  as a non-authoritative hint (observability of stale entries) until an equally strong mechanism is designed.
- **Flyway head is not readable by the role.** S13-2 grants `orqentra_resolve` nothing outside the entity tables, so the
  startup check proves V044 from what V044 creates (catalog), not from `flyway_schema_history`. A V043 database fails it
  (proved). The resolver never runs Flyway.
- **Redis outage.** The entity path survives it (bounded cache waits → miss → PostgreSQL commits). The event's
  publication still waits for the PRE-EXISTING routing-config Redis dependency (`RoutingConfigService`, unchanged by
  design, D-S13-9); the record is redelivered and then publishes the same committed canonical. Not a correctness outage.
- **Legacy carried debt untouched (disabled mode must be byte-identical):** the placeholder's `source_raw` cache-hit log
  line and the `FUZZY_*` thresholds remain on the legacy path only; they disappear when the legacy path is retired.
- **Logging:** the existing "Event resolved and published" line gains, only when the registry is mounted,
  `entity_resolution_path` (`persistent | no_entity_subject | entity_subject_invalid`), `entity_decision` and
  `canonical_id`. Cache observations are closed codes at debug level. No metrics framework exists in resolve; none added.
- **Guards:** the S13-3 not-mounted spec is REPLACED by `src/entity-mount/mount-boundary.spec.ts` (gate default and
  parsing, no pool when disabled, the Nest graph in both modes, the import graph of the gate path, the consumer path,
  `CachedEntityRegistry` mounted nowhere, `pg` loaded only by the registry database module).
  `EntityRegistryDatabaseAuthorityGuardTests` now allows the role literal only in `config/resolve-env.ts` and the driver
  only in `entity-mount/registry-database.ts`, and requires the checked-in gate `false`.

**S13-1 cutover note (carried to S13-9):** when the S13-1 Odoo adapter build is deployed, eligible payload bytes change
and re-emitted pre-S13-1 records get one new idempotency-key generation. Not deployed or remediated here.

*(Superseded by S13-5 below: "Next (S13-5)".)*

### S13-5 — resolver credential + runtime tooling, as delivered (2026-10-07; disposable-proven, nothing live)

**Precedent reused:** the E5 validate pattern (`validate-db-credential.ps1`, `validate-runtime.ps1`,
`docker-compose.validate-db.yml`) and the shared `scripts/lib/native-stdin.ps1`, `db-target-guard.ps1`,
`local-postgres-credential.ps1`. No shared tool was changed; no new secret architecture.

**Authority boundaries (explicit):** V044 = schema; `orqentra_resolve_bootstrap.sql` = role and posture;
`orqentra_resolve_grants.sql` = grant surface; **`scripts/resolve-db-credential.ps1` = password, DPAPI store and read-only
verification**; **`scripts/resolve-runtime.ps1` = child-only injection, start, status**. The credential tool never runs
`CREATE ROLE`, `GRANT`, `REVOKE`, a posture `ALTER` or Flyway; its only `ALTER ROLE` sets the password.

| Piece | Behaviour |
|---|---|
| `scripts/resolve-db-credential.ps1` | role is the LITERAL `orqentra_resolve` (no parameter); store `%USERPROFILE%\.orqentra-pg-resolve.xml`, CurrentUser DPAPI CLIXML, atomic temp + move (`-StoreDir` is the test seam); 48-character CSPRNG password (the shared 64-symbol alphabet); actions `status` (read-only; `-IncludeDatabase` adds role / posture / matrix / V044 / scram state), `load`, `provision-password` (one-way: no stored or pending credential, the bootstrapped role must exist WITHOUT a password and verify; store FIRST, then `ALTER ROLE ... PASSWORD` on STDIN in a quiet session; a failed ALTER removes the store), `rotate-password` (staged pending → ALTER → promote; new proven, old refused), `verify-role`. No delete action (validate's precedent omits one; the local store lifecycle never touches the database). `-PostgresContainer` and `-Database` are required: no tracked default target |
| Verification | one read-only owner query: posture (LOGIN, NOSUPERUSER, NOBYPASSRLS, NOCREATEDB, NOCREATEROLE, NOREPLICATION, NOINHERIT), no membership, owns nothing, CONNECT + USAGE without CREATE, the effective column privileges EXACTLY equal to the matrix PARSED from the committed grant script (blob == HEAD; the tool carries no matrix), no table-level / other-relation / sequence privilege, a successful Flyway V044 row, the 14 V044 columns, the alias identity key, the trigram + U1 / U2 / U3 indexes, the SECURITY INVOKER guard, pg_trgm, FORCE RLS on all three tables. Then a direct scram login over the container's network address (never the trusted loopback): `session_user` = `current_user` = `orqentra_resolve`, NOSUPERUSER, NOBYPASSRLS, zero rows without tenant context, seven denials, a wrong password refused. Drift is never normalized |
| `infra/docker/docker-compose.resolve-db.yml` | resolver-only, never auto-merged: the gate `"true"`, the literal role, and `${…:?}` interpolation for host / port / db / password — no value, no default |
| `scripts/resolve-runtime.ps1` | `preflight` (read-only: clean environment, reviewed overlay digest, committed authority scripts, credential loads, `verify-role` child with the owner password read in memory from the compose env file), `render` (safe summary + password fingerprint), `activate` (preflight, then ONLY orqentra-resolve rebuilt / recreated with the overlay; password + explicit `-PostgresHost/-PostgresPort/-Database` only in ONE compose child's environment; complete only when readiness reports `entity_registry_persistent` and `entity_registry_database_healthy` and the container records the role and the gate), `deactivate` (recreate WITHOUT the overlay and with nothing injected: the legacy resolver), `status` (read-only). Refuses a caller environment holding the gate, `POSTGRES_*`, the password, another service's secret or a privileged credential, and a `.env` defining the gate / password / target |
| `scripts/lib/bounded-process.ps1` (+ `scripts/test-bounded-process.ps1`) | `Process.Start` (handle owned from creation), wall-clock bound, whole-tree kill (`taskkill /T /F`), timeout = failure (124), unknown exit code = `-999` and never success |

**Activation contract kept (S13-4):** disabled = the gate ABSENT (the tools never write `false`); enabled = exactly
`true`, set only by the overlay. **Credential presence never activates:** the credential tool never composes, starts
the resolver or calls the runtime tool, and status in both tools is read-only (pinned by the static guard).

**Recorded for S13-9:** the tools are ready but were not run against real development. The live sequence (preflight,
backup, bootstrap, V044, grants, `provision-password`, image build, `activate`, verification, `deactivate` as the
rollback) belongs to S13-9. The S13-1 payload / idempotency-key note still applies there.

**Refusal classes (S13-5 verification closeout, 2026-10-08).** Every verification failure of
`scripts/resolve-db-credential.ps1` is tagged with one closed, secret-free class and reported as
`<reasons> [refusal: CLASS,...]` (`Format-Refusal`; `Assert-Verified` and `status -IncludeDatabase` only):
`ROLE_ABSENT`; `ROLE_DRIFT` (posture, membership, ownership); `GRANT_DRIFT` (CONNECT / USAGE / no CREATE, the committed
column matrix, table-level, other-relation and sequence privileges); `V044_CONTRACT` (Flyway V044, columns, identity key,
indexes, invoker guard, pg_trgm, FORCE RLS); `PASSWORD_STATE`. The verification SUCCESS line never carries the token.
Exit codes, gate logic, the matrix source and every other behaviour are unchanged; `scripts/resolve-runtime.ps1` is
unchanged (its preflight forwards the verify-role child's line, token included). Callers and harnesses identify a
gate refusal by a KNOWN non-zero exit AND the class token — never by verification prose, which success output also
contains.
### S13-6 — entity / proposal API, as delivered (2026-10-08; disposable-proven, NOT deployed)

**Scope:** exactly the five frozen routes (docs/05 → "Step 13", including "S13-6 — the contract as implemented"). No PATCH,
create, delete, manual alias, manual merge, graph or provisioning route. No IAM, token, claim, migration, grant, resolver,
connector or frontend change.

| Piece | Behaviour |
|---|---|
| `Auth/EntityAuthorizationPolicies.cs` + registration | `EntityRead` (admin, analyst) and `EntityManage` (admin) over the V028 vocabulary, on the existing `OrganizationRoleRequirement` / handler; no rank arithmetic; `platform_role` never a bypass |
| `Controllers/EntitiesController.cs` | class-level `EntityRead`, approve / reject also `EntityManage`; tenant from `org`, reviewer from `sub` (canonical UUID or 401); raw query validation (docs/05 codes); impossible ids → the unknown 404 with no lookup; decisions are bodiless (a body is 400) |
| `Entities/EntityRegistryContracts.cs` | id formats, the closed vocabularies, paging bounds, minimized read models (no digest, fingerprint, attribution or founding identity), the repository interface, decision outcomes |
| `Entities/EntityRegistryCursor.cs` | the opaque versioned keyset cursor: `(created_at, id)`, kind-bound, no organization, unknown members refused |
| `Entities/PostgresEntityRegistryRepository.cs` | every operation one transaction as `orqentra_api` with `set_config('app.current_organization_id', org, true)` first (reads `READ ONLY`); RLS is the boundary, `organization_id` predicates are defence in depth; the approve / reject transactions exactly as docs/05 records (D-S13-8 / D-S13-17.9 lock order, one post-lock decision timestamp, target survives, one-hop re-pointing, sibling `entity_merged` supersession, 40P01 / 40001 → Conflict); no cache, Kafka or Redis |
| `Entities/EntityMergeAuditWriter.cs` | `entity.merge_proposal.approved` / `.rejected` audit rows inside the decision transaction (fail closed by construction): ids, counts, score, request id; never names, source ids, payload, digest or fingerprint |
| `Entities/Dto/EntityResponses.cs` | explicit public DTOs mapped field by field |

**API / resolver authority separation (unchanged, proved):** the API's only proposal writes are pending → approved,
pending → rejected and pending → superseded (`entity_merged`); no API source names `evidence_changed`, the alias evidence
digest or the proposal fingerprint (permanent guard). The V044 transition guard stays the independent final authority
(proved: with both API checks removed, a terminal proposal still cannot be approved).

**Not changed:** V044 (frozen `e85b76e6…167c`, source only, NOT applied live), no V045, the S13-2 grant scripts, the
resolver (S13-3 / S13-4 algorithms, cache, Kafka, activation) and its S13-5 tooling, Odoo, Business Central, Scheduler
Identity, Polling, the frontend. Cache invalidation is not owned here: the S13-4 resolver confirms cached canonical
liveness against PostgreSQL, so an approved merge is honoured without a cache delete. Stored events are never rewritten.

**Recorded for S13-7 / S13-8 / S13-9:** S13-8 (2026-10-10) ran this API build for real (Production environment, `orqentra_api`, per-run JWT key) against the real persistent resolver and the real browser on disposable infrastructure, without changing it; after a PostgreSQL restart each stale pooled connection answers one safe 500 and is evicted (no restart needed). S13-7 built the merge-review UI against this contract (DONE 2026-10-09) without changing it; the frontend contract guard pins `EntitiesController.cs` and `EntityResponses.cs` by hash, so a later backend change must be reviewed together with its consumer. Deployment of the API build belongs
to S13-9 (after V044 and the grants are applied live).

### Live cutover (S13-9, later, separately authorized)

Gates, in order: a read-only preflight (head V043, entity tables empty, no `orqentra_resolve` artifact, pipeline health
baseline, consumer lag); a restore-proven backup; the `orqentra_resolve` bootstrap → V044 → the grant scripts (API +
resolve) → the credential; deploy the API (entity routes over an empty registry); deploy the S13-1 adapter build if it was
not already live; deploy resolve last. Then verify: the resolved topic flows, entity-eligible events carry `ent_<uuid>`,
redelivery reuses ids, Polling and the connectors are unaffected, and the DLQ shows no new refusal class.

**Rollback:** redeploy the previous resolve image through the runtime tooling (S13-5). It returns to placeholder
behaviour; registry rows remain, harmlessly (V044 is forward-only). The API routes keep serving the registry. **No rollback
touches F3/F4/F5, V042, V043, Scheduler Identity, Add Connector or the event-type barrier**, and no Kafka barrier is reused:
the validated-topic contract is unchanged, and pre-S13-1 records simply take the no-entity path. There is no runtime
feature flag; the image is the switch.

*(Superseded 2026-10-11 by S13-9A below: the gate ORDER above ("deploy the API … deploy resolve last") and "there is no
runtime feature flag; the image is the switch" predate S13-4 / S13-5. Since S13-5 the persistent registry is switched by
`scripts/resolve-runtime.ps1 -Action activate` / `deactivate` (the reviewed overlay sets `ENTITY_REGISTRY_PERSISTENT_ENABLED`),
and the frozen order is RESOLVER FIRST, API SECOND.)*

### S13-9A — real-development cutover preflight (2026-10-11, read only + docs) — PRE-CUTOVER READINESS GO

Read-only against real development from HEAD `6e9c9e26…` (clean, 0 / 0). Nothing was migrated, granted, provisioned,
deployed, restarted or toggled. **S13-9B (execution) is NOT authorized by this record.**

**Live state found (runtime truth, not documentation):**

- **Containers:** 12 running, all started 2026-10-11 18:26–18:27Z (the operator-approved restart that closed S13-8) and
  unchanged for the whole preflight (same start times and restart counts at the start and the end). Images: ingest
  `1e4e5751…` (F4), validate `5b15aa14…` (F5, `contract_database_verified`), resolve `00836480…` (`orqentra-resolve:local`,
  built 8 weeks ago: **pre-S13 code, no persistent-registry flag in it**), classify `947b2aee…`, enrich `89a5aa65…`, store
  `ff49e842…`, postgres `fff3594b…`, kafka `5b4c6359…`, redis `487efc06…`, both Vaults `775b23fe…`. The Node services show
  restart count 1 each (one restart-policy restart at the 18:26 start, stable since); all six `/health/ready` = ready.
- **API, IAM and frontend are host processes and were NOT running** (ports 5000 / 3101 / 5174 free). The last Odoo run is
  2026-10-04 16:34Z. Polling therefore executes nothing; its committed default is `false` (both appsettings files) and no
  `Odoo__PollingEnabled` exists in any environment scope. SI-5B's "Polling LIVE" was the launcher-process override.
- **Vault:** the durable `orqentra-vault-persistent` (:8210, raft, restart count 0) was **SEALED** (Docker reports it
  healthy because its healthcheck maps sealed to 200). The operator unsealed it in their own terminal; Claude never saw,
  requested or handled unseal material. Re-check: HTTP 200, initialized, unsealed. The dev-mode `orqentra-vault` (:8200)
  is unsealed and answers 200; its Docker "unhealthy" (and ClickHouse's) is a healthcheck defect — `wget localhost`
  inside the container gets "connection refused" while the service answers on IPv4 — pre-existing and off the cutover path
  (the pipeline uses no Vault; API / IAM use :8210).
- **Kafka:** `orqentra-resolve` lag 0 (185 / 586 / 183). End offsets: `dlq.ingest` 0, `dlq.pipeline` 226, `dlq.ai` 0,
  `raw.events.erp` 1000, validated / resolved / classified 954 each (these are the S13-9B "no surge" baselines).
- **E6:** barrier `%USERPROFILE%/.orqentra-validate-raw-barrier.json` SHA-256 `95ce1450…8c6c` exact; no container runs the
  legacy `orqentra-ingest:pre-f4` image (image retained).

**Database (real development, read-only transactions as the migration owner):** Flyway head **043** (21 rows, 0 failed, no
044 row; V043 checksum `-2097496559`); `flyway validate -ignoreMigrationPatterns=*:pending` (OSS 10.22.0) → 45 validated,
V044 the only pending. `entity_canonical` / `entity_aliases` / `entity_merge_proposals` = **0 / 0 / 0** (empty-table
guard satisfied), RLS enabled + FORCED on all three. **`pg_trgm` 1.6 is ALREADY INSTALLED in `public`** (owner
`orqentra_dev`, zero dependent indexes): it comes from `infra/docker/postgres/init/01_extensions.sql` at cluster creation,
so V044's `CREATE EXTENSION IF NOT EXISTS pg_trgm` will be a no-op and its "installed in schema public" assertion holds.
*(Correction: earlier status lines said "pg_trgm not installed live"; the accurate statement is "no Step 13 slice
installed pg_trgm live; it has been present since database creation".)* The migration identity `orqentra_dev` is
SUPERUSER + BYPASSRLS, which V044's first guard requires.

**Roles:** `orqentra_resolve` **ABSENT** (expected; S13-9B bootstraps it); no `%USERPROFILE%/.orqentra-pg-resolve.xml`.
`orqentra_api`: LOGIN, every privileged attribute false, no membership, no routine grant, **no entity privilege**; its 15
table grants are exactly the committed `orqentra_api_grants.sql` non-entity set, so re-running that script after V044 adds
only the entity column grants. `orqentra_scheduler`: column `SELECT (enabled, id, organization_id, source_system)` on
`connectors` only, policy `orqentra_scheduler_fleet_select` exact; `scheduler-db-credential.ps1 -Action status
-IncludeDatabase` → consistent (stored password authenticates over scram). `orqentra_bootstrap_resolver` (NOLOGIN) is the
IAM routing-function owner from `orqentra_iam_grants.sql` — unrelated to the entity resolver.

**Image / artifact supply:** Docker 29.8.2 responsive. One bounded pull of `node:20-alpine` succeeded in 12 s (digest
`fb4cd12c…2293`); the npm registry was reachable from the build. **Resolver:** a proof build of
`infra/docker/Dockerfile.pipeline-service` (`SERVICE_NAME=orqentra-resolve`, `--pull=false`) under the non-live tag
`orqentra-resolve:s139a-proof` → exit 0 in 160 s, image `ece297dd54d5…`, `dist/entity/entity-registry.service.js` and the
`ENTITY_REGISTRY_PERSISTENT_ENABLED` config present; tag then removed (build cache kept); the live `:local` tag untouched.
**API:** `dotnet build -c Release` of HEAD into a scratch directory → 0 errors, 2 pre-existing CS9113 warnings,
`OrqentraApi.dll` SHA-256 `e4515712…fbae` (the live launcher's `bin/Release` untouched). **Frontend:** not rebuilt in this
slice (memory); no production source changed since `6625c4f` (git), so S13-8's `vite build` PASS on identical source
stands. Image ids are not reproducible across builds, so S13-9B records its own.

**Resource finding (frozen as a gate):** host 15.9 GB, Docker VM 7.7 GB, the 12 live containers ≈ 1.7 GB. Immediately
after the proof image was built, Docker Desktop's `docker-scout` grew to 3.8 GB, host free memory fell to 1.6 GB and the
concurrent API build took **95 minutes** (normally minutes); once `docker-scout` exited, free memory recovered to 5.7 GB.
S13-9B therefore builds strictly sequentially and starts a build only with ≥ 4 GB host free and no `docker-scout` process.

**S13-1 idempotency boundary (operator ACCEPTED 2026-10-11):** the API's dispatch claim key is
`sha256(org:connector:odoo:model:record:eventType:writeDate)` — payload-independent — so an unchanged, already-dispatched
record is NOT re-emitted by the new API. Eligible live models: `res.partner` (11 records) and `product.template` (6), both
in `odoo_model_sync_state` (success), all `dispatched`, **0 non-terminal claims**. A record re-emitted after the deployment
(a real Odoo edit, a retry, a backfill / republish) carries the two carriers and gets ONE new ingest idempotency key.
Algorithm unchanged. S13-9B runs no backfill / republish across the boundary.

**Backup / restore rehearsal:** `pg_dump -Fc` of `orqentra` as the owner (streamed, no in-container copy) → 608,765 bytes,
SHA-256 `8c830b2f…6185`; restored into a labelled disposable `postgres:16-alpine` with `--network none` and
`pg_restore --no-owner --no-privileges --exit-on-error`. **Finding:** a post-V043 dump does not restore into an empty
cluster — V043's policy is `TO orqentra_scheduler`, so `CREATE POLICY` fails. **Procedure amendment:** create
`orqentra_scheduler` NOLOGIN in the disposable cluster first (the only role any live policy names; V044 adds no
role-scoped policy). Then exit 0 and a fingerprint **identical** to live: head 043 / 21 rows / 0 failed, 30 tables, 2,665
rows (row-count digest `f3297d9f…`), 0 entity rows, 26 FORCE-RLS tables, 27 policies, pg_trgm 1.6. Container, dump and
role removed; the preflight dump is NOT the cutover backup.

**Operator stores:** the 13 `%USERPROFILE%/.orqentra*` files were hashed before, after the read-only tools, and after the
operator's unseal — identical each time; no unrelated launcher ran during the preflight.

#### Frozen S13-9B execution order (not executed)

Resolver first: an API that can emit carriers must never be live while the resolver is legacy — eligible events would
take `ent_proposed_*` ids and are never re-resolved. Because the API is already down, no pause is needed: Polling stays off
until step 18.

1. **Entry gates:** HEAD reviewed, clean, synchronized; durable Vault unsealed; ≥ 4 GB host free, no `docker-scout`, no
   disposable stack; no unrelated Orqentra launcher running.
2. **Final live snapshot:** containers / images / start times / restart counts, the 13 stores, the database fingerprint
   above, Kafka end offsets + resolve lag, barrier SHA.
3. **Keep the rollback image:** `docker tag orqentra-resolve:local orqentra-resolve:pre-s13` (`00836480…`).
4. **Fresh backup:** `pg_dump -Fc` as the owner → `%USERPROFILE%/orqentra-backups/orqentra-pre-v044-<UTC>.dump`, size and
   SHA-256 recorded.
5. **Restore proof** of that dump (amended procedure above): identical fingerprint, head 043, no V044 artifact.
6. **Re-verify immediately before migrating:** head 043, no 044 row, 0 failed, entity tables 0 / 0 / 0.
7. **V044 exactly once:** Flyway 10 container, `--network host`, `-user=orqentra_dev`, `FLYWAY_PASSWORD` forwarded by name;
   `validate -ignoreMigrationPatterns=*:pending` → `-target=044 migrate` → `validate` (no ignore flag).
8. **Verify:** head 044, V044 history checksum, file SHA `e85b76e6…167c`, pg_trgm in `public`, FORCE RLS on the three
   tables, V044 objects and transition guard present.
9. **`orqentra_resolve_bootstrap.sql`** (committed blob) → exact posture (LOGIN, NOINHERIT, nothing else, owns nothing).
10. **`orqentra_resolve_grants.sql`**, then **`orqentra_api_grants.sql`** (committed blobs) → the resolver matrix exact; the
    API gains only the S13-2 entity columns, its 15 other grants unchanged.
11. **`resolve-db-credential.ps1 -Action provision-password`** (`-PostgresContainer orqentra-postgres -Database orqentra`)
    → `verify-role` (scram direct login, denials, wrong password refused) and `status -IncludeDatabase`. *(Corrected
    2026-10-12 in S13-9B1: this tool's actions are `provision-password` / `verify-role`; `provision-credential` /
    `verify-login` are the scheduler tool's names.)*
12. **`resolve-runtime.ps1 -Action preflight`, then `-Action activate`** — deploys AND enables in one step (rebuild of
    `orqentra-resolve` from HEAD, reviewed overlay, child-only injection) → `/health/ready` with
    `entity_registry_persistent` and `entity_registry_database_healthy` true; container `POSTGRES_USER=orqentra_resolve`.
13. **Resource gate** again (the activation built an image).
14. **Operator:** `scripts/start-local-dev.ps1 -SkipDockerStack -SkipFrontend` (human `CONFIRM` for the IAM token) → IAM
    :3101 and the HEAD API :5000 (S13-1 + S13-6) with Polling at its committed default OFF.
15. **Verify API:** readiness, Odoo `polling` absent, entity routes 401 anonymous / 200 admin and analyst over the registry,
    manager 403 on decisions.
16. **Frontend:** the S13-7 Vite server from HEAD on :5174 (as `start-local-dev.ps1` runs it); Entities renders for admin
    and analyst, no mutation controls for analyst.
17. **Controlled smoke** (vendor contact authorized only in S13-9B): every eligible record is already dispatched, so a sync
    alone emits nothing (the E6-P2C lesson). One benign operator edit of one `res.partner` in Odoo, then one manual sync →
    one eligible event → a persistent `ent_<uuid>` + one alias; a second benign edit of the same record → the SAME
    canonical (`exact`). API list / detail and the browser show it; no digest / fingerprint / `subject_alias_id` in any
    response; DLQ offsets unchanged; resolve lag 0.
18. **Polling:** relaunch the API with `Odoo__PollingEnabled=true` in the launcher process only (the SI-5B stage-2 method)
    → `scheduler_database_verified` healthy; first tick observed (unchanged records are not re-dispatched).
19. **Final live snapshot**; store changes attributed (expected: the new resolver store and the launchers' Vault-token
    state files).

#### Failure boundaries (forward-only)

- **Before V044 (steps 1–6):** stop; nothing changed. Retry later.
- **After V044, before the resolver credential (7–11):** V044 stays (forward-only; never edited, never down-migrated,
  objects never dropped). The empty registry is harmless; the legacy resolver keeps running; the API stays down. Grant
  scripts are transactional. Fix forward.
- **After resolver activation (12–13):** `resolve-runtime.ps1 -Action deactivate` (legacy behaviour, gate absent); the
  `pre-s13` image is the secondary fallback. Registry rows remain, harmlessly.
- **After the API / carriers (14–18):** stop the API (Polling stops with it; emergency disable = relaunch with
  `-DisableOdooPolling`). The HEAD API stays compatible with a deactivated (legacy) resolver: carriers are just payload
  fields there. Events already emitted keep their accepted new ingest keys; terminal claims prevent re-emission.
- **After the frontend:** stop the Vite server; nothing persistent.
- **Restoring the backup over live is disaster recovery only**, with separate explicit approval — never a way to undo V044.

### S13-9B1 — database + resolver cutover (2026-10-11 21:16–21:52Z, operational) — DONE + VERIFIED

Executed exactly steps 1–13 of the frozen order above, strictly one heavy operation at a time; then STOPPED. **S13-9B2
(steps 14–19: IAM + API, frontend, live smoke, Polling) is NOT authorized by this record.**

- **Entry:** HEAD `bf527d86…` clean / synchronized; V043 / V044 SHAs exact, no V045; host 5.4 GB free, no `docker-scout`;
  durable Vault unsealed; ports 5000 / 3101 / 5174 free; no `Odoo__PollingEnabled` in any scope; 12 containers identical
  to S13-9A; resolve lag 0; offsets `dlq` 0 / 226 / 0, `raw.events.erp` 1000, validated / resolved 954; barrier
  `95ce1450…8c6c`; the 13 operator stores identical to S13-9A; live fingerprint identical; entity tables 0 / 0 / 0.
- **Rollback image:** `orqentra-resolve:pre-s13` = the running image `sha256:00836480…ead3e` (created 2026-08-14, no repo
  digest), tagged by image id before anything changed.
- **Resolver artifact first:** the activation's own compose build (`--env-file .env -f docker-compose.yml -f
  docker-compose.override.yml build orqentra-resolve`) warmed `orqentra-resolve:local` = **`sha256:998ce021…778d`** (363 s,
  cached base layers, no pull) while the running container stayed on its old image id; the image carries the HEAD
  persistent-registry code. `docker-scout` then started (host free fell to 1.9 GB); work waited (two bounded windows)
  until it exited and 5.3 GB was free.
- **Backup:** `%USERPROFILE%/orqentra-backups/orqentra-pre-v044-20261011-214140.dump` — 2026-10-11T21:41:40Z, 608,765
  bytes, SHA-256 `750029e056863d158d8dd929d76a432fe7626e412c8175fac9265e712202d002`, streamed (no in-container copy).
- **Restore proof (one `postgres:16-alpine`, `--network none`):** `CREATE ROLE orqentra_scheduler NOLOGIN` first, then
  `pg_restore --no-owner --no-privileges --exit-on-error` exit 0; fingerprint identical to live (head 043 / 21 rows /
  0 failed, 30 tables, 2,665 rows, row-count digest `f3297d9f…`, 0 entity rows, 26 FORCE-RLS tables, 27 policies,
  pg_trgm 1.6). Container and its volume removed (the two dangling volumes left are unrelated `shoman_*` volumes from
  2026-09-17; volume total unchanged at 14).
- **V044, exactly once:** Flyway OSS 10.22.0 as `orqentra_dev` (`FLYWAY_PASSWORD` in memory, forwarded by name, cleared):
  pre-validate 45 validated → `-target=044 migrate` at 21:43:34Z → "Successfully applied 1 migration … now at version
  v044" (0.599 s; pg_trgm: "extension already exists, skipping") → post-validate 45 validated, no ignore flag. History
  row 044: success, checksum **`865528881`**, installed by `orqentra_dev` at 21:43:38Z; 0 failed rows; nothing beyond 044.
- **V044 authority verified:** RLS enabled + FORCED on the three tables; `entity_merge_proposal_guard_transition`
  (plpgsql, SECURITY INVOKER) + its enabled trigger; U1 / U2 / U3 (`entity_merge_proposals_evidence_key`,
  `_pending_pair_key`, `_pending_alias_key`) unique + valid; trigram and candidate indexes valid;
  `entity_aliases_source_identity_key`; every entity FK tenant-composite `(organization_id, …)`; tables 0 / 0 / 0.
- **`orqentra_resolve`:** committed bootstrap (HEAD blob) → LOGIN, NOSUPERUSER, NOBYPASSRLS, NOCREATEDB, NOCREATEROLE,
  NOREPLICATION, NOINHERIT, 0 memberships, owns nothing, no password. Committed grants (HEAD blob) → column-level only:
  aliases INSERT (11) / SELECT (7) / UPDATE (`subject_evidence_digest`); canonical INSERT (5) / SELECT (7); proposals
  INSERT (9) / SELECT (7) / UPDATE (`status`, `superseded_at`, `superseded_reason`); 0 table-level grants, no schema
  CREATE, no sequence or routine grant.
- **API grants (API stayed DOWN):** the committed `orqentra_api_grants.sql` re-run → its 15 non-entity grants
  byte-identical before / after; added only the S13-2 entity columns (SELECT without `subject_evidence_digest` /
  `evidence_fingerprint`; UPDATE canonical `status, merged_into_id, merged_at`, alias `canonical_id`, proposal review
  columns); no entity INSERT / DELETE; role attributes unchanged.
- **Credential:** `resolve-db-credential.ps1 -Action provision-password` → verified before, stored DPAPI first
  (`%USERPROFILE%/.orqentra-pg-resolve.xml`, 2,078 bytes), password set over STDIN, verified after; direct scram login
  over the container network address: `session_user = current_user = orqentra_resolve`, NOSUPERUSER, NOBYPASSRLS, 0 rows
  without tenant context; 7 denials; wrong password refused. `verify-role` exit 0; `status -IncludeDatabase` = consistent.
- **Activation:** `resolve-runtime.ps1 -Action preflight` PASSED (nothing built / started), then `-Action activate`
  (`-PostgresHost postgres -PostgresPort 5432 -Database orqentra -PostgresContainer orqentra-postgres`), 21:47:54–21:48:48Z:
  only `orqentra-resolve` recreated with the reviewed overlay; `/health/ready` = ready, `kafka_connected`,
  `redis_connected`, `entity_registry_persistent: true`, `entity_registry_database_healthy: true`; container
  `POSTGRES_USER=orqentra_resolve`, `ENTITY_REGISTRY_PERSISTENT_ENABLED=true`; image `998ce021…`; log "entity registry
  mode … persistent_registry_enabled: true", 0 error lines, no secret-shaped string. Only DB session of the role:
  `orqentra_resolve` (non-privileged). After a 2-minute window: restart count 0, one consumer member on all 3 partitions,
  lag 0; every other container's image / start / restart count unchanged.
- **Stop state:** Flyway 044; entity tables 0 / 0 / 0 (no event arrived: validated / resolved stay 954, DLQ unchanged);
  API / IAM / frontend DOWN; Polling OFF (no override; Odoo runs still 147, last 2026-10-04); Odoo and Business Central
  not contacted; no smoke; barrier unchanged; Vault unsealed; operator stores: the 13 unchanged + the intended new
  `.orqentra-pg-resolve.xml`.
- **Rollback options from here (unused):** `resolve-runtime.ps1 -Action deactivate` (legacy, flag absent), then the
  `pre-s13` image as a secondary fallback. V044, the role, its grants and the credential stay (forward-only).

### S13-9B2A — API + IAM + frontend activation (2026-10-12, operational) — DONE + VERIFIED

Step 14–16 of the frozen order, with Polling OFF and no vendor contact; then STOPPED. **S13-9B2B (controlled Odoo smoke +
Polling restore) is NOT authorized by this record.**

- **Entry finding — the stack was down.** Windows entered sleep at 2026-10-12 00:58:58 local (21:58:58Z); Docker / WSL
  stopped every live container at 21:57:54–59Z (PostgreSQL, Redis, both Vaults exit 0; Node services and Kafka 137; no
  OOM), five minutes after the B1 verification. Not caused by any Step 13 command. With the operator's explicit approval
  the stack was restarted through `scripts/start-local-stack.ps1` (`docker start` only, configuration preserved); it
  started PostgreSQL, Redis, Kafka, ClickHouse and the durable Vault, then stopped on ClickHouse's known healthcheck defect
  (`wget localhost` refused while `/ping` answers `Ok.`), so the six pipeline containers were started with the same
  `docker start`, in the script's order. The dev-mode `orqentra-vault` stays stopped (the script excludes it by design;
  nothing on the cutover path uses it). The resolver container kept its overlay configuration: image `998ce021…`,
  `POSTGRES_USER=orqentra_resolve`, `ENTITY_REGISTRY_PERSISTENT_ENABLED=true`, ready with `entity_registry_database_healthy`.
  The durable Vault came back sealed; the operator unsealed it by hand.
- **Live state re-verified before any launch:** Flyway 044 (one successful V044 row, 0 failed), entity tables 0 / 0 / 0,
  lag 0, offsets unchanged (`dlq` 0 / 226 / 0, raw 1000, validated / resolved 954), barrier `95ce1450…8c6c`, Odoo runs 147
  (last 2026-10-04), connector runs 0, no clock skew (host = Docker VM = PostgreSQL).
- **Launch audit:** `scripts/start-local-dev.ps1 -SkipDockerStack -SkipFrontend` skips Docker, builds IAM (`npm run build`),
  mints the IAM Vault token behind the human `CONFIRM`, starts IAM :3101, rotates the narrow API Vault token, builds the API
  (`dotnet build -c Release`) and starts it :5000. No launcher kills a process (a busy port refuses); nothing sets
  `Odoo__PollingEnabled`; no Docker image build (so no `docker-scout` trigger).
- **Resource discipline:** the operator closed Chrome to lift free memory from 3.6 to 4.5 GB before the builds; after the
  API started, the frontend waited (bounded) until ≥ 4 GB was free again.
- **IAM (operator-run, CONFIRM typed by the operator):** node :3101 (started 11:47:43Z), `/v1/health` 200 with PostgreSQL up.
- **API:** dotnet :5000 (started 11:48:10Z), `OrqentraApi.dll` ProductVersion `1.0.0+80cfd29408bbee4129cbdfd4853f2d55af6080e2`
  (HEAD), containing `EntitiesController`, the `EntityRead` / `EntityManage` policies and `PostgresEntityRegistryRepository`.
  `/health/ready` 200: postgres, vault, clickhouse healthy; **no `scheduler_database_verified` check** (it is registered
  only when `Odoo:PollingEnabled` is true). Database session: `orqentra_api` only, NOSUPERUSER, NOBYPASSRLS; its grants are
  the B1 set (no change). Anonymous `GET /v1/entities`, `/v1/entities/proposals` and `/v1/entities/{id}` → 401. *(401 is the
  API's default-deny for every anonymous request — an unknown path also answers 401 — so it proves authentication is
  enforced; route presence is proved by the HEAD assembly. The authenticated 200 / 403 proof is deferred to B2B's
  operator browser step: no operator credential or signing key was handled.)*
- **Scheduler / Polling:** Polling OFF — no override in any scope, no scheduler readiness check, 0 `orqentra_scheduler`
  sessions, 0 advisory locks, Odoo runs 147 and connector runs 0 before and after; `scheduler-db-credential.ps1 -Action status
  -IncludeDatabase` = consistent.
- **Frontend:** the S13-7 Vite dev server from HEAD (`pnpm dev` in `apps/web-dashboard`, as `start-local-dev.ps1` runs it),
  VITE 5.4.21, `localhost:5174` (strictPort), `/` 200 ("Orqentra"), the Entities page modules served; the served runtime
  configuration names only `http://localhost:5000` and `http://localhost:3101`; no secret in it; error log empty. No
  browser or aggregate test suite ran.
- **Stability (5 minutes, 11:54:59–12:00:14Z):** zero difference across the 11 containers (restart counts 0), the three
  host processes, IAM / API / resolver / frontend health, Vault unsealed, Flyway, entity tables 0 / 0 / 0, run counts,
  scheduler sessions, lag, all offsets, barrier and Polling.
- **Operator stores:** unchanged except `.orqentra-vault-mfa-state.xml` (11:47:30Z) and `.orqentra-vault-api-state.xml`
  (11:47:48Z), written by the operator's `start-local-dev.ps1` run (IAM token at CONFIRM; API token rotation) — documented
  launcher behaviour. The resolver store is unchanged.

### S13-9B2B — controlled Odoo smoke + Polling restore (2026-10-12, operational) — DONE + VERIFIED

**S13-9 — REAL-DEVELOPMENT ENTITY REGISTRY CUTOVER: DONE + VERIFIED.** Steps 17–19 of the frozen order, no build, no
backfill, no republish, no Business Central operation, no merge decision.

- **Entry:** HEAD `e027a9a9…` clean / synchronized; state identical to B2A's exit (11 containers, 0 restarts; IAM / API
  / resolver / frontend 200; Vault unsealed; Flyway 044; registry 0 / 0 / 0; Odoo runs 147, connector runs 0; lag 0;
  `dlq` 0 / 226 / 0, raw 1000, validated / resolved 954; barrier exact). A Windows sleep at 17:04:01–17:18:37 local
  (before the operator confirmed sleep = Never) did not stop the stack this time (start times unchanged). Memory: the
  operator accepted 3.7 GB free with a 3.0 GB floor (no builds in this slice); never breached.
- **Method:** the dashboard's connector **Sync** → `POST /v1/connectors/{connectorId}/sync` (Operate policy; body-less;
  trigger forced `Manual`; the same service, overlap guard and atomic claims as scheduled runs; incremental window
  `[watermark − 30 min, cutoff)`). Never Backfill, never a watermark reset, never claim clearing. Run by the operator as the
  existing org admin; Claude handled no credential.
- **Source:** an existing Odoo `res.partner`, record id **9** (already synced before; no record created; no business name
  recorded). Local watermark before: `res.partner` last_seen_write_date 2026-08-12 09:50:31.
- **Edit #1 (operator, 14:41Z) → sync #1:** run `fd586417-06eb-42d6-8655-17da0d031471`, manual, real, success — 52 fetched,
  **1 dispatched** (res.partner 9 only; the only model with a dispatch), 51 duplicates, 0 failed. Pipeline: raw 1000→1001,
  validated / resolved / classified 954→955 (partition 1), DLQ unchanged, lag 0. Resolved event
  `1ae4892f-98ee-4bfb-8848-41079e811e32`: `entity_resolution_status=new`, one entity **`ent_818a2d02-3a12-470a-9e8f-1417d80d03cc`**,
  type `party`, method `proposed` (the S13-4 contract for a newly born canonical); no `ent_proposed_*`. Registry
  **1 / 1 / 0**: canonical active, not merged; alias org `…0001`, connector `a1b2c3d4…`, `odoo` / `res.partner` / `9`,
  `link_method=created`, founding = canonical, evidence digest present (never printed).
- **Admin (operator-observed, normal login):** Entities in navigation; one row (`…d80d03cc`); detail type Party with the
  Odoo / res.partner / 9 alias; no digest, fingerprint or subject-alias id shown; `GET /v1/entities` 200. No mutation.
- **Analyst (existing principal, normal login):** the same entity and detail; Merge Review readable; no Approve / Reject
  controls; a direct body-less `POST /v1/entities/proposals/3f0c2b9e-7d4a-4c1e-9b2f-1a2b3c4d5e6f/approve` with the analyst's
  own token → **403** (authorization before resource existence). *(The operator's first curl attempt answered 401 because
  of a copy error in the command; repeated correctly, 403.)* **Manager (existing, no EntityRead):** Entities not offered
  in the UI; the direct API 403 was not executed (proved on disposable infrastructure in S13-6 / S13-8).
- **Edit #2 (operator, same record 9, 15:53Z) → sync #2:** run `ee8efef1-f340-4058-94a3-94ea91673fde`, manual, real, success —
  51 fetched, **1 dispatched** (res.partner 9; the watermark had advanced), 50 duplicates, 0 failed. Resolved event
  `081a32bc-fb64-4cd0-9cf2-3fbaf893b74d`: `entity_resolution_status=resolved`, **the same `ent_818a2d02-…03cc`**, method
  **`exact`**; its source idempotency key differs from smoke #1 (new `write_date` — expected, at-least-once, not
  exactly-once). Registry still **1 / 1 / 0**; no second canonical, alias or proposal. Admin browser: still one row, same id,
  same single alias.
- **Polling restore (SI-5B stage-2 method):** the API alone was stopped with `scripts/lib/process-manager.ps1`
  `Stop-ManagedProcess` (port-free proof; IAM and Vite untouched) and relaunched with `Start-ManagedProcess` running a
  scratch wrapper that loads exactly `start-local-dev.ps1` step 6's four API credential loaders, sets
  `Odoo__PollingEnabled=true` **in that process only**, and runs the unchanged `run-api-local.ps1 -SkipBuild` (the HEAD
  `80cfd294` build). The launcher verified the scheduler credential (DPAPI, `orqentra_scheduler`, exact SI-1 posture);
  `/health/ready` = postgres, vault, clickhouse, **`scheduler_database_verified` healthy**; "Odoo scheduler started -
  interval=00:05:00". Checked-in `PollingEnabled` remains `false`; no user / machine / repository override.
- **Scheduled ticks:** `f3c24201-0992-41a1-b6e4-f08c12006181` (15:57:46Z) and `60a3558b-f93b-4ec0-b489-f05bc98fe389`
  (16:02:54Z), both `scheduled`, success, 51 fetched / 0 dispatched / 51 duplicates / 0 failed (`ENUMERATED count=1`,
  candidate STARTED). Scheduler session observed during the second tick: `orqentra_scheduler`, NOSUPERUSER, NOBYPASSRLS,
  application `orqentra-scheduler`; API session `orqentra_api` (NOSUPERUSER, NOBYPASSRLS).
- **Stability (15:58–16:04Z):** zero difference in containers, health (IAM / API / resolver / frontend), Vault, lag, all
  offsets and barrier; exactly one tick; no DLQ change; no restart.
- **Final state:** canonical 1 (active 1, merged 0), aliases 1, proposals 0 (pending / approved / rejected / superseded all
  0), entity audit actions 0; Odoo runs 151 (147 + 2 manual + 2 scheduled), connector runs 0; raw 1002, validated /
  resolved 956, `dlq` 0 / 226 / 0. Operator stores: unchanged except `.orqentra-vault-api-state.xml` (15:57:25Z, the API
  Vault-token rotation of the Polling relaunch — documented launcher behaviour).
- **S13-1 boundary:** exercised deliberately — record 9 was re-emitted after the carrier deployment and received new ingest
  keys; the other eligible records (res.partner 1 / 3 / 10, the six product.template records) were not re-emitted and stay
  untouched until a real source edit. No historical backfill, republish or rewrite; the algorithm is unchanged.

## S12-G0 — Step 12 graph-engine foundation: gap audit + design (2026-10-12; read only + documentation)

Build Order Step 12 lists "Neo4j/AGE"; Step 13's dependency-graph bootstrapping (S13-G) depends on it. S12-G0 audited
the repository, the live development database and runtime, and the source documents, and freezes the design below.
**Nothing was installed, built, migrated, provisioned or started. No implementation slice is authorized by this record.**
Step 13's registry / alias / merge-proposal track stays LIVE (S13-9); S13-G stays BLOCKED; Step 14 is not started.

### Audited reality (HEAD `4cf73cde…`, live 2026-10-12)

| Area | Truth |
|---|---|
| `services/orqentra-graph`, `orqentra-correlate`, `orqentra-provision` | README only (no source, no manifest, no test) |
| `orqentra-anomaly`, `orqentra-vector` | README only — so `final_severity` is never set on live events (enrich writes `null`) |
| Enrich graph step | `GraphTraversalService.getDownstreamEntities()` is a **placeholder that returns `[]` as a normal result** for priority events (bulk events skip it); `checkGraphResult` validates shape only. The wire field `downstream_entities: string[]` cannot express "graph unavailable / not enabled" |
| Routing | `orqentra-resolve` `RoutingConfigService` returns the hardcoded default `{ graph_engine: 'age', kafka_topic_mode: 'bulk' }` for every org (Redis-cached 60 s); its comment names a table `organization_routing_config` that **does not exist**. The value travels resolve → classify → enrich in `routing_config` and is read by nobody |
| Plan authority | `tenant_plans.graph_engine` (V002, `CHECK IN ('age','neo4j')`), seeded by V015: starter → `age`, growth → `age`, enterprise → `neo4j`; `organizations.plan_id` → `tenant_plans`. There is no per-org engine, migration-state or Neo4j-endpoint field |
| Development orgs | **both** `org-integration-test-001` and `org-isolation-test-002` are on **`enterprise`** (V018 seed) → their authoritative engine is **`neo4j`**, contradicting the `'age'` the routing placeholder stamps |
| PostgreSQL | official `postgres:16-alpine` (16.14, musl; image `fff3594b…`, repo digest `postgres@sha256:16bc17c6…`); extensions citext, pg_trgm, pgcrypto, plpgsql, uuid-ossp; **no `age` control file or library** in the image (61 control files), `shared_preload_libraries` empty, no `ag_catalog`, no graph schema, no graph role |
| Neo4j | no container, process, image, compose service or code. `infra/docker/.env.example` carries `NEO4J_URI/USER/PASSWORD` AuraDB placeholders; the gitignored local `infra/docker/.env` has an unreplaced `NEO4J_URI` and a short `NEO4J_PASSWORD` value read by nothing — a plaintext graph-credential slot that conflicts with the Vault-reference rule and should be removed when Step 12 graph credentials are designed |
| Kafka | no graph topic and no entity-lifecycle topic. Canonical ids appear on `orqentra.pipeline.resolved` / `orqentra.normalized.events` (`entities[].canonical_id`); **merges publish nothing** (an API PostgreSQL transaction + audit row); `orqentra.enrich.backfill` exists (the correlate → enrich target) |
| ClickHouse | `orqentra.events` (`ReplacingMergeTree`, 365-day TTL) stores `entities` as a **JSON string**; only `severity_counts_mv` exists; no per-entity projection and no `event_with_context` view; metadata queries need credentials (not used) |
| Connectors | no connector declares entity dependencies — the "declarative seed" input has no contract |
| Live graph engine | **none** |

### Source-of-truth target (confirmed, with recorded conflicts)

Starter / Growth: PostgreSQL + Apache AGE; Enterprise: dedicated Neo4j (graph README: "Dedicated Neo4j AuraDB"; Master
§19: "dedicated Neo4j instance"); "AGE reuses existing PostgreSQL at zero extra cost" (Master data-platform table); "AGE
namespace per org" (08). Traversal up to **5 hops** (Master §5.4 and the enrich / correlate text). `DEPENDS_ON` edges
carry `confidence_score`, `evidence_count` and `avg_lag_sec`; the org-level `graph_maturity_score` (0.0–1.0) is read by
correlate (graph context downweighted below 0.5). **Conflicts recorded, not resolved silently:** (1) co-occurrence
cadence — Master §5.5 "nightly 90-day batch" vs the graph README / Master §19 "every 6 hours" (Master's Day 1–7 text
calls 6 h "accelerated"); (2) the upgrade flow updates a per-org "`graph_engine` column", but the only column is
plan-level on `tenant_plans`; (3) edge direction is never defined.

### Frozen design

- **Ownership.** `orqentra-graph` is the **sole graph writer** (nodes, edges, inference, retroactive updates, maturity).
  `orqentra-enrich` and `orqentra-correlate` are **read-only traversers** through a shared engine-agnostic read client
  with a read-only identity. `orqentra-provision` owns engine lifecycle (namespace creation at onboarding, AGE → Neo4j
  migration, GDPR deletion); until it exists, operator tooling performs the same steps.
- **Step 12 vs S13-G.** *Step 12 owns:* engine availability (an AGE-capable PostgreSQL image + extension; the Neo4j
  instance basis), the engine-agnostic graph client port with AGE and Neo4j adapters, per-org engine routing, per-org
  namespace primitives (create / verify / delete), least-privilege identities and credential tooling, health /
  readiness, query guards (bounds, timeouts), backup / restore. *S13-G owns:* entity nodes, `DEPENDS_ON` edges,
  declarative seed, co-occurrence inference, retroactive updates, evidence / maturity. *Later slices own:* the enrich
  traversal mount, the correlate RCA consumer, the provision upgrade saga, any graph UI.
- **Data model (minimum; PostgreSQL stays the entity authority).** Node `Entity` identity = (`organization_id`,
  `canonical_id`) — the registry's `ent_<uuid>`; properties limited to `organization_id`, `canonical_id`, entity `type`,
  `created_at`, `updated_at`. **No name, alias, source id, digest, fingerprint or payload** (names are PII-bearing and
  stay in PostgreSQL). Edge `DEPENDS_ON` identity = (`organization_id`, from `canonical_id`, to `canonical_id`);
  properties `organization_id`, `confidence_score`, `evidence_count`, `avg_lag_sec`, `origin` (`declared` and / or
  `inferred`), `first_seen_at`, `updated_at`, and the inference-window id that last set the evidence. Proposed direction
  (operator decision D-G5): **(dependent)-[:DEPENDS_ON]->(dependency)**, so `downstream(X)` = the nodes with a
  `DEPENDS_ON` path to X.
- **Merges.** No merge event exists on Kafka, so the graph never learns of a merge by event. Rule: **readers resolve
  every returned id through the PostgreSQL survivor mapping (one hop via `merged_into_id`), and `orqentra-graph` runs a
  reconciliation pass that rewires a retired canonical's edges to its survivor and removes the retired node.** A retired
  canonical never surfaces as an independent result; the graph never becomes an identity authority; stored events are
  never rewritten.
- **Idempotency (at-least-once, never exactly-once).** Node upsert = MERGE on (org, canonical_id). Edge upsert = MERGE on
  (org, from, to). Evidence is **set, never incremented**: each inference run computes absolute values for a
  deterministic window and writes them keyed by that window, so a replay writes the same values. A failed write is
  retried, and the source offset or batch is not acknowledged.
- **Query safety.** Every query is bound to one org namespace derived from the validated org id (never from input); at
  most `DEPENDS_ON*1..5` (5 hops); a result cap and a per-query timeout (values frozen in S12-G1 against the 5-second RCA
  SLA); parameters only (AGE `cypher()` parameter argument / Neo4j driver parameters); **no user-supplied Cypher, no
  graph name or label built from input, no unbounded scan, no cross-org traversal.**
- **AGE isolation.** Source truth is a graph **namespace per org** (an AGE graph is its own PostgreSQL schema, and an AGE
  edge joins vertices of one graph only, so cross-org edges are structurally impossible — to be confirmed in S12-G1).
  **PostgreSQL FORCE RLS does not by itself isolate AGE:** a runtime role that can use two org graphs can read both.
  Isolation therefore = per-org graph + service-derived graph name + `organization_id` on every element + tests;
  defense-in-depth RLS on AGE label tables is to be proven feasible in S12-G1 (operator decision D-G2).
- **Neo4j (Enterprise).** One dedicated instance per Enterprise tenant (AuraDB in production); the per-org endpoint and a
  Vault credential reference (never a plaintext environment variable) live in the per-org routing record; TLS
  (`neo4j+s`); the browser / admin endpoint is never exposed; provision owns creation, backup policy and upgrade.
- **Routing authority.** `tenant_plans.graph_engine` stays the *intended* engine per plan. A **per-org routing record**
  (effective engine, migration state, Neo4j endpoint + Vault credential ref) is needed for dual-write upgrades and
  per-tenant Neo4j. **D-G4 Option A APPROVED and implemented in source by S12-G3** (V045 `organization_graph_routing`,
  below): the resolver's hardcoded `'age'` is gone; the route is the only runtime authority and fails closed.
- **Extension / migration separation.** OS / package / image work (an AGE-capable server image) is infrastructure, never
  Flyway. `CREATE EXTENSION age` (superuser-only — to be confirmed in S12-G1) is a versioned Flyway migration run by the
  migration identity. Per-org graph and label creation are operator / provision tooling (they depend on org existence).
  Runtime roles and grants live in operator scripts (`infra/docker/postgres/operator/`), credentials in DPAPI tooling —
  never in a migration.
- **Identities (none created).** `orqentra_graph` (AGE writer): LOGIN, NOSUPERUSER, NOBYPASSRLS, NOINHERIT, no
  membership, owns nothing; DML on the pre-created per-org label tables plus `USAGE` on `ag_catalog` and the org graph
  schemas; labels pre-created by bootstrap authority so the runtime needs no DDL. A read-only traversal identity for
  enrich / correlate (SELECT only). **Open technical risk for S12-G1:** loading AGE as a non-superuser (`LOAD 'age'` is
  superuser-only unless the library is exposed under `$libdir/plugins` or preloaded) must be proven; if it cannot be done
  without privilege, that is a blocker to escalate — never solved with SUPERUSER.
- **Backup / upgrade.** AGE data lives inside PostgreSQL, so `pg_dump` covers it, but every restore proof then needs an
  AGE-capable image. Neo4j backups belong to the managed service (AuraDB) or `neo4j-admin` locally. The AGE → Neo4j
  dual-write migration, the `graph_engine` switch and the 30-day AGE retention are **aspirational** (no provision code).
- **Health / failure.** A graph-dependent processor (the graph writer; enrich once traversal is mounted for an org)
  **fails closed**: engine down, tenant graph absent, query timeout or write failure → retry without committing the
  source offset, then DLQ under the existing pipeline rules — **never an empty `downstream_entities` presented as
  success**. Until graph intelligence is enabled for an org, enrich's current `[]` remains the documented placeholder;
  mounting traversal needs a wire decision (a status field or retry-only semantics, D-G7). Validate, resolve, classify,
  store, ingest, API, IAM and the scheduler do not depend on the graph and keep running.

### Prerequisites S13-G will need beyond Step 12

A declarative-dependency contract in the connector framework (phase 1 input); a populated `final_severity`
(`orqentra-anomaly` is README-only) or an approved alternative severity input for co-occurrence (phase 2); a ClickHouse
per-entity projection (org / canonical id / event time / severity) instead of scanning the `entities` JSON string; a
merge-reconciliation read of PostgreSQL; the cadence and maturity-formula decisions (D-G6).

### Operator decisions

| id | decision | options | recommendation |
|---|---|---|---|
| D-G1 | where AGE runs | A: inside the existing primary PostgreSQL via a **derived image** built on the same pinned `postgres:16-alpine` digest + AGE compiled from a pinned release (same libc, same data volume, one backup); B: a separate PostgreSQL + AGE instance | **A** — source truth ("reuses existing PostgreSQL"), no extra RAM, one backup / RLS / role model; cost: the primary database image changes in a restore-proven live cutover. B adds a second database to operate and back up and splits tenant authority. Avoid switching the primary to a Debian-based image (a libc collation change forces a dump / restore cutover) |
| D-G2 | AGE tenant isolation | A: per-org graph namespace + service-derived graph name + `organization_id` on elements + tests (source truth); B: one shared graph + RLS on label tables | **A**, plus proving defense-in-depth RLS on label tables in S12-G1 |
| D-G3 | engine for local development, given both dev orgs are `enterprise` | A: retier the two dev orgs to `growth` (AGE) by an audited, operator-approved dev-data change; B: run local Neo4j (≈1–1.5 GB each; two dedicated tenants means two instances); C: AuraDB free tier (external vendor) | **A** for ordinary local development on 16 GB; prove the Neo4j adapter on demand in a disposable slice. Needs approval because it changes development data and which engine the live smoke exercises |
| D-G4 | per-org routing authority | A: a new per-org routing record (effective engine, migration state, Neo4j endpoint, Vault credential ref); B: plan-level `tenant_plans.graph_engine` only | **A** — B cannot represent a dual-write migration or a per-tenant Neo4j endpoint |
| D-G5 | `DEPENDS_ON` direction | A: (dependent)->(dependency); B: (cause)->(effect) | **A** (it matches the edge name); it defines what "downstream" means for enrich and RCA |
| D-G6 | co-occurrence cadence + maturity formula | the documented sources disagree | defer to S13-G design (6 h while immature, nightly 90-day steady state) — not needed for Step 12 |
| D-G7 | enrich wire contract once traversal is mounted | A: add a graph-status field (UES schema change); B: retry / DLQ only, no field | defer to the enrich-mount slice — not needed for Step 12 |

D-G1 and D-G2 must be decided before S12-G1; D-G3 and D-G4 before the live graph cutover; D-G5 before S13-G1.

### Proposed sequence (NOT authorized)

| slice | purpose | live mutation | depends on |
|---|---|---|---|
| S12-G1 | AGE-capable derived image source + engine-agnostic graph client port + AGE adapter + per-org namespace primitive; disposable proof (non-superuser load, isolation, bounds, backup / restore) | no | D-G1, D-G2 |
| S12-G2 | `orqentra_graph` writer + read identities, bootstrap / grant scripts, DPAPI credential tooling, health / readiness | no | S12-G1 |
| S12-G3 | per-org routing authority (migration + resolver routing wired to it) | no (source + disposable) | D-G4 |
| S12-G4 | Neo4j adapter + single-instance disposable proof (on demand, never beside the live stack) | no | S12-G1 |
| S12-G5 | real-development graph-engine cutover (derived image on the existing volume, `CREATE EXTENSION age`, per-org graphs, identities) | **yes** | S12-G1 … G3, D-G3 |
| S13-G1 … G3 | dependency-graph model + bootstrap core (unmounted) → mount + disposable E2E → live bootstrap | G3 yes | Step 12 + the S13-G prerequisites above |

## S12-G1 — AGE engine foundation: source + disposable proof (2026-10-12)

**Operator decisions recorded:** **D-G1 Option A — APPROVED for local development** (AGE inside the existing primary
PostgreSQL architecture via a pinned AGE-capable derivative of the same `postgres:16-alpine` image; this authorized source
+ disposable proof only — the live PostgreSQL image is NOT replaced). **D-G2 Option A — APPROVED** (one graph namespace
per organization, derived only from trusted organization identity, all access through trusted Orqentra code, plus a direct
defense-in-depth proof; FORCE RLS is not assumed to protect AGE internals). **AWS production topology: DEFERRED** until
the full project is implemented. D-G3 … D-G7 stay open. **Live graph engine: NOT CUT OVER. S13-G: still BLOCKED. Step 14:
not started.** `docs/02_BUILD_ORDER.md` is unchanged.

### What exists now (source)

| path | content |
|---|---|
| `infra/docker/postgres/age/Dockerfile` | two-stage build; **both stages** `FROM postgres:16-alpine@sha256:16bc17c64a573ef34162af9298258d1aec548232985b33ed7b1eac33ba35c229` (the live image `fff3594b…`, PostgreSQL 16.14, Alpine 3.23.4, musl); AGE 1.6.0 from `https://archive.apache.org/dist/age/PG16/1.6.0/apache-age-1.6.0-src.tar.gz`, **SHA-512 re-verified on every build** (`1e0a434d…bd795c8`); `make USE_PGXS=1 with_llvm=no`; the final stage receives only `age.so`, `age.control`, `age--1.6.0.sql` and the symlink `$libdir/plugins/age.so -> ../age.so`. No toolchain, source, secret or credential in the final image; nothing in `shared_preload_libraries`. **The compose `postgres` service is unchanged.** |
| `packages/shared-graph` (`@orqentra/shared-graph`) | the engine-agnostic port, the AGE adapter, the AGE namespace provisioner, bounds, closed vocabulary, typed failures; unit / static / integration tests. **Not mounted:** no service, app or connector depends on or imports it (a static test enforces this). |
| `scripts/test-graph-age-harness.ps1` | the disposable proof (below); `-MutationMatrix` for non-vacuity |

Pins and integrity: AGE release **1.6.0 for PostgreSQL 16** (tag `PG16/v1.6.0-rc0`, commit
`2db2f060c4c9265a14d40f007eb8c56febf31e4c`; sampled files of the tarball are byte-identical to that commit); SHA-512 equal
to the value Apache publishes; the detached `.asc` signature verifies against the Apache AGE `KEYS` file (release key
`4293 0603 8E35 AC05 4DBB 4B58 26B6 CD9D CD5B 0045`; not web-of-trust certified on this host). Build:
`docker build -t orqentra-postgres-age:16.14-age1.6.0 infra/docker/postgres/age` (67 s, unpatched, no compiler error).
Final image id `sha256:0e6d01d3450e1bb7bb87f7f4eea21ab3211660bc90149e34520f881a9b0d3490` (local only, never pushed, so
it has no registry digest); `age.so` links only musl libc. Build-stage Alpine packages come from the base image's own
Alpine 3.23 repositories and are not version-pinned (build stage only). No vulnerability scanner was run (the resource
boundary forbids docker-scout on this host) — deferred.

### The port (engine-agnostic)

`GraphReader { namespaceStatus(org), traverse(org, query) }`, `GraphWriter extends GraphReader { upsertVertex(org, cmd),
upsertEdge(org, cmd) }`, `GraphNamespaceProvisioner { ensureNamespace(org), inspectNamespace(org) }`. Inputs are a
`TrustedOrganizationId` (canonical, lower-case, non-nil UUID — re-validated at every entry, so a cast string fails), label
**objects** from a closed code-defined vocabulary (`defineGraphVocabulary`, frozen, identity-checked — a forged or
foreign label object is refused), element keys (`^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$`), declared scalar properties and
bounded integers. **No raw Cypher, raw SQL, graph name, schema, label string or endpoint** is accepted; nothing names AGE
or SQL, so a Neo4j adapter (S12-G4) can implement the same contract. S12-G1 defines **no production vocabulary**: entity
nodes and `DEPENDS_ON` belong to S13-G; tests use the test-only `S12g1ProofNode` / `S12G1_PROOF_LINK`.

### Frozen namespace contract

`orq_g_<the organization UUID's 32 lower-case hex digits, hyphens removed>` — e.g.
`00000000-0000-0000-0000-000000000001` → `orq_g_00000000000000000000000000000001`. 38 characters (limit 63), alphabet
`[a-z0-9_]`, starts with a letter, injective (one UUID ↔ one namespace), derived only from `TrustedOrganizationId`; no
display name, slug, connector name or caller text. An AGE graph is a PostgreSQL schema of the same name.

### Namespace primitive (bootstrap authority; grants nothing)

`ensureNamespace` — one transaction, serialized per namespace by `pg_advisory_xact_lock`, idempotent (a replay issues no
DDL; two concurrent first calls create exactly one graph): create the graph and the vocabulary labels if absent
(`create_graph($1::name)`, `create_vlabel / create_elabel($1::text::cstring, …)`), then on **every** label table
(`_ag_label_vertex`, `_ag_label_edge`, each label): **ENABLE + FORCE ROW LEVEL SECURITY** and policy `orq_graph_tenant`
`USING / WITH CHECK (current_setting('app.current_organization_id', true) = '<org>')`; and CHECK constraint
`orq_graph_org_stamp` on both AGE parents (inherited by every current and future label table): the element's
`organization_id` property equals the org **and** the transaction's tenant context is unset or the org (unset is admitted
so `pg_dump` / restore keeps working). `inspectNamespace` reports present / labels complete / isolation complete.

### Adapter protocol

One transaction per operation on one pooled connection: `BEGIN [READ ONLY]` → transaction-local `statement_timeout` →
transaction-local `app.current_organization_id` (echo compared) → `LOAD '$libdir/plugins/age'` → transaction-local
`search_path` → namespace lookup (`ag_catalog.ag_graph`) → the parameterized `cypher()` → `COMMIT`. Every value (org stamp,
keys, properties) travels in the single agtype parameter `$1`; the only non-parameterizable tokens (graph name, labels,
property names, the `*1..N` hop bound, `LIMIT`) are produced from validated sources and re-checked in
`age-statements.ts`, the single assembly site. Vertex upsert = `MERGE` on (org, key); edge upsert = endpoints matched by
(org, key) then `MERGE` on (org, from, to); traversal = start-existence check, then
`MATCH (s {org, key})-[:E*1..N {organization_id: $org}]->(m) WHERE m.organization_id = $org AND id(m) <> id(s) WITH
DISTINCT m RETURN label(m), m.key ORDER BY m.key, label(m) LIMIT n+1` (AGE 1.6.0 rejects ORDER BY on a `RETURN DISTINCT`
alias). The adapter reads no environment, holds no secret and logs nothing; `GraphClientError` carries only the failure
code and SQLSTATE (no driver text, no cause chain).

**Frozen bounds:** hops 1 … **5** (source truth; not configurable); result cap default **100**, max **500**; timeout
default **2000 ms**, range **50 … 4000 ms** (under the 5-second RCA SLA). Invalid / negative / fractional / oversized →
`invalid_request` before any engine contact. The product values are owned by the enrich-mount / correlate slices (which
may only lower them without a new decision).

**Failure codes:** `invalid_organization`, `invalid_request`, `graph_unavailable` (connect refused / lost, 08xxx,
57P0x), `graph_misconfigured` (plugin / catalog absent, privilege denied), `namespace_absent` (lookup empty or AGE
3F000 inside execution), `query_timeout` (57014 or the client deadline), `endpoint_absent`, `query_failed`. A legitimate
empty answer is `{ startFound, vertices: [], truncated: false }`; no failure is ever mapped to `[]`. **Any failure
destroys the pooled connection**; on the client deadline (timeout + 1 s) the socket is closed immediately.

### Disposable proof (scripts/test-graph-age-harness.ps1)

One cluster from the S12-G1 image (`orqentra-graph-age-disposable`, own network, `127.0.0.1:55446`, per-run passwords on
STDIN, labelled; container, network **and data volume** removed afterwards). Image hygiene (16.14, Alpine 3.23.4 / musl,
`age.so` + plugins symlink, no toolchain / source / secret-bearing history, probe-completion sentinel); the compose init
mount + the committed fence and scheduler bootstraps + **Flyway V001 → V044** (exit 0, head 044, 0 failed rows, 44
versions); locale / collation **identical to real development** (`en_US.utf8|en_US.utf8|UTF8|c|-`, read-only comparison);
extensions identical (`citext,pg_trgm,pgcrypto,plpgsql,uuid-ossp`) and exercised before and after AGE; **`CREATE EXTENSION
age`** (disposable bootstrap authority — test setup, not a migration) → AGE **1.6.0**; `flyway validate` still exit 0;
two proof-only roles `s12g1_graph_writer_proof` / `s12g1_graph_reader_proof` (LOGIN NOSUPERUSER NOBYPASSRLS NOINHERIT,
own nothing). Exact AGE setup statements: bootstrap `CREATE EXTENSION age;` once per database; per runtime transaction
`LOAD '$libdir/plugins/age'` and `search_path = ag_catalog, pg_catalog`. Proof-only grants (S12-G2 owns the real ones):
`USAGE ON SCHEMA ag_catalog`, `SELECT ON ag_catalog.ag_graph`, `USAGE ON SCHEMA <ns>`, writer DML on all tables +
`USAGE` on all sequences of `<ns>`, reader `SELECT` on all tables of `<ns>`.

Integration spec (`test/age.integration.spec.ts`, fresh random synthetic org UUIDs each run): AGE loaded, nothing
preloaded; the proof roles cannot `LOAD 'age'` (42501) but can `LOAD '$libdir/plugins/age'`; provisioning replay creates
nothing (1 graph / 4 labels / 4 policies / 4 stamps unchanged) and concurrent first provisioning creates exactly one
graph; inspection complete; vertex / edge upserts replayed 3× leave exactly 4 vertices / 3 edges (no duplicate physical
element); identical keys in A and B never mix, neither traverses into the other, a smuggled `graph` field is ignored;
display names, slugs, a namespace string and injection text are refused and create no graph; hostile property text is
stored verbatim; hops 5 / 2 / inbound exact and 6 refused; result cap 5 → truncated; a dense 12-vertex complete graph at
`timeoutMs: 50` → `query_timeout` (57014) and the pool stays healthy; absent namespace / dead port / reader write →
`namespace_absent` / `graph_unavailable` / `graph_misconfigured`; an isolated vertex → empty success.

### D-G2 defense in depth — AGE physical storage and RLS (proven, with two AGE caveats)

Each org graph is its own schema: `_ag_label_vertex` / `_ag_label_edge` parents, one table per label inheriting from them,
an `id` graphid and an agtype `properties`; edges also `start_id` / `end_id`. Proven as the NON-superuser writer role:

- **RLS + FORCE RLS apply** to every AGE label table and AGE keeps working (all integration tests run under it).
- **Direct SQL across orgs is denied:** under A's context every B table reads 0 rows; `INSERT` → 42501 (RLS WITH CHECK);
  `UPDATE` / `DELETE` affect 0 rows; with no context nothing is visible.
- **Cypher reads honour RLS:** under A's context `MATCH` and variable-length `MATCH` in B's graph return 0; `SET` /
  `DETACH DELETE` there affect 0 rows.
- **Caveat 1 — AGE writes bypass RLS WITH CHECK.** AGE's CREATE / MERGE / SET executors write tuples directly
  (`table_tuple_insert` / `table_tuple_update`), so a WITH CHECK clause never runs; proven by the characterization test
  that drops the stamp CHECK on a test namespace and watches a Cypher CREATE under A's context land in it. They **do**
  evaluate CHECK constraints, so `orq_graph_org_stamp` is the layer that refuses every cross-org Cypher write (foreign
  stamp, missing stamp, right stamp under the wrong context, MERGE, path CREATE) — B unchanged, and the same statements
  with the right context and stamp succeed. AGE 1.6.0 sometimes reports these violations as XX000 "invalid perminfoindex"
  while formatting the message; the write is refused either way.
- **Caveat 2 — AGE checks INSERT privilege only.** A SELECT-only role can run Cypher `SET` and `DETACH DELETE` on rows it
  can see, even inside `BEGIN READ ONLY`; CREATE is refused (42501). RLS still confines it to its own tenant context
  (cross-org `SET` / `DELETE` affect 0 rows). **A read-only graph identity therefore cannot be enforced by grants or READ
  ONLY transactions alone** — S12-G2 must decide how (e.g. a reader that only ever runs the adapter's fixed read
  statements, a standby / replica, or an AGE-level fix) before enrich / correlate rely on "read-only".
- Variable-length expansion (AGE's global graph context) scans the graph's label tables directly, without RLS; within a
  per-org namespace every row carries that org's stamp (enforced by the CHECK), so it cannot reach foreign data. Graph
  names are visible cluster-wide in `pg_namespace` (as for any schema); they reveal organization UUIDs, not data.
- **Runtime privilege:** AGE runs for a role that is NOSUPERUSER, NOBYPASSRLS and owns nothing, with FORCE RLS on;
  only `CREATE EXTENSION age` (bootstrap) and namespace provisioning (schema owner) need elevated authority. Tenant context
  a future policy needs: `app.current_organization_id`, transaction-local, the same GUC as the relational RLS.

### AGE timeout caveat (observed once; mitigated, residual risk recorded)

AGE 1.6.0's `age_vle.c` / `age_global_graph.c` contain no `CHECK_FOR_INTERRUPTS`: `statement_timeout` (and cancel /
terminate) take effect only between result rows. During the first full integration run a 5-hop traversal of a tiny
graph — on a pooled connection that had just served a cancelled traversal — ran for over nine minutes despite its 2 s
`statement_timeout`, until the disposable container was removed. It could not be reproduced afterwards (four
cancel-timing variants in psql and eight adapter rounds, all clean), so no root cause is claimed. Mitigations in the
adapter: the client deadline returns `query_timeout` and closes the socket at once; every failure destroys the
connection, so AGE session state is never reused after an error or cancellation. **Residual risk:** an uninterruptible
backend can keep running server-side after the client gives up; S12-G2's health / readiness must watch long-running
graph backends, and the live cutover decision (S12-G5) must weigh it.

### Tests

Unit + static (`packages/shared-graph`, 43): namespace format / identity / invalid org / cast bypass; bounds; closed
vocabulary; protocol order; tenant-context echo; parameterization; org stamp; hop literal; bounds before execution;
forged labels; caller graph ignored; typed failures incl. client deadline and destroy-on-failure; truncation; provisioner
DDL / replay / inspection / catalog-name guard; port surface; single assembly site; no logging / env / Neo4j; not
mounted; Dockerfile pins and hygiene; compose not cut over; no V045 / no AGE migration. Integration (16) as above.
**Harness: ALL 112 CHECKS PASSED**, including the mutation matrix: **23 mutants, each caught DIRECTLY by its
named assertion** (read from Jest's JSON report; a suite that fails to compile counts as a false catch — 0 false
catches); exit codes taken from the process handle (never `$null`); every file restored byte-identically; unmutated
control green.

### Not done (by design)

No V045, no live `CREATE EXTENSION`, no live graph / role / grant, no image cutover, no routing migration, no
`tenant_plans` / organization change, no Neo4j, no domain vocabulary, no enrich / correlate mount, no credential (DPAPI /
Vault / `.env`), no Kafka publication, no vendor contact.

### Proposed next slice (NOT authorized)

**S12-G2 — runtime graph identities + grants + credential tooling + health / readiness:** `orqentra_graph` writer and a
traversal identity (LOGIN, NOSUPERUSER, NOBYPASSRLS, NOINHERIT, own nothing) with the exact grant set proven here;
bootstrap / grant operator scripts (`infra/docker/postgres/operator/`); DPAPI credential tooling; graph health /
readiness (extension present, plugin loadable, namespace inspection, long-running-backend watch); **resolution of AGE
caveat 2** (read-only enforcement) and the reader posture; disposable proof only.

## S12-G2 — AGE runtime identities, grants, credential tooling, read-only / query hardening + health / readiness (2026-10-12; source + disposable proof)

**State:** S12-G1 DONE + ACCEPTED. D-G1 Option A (local development) and D-G2 Option A remain approved. **Live AGE: NOT CUT
OVER. S13-G: BLOCKED. Neo4j: NOT STARTED. AWS: DEFERRED. Step 14: not started.** `docs/02_BUILD_ORDER.md` unchanged.

S12-G2 closes the two release gates S12-G1 found:

- **Finding A (read-only privilege failure):** AGE checks only INSERT privilege, so SELECT-only grants and READ ONLY
  transactions do not stop Cypher SET / DELETE. **Closed by removing direct AGE access from every runtime identity.**
- **Finding B (uninterruptible variable-length traversal):** AGE's VLE code has no interrupt checks. **Closed by never
  using variable-length syntax**: traversal is a bounded breadth-first search of single hops, each an ordinary
  (interruptible) executor plan under its own server `statement_timeout`.

### Frozen runtime authority split

| authority | identity | may | may not |
|---|---|---|---|
| provisioning / bootstrap | the migration / bootstrap superuser (operator path) | `CREATE EXTENSION age`; the roles; the `orq_graph` schema; grants; per-org graph, labels, label registry, RLS + FORCE RLS, org-stamp CHECK, executor table grants | — (never a runtime credential) |
| graph writer runtime | `orqentra_graph_writer` — LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT, no membership, owns nothing | EXECUTE the reader wrappers + `upsert_vertex`, `upsert_edge` | ag_catalog, any AGE entry point, any graph schema / table, DDL, policy, grant, role, delete |
| graph reader runtime | `orqentra_graph_reader` — same posture | EXECUTE `namespace_present`, `namespace_posture`, `vertex_id`, `neighbors`, `runtime_version`, `runtime_posture` | everything else, including every writer wrapper |
| wrapper executors | `orqentra_graph_read_exec`, `orqentra_graph_write_exec` — **NOLOGIN** NOSUPERUSER NOBYPASSRLS NOINHERIT, no membership, own only their wrapper functions (no table, no schema) | read_exec: USAGE ag_catalog, EXECUTE `cypher`, SELECT `ag_graph` / `ag_label`, SELECT on namespace tables; write_exec: same + SELECT / INSERT / UPDATE on namespace tables + sequence USAGE | DELETE / TRUNCATE anywhere, any other AGE entry point, login |

### Source

| path | content |
|---|---|
| `infra/docker/postgres/operator/orqentra_graph_bootstrap.sql` | creates / asserts the four roles; refuses every privilege-adding drift (only INHERIT → NOINHERIT is normalized) |
| `infra/docker/postgres/graph/orqentra_graph_runtime.sql` | schema `orq_graph`: `label_registry` (pattern CHECKs), internal helpers (SECURITY INVOKER), six SECURITY DEFINER wrappers, `runtime_posture`, `runtime_version` (`orq_graph/s12g2.1`); every function `SET search_path = ag_catalog, pg_catalog, pg_temp`; PUBLIC EXECUTE revoked. Custom SQLSTATEs OG001 namespace absent / OG002 label not registered / OG003 invalid context, key, property or bound. **Future home: a versioned Flyway migration after the `CREATE EXTENSION age` migration, in the authorized live-cutover slice — not V045 now** |
| `infra/docker/postgres/operator/orqentra_graph_grants.sql` | revokes PUBLIC EXECUTE on every AGE entry point (cypher, create / drop / alter graph, labels, loaders, generators, prepare); normalizes then grants the exact surface; aborts unless `orq_graph.runtime_posture()` is all-true for both runtime roles |
| `scripts/graph-db-credential.ps1` | `-Identity writer|reader`, separate CurrentUser-DPAPI stores `$HOME\.orqentra-pg-graph-writer.xml` / `-reader.xml` (operator-only ACL), status / load / provision-password / rotate-password / verify-role (resolver-tool pattern) |
| `packages/shared-graph` | port split into `GraphTraversalClient` / `GraphMutationClient` / `GraphProvisioningClient`; `AgeTraversalClient`, `AgeMutationClient`, `AgeNamespaceProvisioner`, `AgeGraphHealth`; **no Cypher text anywhere in TypeScript** |
| `scripts/test-graph-age-harness.ps1`, `scripts/test-graph-db-credential.ps1` | the disposable proof |

Separation: server image (AGE capability, S12-G1) · extension (`CREATE EXTENSION age`, migration identity) · wrapper
schema (`orqentra_graph_runtime.sql`, future migration) · roles / grants (operator scripts) · credentials (DPAPI tool) ·
per-org namespaces (provisioner). No OS package in Flyway; no credential in any SQL file.

### Wrapper boundary

No wrapper takes an organization, graph name, schema, Cypher or identifier. The namespace is
`'orq_g_' || replace(current_setting('app.current_organization_id'), '-', '')` after a canonical-UUID check — the same
GUC the RLS policies compare, so namespace and policy cannot disagree; caller-settable state (other GUCs, `search_path`)
does not move it (tested). Labels must be registered by bootstrap authority (`label_registry`), are re-checked by CHECK
constraints and embedded in back-quotes; properties must be declared for the label and scalar; every value is the single
agtype parameter. The executors are not table owners, so RLS applies inside every wrapper (FORCE is retained for the
bootstrap owner) and the org-stamp CHECK applies to every write. Reader wrappers contain no mutation template (static
guard + fingerprint proof).

**Trust model (unchanged from the relational RLS):** the runtime role serves all tenants; it chooses the tenant by setting
`app.current_organization_id` from the trusted organization identity (Kafka header / authenticated session). Within one
call nothing can make a wrapper operate on any namespace other than that context's.

### Traversal and the server-side bound

`AgeTraversalClient.traverse`: one `REPEATABLE READ, READ ONLY` transaction; `vertex_id` (start) then at most `maxHops`
(≤ 5) calls of `orq_graph.neighbors(frontier, visited, edge, direction, needed)`; each call excludes every visited vertex
(cycles never re-expand), asks only for the rows still needed (`limit + 1` overall → truncation detectable), and is
preceded by `statement_timeout` = the remaining budget; visited / frontier sets ≤ 502 ids. Bounds unchanged: hops 5,
cap 100 (max 500), timeout 2000 ms (50–4000 ms) for the whole traversal; invalid values fail before execution. The client
deadline (budget + 1 s) closes the socket; every failure destroys the connection.

**Proof (dense disposable graph: one hub with 20,000 neighbours):** the same one-hop traversal with a 4000 ms budget
succeeds and takes ~760–820 ms; with a 150 ms budget, five consecutive rounds each return `query_timeout` with SQLSTATE
**57014** (cancelled by the server) within budget + 1 s; one second later `pg_stat_activity` shows **0 active** reader
backends and no accumulation (≤ the pool size). No runtime role holds `pg_signal_backend` / `pg_terminate_backend` or
SUPERUSER; an operator-only emergency termination remains outside the runtime. (The budget covers connection acquisition,
which is re-done every round because failed connections are destroyed; at 50 ms a round could end on the client
deadline instead — the reason the proof uses 150 ms.)

### Proven (disposable)

Reader: traverses; cannot CREATE / DROP graph, create a label, CREATE / MERGE / SET / DELETE through any path (writer
wrappers, direct `ag_catalog.cypher`, direct table DML), read backing tables, write the label registry, `SET ROLE` to an
executor, define or alter a function, `LOAD 'age'` — all **42501**; hostile values through its wrappers are refused as
data errors (OG002 / OG003); graph fingerprints of both orgs unchanged. Writer: typed upserts only; direct Cypher, DDL,
`DISABLE ROW LEVEL SECURITY`, `DROP POLICY`, dropping the CHECK, `CREATE ROLE`, `ALTER ROLE … SUPERUSER / BYPASSRLS`,
`SET ROLE`, registry write, function definition — 42501; a non-owner GRANT changes nothing; unregistered label OG002;
reserved / undeclared / hostile property OG003; writes never reach another org. Executors under A's context read 0 rows
of B and cannot insert into B (direct SQL 42501; Cypher refused by the stamp CHECK). Bootstrap and grants scripts are
idempotent and refuse drift (CREATEDB, membership); grants normalize excess grants; `runtime_posture` reports each drift
by name. Two-org isolation, idempotent replay (no duplicate elements), concurrent first provisioning (one graph),
cycles, cap, hop bounds, typed failures (`namespace_absent`, `graph_unavailable`, `graph_unauthorized`,
`graph_misconfigured`, `query_timeout`, `invalid_request`, `endpoint_absent`) — never `[]`.

**Health / readiness** (`AgeGraphHealth`): health = `SELECT 1`; readiness = AGE 1.6.0 present, plugin loadable, wrapper
version, session = expected role, `runtime_posture` all-true AND exactly the expected 20 checks, each requested namespace
present / labelled / isolated / granted, frozen bounds intact, no backend of the role active beyond the threshold
(default 10 s). One READ ONLY transaction, rolled back; reads only counts from `pg_stat_activity` (never query text);
never terminates; fail-closed per check. Proven ready on an exact engine and not ready on grant drift, wrong identity,
absent namespace and a deliberately long-running backend.

**Credential tooling** (temporary stores only): both identities provisioned (48-char CSPRNG, DPAPI, store-first, quiet
ALTER over STDIN), scram network-login proof with denials, wrong and cross-role passwords refused, separate passwords,
no plaintext in the store, operator-only ACL, verify, rotate (old refused), load sets Process scope only (no User /
Machine variable), wrong-role and corrupt stores refused, GRANT_DRIFT / ROLE_DRIFT refusals, no default target, never
overwrites, no secret in output, temporary stores removed. **No real-development graph credential exists.**

### Tests

Unit + static 55 · integration 24 · credential 19 · harness **ALL 124 CHECKS PASSED** with the mutation matrix:
**26 mutants, each caught directly by its named assertion** (Jest JSON report, CREDCHECK id or LINGER-EVIDENCE),
0 false catches, strict exit codes, files restored byte-identically, unmutated controls green.

### Recorded limits

- Within its own tenant context a writer can upsert into any registered label of that tenant (by design: generic Step 12
  primitive). The S13-G domain vocabulary and domain-specific wrappers are S13-G's.
- Graph names (derived from organization UUIDs) are visible in the catalogs to any role, as every schema name is.
- The resource floor for this proof was operator-approved at 4.5 GB free (target 5 GB) on this 16 GB host.

### Next (proposed, NOT authorized): S12-G3 *(superseded: authorized and DONE — see "S12-G3" below)*

Per-organization graph routing authority (D-G4 must be decided first): a routing record (effective engine, migration
state, future Neo4j endpoint + Vault credential reference) as a separately authorized migration, the resolver's routing
placeholder wired to it, and the graph clients' engine selection through it — source + disposable proof only. No
retiering, no Neo4j, no live cutover.

## S12-G3 — per-organization graph routing authority (2026-10-13; source + disposable proof)

**State:** S12-G1 and S12-G2 DONE + ACCEPTED. **D-G4 Option A APPROVED and implemented in source.** D-G1 Option A (local
development) and D-G2 Option A remain approved. **V045 is SOURCE-ONLY: real development stays at V044. Live graph routing:
NOT CUT OVER. Live AGE: ABSENT. D-G3: UNRESOLVED (deferred to live cutover planning). Neo4j: NOT STARTED. S13-G: BLOCKED.
Step 14: NOT STARTED.** `docs/02_BUILD_ORDER.md` unchanged.

### Frozen authority (D-G4 Option A)

| | authority | runtime use |
|---|---|---|
| `tenant_plans.graph_engine` | plan default / product-tier policy (starter → age, growth → age, enterprise → neo4j) | seeds an organization's INITIAL route only; never a runtime fallback |
| `organization_graph_routing` (V045) | OPERATIONAL authority, one row per organization | the only source of `routing_config.graph_engine` and of graph-client engine selection |

Missing / invalid / unsupported / unprovisioned route, or no adapter for the route's engine → **fail closed**. Never
`'age'`, never the plan, never neo4j → AGE. A plan change never changes the route.

### V045 `organization_graph_routing`

`organization_id` UUID PK + FK → `organizations(id)` ON DELETE CASCADE (production soft-deletes only) · `effective_engine`
`age|neo4j` · `routing_state` · `target_engine` · `previous_engine` + `previous_retained_until` · `neo4j_uri` +
`neo4j_credential_ref` · `revision` (database-maintained: 1 at birth, +1 per update — the compare-and-set token for the
future provisioner; no cache exists to invalidate) · `created_at` / `updated_at`. ENABLE + FORCE RLS, canonical
`tenant_isolation` policy (V016 form). No graph-name column: the AGE namespace stays derived from the organization UUID
(D-G2).

| state | meaning | effective engine serves? | target | required metadata |
|---|---|---|---|---|
| `unprovisioned` | route born from the plan; engine not provisioned | **no** | none | no Neo4j binding |
| `ready` | effective engine provisioned and serving | yes | none | Neo4j binding iff effective = neo4j |
| `target_provisioning` | serving on effective; target being provisioned / backfilled | yes | ≠ effective | binding iff neo4j involved |
| `dual_write` | reads on effective; writes to effective + target | yes | ≠ effective | binding iff neo4j involved |
| `rollback_window` | after cutover: serving on the new engine; previous retained until `previous_retained_until` | yes | none | previous ≠ effective, deadline set; binding iff neo4j involved |

**Cutover** is the single atomic transition `dual_write → rollback_window` (effective := old target, previous := old
effective). Legal transitions (route guard, SECURITY INVOKER): unprovisioned → ready; unprovisioned → unprovisioned only
re-derived to the CURRENT plan default; ready → target_provisioning; target_provisioning → dual_write;
target_provisioning | dual_write → ready (abort); dual_write → rollback_window; rollback_window → ready (finalize, or roll
back to previous); same state with engines unchanged (binding rotation). Everything else, an organization / creation-time
change and any revision write are refused. DB CHECKs reject: unknown engines / states; a target outside a migration or
equal to the effective engine; a previous engine outside the rollback window; half a binding; a binding on an AGE-only or
unprovisioned route; a serving Neo4j route without one; any endpoint that is not `neo4j+s://<dns name>[:port]` (user
info, password, path, query, fragment, non-TLS and `file:` all refused); any credential reference other than exactly
`vault:secret/orqentra/<env>/organizations/<this organization>/graph/neo4j`. **No plaintext credential can be stored.**

**Backfill + creation invariant.** V045 locks `organizations` (SHARE ROW EXCLUSIVE), refuses an organization without a plan
or a plan with an unsupported `graph_engine` (no guessed route), backfills one `unprovisioned` route per organization
(soft-deleted included) at its plan default, verifies 1:1 coverage, then enables RLS and creates
`organization_graph_routing_establish` (AFTER INSERT ON organizations, SECURITY INVOKER): the route is inserted by the
same statement as the organization, under the new organization's transaction-local tenant context (restored afterwards; a
session scoped to a different organization is refused). An identity without route-insert authority cannot create an
organization at all. Routes are deleted only by the cascade from their organization; TRUNCATE is refused. Bypass: only a
superuser's `session_replication_role = replica` (pg_dump / restore). No production code creates organizations today
(only V018 and test fixtures); the future `orqentra-provision` identity will need INSERT on organizations and the route,
SELECT on organizations and tenant_plans.

**Route write authority.** No runtime role can write a route: the resolver, graph reader / writer, API and frontend have
no INSERT / UPDATE / DELETE; there is no API or UI surface for graph routing. Future transitions belong to
`orqentra-provision` / the operator provisioning path (not implemented; the migration saga is not built).

### Resolver

`RoutingConfigService.lookup` → `PgGraphRouteReader`: one `BEGIN READ ONLY` transaction on the posture-checked
`orqentra_resolve` pool, transaction-local `app.current_organization_id` (echo-checked), `SELECT organization_id,
effective_engine, routing_state FROM public.organization_graph_routing WHERE organization_id = $1`, COMMIT; the client is
destroyed unless COMMIT / ROLLBACK is observed. `servingRouteFromRows` decides: no row → `route_missing`; >1 →
`route_invalid`; another organization's row → `route_unauthorized`; unknown state → `route_invalid`; unknown engine →
`engine_unsupported`; `unprovisioned` → `route_not_ready`; 42501 → `route_unauthorized`; anything else →
`route_store_unavailable`. `GraphRoutingError` carries only the code + SQLSTATE. The route is read **before** any
entity-registry write; a routing failure throws (TRANSIENT, never DLQ'd), nothing is published, Kafka redelivers. The
Redis routing cache (`routing:{org}`, 60 s) is **removed** — PostgreSQL is read on every event, so no stale engine choice
can survive a cutover. The wire is unchanged: `routing_config = { graph_engine, kafka_topic_mode: 'bulk' }`
(`kafka_topic_mode` keeps its placeholder; it is not graph routing). No endpoint, reference, target or revision leaves the
reader; nothing about the route is logged.

**Startup.** The resolver database (`POSTGRES_*` as `orqentra_resolve`) is now required in BOTH entity-registry modes
(routing has no default engine); `ENTITY_REGISTRY_PERSISTENT_ENABLED` still gates only the persistent entity registry. The
startup posture check additionally requires the route column grant, FORCE RLS on the route table (4 tables) and both V045
triggers (SECURITY INVOKER).

**Grants (source only, NOT applied live).** `orqentra_resolve_grants.sql` / `_bootstrap.sql` (byte-identical matrix) add
`organization_graph_routing.SELECT:effective_engine,organization_id,routing_state` — column SELECT only; no target /
previous / revision / endpoint / Vault reference; no INSERT / UPDATE / DELETE / TRUNCATE; no `tenant_plans` or
`organizations` grant. The grants refuse a database without V045. `scripts/resolve-db-credential.ps1` verifies the same
surface (4 RLS-forced tables).

### Graph-client engine selection (`packages/shared-graph`, still NOT mounted)

`graphRouteFromRecord(org, record)` validates a route record against the V045 constraints (engine, state, target /
previous combinations, binding presence, endpoint and reference patterns, organization binding) and mints a frozen
`GraphRoute`. `GraphEngineSelector({ age })` selects only minted routes for the caller's own organization: missing →
`route_missing`, forged / mutated → `route_invalid`, other organization → `route_unauthorized`, unprovisioned →
`route_not_ready`, no adapter for the engine → `engine_unavailable` (a Neo4j route with no Neo4j adapter never gets
AGE). `RoutedGraphClientProvider` reads the route from a `GraphRouteSource` on every call. Callers cannot name an engine,
endpoint or graph. No production Neo4j adapter exists (tests use a fake client); no graph runtime reads the route yet (how
a graph identity reads it is decided with the live cutover).

### Deployment gates created by S12-G3 (for the live cutover slice)

1. **A resolver built from this source must not be deployed** until real development has V045, the updated
   `orqentra_resolve` grants and **serve-ready** routes: every backfilled route is `unprovisioned`, and an unprovisioned
   route fails closed — the resolver would publish nothing. (Both dev organizations are `enterprise` → `neo4j`
   unprovisioned; D-G3 decides what they become.)
2. `scripts/resolve-runtime.ps1 preflight / activate` against live V044 now refuses (the committed matrix names the route
   columns). The running resolver container is unaffected.
3. V044-era disposable harnesses (`test-resolve-mount`, `test-resolve-credential-runtime`, `test-resolve-registry-core`,
   `test-entity-registry-authority`, `test-entity-registry-e2e`, `test-entity-api`, `test-entity-registry-e2e-guard`,
   `test-graph-age`, `test-resolve-tooling-guard`, `test-entity-ui-mutation`) pin "no V045" / head 044 and refuse at
   pre-flight (fail closed); reconciling them is carried debt. Their permanent Jest / xUnit / Vitest guards were updated
   and pass. The two harness-only resolver specs they drive (`mounted-resolver.e2e.spec.ts`,
   `structural-verification.integration.spec.ts`) were updated for the new routing contract but not executed here.

### Proof

`scripts/test-graph-routing-harness.ps1 -MutationMatrix` — **ALL 208 CHECKS PASSED** (one disposable plain
`postgres:16-alpine`, 127.0.0.1 only, resource gate 5821 MB free ≥ 5000 MB). Fresh V001 → V045: exit 0, head 045, 45
versions, 0 failed, validate clean, rerun a no-op, the V018 seed organization gets one `neo4j` `unprovisioned` route.
Upgrade (V044 template + Starter / Growth / Enterprise / soft-deleted Growth + the V018 seed): 5 organizations → 5
routes, 1:1, no duplicates, starter / growth → age and enterprise → neo4j, all `unprovisioned`, revision 1; organization
rows byte-identical; V044 checksum unchanged; exactly one successful V045; identical V045 checksum on both paths
(`108178196`). Corrupt plan (`janusgraph`): V045 fails naming the refusal; no table, no V045 row, head 044. The resolver
grants refuse a V044-only database and apply on V045. **81 named SQL probes, 0 failed** (17 constraint cases + a positive
control, the guard lifecycle / abort / rollback / finalize / re-derivation / illegal transitions / birth rules, the
creation invariant incl. rollback, unknown plan, invalid plan engine, duplicates, orphan / cascade, delete / truncate
refusal, a creator without route authority, a foreign tenant context; plan change in four forms; RLS A↔B, no / empty
context, cross-org UPDATE / DELETE = 0 rows; the resolver's exact posture, three-column SELECT surface and denials of
the Vault reference, endpoint, target, INSERT / UPDATE / DELETE / TRUNCATE, `tenant_plans` and `organizations` writes).
Resolver routing specs incl. the PRODUCTION path against this database: 175 passed, 0 skipped (RS-POSTURE / RS-AGE /
RS-NEO4J / RS-NOT-READY / RS-MISSING / RS-CROSS-ORG / RS-NO-REF); shared-graph selection spec 43 passed. **Mutation
matrix: 28 / 28 caught directly by the named probe / test, 0 false catches** (hardcoded age, missing → age, missing →
plan, no tenant context, not-ready treated as ready, Vault reference on the wire DTO, neo4j → AGE, route state ignored,
missing → AGE in the selector, RLS removed, FORCE removed, permissive policy, resolver UPDATE / DELETE / INSERT / Vault
reference, creation trigger removed, FK removed, PK removed, plan-follows trigger, invalid engine, invalid state,
plaintext credential, URI user info, target == effective, born ready, PUBLIC EXECUTE, a `docs/02_BUILD_ORDER.md` edit);
strict process exit codes; every file restored byte-identically; unmutated controls green. Container, network and
data volume removed. Permanent suites: resolver 586 passed; shared-graph 98; C# migration guards 225 (full C# suite
3,277 passed / 0 failed, then the test host crashed on rdkafka reaching the stopped live Kafka — environmental); the
dashboard entity contract guard 11.
**V045 FROZEN:** SHA-256 `f7ea0c7ff9731f914f5895697e9ec2002426d1105903b57663f0ec40e58c64f3`, Flyway checksum `108178196`.

### Next (proposed, NOT authorized): S12-G4 *(superseded: authorized and DONE — see "S12-G4" below)*

Neo4j adapter + single-instance disposable proof (on demand, never beside the live stack): an implementation of the
traversal / mutation ports over the Neo4j driver, consuming `GraphRoute.neo4j` (endpoint + Vault reference resolved by a
Vault reader), registered in `GraphEngineSelector` under `neo4j`. The live cutover (S12-G5) additionally needs D-G3.

## S12-G4 — dedicated-instance Neo4j adapter (2026-10-13; source + isolated disposable proof)

**State:** S12-G1, S12-G2 and S12-G3 DONE + ACCEPTED. D-G1 Option A (local AGE), D-G2 Option A and D-G4 Option A remain
approved. **V045 FROZEN SOURCE-ONLY / NOT LIVE (real development V044). Live AGE: NOT CUT OVER. Live Neo4j: NOT CUT OVER (none
exists). D-G3: UNRESOLVED (deferred to live-cutover planning). S13-G: BLOCKED. AWS: DEFERRED. Step 14: NOT STARTED.**
`docs/02_BUILD_ORDER.md` unchanged. Nothing is mounted: no service, app or connector depends on `@orqentra/shared-graph`.

### Engine and supply chain (pinned)

| item | value |
|---|---|
| image | official `neo4j:5.26.31-enterprise` (Debian trixie), **5.26 LTS line**, pinned by index digest `sha256:02d30e0a80f0aaed71cfdfaa85c8ea01cf44aacd55510d4a2b4a53f9f1a2e1ad` (amd64 manifest `sha256:b991b56f5f5bad29acaf7787cb43c4c637c66aa04b7421099ef25643b771a7f9`, local image id `sha256:fd91147ae06d…`, tarball `neo4j-enterprise-5.26.31-unix.tar.gz` SHA-256 `191b06ef05643360a8cb326e48222fc0a9d857085082d88a7a32076222167fd3`) |
| edition | **Enterprise — required**: Community has no RBAC, so it cannot technically separate reader / writer / provisioner |
| licence | **Neo4j Evaluation Agreement** (`NEO4J_ACCEPT_LICENSE_AGREEMENT=eval`), explicitly approved by the operator on 2026-10-13 for this local, disposable, non-production proof; the server log records the acceptance. Production licensing (AuraDB / commercial) is not decided here |
| driver | official `neo4j-driver` **6.2.0** (exact pin; `neo4j-driver-core` / `-bolt-connection` 6.2.0); Bolt **5.8** negotiated with the server — compatible |
| floating refs / third-party image | none |

The disposable instance runs with: Bolt only, published on `127.0.0.1` only; HTTP and HTTPS connectors disabled (no
Browser / admin endpoint); `server.bolt.tls_level=REQUIRED` with an ephemeral CA; `dbms.usage_report.enabled=false`;
`db.transaction.timeout=10s` (backstop); **`db.transaction.monitor.check.interval=50ms`**; 1 GB heap, 256 MB page cache.

**Disclosure.** During the design spike, before telemetry was disabled, one throwaway spike container ran for about 30 s
with Neo4j's default anonymous usage reporting enabled (its log announced it). It was removed immediately; every later run
(and the harness, statically guarded) disables usage reporting, and the harness asserts the log carries no such line.

### Package surface (`packages/shared-graph/src/neo4j/`, NOT MOUNTED)

| module | role |
|---|---|
| `neo4j-connection.ts` | the ONLY driver import. `connectNeo4jRuntime(route, 'reader' \| 'writer', provider)`, `connectNeo4jOperator('provisioner' \| 'bootstrap', endpoint, credential)`, `deriveNeo4jCredentialReference`, fixed driver config (pool 5, 3 s acquisition / connect, **no retries**, no logging), no transport override |
| `neo4j-statements.ts` | the ONLY Cypher assembly site: minted statement objects; every value a `$parameter`; labels / types only from the closed vocabulary, re-checked and back-quoted; the privilege model and admin commands |
| `neo4j-session.ts` | one transaction per operation: server-side `timeout`, tenant-binding check first, client deadline (budget + 1 s), bounded rollback / close |
| `neo4j-traversal-client.ts` | `Neo4jTraversalClient implements GraphTraversalClient` (reader connection only) |
| `neo4j-mutation-client.ts` | `Neo4jMutationClient implements GraphMutationClient` (writer connection only) |
| `neo4j-provisioning-client.ts` | `Neo4jInstanceProvisioner implements GraphProvisioningClient` (provisioner only) |
| `neo4j-authority.ts` | `Neo4jAuthorityBootstrap` (operator's initial admin only): roles, users, exact privileges, PUBLIC hardening |
| `neo4j-graph-readiness.ts` | `Neo4jGraphHealth` — health / readiness |

No public method accepts Cypher, a label / type string, a database name, an endpoint, a username, a credential or a
tenant other than a `TrustedOrganizationId`; the clients expose exactly the port methods (static guard). The database is
the closed constant `neo4j` (`system` only for the operator's authority commands).

### TLS contract (unchanged from S12-G3, enforced again here)

Every connection is `neo4j+s://<dns name>[:port]`: the driver verifies the chain against the process's trusted CAs and
the hostname against the endpoint's DNS name (SNI). The adapter is **stricter than V045**: an IP-literal host is refused
(V045's pattern admits numeric labels; such a row fails closed with `route_invalid`). Proven refused: `neo4j://`,
`bolt://`, `bolt+s://`, `neo4j+ssc://`, `http(s)://`, `file://`, user info, password / token in query, fragment, path,
`localhost`, `127.0.0.1`. Proven against the instance: a certificate for another DNS name is refused (raw driver AND the
production adapter), a process that does not trust the ephemeral CA is refused, and the server refuses plaintext Bolt.
The disposable proof keeps the production name: the CA is trusted by the test process only (`NODE_EXTRA_CA_CERTS`) and
`*.graph.orqentra.test` is mapped to 127.0.0.1 inside that process only (`test/support/disposable-dns.ts`, never imported
by `src/`). No hosts file, no OS trust store; the CA private key is deleted right after signing and the whole TLS
directory after the run.

### Dedicated-instance tenant binding

One Enterprise tenant per instance. The instance's tenant authority is the infrastructure node
`(:OrqentraInstanceBinding {singleton: 'orqentra', organization_id})` — Step 12 metadata, not a domain entity — with
`orq_instance_binding_singleton` (UNIQUE `singleton`: at most one binding) and `orq_instance_binding_organization`
(`organization_id IS NOT NULL`). `Neo4jInstanceProvisioner.ensureNamespace(org)`: read the binding (another organization →
`tenant_binding_mismatch`, nothing changed); create the binding constraints, one `orq_key_<Label>` NODE KEY
`(organization_id, key)` per vocabulary label and the relationship-type / property-name tokens; MERGE the binding
(created only if absent) and re-check it. Replay for the same organization creates nothing. **Every runtime transaction
first verifies the binding** (absent → `namespace_absent`, other organization → `tenant_binding_mismatch`) and a runtime
connection refuses any organization but its route's before contacting the engine. The endpoint is never the tenant
authority: an Org B route aimed at Org A's instance cannot read, write or see status there. Elements still carry
`organization_id` (defense in depth); only synthetic keys are stored.

### Exact authority model (Neo4j RBAC, enforced by the server)

| principal (user = role) | privileges (exactly) |
|---|---|
| `orqentra_graph_reader` | ACCESS on `neo4j`; MATCH {*} on all nodes / relationships; EXECUTE `dbms.components`; SHOW CONSTRAINT |
| `orqentra_graph_writer` | the reader's, plus CREATE of each vocabulary label / type and SET PROPERTY of `organization_id`, `key` and each declared property on them — nothing else |
| `orqentra_graph_provisioner` | ACCESS; CREATE CONSTRAINT, SHOW CONSTRAINT; CREATE NEW NODE LABEL / RELATIONSHIP TYPE / PROPERTY NAME; EXECUTE `db.createProperty`, `db.createRelationshipType`, `dbms.components`; MATCH / CREATE / SET PROPERTY {organization_id, singleton} on `OrqentraInstanceBinding` only; SHOW ROLE, SHOW PRIVILEGE |
| `PUBLIC` | hardened to `ACCESS ON HOME DATABASE` only (the defaults `EXECUTE PROCEDURE *`, `EXECUTE USER DEFINED FUNCTION *` and `LOAD ON ALL DATA` — LOAD CSV, an SSRF / file-read path — are revoked) |
| bootstrap admin (`neo4j`) | the instance's initial admin; operator only, never a runtime credential; creates users / roles and applies the model |

`Neo4jAuthorityBootstrap.apply` is idempotent and normalizing (excess privileges and extra roles revoked, missing ones
granted). Proven against the instance (all `Neo.ClientError.Security.Forbidden`): the reader cannot CREATE / MERGE a node
or relationship, SET / REMOVE a property, DELETE / DETACH DELETE, create / drop a constraint or index, create a token, call
token procedures, write the binding, LOAD CSV, create / alter users or roles, GRANT / DENY, or create a database; the
writer cannot DELETE, change labels, create a label / property it was not granted, change schema, call token procedures,
rebind / delete / create the binding, LOAD CSV, administer users / roles / privileges, or create / stop a database; each
principal's password authenticates no other principal. Reader / writer / provisioner clients refuse a connection of the
wrong authority. **Recorded limits:** the writer may REMOVE a property it may SET (Neo4j treats it as SET PROPERTY to
null); the provisioner holds SET PROPERTY on the binding node (required for its MERGE), so rebind refusal against a
malicious operator rests on the code path, not on RBAC — the provisioner is operator authority, never a runtime service.

### Credential-reference model (V045 frozen — no change needed)

`neo4j_credential_ref` is a non-secret **credential ROOT**
(`vault:secret/orqentra/<env>/organizations/<org>/graph/neo4j`, organization-bound by V045 and `graphRouteFromRecord`).
Runtime references are DERIVED from the closed role list: `<root>/reader` (enrich / correlate) and `<root>/writer`
(orqentra-graph) — distinct Vault paths, so each service gets a Vault policy for its own path only (for example
`path "secret/data/orqentra/+/organizations/+/graph/neo4j/reader" { capabilities = ["read"] }`); no secret ever lives at the
root. The provisioner credential is not derived from a route (operator path). A `Neo4jCredentialProvider` resolves a
minted reference; the returned username must be exactly the role's principal. No caller can append a path, escape the
root or name another organization (the route refuses such roots). No Vault secret was created in S12-G4.

### Traversal, bounds and the server-side bound

Same semantics as AGE (S12-G2): bounded breadth-first search of single hops (never variable-length Cypher), ≤ 5 hops,
result cap 100 default / 500 max, visited-set exclusion (cycles never re-expand), de-duplicated, ordered (key, label),
`limit + 1` rows to detect truncation; timeout 2000 ms default, 50 … 4000 ms. The whole traversal is ONE read
transaction whose server-side `timeout` is the budget (Bolt integers via `neo4jInteger`). **Proof** (400 000 distinct
second-hop candidates): cold control completes in ~1.2–1.4 s; with a 100 ms budget, 5 / 5 rounds return `query_timeout`
in ≤ ~150 ms — far below the 1.1 s client deadline, so the SERVER cancelled each — and one second later no transaction
of the reader is listed. **Production requirement found:** Neo4j checks transaction timeouts only every
`db.transaction.monitor.check.interval` (default **2 s**); with the default, a 100 ms timeout ran ~1.1 s and was ended by
the client deadline instead. A dedicated instance must set it to ≤ 50 ms (or accept that granularity). No runtime role
needs or holds a kill / terminate privilege.

### Engine selection (S12-G3 contract)

`GraphEngineSelector({ age, neo4j })`: a ready Neo4j route selects the Neo4j adapter and traverses; a ready AGE route still
selects AGE; an unprovisioned route → `route_not_ready`; no Neo4j adapter → `engine_unavailable`; never Neo4j → AGE,
AGE → Neo4j, plan fallback or hardcoded engine. `deriveNeo4jCredentialReference` / `connectNeo4jRuntime` accept only
minted, serving Neo4j routes (AGE → `engine_unavailable`, unprovisioned → `route_not_ready`, forged → `route_invalid`).

### Health / readiness

`health()` = `RETURN 1` over TLS. `readiness(org)` checks, each fail-closed with its code: `server_version` (5.26.31
Enterprise), `tls` (by construction: `neo4j+s` only), `tenant_binding`, `identity` (session user = the role's principal,
roles exactly `[PUBLIC, role]`), `privileges_exact` (role model + hardened PUBLIC, nothing more), `constraints`, `bounds`,
`no_long_running`. One read transaction, rolled back — proven to write nothing. Proven NOT READY on: an Org B identity on
Org A's instance; an excess DELETE on the writer; PUBLIC LOAD restored; the writer role added to the reader; a dropped NODE
KEY constraint — and READY again after the bootstrap / provisioning replay.

### Failure semantics

`graph_unavailable` (dead endpoint, connection loss), `graph_unauthorized` (bad credential, Forbidden),
`graph_misconfigured` (provider failure, principal mismatch, missing database / procedure), `namespace_absent` (no
binding), `tenant_binding_mismatch`, `route_not_ready` / `engine_unavailable` (routing), `query_timeout`, `query_failed`,
`endpoint_absent`; a legitimate empty answer is `{ startFound, vertices: [], truncated: false }`. No failure becomes `[]`;
no driver text, Cypher, parameter, endpoint or reference survives in an error; the package logs nothing.

### Proof

`scripts/test-graph-neo4j-harness.ps1 -MutationMatrix` — **ALL 127 CHECKS PASSED** (resource gate 5313 MB free ≥ 5000 MB
before start, 5106 MB with Neo4j running, after the operator closed ordinary applications; ONE instance; no other graph
engine). Instance checks: only Bolt published on 127.0.0.1:57687; licence `eval` logged; usage reporting off; HTTP /
HTTPS off; Bolt TLS REQUIRED; the CA private key destroyed right after signing. Integration spec: **27 / 27 passed, 0
skipped** (N4J-VERSION, TLS-HOSTNAME, TLS-ADAPTER-HOSTNAME, TLS-UNTRUSTED-CA, TLS-PLAINTEXT-REFUSED, AUTHORITY-EXACT,
AUTHORITY-NORMALIZES, PRINCIPAL-SEPARATION, PROVISION-BIND, PROVISION-REBIND-REFUSED, BINDING-UNIQUE,
WRITER-UPSERT-IDEMPOTENT, READER-TRAVERSE, READER-CYCLES, READER-DENIED, WRITER-DENIED, TENANT-MISMATCH, SELECTOR,
CREDENTIAL-ROOT, HEALTH-READY, NOT-READY-TENANT / -EXCESS / -WRONG-ROLE / -CONSTRAINT, FAILURES, TIMEOUT-SERVER-BOUND,
NO-LINGER). Timeout evidence: `control=ok control_ms=1247 codes=query_timeout rounds=5 max_round_ms=149
active_after_grace=0`. Whole shared-graph suite 182 passed. **Mutation matrix: 28 / 28 caught directly by the named
test, 0 false catches** (raw Cypher method, caller database field, endpoint contract skipped, insecure scheme, URI user
info, TLS verification disabled, role not closed, provider principal swap, reader write grant, writer provisioning
grant, PUBLIC hardening removed, binding check removed, binding organization not compared, rebind allowed, binding
uniqueness removed, edge MERGE → CREATE, hop bound, result cap, server timeout removed, failure → empty result, literal
LIMIT, interpolated label, health ignores tenant mismatch / excess privilege, secret logged, Browser port published,
V045 changed, `docs/02_BUILD_ORDER.md` changed); strict exit codes; every file restored byte-identically; unmutated
controls green. Cleanup: container, network, both volumes, TLS directory removed; the pinned image kept. Also: the
server-free unit spec (52), shared-graph total 155 unit / static passing outside the harness, resolver suite 586 (store
intact), `pnpm install --frozen-lockfile --offline` clean. Lockfile delta: `neo4j-driver`, `neo4j-driver-core`,
`neo4j-driver-bolt-connection` 6.2.0 only.

### Not done (by design)

No live Neo4j, AuraDB, AWS, Vault secret or real credential; no V045 change or live application; no routing / plan change,
no retiering (D-G3 open); no AGE change or AGE container during the proof; no S13-G vocabulary (entity nodes,
`DEPENDS_ON`, maturity, inference); no enrich / correlate mount; no graph API / UI.

### Next required action

**D-G3 + S12-G5 live-cutover planning** (separately authorized) *(done: D-G3 Option B APPROVED; S12-G5A preflight below)*: decide what engine the Enterprise development
organizations exercise, then plan V045 application, route provisioning (serve-ready routes), the resolver deployment gate
recorded in S12-G3, the AGE image / extension / runtime migration and, if chosen, a dedicated local Neo4j with the
settings above.

## S12-G5A — real-development Enterprise Neo4j cutover PREFLIGHT (2026-10-13; read-only / planning only)

**State:** S12-G1 … S12-G4 DONE + ACCEPTED. **D-G3 Option B APPROVED** (2026-10-13): the two local development
organizations stay **Enterprise** (no Growth retiering); their live graph engine target is **dedicated local Neo4j, one
instance per tenant**; AGE stays the Starter / Growth engine and is not the selected live engine for them. D-G3 does not by
itself authorize a live Neo4j start or V045 application. **V045 FROZEN SOURCE-ONLY / NOT LIVE (real development V044).
Live graph routing, live AGE, live Neo4j: NONE. S12-G5B: NOT AUTHORIZED. S13-G: BLOCKED. AWS: DEFERRED. Step 14: NOT
STARTED.** `docs/02_BUILD_ORDER.md` unchanged. Nothing was cut over, created or deployed.

**RESULT: S12-G5A BLOCKED — LOCAL ENTERPRISE NEO4J CAPACITY NOT PROVEN** (projected steady-state host headroom below
the 3 GB safety principle; see Capacity). Independently of capacity, S12-G5B also needs the source-only prep slice
**S12-G5P** (below) and an explicit persistent-Enterprise-licence approval.

### Live state and authorized read (2026-10-13)

Docker 29.8.2 up; every Orqentra container stopped since the 2026-10-12 laptop sleep (PostgreSQL exited 0, the others
137); no API / IAM / frontend process; no Neo4j or AGE container. **Operator-authorized:** `orqentra-postgres` ALONE was
started for a read-only inventory (`BEGIN READ ONLY` sessions, no Flyway, no write, no CREATE) and stopped again as the
operator requested (final state: exited, restarts 0). Read: Flyway head **044**, 0 failed rows, V044 one row, **no V045
row**, no `organization_graph_routing`, no `age` extension, no `orqentra_graph_*` role; database 13 MB.

### Organization inventory (fresh read)

| organization_id | display | plan | plan graph_engine | state | members | entity registry |
|---|---|---|---|---|---|---|
| `00000000-0000-0000-0000-000000000001` | Int (`org-integration-test-001`) | enterprise | neo4j | active | 3 | 1 canonical / 1 alias / 0 proposals |
| `00000000-0000-0000-0000-000000000002` | Isolation Test Org (`org-isolation-test-002`) | enterprise | neo4j | active | 1 | 0 / 0 / 0 |

### Traffic / serving set

| org | connectors (enabled) | polling | recent evidence | class | graph-ready before new resolver? |
|---|---|---|---|---|---|
| A `…0001` | Odoo `a1b2c3d4…` (polling 300 s, healthy, credential configured); Business Central `c0d57475…` (polling 300 s, healthy, credential configured, **no run ever**) | Odoo **scheduled** (140 scheduled + 64 manual successful runs; last scheduled 2026-10-12 21:04 UTC, last success 21:04:13); BC: on-demand only (the scheduler enumerates `source_system = 'odoo'` only) | 59 runs / 2 events dispatched in the last 3 days | **ACTIVE_TRAFFIC** | **YES** |
| B `…0002` | none | none | none ever | NO_CURRENT_TRAFFIC — but an Org B admin can create and enable a connector through the existing Add Connector workflow at any time; nothing technical prevents emission | **YES** |

**Why B cannot be excluded:** the resolver consumer throws on a routing failure and KafkaJS leaves the offset uncommitted
and redelivers (`kafka.consumer.ts`), so ONE event of an unprovisioned organization stalls its partition — and with
`${org}:${connector}` keys over 3 partitions, Org A's events behind it too (head-of-line blocking). A technical alternative
(refusing connector enable / sync for organizations whose route is not serve-ready) would be new source and is NOT
proposed here. **Serving set = {A, B}; Enterprise serving organizations = 2; required concurrently available dedicated
Neo4j instances = 2. No instance may be shared.**

### Proposed topology (not created)

| instance | org | DNS name (cert SAN) | Bolt | caps | volumes |
|---|---|---|---|---|---|
| `orqentra-neo4j-g00000001` | `…0001` | `g-00000000000000000000000000000001.graph.orqentra.internal` | 127.0.0.2:7687 (host loopback alias) + network alias on `orqentra-network` | heap 512 MB (init = max), page cache 128 MB, `dbms.memory.transaction.total.max` 256 MB, `db.memory.transaction.max` 128 MB, container limit 1.2 GB | `orqentra-neo4j-g00000001-data`, `-logs` |
| `orqentra-neo4j-g00000002` | `…0002` | `g-00000000000000000000000000000002.graph.orqentra.internal` | 127.0.0.3:7687 + network alias | same | `orqentra-neo4j-g00000002-data`, `-logs` |

Both: official `neo4j:5.26.31-enterprise@sha256:02d30e0a80f0aaed71cfdfaa85c8ea01cf44aacd55510d4a2b4a53f9f1a2e1ad`; Bolt
only; HTTP / HTTPS off; `server.bolt.tls_level=REQUIRED`; usage reporting off; `db.transaction.monitor.check.interval=50ms`;
`db.transaction.timeout=10s`; advertised `<dns>:7687` (one address valid for host and in-network clients — the reason for
per-instance loopback IPs instead of per-instance host ports; Docker Desktop publishing on 127.0.0.2/.3 is a **to-prove
item for S12-G5P**, fallback: distinct host ports with host-side clients only); restart policy `unless-stopped`;
readiness = `Neo4jGraphHealth` + `Neo4jInstanceProvisioner.inspectNamespace`.

### Capacity (host ~16 GB; RESULT-DETERMINING)

Measured now: host total 16 276 MB, free 7 184 MB with the whole stack stopped; WSL / Docker VM `MemTotal` **8.27 GB**
(the WSL default — no `.wslconfig`); `vmmem` 1.4 GB idle (it held 3.4 GB after the S12-G4 runs and releases slowly);
other resident: VS Code ~2.2 GB, system services ~1.1 GB, Defender ~0.4 GB. One Neo4j at 512 MB heap / 256 MB page cache
measured 1.14 GiB in S12-G4. **The live stack has never been measured** (no record; starting it only to measure is not
allowed in this slice), so it is estimated from its configuration: Kafka (cp-kafka default 1 GB heap) ~1.2 GB, ClickHouse
~0.3–0.5 GB, PostgreSQL ~0.15 GB, Vault ~0.1 GB, Redis (512 MB cap, nearly empty) ~0.02 GB, six Node pipeline services
~0.5–0.6 GB → ~2.3–2.6 GB in the VM; host-side API + IAM + Vite ~0.8–1.0 GB.

| scenario | projected host free |
|---|---|
| stack only | ~4.7 GB |
| stack + 1 Neo4j | ~3.6 GB |
| **stack + 2 Neo4j (required)** | **~2.4 GB steady state**; worst case near exhaustion (the VM can grow to its 8.27 GB cap through page cache before reclaim) |

Steady state is below the ~3 GB operating-reserve principle and the worst case is unbounded by the current WSL
configuration → **capacity NOT proven. Sharing an instance is not a workaround.** Unblocking requires all of: (1) an
operator-authorized MEASUREMENT of the real stack in normal operation (docker stats + host free over a polling window);
(2) S12-G5P source with tightened caps (Neo4j heap 384–512 MB / page cache 64–128 MB for these tiny graphs; Kafka heap
512 MB via `KAFKA_HEAP_OPTS` — a compose change requiring its own review); (3) an operator WSL setting
(`%USERPROFILE%\.wslconfig` with `autoMemoryReclaim=gradual` and an explicit `memory=` cap), which takes effect only after
the OPERATOR restarts WSL — the agent never does. Re-run the capacity gate after (1)–(3).

### Disk

E: 246 GB free (repo); C: 72 GB free (Docker's WSL disk; images 74 GB with 62 GB reclaimable and 70 GB build cache —
NOT pruned). Image already present (0.97 GB). Per instance: data + transaction logs ~0.5 GB initially (cap tx-log
retention, e.g. `db.tx_log.rotation.retention_policy=1 days 256M`), logs ~0.1 GB; backups: PostgreSQL dump < 10 MB, Neo4j
volume archives < 0.5 GB each. Total < 3 GB against 72 GB free → **disk OK.**

### Persistent Enterprise licence gate

The S12-G4 approval covered a local, disposable, non-production proof only — **NOT** persistent development containers.
The official image requires `NEO4J_ACCEPT_LICENSE_AGREEMENT` on the container (`eval` = the Neo4j Evaluation Agreement,
whose terms — including any time limit — the operator must accept; `yes` = the operator holds a commercial licence). It is
stored in the container's own configuration (needed for every restart), never as a user / machine environment variable.
**Required operator approval text for S12-G5B (verbatim intent):** "I accept the Neo4j [Evaluation Agreement | our
commercial Neo4j Enterprise licence] for the persistent local, non-production Orqentra development containers
`orqentra-neo4j-g00000001` and `orqentra-neo4j-g00000002` on this workstation only. This does not authorize AWS, hosted,
AuraDB, production or commercial use." No legal conclusion is drawn here.

### Credentials (local development; none created)

Principals per instance: `orqentra_graph_reader`, `orqentra_graph_writer`, `orqentra_graph_provisioner` (exact S12-G4
model) and the instance's initial admin (operator bootstrap only). Proposed CurrentUser-DPAPI stores (existing
`graph-db-credential.ps1` pattern: 48-char CSPRNG, store-first, operator-only ACL, Process-scope load, child-process
injection only): `%USERPROFILE%\.orqentra-neo4j-g00000001-{bootstrap,provisioner,writer,reader}.xml` and the same for
`g00000002` — 8 stores, never shared between instances or roles. The route's `neo4j_credential_ref` root
(`vault:secret/orqentra/development/organizations/<org>/graph/neo4j`) derives `<root>/reader` / `<root>/writer`; for local
development a DPAPI-backed `Neo4jCredentialProvider` maps exactly those two references to the matching stores (S12-G5P).
Proof per principal: direct Bolt login over TLS + `SHOW CURRENT USER` + exact privileges; cross-principal / cross-instance
reuse refused. No `.env`, no persistent secret variable, no Vault write (local Vault not required for this path).

### TLS (no parser change)

`neo4j+s://g-<32 hex>.graph.orqentra.internal:7687` (`.internal` is reserved for private use; satisfies the frozen
parser; no IP literal, no insecure scheme). A persistent local development CA signs one server certificate per instance
(SAN = that DNS name only); the CA private key is destroyed after issuing (rotation = a new CA + re-issue); certificates /
keys live under `%LOCALAPPDATA%\Orqentra\neo4j\<instance>\ssl` (operator-only ACL), mounted read-only. Trust is
process-local (`NODE_EXTRA_CA_CERTS` for the Node clients; the CA file mounted read-only into future graph containers) —
**no OS trust-store change.** **Operator action (elevated, S12-G5B):** two `hosts` entries mapping the names to 127.0.0.2 /
127.0.0.3 (host-side clients); in-network clients resolve the Docker network aliases.

### Tooling readiness

| source / tool | exists? | missing |
|---|---|---|
| `Neo4jAuthorityBootstrap`, `Neo4jInstanceProvisioner`, `Neo4jGraphHealth` (library) | yes | an operator entry point to run them against a persistent instance |
| persistent Neo4j launcher (create / start / verify instances, volumes, TLS mounts, licence env, restart policy, memory caps, network aliases) | **no** | all of it — the S12-G4 harness is disposable-only and is NOT a supported launcher |
| Neo4j credential tool (DPAPI stores, provision / rotate / verify / load) | **no** | all of it (`graph-db-credential.ps1` is the AGE / PostgreSQL tool) |
| local DPAPI `Neo4jCredentialProvider` | **no** | the provider mapping derived references to stores |
| route-transition tool (`unprovisioned → ready` with endpoint + root, guarded, idempotent, audited) | **no** | all of it (only harnesses touch the table); ad-hoc SQL is not acceptable |
| pre-V045 backup + restore rehearsal | pattern yes (V040 / V044 cutovers, `test-connector-config-rehearsal.ps1`) | a G5B runbook step reusing it |
| resolver build / deploy (`resolve-runtime.ps1`) | yes | after V045 + grants its verify-role matches; run only in the order below |
| capacity measurement procedure | no | an operator-authorized measurement step |

### Frozen S12-G5B order (NOT executed; valid only after S12-G5P + capacity + licence)

1. Approvals recorded: licence text; capacity re-run passes; hosts entries done by the operator.
2. **Fence:** keep the API stopped (it hosts the scheduler, manual sync and Add Connector), so no connector can emit or be
   created; stop the resolver. Kafka accumulates; nothing is published through an invalid route.
3. Fresh `pg_dump -Fc` of `orqentra`; restore-proven into a disposable database; checksums recorded.
4. Flyway `migrate -target=045` as the migration identity; `validate`; exactly one V045 row; checksum **108178196**.
5. Verify: 2 routes, `neo4j` / `unprovisioned` / revision 1; RLS + FORCE; triggers; policy canonical.
6. `orqentra_resolve_bootstrap.sql` + `orqentra_resolve_grants.sql`; `resolve-db-credential.ps1 -Action verify-role`.
   (From here the pre-S12-G3 resolver can no longer start: its exact-matrix posture check refuses the new grant — it is
   NEVER restarted again.)
7. TLS material; Neo4j credential stores (8); start both instances with caps, licence, telemetry off, monitor 50 ms.
8. Per instance: `Neo4jAuthorityBootstrap.apply` → `Neo4jInstanceProvisioner.ensureNamespace(<its org>)` → reader +
   writer readiness READY; Org A ↔ B cross-instance mismatch proven both ways.
9. Route transition per organization `unprovisioned → ready` with its instance's endpoint and credential root (S12-G5P
   tool); verify revision 2; **both routes ready before step 10.**
10. Build the S12-G3 + S12-G4 resolver image; `resolve-runtime.ps1 preflight`, then `activate`; startup posture passes.
11. Drain: the resolver consumes the accumulated backlog; every resolved event carries `graph_engine = neo4j` (read-only
    observation of the resolved topic; no test publication); DLQ delta 0; lag returns to 0.
12. Restore API (scheduler) / IAM / frontend in the established order; Polling resumes; first scheduled Odoo poll observed
    end to end.
13. Infrastructure-only graph smoke per instance (synthetic test vocabulary node + edge by the writer, bounded traversal by
    the reader, synthetic data removed by the provisioning / bootstrap path) — no entity nodes, no `DEPENDS_ON`, no
    event-derived graph data.
14. Stability window ≥ 24 h including one Windows sleep / resume and one Docker Desktop restart: instances return,
    binding / roles / TLS intact, readiness READY, resolver healthy, no stalled partition.

**Downtime:** the resolver (and the API fence) is down from step 2 to step 10. **Bound: well under 72 h** —
`orqentra.pipeline.validated` / `.resolved` retain 3 days (`retention.ms` 259 200 000; raw topics 7 days), so the window
must end long before the oldest unconsumed validated record ages out (at the last scheduled Odoo poll, 2026-10-12 21:04 UTC,
scheduled runs had dispatched 0 events; the backlog is expected to be tiny). **Offsets:** a stopped resolver commits nothing; the new resolver resumes from the committed
offsets; a routing failure throws and is never committed or DLQ'd; no republish or backfill is needed. **New connector for
an unprovisioned organization after cutover:** impossible in this topology (both routes ready); any future organization
must receive its instance and a ready route BEFORE a connector is enabled (runbook rule; no permissive fallback).

### Backup / rollback

V045 is forward-only once live — **Flyway history is never edited.** The pre-V045 dump is disaster recovery only. Before
step 6 the old resolver is still compatible (it ignores the route table). Routes cannot go back from `ready` to
`unprovisioned` (no such V045 transition) — after step 9 rollback is FIX-FORWARD: the resolver does not contact Neo4j, so
a Neo4j fault does not stop the pipeline; a resolver fault means stopping it (Kafka accumulates) and redeploying a fixed
S12-G3+ build — **never the pre-S12-G3 build (hardcoded `age`, and refused by its own posture check after step 6).**
Neo4j: archive each data volume after step 8 with the instance stopped (graph data is derived and rebuildable).
Credentials: rotate per store; containers / image: the pinned digest is retained.

### Runtime persistence

Laptop sleep already killed the stack (exit 137) once. With named volumes and `unless-stopped`, after a Docker Desktop
restart or reboot each instance restarts from its volume: tenant binding, users / roles and constraints persist in the
data volume (system + `neo4j` databases); certificates persist on the host mount; nothing lives in the container
filesystem. Credentials stay in DPAPI and are injected per child process. Runbook (S12-G5P): after any sleep / Docker
restart, run instance readiness for both before trusting graph work; the resolver itself is unaffected by a Neo4j outage.
WSL hangs after sleep (`docs` memory: WslService StopPending) are an operator recovery.

### GO checklist (2026-10-13)

organization set exact: YES · instance count exact: YES (2) · RAM safe: **NO** · disk safe: YES · licence authorization
complete: **NO** · credential plan complete: YES (tooling missing) · TLS plan complete: YES (operator hosts entries pending;
loopback-alias publishing to prove) · V045 order frozen: YES · route-transition path safe: **NO (tool missing)** ·
persistent Neo4j tooling ready: **NO** · resolver sequence safe: YES · Polling fence frozen: YES · backup / rollback frozen:
YES · tenant isolation preserved: YES.

### Next (proposed, NOT authorized)

1. **Capacity unblock** (operator decisions): a measurement window of the real stack; the `.wslconfig` memory settings
   (operator-applied WSL restart); review of tightened Kafka / Neo4j caps.
2. **S12-G5P — persistent Enterprise Neo4j operator tooling (source-only + disposable proof):** instance launcher (caps,
   volumes, TLS mounts, licence env passed only at create, telemetry off, monitor interval, network alias, loopback
   publishing proof), Neo4j DPAPI credential tool, local DPAPI `Neo4jCredentialProvider`, guarded idempotent route-transition
   tool (`unprovisioned → ready`, endpoint + root, revision CAS, audit), restart / sleep recovery runbook, capacity gate.
3. Re-run the S12-G5A gate, then a separately authorized **S12-G5B** live cutover.

## S12-G5M — local Enterprise graph capacity MEASUREMENT + tuning plan (2026-10-13; measurement + design only)

**State:** S12-G1 … S12-G4 DONE; S12-G5A complete (BLOCKED — capacity not proven). D-G3 Option B remains APPROVED
(Enterprise development organizations on dedicated local Neo4j, one instance per tenant, 2 instances required).
**V045 FROZEN SOURCE-ONLY / NOT LIVE. No Neo4j, no AGE, no configuration change, no WSL / Docker restart. S13-G: BLOCKED.
Step 14: NOT STARTED.** `docs/02_BUILD_ORDER.md` unchanged.

**RESULT: S12-G5M — OPTION B REQUIRES LOCAL RESOURCE TUNING** (classification `VIABLE_WITH_TUNING`). Next:
**S12-G5T — local resource tuning application + measurement** (separately authorized; it needs operator approval for the
`.wslconfig` edit and the operator-performed WSL / Docker restart).

### Measurement window (operator-authorized)

Operator answer to the exact S12-G5M question: **"YES"**. The existing Docker stack was started by the documented
`scripts/start-local-stack.ps1` (state-first: `docker start` of the existing containers — no build, pull, recreate or
migration). It reported **ClickHouse unhealthy** and stopped before the pipeline phase; diagnosis (read-only): ClickHouse
was serving (`/ping` → `Ok.` on 127.0.0.1) — its healthcheck `wget http://localhost:8123/ping` fails because `localhost`
resolves to `::1` and ClickHouse cannot bind `[::]` in the container (**pre-existing false-negative healthcheck — a
separate infra fix, NOT changed here**). The six pipeline containers were then started with the same `docker start` the
script performs. The durable Vault came up SEALED; **the operator** unsealed it and started IAM, API (scheduler) and the
frontend with `scripts/start-local-dev.ps1 -SkipDockerStack` (human-only steps; no unseal material was seen by the agent).
Representative stack: PostgreSQL, Redis, Kafka, ClickHouse, durable Vault, ingest / validate / resolve / classify / enrich /
store, IAM, API (+ scheduler), Vite frontend — all running. No workload was generated (no Sync, Backfill or publication);
ordinary scheduled Polling may have run. 21 samples, every 30 s, over 11 minutes (`docker stats`, process working sets,
`Win32_OperatingSystem`). Afterwards the documented `scripts/stop-local-dev.ps1` (ports proven free) and `docker stop` of
the 11 containers returned everything to the pre-slice stopped state.

### Measured host

| | value |
|---|---|
| physical RAM | 16 276 MB |
| pre-start available / commit | 5 959 MB / 13.8 GB of 28.5 GB (page file 12 GB on D:, 0.5 GB used) |
| pre-start `vmmem` / Docker Desktop | 1 272 MB / 623 MB |
| **full stack running: host available** | T0 4 495 · T+2 4 459 · T+5 4 417 · T+10 4 401 MB; **lowest 4 333 MB** |
| full stack: `vmmem` | 3 424 → **3 492 MB (highest)** |
| full stack: commit | ~16.5–16.7 GB |
| after stopping everything | available 5 135 MB, **`vmmem` still 3 423 MB** — WSL retained ~2.1 GB it no longer used |
| desktop context | VS Code ~2.2 GB, system services ~1.1 GB, Defender ~0.45 GB; Chrome closed |
| disk | C: 72 GB free; E: 246 GB free |

### Measured components (11 minutes)

| component | measured idle | peak | configured cap | notes |
|---|---|---|---|---|
| ClickHouse | 691 MB | **827 MB (still rising)** | none (`max_server_memory_usage_to_ram_ratio` 0.9 of the VM) | largest; unbounded growth |
| Kafka | 580 MB | 668 MB | JVM `-Xms1G -Xmx1G` (image default), no container limit | |
| PostgreSQL | 69 MB | 70 MB | none | |
| Vault (durable) | 55 MB | 56 MB | none | |
| store / validate / ingest / enrich / resolve / classify | 67 / 50 / 46 / 46 / 46 / 44 MB | ≤ 67 MB each | none | ~305 MB together |
| Redis | 8 MB | 8 MB | `maxmemory 512mb` | nearly empty |
| **containers total** | **~1.86 GB** | **~1.94 GB** | — | |
| Vite (+ pnpm wrapper) | 208 + 81 MB | 209 + 81 MB | — | host |
| API (scheduler) | 126 MB | 130 MB | — | host |
| IAM | 88 MB | 88 MB | — | host |
| **host processes total** | **~0.5 GB** | | | |
| VM overhead above container RSS | ~1.6 GB | | | kernel, dockerd, retained page cache |

### Docker / WSL resource model (read-only)

No `%USERPROFILE%\.wslconfig` (WSL defaults). Docker / WSL VM `MemTotal` 7.7 GiB (8.27 GB — half the host), swap 2 GiB
(unused), 8 CPUs; no container memory limits. The measured retention after stop (2.1 GB) shows the default does not hand
idle memory back to Windows promptly; the 7.7 GiB cap — not the containers' real need (~2 GB) — is what the host can lose to
the VM in the worst case.

### Projections (measured baseline: host available 4 333 MB with the full stack; Neo4j measured 1.14 GiB ≈ 1 170 MB at 512 MB heap / 256 MB page cache in S12-G4)

| scenario | stack | Neo4j (2) | host reserve | WSL (`vmmem`) | safe? |
|---|---|---|---|---|---|
| **A current settings** (512 MB heap / 256 MB page cache; Kafka 1 GB heap; no reclaim) | measured | ~2.34 GB | **~2.0 GB** | ~5.8 GB | **NO** |
| **B conservative tuning** (Neo4j heap 384 MB / page cache 64 MB ≈ 0.82 GB each; Kafka `-Xmx512m` (−~0.08 GB now, bounds growth); ClickHouse capped at 1 GiB (bounds growth); WSL `autoMemoryReclaim=gradual` recovering an assumed ≥ 0.8 GB of the measured 1.6–2.1 GB retained) | measured − 0.08 | ~1.64 GB | **~3.6 GB** (only **~2.8 GB** if reclaim recovers nothing) | ~4.3 GB | **YES only if the reclaim effect is proven** |
| C aggressive (Neo4j heap 256 MB / page cache 32 MB; Kafka 384 MB; ClickHouse 512 MiB + trimmed system logs) | measured − 0.5 | ~1.3 GB | ~4.7 GB | ~3.9 GB | NOT recommended — 256 MB heap leaves no margin for Neo4j Enterprise's system database, auth and Bolt threads |

Option B therefore fits only with tuning, and the decisive term — WSL reclaim — is measured as a problem (2.1 GB retained)
but its fix is not yet measured. Scenario B must be **applied and re-measured** (S12-G5T) before any GO.

### Tuning candidates (local development only; NOT applied)

| component | current | measured | proposed | risk |
|---|---|---|---|---|
| WSL | defaults: cap ~7.7 GiB, no reclaim | 2.1 GB retained after stop | `.wslconfig` below | needs an operator WSL restart (stops Docker); the cap must stay above the full need |
| Kafka | `-Xms1G -Xmx1G` | 580–668 MB | `KAFKA_HEAP_OPTS=-Xms256m -Xmx512m` (local dev compose override) | low at development volume; watch GC / broker stalls during the S12-G5T window; production sizing untouched |
| ClickHouse | uncapped (0.9 × VM) | 691 → 827 MB, rising | `max_server_memory_usage` 1 GiB via a `config.d` override; optionally shorter TTL / disabled `trace_log` / `metric_log` system tables | queries over the cap fail with a memory error (development data is tiny); fix the IPv6 healthcheck in the same infra slice |
| Neo4j (×2) | proposed 512 MB heap / 128 MB page cache / 1.2 GB limit | 1.14 GiB at 512 / 256 (S12-G4) | heap 384 MB (init = max), page cache 64 MB, `db.memory.transaction.total.max` 128 MB, container limit 1 GB | to be proven by S12-G4-style readiness + timeout tests at these settings |
| PostgreSQL, Redis, Vault, pipeline services | small | 7–70 MB each | none | — |
| Vite / API / IAM | host | ~0.5 GB | none (Vite is optional when the UI is not needed) | — |

### Proposed `.wslconfig` (NOT created; operator decision)

```ini
[wsl2]
memory=6GB
swap=2GB

[experimental]
autoMemoryReclaim=gradual
```

Current behaviour: the VM may grow to ~7.7 GiB and keeps freed memory (measured). Benefit: `gradual` reclaim returns idle
VM memory to Windows; the 6 GB cap bounds the worst case the VM can take from the host. Need check: tuned containers ~1.9 +
2 × ~0.8 GB Neo4j + ~0.6 GB VM overhead ≈ 4.1–4.3 GB → 6 GB leaves ~1.7 GB headroom plus 2 GB swap — **the cap does not
create memory; it only stops retention and bounds growth.** Trade-off: an over-limit spike swaps or OOM-kills a container;
gradual reclaim may cost some file-cache warmth. S12-G5T must confirm the setting keys against the installed WSL 3.0.1
(the reclaim key has moved between `[experimental]` and `[wsl2]` across WSL releases). Applying it requires the OPERATOR to
run `wsl --shutdown` (Docker Desktop and every container stop) — never the agent.

### If tuning proves insufficient (operator roadmap choices — none taken)

Revisit D-G3; use a host with more RAM; later remote / dedicated Neo4j infrastructure; deactivate a non-serving test
organization only if separately authorized and architecturally valid. Tenant sharing is never an option.

### Next (proposed, NOT authorized)

**S12-G5T — local resource tuning application + measurement:** operator-approved `.wslconfig`, operator-performed WSL
restart, the Kafka / ClickHouse local caps (+ the ClickHouse healthcheck fix) as reviewed local-development configuration,
re-measurement of the full stack, then a separately approved bounded measurement of two tuned DISPOSABLE Neo4j instances
beside it (scenario B) — still no V045, no persistent Neo4j, no licence change beyond what is separately approved. GO for
S12-G5P only if steady-state host reserve ≥ 3 GB (prefer 4 GB) is measured.

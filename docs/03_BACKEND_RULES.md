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

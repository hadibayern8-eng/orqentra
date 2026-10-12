# 06 — Connector Framework

Every connector in Orqentra must implement the standard connector framework. No exceptions.

Source: Section 19.5 of `/docs/Orqentra_Master_Documentation.md`.

---

## The Core Rule

> New data sources must be added through the connector framework — not by changing the core ingestion, AI, dashboard, notification, or storage layers.

A new connector never requires changes to:
- AI engines
- Dashboard logic
- ClickHouse event table schema
- Notification engine
- Forecast engine
- Root cause correlation engine
- Universal Event Schema core fields
- Tenant lifecycle logic
- Existing connector implementations

If a new source has unique fields, those fields live inside the connector-specific `payload` object. The UES envelope is fixed.

---

## How to Add a New Data Source

1. Create a connector package in `/connectors/{system-name}/`
2. Register the connector for a tenant via `POST /v1/connectors`
3. Define connector type and category
4. Configure authentication — store credentials in Vault only
5. Declare all supported event types in `event_type_definitions`
6. Declare source-to-UES field mappings in `ues_mapping` — stored registration metadata; execution maps with
   code-driven, typed adapter mapping (Phase C+2, decision B)
7. Define entity mapping rules
8. Configure transport mode: `polling`, `webhook`, or `grpc_stream`
9. Submit raw connector events through `orqentra-ingest`, which owns publication to `orqentra.raw.events.*` —
   a connector never publishes to Kafka directly
10. The existing validation, normalization, enrichment, AI, and delivery pipeline handles everything else

---

## Required Framework Fields

See `/contracts/connector-contract.schema.json` for the full JSON Schema.

| Field | Required | Description |
|-------|---------|-------------|
| `connector_id` | Auto-assigned | UUID at registration |
| `connector_type` | Yes | `erp`, `collaboration`, `it_infrastructure`, `industrial` |
| `source_system` | Yes | Human-readable name (e.g., `odoo`, `siemens_s7`) |
| `auth_method` | Yes | `oauth2`, `api_key`, `basic`, `mtls`, `saml` |
| `credential_ref` | Yes | Vault path — never the credential value |
| `transport_mode` | Yes | `polling`, `webhook`, `grpc_stream` |
| `polling_interval_sec` | If polling | Seconds between polls |
| `event_type_definitions` | Yes | Array of declared event types |
| `ues_mapping` | Yes | Source field → UES field mapping |
| `retry_policy` | Yes | Max retries, backoff, DLQ topic — **declared, stored and validated; NOT consumed by a generic runtime policy engine** (see below) |
| `rate_limit_policy` | Yes | Max requests/min, burst ceiling — **declared, stored and validated; NOT consumed by a generic runtime policy engine** (see below) |
| `organization_id` | Yes | Tenant that owns this connector |
| `enabled` | Yes | Boolean — can be disabled without deleting |

**Declared is not enforced.** `retry_policy` and `rate_limit_policy` are registration contract metadata:
they are validated at the API boundary, stored and returned by the API, and no generic runtime reads them. There is
no generic retry engine and no generic rate limiter. Each adapter owns its own source retry behaviour —
Business Central's fixed policy (429/502/503 retried within bounds, 504 not retried) is connector code and
is NOT derived from `retry_policy`. `retry_policy.dlq_topic` in particular has no runtime meaning today,
because a connector never publishes to Kafka. Runtime consumption of both fields is DEFERRED to a future
policy engine (Phase C+2). The fields and the contract are unchanged.

---

## Runtime Health Fields

**Runtime health fields — FIELD-LEVEL OWNERSHIP:**

| Field | Owner | Meaning |
|-------|-------|---------|
| `health_status` = `healthy` / `degraded` / `failed` | **`orqentra-api` connector execution** | Whether the SOURCE answered, and how persistently it has not |
| `health_status` = `disabled` | **`orqentra-api` control plane** | A lifecycle decision. Execution health observations never overwrite it |
| `last_error` | `orqentra-api` connector execution | The CURRENT unresolved problem, not a log. Cleared by a successful source-reachability observation; history lives in `odoo_sync_runs` and the audit trail |
| `last_error_occurred_at` | `orqentra-api` connector execution | Companion timestamp for `last_error` |
| `consecutive_failures` | `orqentra-api` connector execution | Consecutive SOURCE-REACHABILITY failures. `degraded` at 3, `failed` at 10 |
| `last_successful_sync_at` | `orqentra-api` connector execution | Timestamp of the last CLEAN sync cycle |
| `events_ingested_today` | **ClickHouse, at read time** | Counted from stored events on every List request. The `connectors.events_ingested_today` column added by V017 is VESTIGIAL — nothing increments it and nothing reads it |
| — | **`orqentra-ingest`** | **No persisted `connectors` health column.** See below |

**Why the previous rule assigning runtime health to `orqentra-ingest` was invalid.** It was never
implemented and could not be. `orqentra-ingest` has no PostgreSQL data layer at all — no `pg`, no
ORM, and its connector-status code is a log-only placeholder that names a `last_seen_at` column no
migration ever created. More fundamentally, it is the wrong vantage point: ingest sees events
arriving, so it never observes an authentication refusal, and a clean sync with no upstream changes
is indistinguishable from a total credential failure from where it stands. Health describes whether
a SOURCE answered, which only the code that dialled the source knows.

**Health status transition rules:**

| Observation | `health_status` | `consecutive_failures` | `last_error` | `last_successful_sync_at` |
|-------------|-----------------|------------------------|--------------|---------------------------|
| Source reachable / authenticated | `healthy` | reset to 0 | cleared | unchanged |
| Source unreachable / auth refused | 1–2 → `healthy`, 3–9 → `degraded`, 10+ → `failed`; an already-`failed` connector stays `failed` | +1, atomically in PostgreSQL | set | unchanged |
| Deterministic configuration fault (valid `credential_ref`, expected secret absent) | `failed` immediately | **unchanged** | set | unchanged |
| Clean sync cycle completed | unchanged | unchanged | unchanged | advanced |
| Blocked by state, overlap skip, cancellation, Vault outage, downstream ingest failure | unchanged | unchanged | unchanged | unchanged |

A deterministic configuration fault is `failed` at once WITHOUT feeding the connectivity streak:
`consecutive_failures` means "the source keeps refusing us", and a connector whose secret is absent
never contacted a source. Three retries cannot learn anything new about a missing credential, so
waiting for the threshold would hide a definitively unusable connector behind a healthy badge.

A CLEAN sync — reached the source, ran the model loop, no failed records — advances
`last_successful_sync_at` even when zero records changed, every record was a duplicate, and zero
events were dispatched. The timestamp must never depend on event volume: "nothing changed upstream"
is the ordinary healthy state of a working connector.

**Health is OBSERVABILITY ONLY.** It is never an input to authentication, authorization, connector
eligibility, configuration verification, source identity or scheduler admission, and no verification
outcome changes it. `updated_at` moves when health is written (the V007 trigger) and is DESCRIPTIVE:
it is not a concurrency token, and configuration concurrency is decided by `configuration_revision`,
which no health write touches.

### The health persistence port

Connector execution persists health through ONE narrow capability, `IConnectorHealthWriter`, with
four deliberately distinct observations:

| Method | Records |
|--------|---------|
| `RecordSourceReachableAsync` | The source answered and authenticated |
| `RecordSourceUnreachableAsync` | The source could not be reached or refused authentication |
| `RecordConfigurationFaultAsync` | A deterministic configuration/credential fault |
| `RecordSuccessfulSyncAsync` | A clean sync cycle completed |

No `ConnectorRecord` crosses that boundary, in either direction, and each statement names only health
columns.

**Why a narrow port rather than the connector repository.** Health used to be persisted by mutating
an in-memory `ConnectorRecord` and calling `IConnectorRepository.UpdateAsync`, whose statement names
twenty-two columns. Every health observation therefore rewrote `ues_mapping`, `credential_ref`,
`enabled`, `retry_policy` and the rest from a record read at some earlier moment, silently reverting
anything that changed in between. Two concrete defects followed: a runtime hint patched by
`TryPatchGenericRuntimeHintAsync` was ERASED by the health write a few lines later in the same
operation, and a concurrent Manage edit was reverted by whichever connector run finished next.

Neither was a bug in the health RULES, so no amount of care at the call sites would have fixed it —
which is why the correction is a port and not a more careful caller. "Remember not to use
`UpdateAsync` for health" is a convention, and a convention cannot be enforced by a compiler.

The failure counter is incremented INSIDE PostgreSQL, with the threshold evaluated in the same
statement, so two concurrent failures for one connector cannot lose an increment. A read-then-write
counter in C# would read the same value twice and store one increment, and would pass every
single-threaded test written for it.

A health write whose predicate matches no row reports "not applied" and is never an operation
failure. It cannot distinguish a missing connector from another tenant's from a disabled one — a
statement matching zero rows returns zero rows — and does not need to: tenant existence and access
were decided upstream, and lifecycle belongs to the control plane.

---

## Connector Invariants

1. **Publish only to `orqentra.raw.events.*`** — never to normalized, AI, or delivery topics.
2. **Credentials retrieved from Vault at runtime** — never cached in memory beyond the current request.
3. **Implement `test_connection`** — validates credentials and reachability without producing events.
4. **Event types must be declared** before events of that type are accepted by `orqentra-validate`.
5. **Unique fields go in `payload`** — the UES envelope fields are fixed for all connectors.

---

## Transport Modes

### Polling

```
Timer fires every {polling_interval_sec}
  → Retrieve new records from source API (incremental where supported)
  → Map each record to a RAW connector event with a TYPED, source-specific mapper
  → Claim the source version durably (connector-owned idempotency key)
  → POST the raw event to orqentra-ingest
  → orqentra-ingest stamps event_id + source_idempotency_key and publishes it
  → validate → resolve → classify → enrich produce the final Universal Event
```

**Two corrections to the shape above, both current production truth.** Mapping is CODE-DRIVEN and
source-specific: `ues_mapping` remains stored registration metadata that execution does not consume,
and there is no mapping interpreter. And a connector does NOT attach `source_idempotency_key` — the
ingest boundary derives its own from the submitted event. A connector's OWN idempotency key is a
separate, connector-side concept: it names a source VERSION and backs the dispatch claim that makes
re-delivery safe. The two are different mechanisms and are never conflated.

**A timer is not implied.** This is the shape of a polling connector's cycle; whether anything schedules
it is a separate capability. Business Central S5 runs exactly this cycle, manually triggered, with no
scheduler.

### Webhook

```
Source system sends HMAC-signed HTTP POST to:
  https://webhooks.{region}.orqentraiq.io/v1/connectors/{connector_id}

orqentra-ingest:
  → Validates HMAC signature
  → Maps payload to UES
  → Publishes to raw.events
```

### gRPC Stream (Native Agent only)

```
Native Agent (Go binary, mTLS) opens bidirectional gRPC stream to orqentra-ingest
  → Streams events continuously
  → Backpressure managed at gRPC layer
  → mTLS certificate validated per agent registration
```

---

## Event Type Contract Declaration

Each event type must declare:

```json
{
  "event_type": "inventory_threshold",
  "default_category": "operational",
  "default_subcategory": "inventory",
  "default_severity": "warning",
  "default_ai_tags": ["inventory_risk"]
}
```

Events of types not in this list are rejected by `orqentra-validate` with `CONNECTOR_UNKNOWN_EVENT_TYPE`, recorded on the canonical pipeline DLQ (`orqentra.dlq.pipeline`) with closed operational logging — no connector sync-log write (approved D2). *(Earlier wording said "and written to the connector sync log"; superseded by D2.)*

> **Current state:** the sentence above is the TARGET. Validate/classify event-type enforcement is **not live**;
> today declarations are enforced at registration only. Before enforcement can be switched on, stored
> declarations must pass the read-only preflight — see **Event-type declaration preflight — read-only operator
> tool** at the end of this document.

---

## Generic Execution Contract (Phase A — implemented)

The framework fields above describe what a connector *is*. This section describes what a connector
can be *asked to do*, independent of source system. Implemented in
`services/orqentra-api/src/OrqentraApi/Connectors/Framework/`.

```
IConnectorAdapter                      generic execution surface
        ↑
OdooConnectorAdapter                   thin translation layer (reference adapter)
        │
        ├── OdooConnectorService       test connection, sync, config, history
        ├── OdooDiscoveryService       discovery, sync plan
        └── OdooBackfillService        backfill / rebuild events
```

### Adapter responsibility

An adapter exposes five operations — `TestConnectionAsync`, `DiscoverAsync`, `SyncAsync`,
`BackfillAsync`, `GetHealthAsync` — and declares which of them it genuinely implements. It owns
translation between the generic contract and its source system, and nothing else. It does not own
persistence, transport, or UES mapping.

### Capabilities

`ConnectorCapabilities` is a declared set, not an aspiration: `TestConnection`, `Discovery`, `Sync`,
`IncrementalSync`, `Backfill`, `Polling`, `Webhook`, `GrpcStreaming`. An operation whose capability
is not declared throws `ConnectorOperationNotSupportedException`. It never returns an empty success,
because a silent no-op is indistinguishable from "there was nothing to do".

A capability declared but not implemented also throws, naming the adapter — that combination is a
wiring bug, not a source-system limitation, and is reported as such.

Health is not capability-gated. Every connector has health.

**Capabilities are EXECUTION truth; registration metadata is declared separately (Business Central
S1).** `Polling` means scheduled/timer-driven execution exists — not that a connector's data is
pulled. Which `transport_mode` and `auth_method` values describe a connector truthfully is declared by
the descriptor's optional `SupportedTransportModes` / `SupportedAuthMethods` sets, which registration
validates against. A pull-based adapter with no scheduler therefore registers `transport_mode =
polling` while declaring neither `Polling` nor `Sync` until the slices implementing them ship. See
"Registration consistency" below and the Business Central S1 section.

### Multi-tenant AND multi-connector — the three identities

Orqentra is multi-tenant *and* multi-connector. One organization holds many connector INSTANCES at
once, **including several instances of the same source system**:

```
Organization A
    ├── Odoo Main            source_system = odoo
    ├── Odoo Subsidiary      source_system = odoo      ← same adapter type, different instance
    ├── WinCC Factory 1      source_system = wincc
    ├── WinCC Factory 2      source_system = wincc
    └── Slack Workspace A    source_system = slack
```

Three separate identities, never conflated:

| Field | Means |
|---|---|
| `connectors.id` | unique **connector-instance** identity — what a request is about |
| `organization_id` | tenant ownership — who may see it |
| `source_system` | **adapter type / implementation** — which code executes it |
| `credential_ref` | that **instance's own** credentials |

> **`source_system` is NOT a connector-instance identifier.** There is no
> `UNIQUE (organization_id, source_system)` constraint and no equivalent application validation, and
> none may be added. **No unique constraint or index on `connectors` may contain `source_system`.**
> `connectors.id` is the globally unique instance identity. V038 adds one further unique index,
> `connectors_organization_id_id_key` on `(organization_id, id)`, **solely** as a tenant-safe
> composite foreign-key target; it adds no business uniqueness because `id` is already unique.
> `idx_connectors_source_system` on `(organization_id, source_system)` is a **non-unique lookup
> index**, and adding `UNIQUE` to it would silently make the multi-instance model impossible.
> `ConnectorLookupRlsTests.Schema_DoesNotConstrainOrganizationPlusSourceSystemToBeUnique` pins this
> against the real database.

Instances sharing an adapter type share **implementation only**. Credentials, configuration, state,
checkpoints, sync runs, health, discovery state, backfill state, rate-limit state and audit trail
all remain per-instance.

The **adapter registry is global application metadata**; **connector instances are tenant-owned
resources**. Instance or tenant state must never be stored in the registry — the organization
arrives per call in a `ConnectorExecutionContext`, and the registry maps source system → adapter
and nothing else.

```
connector instance (by connector.id)
    → its persisted source_system
    → registered adapter (shared, stateless)
```

### Canonical connector identity

`connectors.source_system` is the runtime adapter identity. For Odoo the canonical persisted value
is exactly `odoo`.

Matching is **exact, ordinal, case-sensitive**, with **no normalization of any kind**:

| Value | Result |
|---|---|
| `odoo` | valid |
| `Odoo`, `ODOO` | invalid |
| `odoo·` (trailing space), `·odoo` (leading space) | invalid |
| `sap`, `unknown`, empty, whitespace | invalid (no adapter registered) |

Invalid input is **rejected, never repaired**. Trimming or lower-casing would persist a value the
caller never sent and — worse — could create a record that `OdooConnectorService`,
`OdooBackfillService` and `OdooSchedulerService` cannot find, since all three match with
`SourceSystem == "odoo"`. A rejected registration is recoverable; a silently rewritten identity is a
connector that looks registered and never runs.

No names are reserved for future adapters. A source system becomes valid the moment its adapter is
registered, and not before.

### Registry-backed registration validation

`ConnectorService.RegisterAsync` validates `source_system` against the registered adapter identities
**before** any connector row is written. That method is the only caller of
`IConnectorRepository.CreateAsync` in the service, so this covers every normal application write
path — not just the HTTP controller.

Rejection surfaces through the existing convention: `ValidationException` → **422
`VALIDATION_ERROR`** in the standard response envelope. No new error style is introduced.

**No database CHECK constraint.** Registered adapters are extensible application capabilities;
requiring a Flyway migration to add a connector would couple plugin registration to schema change.
Validation therefore lives at the application write boundary. Phase B changes no schema — Flyway
stays at **V034**.

**`source_system` is immutable.** `UpdateConnectorRequest` has never exposed it and
`ConnectorService.UpdateAsync` never assigns it. Phase B preserves that rather than adding
mutation: re-pointing a configured connector at a different source system would leave its
`credential_ref`, `ues_mapping` and accumulated `odoo_*` sync state describing a system it no longer
talks to.

### Registration consistency (Business Central S1)

After the identity check, `ConnectorService` validates every client-supplied field that DESCRIBES the
connector against the descriptor of the adapter that identity selects — generically, with no
source-system branch:

| Field | Rule | Path |
|---|---|---|
| `connector_type` | must equal `Descriptor.ConnectorType` exactly | registration (not updatable) |
| `auth_method` | must be in `Descriptor.SupportedAuthMethods`; null set = unchecked | registration + supplied updates |
| `transport_mode` | must be in `Descriptor.SupportedTransportModes`; null set = unchecked | registration + supplied updates |
| `backfill_supported` | `true` requires the LIVE `Backfill` capability | registration + supplied updates |
| `incremental_sync_supported` | `true` requires the LIVE `IncrementalSync` capability | registration + supplied updates |

The update path judges supplied fields only, and checks `auth_method` / `transport_mode` against the
shared contract vocabulary first — `UpdateConnectorRequest` cannot carry `[AllowedValues]`, so before
this an unknown `transport_mode` reached the database CHECK as a 500 and an unknown `auth_method` was
stored. Every refusal is `ValidationException` → 422 `VALIDATION_ERROR`, naming fields and accepted
values, never the submitted value. Odoo leaves both registration sets null, so only a connector_type
mismatch or a contract-invalid value changes its outcome.

### Adapter resolution

- `Resolve(sourceSystem)` → adapter, or `ConnectorAdapterNotFoundException`. There is no default
  adapter and no fallback.
- `TryResolve(...)` / `Supports(...)` → the non-throwing query forms. `Supports` is what
  registration validation uses, so an unsupported identity is ordinary invalid input rather than a
  caught exception.
- `RegisteredIdentities` → what is registered, for diagnostics and validation messages.
- Two adapters claiming one identity → `ConnectorAdapterRegistrationException`, so dispatch never
  depends on DI ordering.
- The registry holds adapters only: no organization state, no credentials, no connector-instance
  state.

### Generic capability endpoint (Phase B)

```
GET /v1/connectors/{connectorId}/capabilities
```

The first API consumer of the resolver. **Read-only metadata — it executes nothing.**

**Tenant resolution order is the security property:**

```
authenticated JWT
   → organization from the validated 'org' claim (never from query/body)
   → load connector by (connectorId, organization)   ← tenant scope FIRST
   → read persisted connector.source_system
   → resolve exact registered adapter
   → return capabilities
```

The inverse order — resolve globally by id, then check ownership — would leak the existence and
source system of another tenant's connector, so it is never done. A connector belonging to another
organization is **indistinguishable** from one that does not exist: both return 404 `NOT_FOUND`,
matching `GET /v1/connectors/{id}`.

Response (capability list derived from the `ConnectorCapabilities` flags, not a second truth source):

```json
{
  "connector_id": "…",
  "source_system": "odoo",
  "connector_type": "erp",
  "capabilities": ["backfill", "discovery", "incremental_sync", "polling", "sync", "test_connection"]
}
```

Odoo lists exactly the six capabilities it implements; `webhook` and `grpc_streaming` simply do not
appear. No implementation class name is exposed.

**Capabilities never access Vault.** They come from the adapter descriptor. Nothing on this path
constructs or calls `ISecretStore` — proven by a test that swaps in an `ISecretStore` which throws
on every member and asserts the request still returns 200.

**No side effects:** zero sync runs, zero discovery, zero backfills, zero raw events, zero
ClickHouse writes, zero Vault reads, zero connector mutation.

### Unsupported persisted source systems

A connector row whose `source_system` has no registered adapter (legacy data, or an adapter that was
removed) is **not hidden and not reinterpreted**:

- `GET /v1/connectors` and `GET /v1/connectors/{id}` still return it — the control plane must be
  able to see misconfigured connectors.
- `GET /v1/connectors/{id}/capabilities` fails explicitly with **409 `UNSUPPORTED_CONNECTOR_SOURCE`**.
- The row is never automatically modified.

### Generic instance-addressed execution routes (Phase C2 — implemented)

```
POST /v1/connectors/{connectorId}/test-connection
POST /v1/connectors/{connectorId}/discovery
POST /v1/connectors/{connectorId}/sync
POST /v1/connectors/{connectorId}/backfill
```

Source-agnostic by construction — `ConnectorExecutionController` contains no `source_system`
branching; dispatch belongs to `IConnectorAdapterResolver`. These are the routes a multi-instance
tenant uses to address "Odoo Lebanon" versus "Odoo UAE"; the legacy id-less routes can only ever
serve a sole instance.

**Resolution order (the security property):**

```
validated JWT  → organization
  → connector loaded by (connectorId, organization)   ← tenant scope FIRST
  → that connector's persisted source_system
  → adapter from the resolver
  → ConnectorExecutionContext(org, connectorId, actor)
  → adapter operation
```

Reversing this — resolving an adapter, or looking a connector up globally, before proving ownership
— would leak another tenant's connector existence, source system and capabilities. A cross-tenant
connector id is **indistinguishable** from a non-existent one: both 404 `NOT_FOUND`, and nothing
runs afterwards (no adapter constructed, no credential read, no state touched).

**Who chooses what:**

| Identity | Source | Client can set it? |
|---|---|---|
| `organization_id` | validated JWT `org` claim | never |
| `connector_id` | the **route** | yes — the only client choice |
| `source_system` | the persisted connector row | never |
| actor (audit) | authenticated principal's `sub` claim | never |

No request body carries organization, connector, source system or actor. `sync` takes no body at
all: the generic sync contract's only field is the trigger, and an API-invoked sync is by definition
`Manual` — `scheduled` belongs to the poller and must not be claimable by a client, since sync
history uses it to distinguish automated from user-initiated runs.

**Capability gating** is enforced by the adapter itself (`ConnectorAdapterBase`), the single source
of truth. Controllers duplicate no capability constants. An operation an adapter does not declare
throws `ConnectorOperationNotSupportedException` → **422 `CONNECTOR_OPERATION_NOT_SUPPORTED`** — it
never returns success, silently no-ops, or falls back to another adapter's behaviour.

**Results are generic.** `OdooTestResult`, `OdooDiscoverySnapshot`, `OdooSyncResult` and
`OdooBackfillResult` are never returned from these routes; they project onto the Phase A outcome
contracts. Odoo-specific richness (per-model breakdowns, `api_mode`, sync plans) stays available
through the legacy `/v1/connectors/odoo/*` routes, which are unchanged. No metric is invented to
make results look symmetrical, and there is no untyped `Dictionary<string, object>` escape hatch.

**Existing protections are preserved, not bypassed.** The adapter delegates to the same services,
so the per-connector sync overlap guard and the atomic idempotency claim still apply — the generic
route adds no path around them. Events still reach the platform through the orqentra-ingest API; no
adapter or controller publishes to Kafka directly.

**Three distinct surfaces, deliberately not merged:**

| Route | Answers |
|---|---|
| `GET /v1/connectors/{id}/health` | control-plane health of that connector instance |
| `GET /v1/connectors/{id}/capabilities` | what its adapter *can* do |
| `POST /v1/connectors/{id}/{operation}` | actually *do* it |

### Configuration architecture (Phase D1 — contracts implemented, nothing persisted yet)

Execution is generic; configuration is not yet. D1 introduces the contracts that describe **what
configuration an adapter requires**, without storing or changing any tenant value.

**Three separate concepts, never merged:**

| Concept | Scope | Contains |
|---|---|---|
| `ConnectorConfigurationDefinition` | global, per adapter TYPE | field metadata only — no tenant, no values, no secrets |
| `ConnectorConfigurationDocument` | one connector INSTANCE | non-secret values |
| `ConnectorSecretFieldInput` / `…State` | one connector INSTANCE | secret intent in / configured-state out |

`IConnectorConfigurationProvider` is **separate from `IConnectorAdapter`**: execution and
configuration are different responsibilities with different lifetimes (adapters are scoped and
delegate to per-request services; definitions are immutable global metadata registered as
**singletons**). A provider is **optional** — an adapter with no configurable fields simply has
none, and that absence *is* the signal. **There is deliberately no `ConnectorCapabilities.Configure`
flag**, which would be a second truth source able to contradict reality.

Providers resolve on the **same canonical identity as adapters** — `source_system`, exact and
ordinal (Phase B) — via a separate `IConnectorConfigurationProviderResolver`. One identity model,
two lookups; not two competing registries. Duplicate identities, and a provider whose declared
identity disagrees with its own definition, both fail deterministically at construction.

**Secrets.** Secrecy is a *characteristic* (`Secret = true`) of an ordinary field, not a separate
type — every secret Orqentra handles is a scalar string, and a distinct type would duplicate every
constraint rule while implying secrets are a different kind of data rather than ordinary data with
different handling.

- **Write:** explicit `Retain` / `Set` / `Clear`. Omitted means retain. An empty value is
  **rejected**, never reinterpreted as a clear — a blanked form field must not delete a working
  credential. A required secret cannot be cleared.
- **Read:** `{ key, configured: true }`. `ConnectorSecretFieldState` has **no value property and
  must never gain one** — asserted by reflection. This generalizes the `credentials_configured`
  boolean the dashboard already relies on.
- A definition **cannot declare a plaintext default on a secret field** (rejected at construction):
  definitions are public metadata.

**Validation runs in layers, deliberately not collapsed:**

1. document structure — keys known, no duplicates, secrets not sent as values
2. field definition — declared type matches, constraints hold, required present
3. adapter semantics — cross-field rules only the adapter knows
4. **test-connection — a separate operation, never part of validation**

Collapsing 1–3 into 4 would make a typo indistinguishable from an outage, cost a network round trip
per check, and make it impossible to validate before credentials exist. Every problem is reported at
once, and **no validation message ever contains a field value** — only keys — so errors are safe to
log and return.

**Unknown fields are rejected, not ignored.** Silently dropping `databse` would leave the caller
believing a value was saved and would let a renamed field vanish exactly when schema versioning most
needs to be visible. **Defaults are server-owned and authoritative**, not UI hints, so every caller
behaves identically.

**Four version-ish concepts that are NOT interchangeable:**

| Concept | Meaning | State |
|---|---|---|
| `SchemaVersion` | version of the adapter's definition FORMAT | implemented (Odoo = 1) |
| source product version | e.g. Odoo `17.0` — what `connectors.version` holds | existing, **must not be repurposed** |
| `configuration_revision` | revision of one instance's config + secrets | design only |
| `verified_configuration_revision` | revision that last passed verification | design only |

Health is **not** verification, and enable eligibility must never key on `health == healthy`.

**Odoo is the first consumer, describing only.** `OdooConfigurationProvider` declares
`url`, `database`, `username`, `api_key` (secret), `api_mode`, `timezone`, `date_format` — every
value taken from audited production code. It deliberately **excludes `detected_api_mode` and
`detected_odoo_version`**: those are discovery output written by the system, not operator
configuration, and including them would recreate inside the new framework exactly the
configuration/runtime-state conflation the audit identified. A structural test enforces the exclusion.

### Configuration persistence and revision semantics (Phase D2 — implemented, V035)

D1 described configuration; **D2 gives it somewhere to live**, plus the concurrency and
verification semantics the connector lifecycle will later depend on. `V035` adds four columns to
`connectors` — 1:1 with a connector, inheriting its RLS automatically, and avoiding a join on every
execution path.

```
configuration                   JSONB   NOT NULL DEFAULT '{}'::jsonb
configuration_schema_version    INTEGER NULL
configuration_revision          BIGINT  NOT NULL DEFAULT 0
verified_configuration_revision BIGINT  NULL
```

#### Four different things, deliberately not three

| Value | Meaning |
|---|---|
| `connectors.version` | Source/product version, e.g. Odoo `"17.0"`. **Never repurposed.** |
| `configuration_schema_version` | Version of the **adapter's configuration definition** |
| `configuration_revision` | Monotonic **epoch** / optimistic-concurrency token for this instance |
| `verified_configuration_revision` | The **exact** epoch that most recently passed verification |

#### The epoch is a change token, not a change count

`configuration_revision` advances on an accepted configuration write **and before a secret mutation
is attempted**. A failed downstream secret write therefore consumes an epoch without the effective
secret changing. **Gaps are expected and are not corruption** — the epoch answers "is this still the
configuration you were looking at?", never "how many times has this changed?".

Revision `0` means *generic configuration persistence is not yet authoritative for this connector*.
It does **not** mean unconfigured: the live Odoo connector sits at revision 0 and works. The domain
model names this `HasGenericConfiguration`, never `Unconfigured`.

#### Six database constraints

| Constraint | Rejects |
|---|---|
| `connectors_configuration_is_object` | array / scalar / JSON-null document roots |
| `connectors_configuration_schema_version_positive` | schema version `0` or negative |
| `connectors_configuration_revision_non_negative` | negative epoch |
| `connectors_configuration_revision_has_schema` | adopted configuration whose schema is unknown |
| `connectors_configuration_without_schema_is_empty` | a **non-empty** document with no schema version |
| `connectors_verified_revision_range` | verified `= 0`, or verified **>** current epoch |

The biconditional `revision = 0 ⟺ schema IS NULL` was considered and **rejected**: it would forbid
`{...} / schema 1 / revision 0`, the approved shape for a future D5 read-comparison state where the
document is populated but not yet authoritative. The two one-directional constraints above block
the genuinely dangerous state — *stored configuration nobody can interpret* — without trapping it.

#### Compare-and-set, in SQL, never in application memory

Three primitives on `IConnectorConfigurationRepository`, each **one statement**:

| Operation | Advances epoch | Touches document | Touches verified |
|---|---|---|---|
| `TryReplaceConfigurationAsync` | yes | yes | **no** |
| `TryAdvanceConfigurationRevisionAsync` (secret-only, D3's future consumer) | yes | no | no |
| `TryMarkConfigurationVerifiedAsync` | no | no | yes |

No method accepts a revision to *store* — callers supply the revision they **expect**, and
PostgreSQL computes `configuration_revision + 1` inside the same UPDATE that checks it. The
read-then-write race is not merely discouraged; it is inexpressible through this interface.

**Verification goes stale by derivation, not by erasure.** A configuration write leaves
`verified_configuration_revision` alone, so `10 == 11` simply stops being true. The record of what
was last proven good survives, which is useful for support and costs nothing.

#### The stale-verification race, and why it is impossible

```
epoch 7  -> test-connection starts
         -> configuration changes, epoch becomes 8
         -> the old (epoch-7) test succeeds
         -> WHERE configuration_revision = 7  matches nothing
```

The only value the verification statement can assign is the epoch that was **tested**, and it can
assign it only while that epoch is still stored. `verified_configuration_revision = 8` is not
avoided by checking first — it is unreachable. A stale result is **discarded**, never retried
against the new epoch: a network test against epoch 7 says nothing about epoch 8.

Outcome vocabulary keeps the two zero-row cases apart, because the correct response is opposite:

- `RevisionConflict` → re-read and re-apply the intent.
- `VerificationStale` → **discard** the verification result.

#### Secret-before-or-after: the locked D3 ordering

PostgreSQL and Vault cannot share a transaction, so one commits first. The approved order is:

1. CAS-advance the epoch in PostgreSQL
2. prior verification is now stale
3. attempt the Vault mutation
4. on Vault failure the operation fails, the epoch stays advanced, the connector stays
   conservatively **unverified**

The reverse order has a fatal case — Vault changes, the epoch advance fails, and
`verified == revision` still holds, **falsely certifying a credential nobody tested**. The chosen
order guarantees that *secret changed* ⟹ *epoch advanced* ⟹ *prior verification is not current*,
under every partial failure. The cost is a false "needs re-verification", which is the safe
direction. **Do not reverse this.**

#### Health is still not verification

`health_status` is unrelated to all four columns and must never be read as evidence that
configuration was verified. `ConnectorConfigurationState` deliberately excludes it, along with
`Enabled`, `CredentialRef`, and `IsSchemaCurrent` (which needs the provider and belongs above
persistence).

#### Legacy Odoo is dormant, not migrated

After V035 the existing Odoo connector holds exactly `{}` / `NULL` / `0` / `NULL`, and continues to
run entirely on `ues_mapping["_odoo_config"]` plus its Vault credential. **V035 contains no DML** —
no backfill, no `_odoo_config` copy, no `credential_ref` change, no index, no `GRANT`, no RLS
change. `ConnectorRecord`, `SelectBase`, `BindAll`, the INSERT and the ordinary `UpdateAsync` all
name their columns explicitly and none of them names a configuration column, so generic connector
CRUD is *structurally* unable to mutate configuration state. A regression suite enforces this.

`orqentra_api`'s privileges are **table-level** with no column-level ACL, so the new columns are
covered automatically: V035 required no grant change, and `orqentra_iam` gained nothing.

#### V035 is frozen

V035 has been applied to real development. **It is never edited again.** Any SQL correction is
`V036` after approval — the same rule that governs V033 and V034.

#### Phase D2 limitations

- **No runtime consumer.** Nothing in production calls these primitives yet; they exist, are
  tested, and are dormant.
- **No Vault writes.** `TryAdvanceConfigurationRevisionAsync` is the persistence half of a future
  secret mutation only. D3 wires it.
- **No HTTP.** Conditional-write semantics (fail-closed, likely `If-Match`/`ETag`) are D4's
  decision; persistence takes a plain `long expectedRevision` and is compatible with either shape.
- **`updated_at` moves on a verification write**, because the `set_updated_at` trigger treats it as
  the state mutation it is. Accepted; the trigger is unchanged.
- **Lifecycle defects untouched** — `RegisterAsync` defaulting `Enabled=true`, `ConfigureAsync`
  asserting healthy without testing, enable-before-verification, and scheduler enable eligibility
  all remain for a later phase. D2 only builds the foundation they need.

### Phase D1 limitations

- **Persistence arrived in D2 (V035).** At D1 nothing was stored and Flyway was at V034.
- **No Vault wiring.** Secret contracts are defined; routing them to `ISecretStore` is D3.
- **No generic configuration API route.** That is D4.
- **Odoo runtime is unchanged** — it still reads and writes `ues_mapping["_odoo_config"]` plus the
  Vault `api_key`, and `POST /v1/connectors/odoo/configure` is untouched. Migration is D5.
- `_odoo_config` remains **temporary legacy compatibility metadata**, protected by D0 and scheduled
  for removal at D5. It is not part of the new model.
- **No lifecycle change.** Enable-without-configuration and `configure` asserting untested health
  remain known defects for a later phase.
- **No frontend at Phase C.** The generic schema-driven connector shell shipped in D5-B; D6
  added the adapter-component registry. See *Frontend* below.
- **Scalar secrets only.** Binary/large artifacts (certificates, private keys, service-account
  files) need a future secure-artifact concept — `ISecretStore` is string-only. Interactive OAuth
  needs a future authentication-flow design. Neither is pretended to be solved by a scalar field.

### Phase C2 limitations

- **No generic configure route.** Connector configuration schemas differ substantially between
  source systems (Odoo vs WinCC vs Slack), and forcing them into one DTO now would bake in the
  wrong shape. Configuration stays source-specific until designed properly.
- **No frontend integration.** The dashboard is not wired to these routes.
- **No second connector.** `odoo` remains the only registered adapter, so "source-agnostic" is
  proven structurally (no branching, resolver-driven dispatch) rather than by a second adapter.
  *(Phase C2-era statement, SUPERSEDED: Business Central S1 registers a second adapter — see the
  final section.)*
- **Legacy `/v1/connectors/odoo/*` routes remain** and are unchanged: sole-instance tenants keep
  working; multi-instance tenants get 409 `AMBIGUOUS_CONNECTOR_INSTANCE` and should use the generic
  routes above.

### Phase B limitations — what this still does NOT provide

- **No generic execution.** There is no generic test-connection, sync, discovery, backfill or
  configure route. Those are Phase C. `/v1/connectors/odoo/*` remains the only execution surface and
  is untouched.
- **No generic frontend.** The dashboard's connector screens remain Odoo-specific.
- **No second connector.** `odoo` is still the only registered adapter identity. *(Phase B-era
  statement, SUPERSEDED by Business Central S1 — see the final section.)*

> **KNOWN GAP — the Odoo EXECUTION layer is still single-instance.**
> `OdooConnectorService.GetConnectorAsync` and `OdooBackfillService.GetOdooConnectorAsync` both
> resolve a tenant's connector with `ListByOrgAsync(org).FirstOrDefault(c => c.SourceSystem ==
> "odoo")` — i.e. by adapter TYPE, arbitrarily picking one when an organization owns several Odoo
> instances. This predates Phase A and Phase B and is untouched by them (Phase B may not modify the
> Odoo services), and it does not affect the framework layer: registration, adapter resolution and
> the capabilities route are all correctly instance-scoped by `connector.id`. But it means the
> product cannot yet correctly OPERATE two Odoo instances in one organization even though it can
> register and describe them. Closing this — threading `connectorId` through the Odoo execution
> entry points instead of re-deriving "the org's Odoo connector" — belongs to the phase that adds
> generic execution.
- Everything listed under "Phase A limitations" below that Phase B did not change still applies:
  no generic persistence, no data-driven mapping, no cursor/checkpoint.

### Tenant context

Every operation takes a `ConnectorExecutionContext` carrying `OrganizationId`. That value must come
from an already-trusted source — a validated JWT `org` claim via `HttpContext.RequireOrganizationId()`,
or a trusted internal execution context. It must never be model-bound from a request body; the type
carries no binding attributes and is not part of any public request DTO. An empty organization throws.

There is no all-tenant execution path, and the framework offers no route around the cross-tenant
scheduler fence on `ListAllEnabledBySourceSystemAsync`.

### Credential boundary

Adapters receive tenant and connector identity — never credentials. Secrets are resolved inside the
adapter's own services through `connectors.credential_ref` → `ISecretStore` → Vault. No generic
contract carries a plaintext credential field, enforced by reflection in
`ConnectorContractSafetyTests`.

### Raw-event invariant

Unchanged and non-negotiable: adapters publish through the orqentra-ingest raw-event API. No adapter
produces to Kafka directly, writes ClickHouse, or bypasses UES validation. The Odoo adapter's only
constructor dependencies are the three Odoo services, so it has no independent path to either.

### Phase A limitations — what Phase A did NOT provide

(Phase B has since added registry-backed identity validation and the read-only capabilities route
documented above. Everything else below still stands.)

- **No generic persistence.** The `odoo_*` state/sync/discovery tables are unchanged and still
  Odoo-specific. Generic connector state comes after the abstraction is proven.
- **No generic EXECUTION routes.** `/v1/connectors/odoo/*` remains the only execution surface and
  still returns the rich Odoo DTOs by calling the Odoo services directly, bypassing the adapter
  entirely.
- **No generic frontend.** The dashboard's connector screens remain Odoo-specific.
- **No data-driven mapping.** `event_type_definitions` and `ues_mapping` remain metadata/contracts;
  Odoo mapping stays code-driven. There is no DSL or interpreter.
- **No second connector.** The contract is proven against Odoo alone. *(Phase A-era statement,
  SUPERSEDED by Business Central S1 — see the final section.)*
- **No cursor/checkpoint and no sync time range.** Deliberately omitted: the only existing adapter
  dedups on `(record id, write_date)` rather than a cursor, and takes no time range on sync. Backfill
  does take a time range, because that is genuinely supported.

---

## UES Field Mapping Example (Odoo)

```json
{
  "inventory_threshold": {
    "event_time":       "$.write_date",
    "source_raw":       "$.product_id.name",
    "department":       "$.location_id.name",
    "payload.metric":   "virtual_available",
    "payload.value":    "$.virtual_available",
    "payload.threshold":"$.reordering_id.product_min_qty",
    "payload.unit":     "units"
  }
}
```

Fields not in the mapping fall into the generic `payload` object.

---

## Phase D3 — Secret-mutation coordination (V036)

**Status: implemented, dormant.** No HTTP route reaches the secret-routing service, and the live
Odoo connector is structurally excluded from it.

### The race V035 could not express

Advancing the configuration epoch before mutating Vault correctly invalidates the *previous*
verification. But it publishes a *new* epoch whose secret material has not been written yet — and
that epoch is immediately verifiable:

```
revision 10 / verified 10 / vault = S_old
  writer   : CAS 10 -> 11              (verified 10 is now stale — correct so far)
  verifier : reads revision 11, reads vault -> still S_old
  verifier : test succeeds (a real Odoo round trip takes ~5 seconds)
  verifier : CAS marks verified = 11
  writer   : Vault PATCH -> S_new
FINAL: revision 11 / verified 11 / vault = S_new
       but epoch 11 was verified against S_old.
```

No ordering of two independent writes fixes this, because the hazard is a *third* concurrent actor.
The epoch is a token for **which configuration**, not for whether that configuration's material has
settled.

### The mechanism

`pending_secret_mutation_id` is claimed in the **same UPDATE** that advances the epoch. A verifier
that can see epoch 11 therefore necessarily sees the marker — they are one row version. Verification
and configuration writes both require the marker to be `NULL`.

That atomicity is the whole design. Split the epoch advance and the marker claim into two statements
and the window reopens.

### The three primitives

| Operation | Requires | Effect |
|---|---|---|
| `TryBeginSecretMutationAsync` | epoch + schema match, epoch > 0, marker NULL | epoch +1 **and** marker claimed, atomically |
| `TryCompleteSecretMutationAsync` | epoch matches **and** operation id owns the marker | marker cleared |
| `TryMarkConfigurationVerifiedAsync` | epoch + schema match **and marker NULL** | verified = the epoch actually tested |

The D2 `TryAdvanceConfigurationRevisionAsync` primitive was **removed**: advancing an epoch without
claiming a marker is the unsafe half of a secret mutation, and leaving it callable was a footgun.

There is no force-clear anywhere. Completion requires both the epoch and the operation id, so a
stale retry cannot unblock a connector whose epoch has moved, and no operation can clear another's
marker.

### A stuck marker is the safe failure

Vault failures are classified conservatively into `DefinitelyRejected` (Vault provably applied
nothing — 400/403/404/405/412) and `OutcomeUnknown` (**everything else**, including every 5xx and
every timeout).

- **Definitely rejected** → the live attempt may release its own marker. The epoch stays consumed;
  a gap is expected and harmless.
- **Outcome unknown** → the marker **stays set**. The connector is blocked for configuration writes,
  further mutations and verification until the mutation is resolved deliberately.

Nothing clears a marker on a timer, on restart, or because Vault became reachable again. A
client-side timeout is not evidence that the server did not apply the request.
`pending_secret_mutation_started_at` is **diagnostic only** — age is not a fencing primitive.

Safe recovery/fencing is deliberately out of scope and must be designed before any generic
configuration HTTP surface exists.

### Batch secret routing

`ISecretStore.ApplySecretChangesAsync` applies every field change in **one** KV v2 merge-patch:
`Set` writes a value, `Clear` passes null (RFC 7386 removal), and `Retain` is dropped at the
boundary so it never reaches Vault at all. One configuration request becomes one epoch, one marker
and one Vault patch — never one call per field.

The field-scoped `DeleteSecretAsync` was **removed**. It ignored the field name and soft-deleted the
entire version at the path, and the runtime Vault policy grants no `delete` capability regardless.
Proven against a real Vault under the restricted runtime policy: merge-patch null removes exactly
one field, a clear-only batch against an absent path writes nothing, and a direct delete still
returns 403.

### Generic adoption gate

Secret routing requires `configuration_revision > 0` **and** a schema version matching the
provider's current one. The live Odoo connector is `{} / NULL / 0 / NULL` and is therefore refused
by the service *and* by the SQL predicate *and* by
`connectors_pending_secret_mutation_needs_epoch`. Odoo keeps using `ues_mapping['_odoo_config']`
plus its Vault credential until its own separately approved cutover.

### Health is still not verification

`health_status` is unrelated to every column above and never becomes an input to verification.

### Vault trust boundary — stated precisely

The runtime policy is:

```hcl
path "secret/data/orqentra/{env}/organizations/+/connectors/+" {
  capabilities = ["create", "read", "update", "patch"]
}
path "secret/metadata/orqentra/{env}/organizations/+/connectors/+" {
  capabilities = ["read"]
}
```

**Do not read "no delete capability" as "credentials cannot be destroyed."** That inference is
wrong, and D3B proved it wrong empirically:

- The runtime token has **no** `delete` capability, so it cannot soft-delete a path or its latest
  version through the KV v2 DELETE API. A direct `DELETE` returns 403.
- The runtime token **does** have `update` and `patch`.
- `patch` can replace any secret field, and a JSON Merge Patch `null` **removes** an individual
  field — which is exactly how `Clear` is implemented.
- Therefore **possession of the runtime token is sufficient to damage or clear connector
  credentials** within the connector paths that token is scoped to. The absence of `delete` narrows
  the blast radius; it does not prevent credential destruction.

What actually contains this risk is unchanged and remains critical: least privilege, path scoping
(`organizations/+/connectors/+` within one environment), short-lived tokens, and Vault audit logs.
**Do not broaden the runtime policy** — granting `delete` would only widen the same exposure.

Separately, a root/operator identity can mutate a connector credential outside Orqentra entirely. No
application-level epoch or marker can prevent that, and none tries to; Vault's own audit log is the
control for that boundary.

---

## Phase D5-B — Generic configuration ownership and connector-id execution (implemented)

D4 made generic connector configuration *writable*. D5-B makes it *authoritative* for Odoo and moves
operational execution onto connector-instance addressing. The Odoo connector is not yet cut over —
that is D5-C, a controlled operator action — so this model and the frozen legacy path are live
simultaneously, by design.

### The three identities

| Identity | Means | Comes from |
|---|---|---|
| `organization_id` | tenant | the validated JWT — never the request |
| `connector_id` | the exact configured instance | the ROUTE — the only identity a client chooses |
| `source_system` | adapter implementation | the persisted connector row — never the request |
| `credential_ref` | that instance's credential identity | derived by the server at registration |

**No operational execution may identify a connector by `source_system` when a `connectorId` exists.**
A source-addressed route is unambiguous only while a tenant has exactly one connector of that
system; the day a second is registered it silently picks a row — the worst possible failure mode for
an operation that spends a credential and contacts an external system.

### Ownership states

Seven states, **derived** — there is no ownership column. Precedence is strict, and the order is not
stylistic: each arm excludes every arm below it.

| # | State | Condition |
|---|---|---|
| 1 | `RECOVERY_REQUIRED` | pending secret-mutation marker present |
| 2 | `GENERIC_ACTIVE` | latch set, `verified == configuration_revision` |
| 3 | `GENERIC_UNVERIFIED_UPDATE` | latch set, `verified != configuration_revision` |
| 4 | `LEGACY_ADOPTION_CANDIDATE` | latch unset, `revision > 0`, legacy snapshot present |
| 5 | `GENERIC_INITIAL_UNVERIFIED` | latch unset, `revision > 0`, no snapshot |
| 6 | `LEGACY_MANAGED` | latch unset, `revision == 0`, legacy snapshot present |
| 7 | `UNCONFIGURED_GENERIC` | latch unset, `revision == 0`, no snapshot |

Two properties carry the design:

- **The marker outranks everything.** A connector mid-credential-change must not execute, whatever
  its ownership columns say.
- **The latch outranks the snapshot.** `verified_configuration_revision` is a one-way latch with
  exactly one writer and nothing that resets it to NULL. Checking it *before* snapshot presence is
  what closes the activation crash window: without it, a post-activation stale revision would
  silently revert to legacy execution.

States 4/5 and 6/7 are pairwise identical in every column *except* legacy-snapshot presence. The
snapshot is the only thing distinguishing "has a working fallback" from "has nothing to fall back
to", which is why it cannot be deleted while any connector still depends on it.

Generic configuration may be consumed **operationally** only when all four hold: no pending marker,
latch set, `verified == configuration_revision`, and stored schema version equal to the provider's.
The schema clause is not decoration — a verification certifies a document against the contract it was
tested under, so a provider version bump must block execution rather than silently reinterpret a
stored document. There is no fallback from state 3 or 5 to legacy: the first is excluded by the
latch, the second by the absent snapshot.

### Execution routes

All four operations are connector-id addressed, backend and frontend agreeing exactly:

```
POST /v1/connectors/{connectorId}/test-connection    Operate
POST /v1/connectors/{connectorId}/discovery          Operate
POST /v1/connectors/{connectorId}/sync               Operate
POST /v1/connectors/{connectorId}/backfill           Manage
```

Resolution order is the security property: validated JWT to organization, connector loaded by
`(connectorId, organization)` *together*, then that connector's persisted `source_system`, then the
adapter. A connector owned by another organization is indistinguishable from one that does not
exist — both are 404, and nothing runs afterwards.

Backfill's generic response carries `item_results[]`, a per-unit breakdown whose `key` is whatever
the adapter calls its execution unit (for Odoo, a model name). The framework never interprets it, so
the contract stays free of any one source system's vocabulary. An empty array is valid and means
"totals only", never "nothing happened".

### Credential and secret authority

- `credential_ref` is **derived by the server** from deployment environment, organization and
  connector id. Registration accepts it omitted or null and **rejects any non-empty value**.
- `credentials_configured` **no longer exists**. It reported that a reference *string* existed,
  which — now that the server derives the reference at registration — is true for every connector
  from birth and proves nothing about a stored secret.
- The authoritative answer is `secrets_status` plus `secrets[].configured` on
  `GET /v1/connectors/{connectorId}/configuration`, which asks the credential store. "Could not be
  checked" is never rendered as "there is none": one sends an operator to investigate, the other to
  reconfigure.
- **Candidate secret immutability** is enforced at *two* surfaces — the configuration service and
  the secret routing service — because legacy fallback and the generic document share one
  `credential_ref` and one Vault `api_key`. A secret write in the candidate state would swap the
  credential underneath live frozen-legacy execution.

### Legacy configuration is retired

```
GET  /v1/connectors/odoo/config       410 ODOO_LEGACY_CONFIGURATION_RETIRED
POST /v1/connectors/odoo/configure    410 ODOO_LEGACY_CONFIGURATION_RETIRED
```

Authorization still runs first, so an unauthenticated caller gets 401 and an under-privileged one
403 — retirement must not become a disclosure of which routes exist. The tombstones write nothing
and perform **no connector lookup**: reintroducing a read purely to populate telemetry would put a
database query back on a path that must do nothing. They emit a structured log line, not an audit
row, because a retired endpoint mutates nothing and an unbounded 410 loop must not append to an
INSERT-only table.

### Adoption and activation are controlled operator actions

```
POST /v1/connectors/{connectorId}/configuration/adopt-legacy      Manage
POST /v1/connectors/{connectorId}/configuration/activate-legacy   Manage
```

Both exist backend-side and are Manage-gated. **The ordinary dashboard has no path to either** — no
call, no control. Audit ordering is deliberate: the pre-action record is written **fail-closed**
before the first Vault contact (adoption) and before any external Odoo contact (activation), so a
one-way ownership transition leaves a durable record even if the process dies mid-call. The
completion record is best-effort and structurally cannot propagate — reporting an *applied*
activation as a failure because a log row could not be written would be strictly worse than losing
the row. Audit payloads carry changed field **keys only**; configuration values never reach a row.

### Runtime hints

Two reserved keys, `_odoo_runtime_legacy` and `_odoo_runtime_generic`, both **flat** — a nested
shape would break `Dictionary<string, Dictionary<string,string>>` deserialization on every row read.
Each is patched with a single-element `jsonb_set` path that cannot reach `_odoo_config`, its sibling
hint, `credential_ref`, or any generic configuration column. The generic hint is revision-bound by a
compare-and-set on `configuration_revision`, so a stale hint is refused *at the write*. Neither hint
can influence the other's execution path.

### The retained legacy snapshot

`_odoo_config` has **zero production writers** after D5-B. It is read for ownership resolution, the
frozen legacy operational path, the adoption projection, and backward-compatible legacy runtime
detection — nothing else. Generic-active execution never consumes it.

It was **deliberately retained** through D5 so a one-release deployment rollback stayed possible.
This superseded the D1-era expectation, recorded above under *Phase D1 limitations*, that the
snapshot would be removed at D5.

**D6 closes that window**, per connector and only for a connector that provably does not depend on
the fallback. The mechanism is an operator utility, `tools/OrqentraLegacySnapshotCleanup`
(`preflight`, then `cleanup --yes`), matching the existing connector-secret migration tool. It is
not a migration and not an API:

- a migration would strip the key from EVERY connector, including the `LEGACY_MANAGED` and
  `LEGACY_ADOPTION_CANDIDATE` rows that still EXECUTE from it — those connectors would simply stop
  working;
- an end-user API for a one-time deployment cleanup would outlive the cleanup.

The gate runs under a row lock and re-decides after taking it. It removes the snapshot only when
ownership derives to `GENERIC_ACTIVE`, the pending secret-mutation marker is null, the verification
latch equals the current revision, the stored document matches the current schema version, and the
snapshot is actually present. Every other state is REFUSED. A connector that is eligible but
already clean reports `ALREADY_CLEAN` and writes nothing, so repeated runs create no misleading
mutation history.

Removal subtracts exactly one jsonb key (`ues_mapping - '_odoo_config'`); every other reserved key,
`credential_ref`, both revisions and the schema version are untouched. The mandatory audit row is
written in the SAME transaction and its affected-row count is checked, so an audit that cannot be
recorded rolls the deletion back — an irreversible deletion must not outlive its record. The audit
carries the removed key's NAME and the durable revisions, never the snapshot's contents and nothing
credential-shaped. **Vault is contacted zero times**: the tool has no Vault dependency at all.

Deletion remains irreversible as rollback material, which is why it is gated rather than automatic.

### Frontend

The generic connector shell shipped in **D5-B**. **D6** added the piece it was missing: a typed
static **adapter-component registry**, so that source-specific screens are SELECTED rather than
hardwired.

Before D6 the connectors page contained `source_system === 'odoo' && <OdooActionRow/>` — one line
that made an otherwise generic shell not generic, and which trapped the generic configuration panel
inside the Odoo-only branch, so any other adapter rendered no way to configure itself at all.

The registry (`apps/web-dashboard/src/connectors/`) is a frozen object literal in trusted frontend
source mapping `source_system` to components this bundle already contains. It is **not** a plugin
system, and that is a security property:

- a `source_system` value from the API is a LOOKUP KEY only — never a module path, never a
  component name to construct. There is no `import()`, no `eval`, no runtime `register()`. A server
  returning `"../../evil"` selects nothing;
- lookup is own-property only, so `"constructor"` or `"toString"` cannot resolve to a function;
- an unregistered adapter gets the GENERIC experience — configuration panel included — and never
  another adapter's UI. There is no default entry and no fallback to Odoo;
- the registry is presentation composition only. Rendering a component grants no permission;
  `ConnectorRead` / `ConnectorOperate` / `ConnectorManage` are enforced by the API regardless of
  what the browser draws.

Adapter components receive the EXACT connector instance. Nothing re-resolves a target from
`source_system`, so two connectors of the same source system in one tenant drive independent rows.

Odoo's discovery panel, backfill drawer and sync-history views stay genuinely Odoo-specific and are
registered rather than generalized: dressing them up as generic components would produce a framework
that fits exactly one connector.

#### What D6 deliberately did NOT do

The seven-state ownership architecture is unchanged, and every state, the adoption and activation
routes, the legacy configuration projection, the frozen legacy operational path and the 410
configuration tombstones all remain. D6 is not a retirement of the ownership machine.

These stay **deferred to Phase C+**, and none of them is required by the registry or the snapshot
cleanup:

- retirement of the source-wide `/v1/connectors/odoo/*` operational routes, and generic
  connector-id read routes to replace `sync-history` and `discovery`;
- deletion of the unreferenced `GET /v1/connectors/odoo/sync-plan`;
- generalization or renaming of the `odoo_*` tables (all five already carry `connector_id`, and the
  idempotency key already includes it, so there is no multi-instance correctness defect to fix);
- a dedicated scheduler identity and removal of the cross-tenant enumeration fence;
- consumption of `ues_mapping`, `retry_policy`, `rate_limit_policy` and `event_type_definitions`,
  which are stored and validated but not yet consumed by execution.

D6 required **no migration**; the highest migration remains V037.

Configuration is **schema-driven** from `GET /v1/connectors/{connectorId}/configuration/schema`; the
Odoo-specific configure form is deleted. Ownership state is read from the backend's `adoption_state`
and never recomputed in React — a UI that derived it independently would agree with a broken mapping
for the same reason the mapping was broken. Secret values are never prefilled, never displayed, never
written to browser storage, and are dropped from component state after a single send. Legacy and
candidate states render genuinely read-only with **no secret mutation affordance at all**, not a
disabled one: a disabled Replace still advertises that the screen changes the secret, which is the
wrong model when the generic document does not own the credential.

### D5-C — real Odoo adoption and activation (COMPLETE)

D5-C was the controlled adoption and activation of the real Odoo connector, completed as a
runtime/database operation with no separate source commit. The real connector moved from
`LEGACY_MANAGED` to `GENERIC_ACTIVE`:

```
GENERIC_ACTIVE
configuration_revision          = 1
verified_configuration_revision = 1
pending_secret_mutation_id      = NULL
configuration_schema_version    = 1
```

`credential_ref` remained unchanged throughout the cutover — no Odoo secret rewrite occurred.
The retained `_odoo_config` snapshot (see "The retained legacy snapshot" above) stayed in place
temporarily as a one-release rollback aid, then was removed by D6's guarded operator
legacy-snapshot cleanup utility. No V038 was created for either step.

### Carried debt

- **Source-wide GET reads, not multi-instance-correct** — `GET /v1/connectors/odoo/sync-history` and
  `GET /v1/connectors/odoo/discovery` are live; `GET /v1/connectors/odoo/sync-plan` exists in source
  but has no production caller and is tree-shaken out of the bundle. All three are reads: no external
  execution, no credential selection, no state mutation. They must become connector-id addressed
  before complete multi-instance observability and history can be claimed.
  **Their connector-ID-addressed replacement is now an ACCEPTED design — see
  "Phase C+1" below. They remain LIVE until implementation, frontend cutover and a separately
  approved retirement all complete.
  **[SUPERSEDED — all three steps are now done: sync-history and discovery are 410 tombstones and
  sync-plan is deleted. See "C+1 Source-Wide Read Retirement" at the end of this document.]**
- Connector list shows a stale `version` value and a truncated sync-run count.
- `GlobalSearch.test.tsx` hangs a Vitest worker and is excluded from suite runs.
- 13 pre-existing TypeScript errors across 5 files.
- SSRF / private-host / DNS-rebinding validation on connector URLs.
  **[CLOSED for Odoo by Item 11, O2a — see "Item 11, O2a" at the end of this document. Any future connector
  whose host is tenant input inherits the rule table in `docs/08_SECURITY_RULES.md`.]**
- Secret-field `MaxLength` is not enforced.
---

## Phase C+1 — Generic Connector Read/History Architecture (COMPLETE — C+1-B/C+1-C1/C+1-C2/C+1-D/C+1-E all COMPLETE)

**Architecture: ACCEPTED (frozen).** This section documents the FROZEN design so implementation
can proceed in small, reviewable subphases (see `docs/ORQENTRA_CONTINUITY_HANDOFF.md` for the
subphase breakdown). Nothing here supersedes anything ABOVE this section — Phases A through D6
remain exactly as documented.

### Implementation status

**C+1-B — backend contracts + resolver infrastructure — is COMPLETE.** What C+1-B actually
delivered, verified directly against the working tree:

- `IConnectorHistoryProvider`, `IConnectorDiscoveryReadProvider` and their resolvers
  (`ConnectorHistoryProviderResolver`, `ConnectorDiscoveryReadProviderResolver`) exist under
  `Connectors/Framework/Reads/`, registered **SCOPED** in `OrqentraApiServiceRegistration.cs`.
- `ConnectorSyncRun`, `ConnectorHistoryQuery`, `ConnectorHistoryPage` and
  `ConnectorDiscoverySnapshot` exist as domain contracts, independent of any HTTP envelope.
  `ConnectorDiscoverySnapshot.Status` is a plain `string` constrained by a dedicated
  `ConnectorDiscoverySnapshotStatus` constants class (currently one member, `Success =
  "success"`) — corrected during review from an earlier draft that wrongly reused
  `ConnectorOperationStatus` (an execution-outcome enum, and one that would not even have
  serialized as `"success"` without inventing `JsonStringEnumConverter` infrastructure that
  exists nowhere else in this project).
- `ConnectorDiscoveredEntity` carries its two additive fields (`Warnings`, `AccessError`).
- `OdooDiscoveryDetailResponse` exists under the Odoo namespace, referenced from nowhere generic.
- `ConnectorHistoryCursorCodec` (versioned, opaque, URL-safe Base64) exists and is fully tested.
- **No migration. No V038.** Real development remains at Flyway V037.
- 79 focused C+1-B tests passed (across 6 test files). `ProductionCompositionTests`: 6 passed / 0
  failed, proving the real DI graph (`ValidateScopes = true`, `ValidateOnBuild = true`) stays valid
  with the new registrations.

**C+1-C1 — backend generic connector-ID sync-history — is COMPLETE**, including its mandatory
real-PostgreSQL/RLS proof, which ran GREEN (see below). What C+1-C1 actually delivered, verified
directly against the working tree:

- `GET /v1/connectors/{connectorId}/sync-history` exists on a new, narrowly-scoped
  `ConnectorReadController` (`v1/connectors`, `ConnectorRead` policy) — separate from
  `ConnectorExecutionController` (mutating) and `ConnectorsController` (control plane), matching
  the same one-responsibility-per-controller precedent both already set.
- The controller contains **zero source-specific branching**: it resolves tenant ownership via
  `IConnectorService.GetByIdAsync`, checks source support via `IConnectorAdapterResolver.Supports`
  (409 `UNSUPPORTED_CONNECTOR_SOURCE` if absent — the adapter registry, never the history-provider
  registry, is the source-support authority), then resolves a history provider via
  `IConnectorHistoryProviderResolver.TryResolve` (422 `CONNECTOR_OPERATION_NOT_SUPPORTED` if the
  adapter exists but has no history-read surface).
- `OdooConnectorHistoryProvider : IConnectorHistoryProvider` exists under `Connectors/Odoo/`,
  registered **SCOPED**, delegating to a new `IOdooSyncHistoryRepository.GetHistoryPageAsync`
  method. It is a pure read: no Vault, no Odoo API/XML-RPC call, no sync, no discovery, no state
  mutation — proven structurally (its only constructor dependency is the history repository) and
  behaviorally (focused tests assert zero external contact).
- `PostgresOdooSyncHistoryRepository.GetHistoryPageAsync` adds the keyset SQL
  (`ORDER BY started_at DESC, sync_run_id DESC`, `WHERE (started_at, sync_run_id) < (@cursor...)`
  when a cursor is given) — parameterized throughout, no string-concatenated cursor values. The
  existing `GetRecentRunsAsync` (the legacy route's bare-`LIMIT`, no-cursor query) is untouched.
- Limit is bound as a plain string and parsed/validated in the controller (default 20, range
  [1, 100]), so a non-numeric value reaches 422 `VALIDATION_ERROR` instead of an ASP.NET automatic
  400. A malformed or unsupported-version cursor maps to the same 422 `VALIDATION_ERROR`, via
  `ConnectorHistoryCursorCodec.Decode`, without leaking codec internals.
- `pagination.total` is always `null` — no `COUNT` query was added.
- **The existing legacy route, `GET /v1/connectors/odoo/sync-history`, is completely unchanged** —
  same controller, same sole-instance resolution, same 20-row cap, same response shape — confirmed
  by its untouched regression suite passing unmodified.
- Two new error codes this route surfaces, `UNSUPPORTED_CONNECTOR_SOURCE` and
  `CONNECTOR_OPERATION_NOT_SUPPORTED`, were added to `contracts/error-codes.md` (both already
  existed as runtime behavior via `ConnectorExecutionController`/`GlobalExceptionFilter`; only the
  contract documentation was missing them). `docs/05_API_SPEC.md`'s endpoint inventory lists the
  new route.
- 38 new focused C+1-C1 tests (provider pagination arithmetic against a fake repository; full
  HTTP-level controller tests via the real DI graph and the in-memory Odoo history fake; one new
  role-matrix route; one new authorization-guard pinned action; four real-PostgreSQL/RLS tests) —
  **all 38 passed, zero skipped.** Full `orqentra-api` regression suite with the RLS environment
  present: 1842 passed / 0 failed / 38 skipped (the 38 remaining skips are the pre-existing,
  unrelated real-Vault-server harness, gated by its own separate environment variable — not RLS).
- **REAL-RLS PROOF — GREEN.** The disposable `orqentra_rls_test` database (already at Flyway
  V037; no rebuild was needed) had the approved `infra/docker/postgres/operator
  /orqentra_api_grants.sql` matrix (re-)applied unmodified, self-verifying `orqentra_api` as
  non-superuser/non-BYPASSRLS/non-CREATEDB/non-CREATEROLE with exactly the approved table
  privileges (including `SELECT` on `odoo_sync_runs`, which `GetHistoryPageAsync` needs). A
  **direct login** as `orqentra_api` (not `SET ROLE`, not `orqentra_dev`) proved
  `session_user = current_user = orqentra_api`, `rolsuper = f`, `rolbypassrls = f`. All four new
  tests in `RealRlsHarnessTests.cs` — exercising the actual `PostgresOdooSyncHistoryRepository
  .GetHistoryPageAsync` method, never hand-rolled SQL — passed: same-org/two-connector instance
  isolation, cross-tenant isolation, keyset ordering with a real duplicate-`started_at` tiebreak
  and a decoy row on a different connector proving the cursor transition crosses no instance or
  tenant boundary, and `odoo_sync_runs`-specific fail-closed-with-no-context. The full pre-existing
  real-RLS baseline (123 tests across `RealRlsHarnessTests`, `RealRlsHarnessCoverageTests`,
  `RlsLoginPostureTests`, `ConnectorConfigurationCasRlsTests` and every other `Tenancy` suite) also
  passed unchanged, proving the disposable database and grant reapplication introduced no
  regression to the existing proofs. No RLS policy, grant, or schema was changed — the operator
  script was applied exactly as committed.

**C+1-C2 — backend generic connector-ID persisted discovery read — is COMPLETE**, including its
mandatory real-PostgreSQL/RLS proof and a follow-up contract-boundary review, both GREEN. What
C+1-C2 delivered, verified directly against the source:

- `GET /v1/connectors/{connectorId}/discovery` exists as a second action on the existing
  `ConnectorReadController` (`v1/connectors`, `ConnectorRead` policy) — a READ of the latest
  PERSISTED discovery snapshot; it never runs discovery. `POST /v1/connectors/{connectorId}/discovery`
  on `ConnectorExecutionController` remains the unchanged execution operation; the two coexist on
  the identical path because HTTP method and controller both differ. The controller gained one new
  constructor dependency, `IConnectorDiscoveryReadProviderResolver`, and contains the same
  zero-source-branching resolution order as `SyncHistory`: tenant-scoped connector lookup, then the
  ADAPTER registry (never the discovery-provider registry) as source-support authority (409
  `UNSUPPORTED_CONNECTOR_SOURCE`), then the discovery-provider registry for read-support (422
  `CONNECTOR_OPERATION_NOT_SUPPORTED`), then the read itself (404 `NOT_FOUND` when no snapshot was
  ever persisted — no synthetic `never_run` status).
- `GET /v1/connectors/{connectorId}/odoo/discovery-detail` exists on a NEW, separate, deliberately
  Odoo-aware `OdooDiscoveryDetailController` — not on `ConnectorReadController`, so that controller
  stays permanently source-agnostic with no compile-time Odoo dependency. This route does not
  consult the adapter or discovery-provider registries at all: it checks
  `source_system == "odoo"` (ordinal, exact) directly after the tenant-scoped connector lookup, and
  a same-tenant connector whose source is anything else is 404 `NOT_FOUND` — byte-identical to the
  "connector not found" message, so a wrong-source connector's existence is never disclosed.
- `OdooDiscoveryReadProvider : IConnectorDiscoveryReadProvider` exists under `Connectors/Odoo/`,
  registered **SCOPED**, delegating directly to the existing `IOdooDiscoveryRepository`
  (not `IOdooDiscoveryService` — tenant ownership is already proven by the calling controller, so
  going through the service would redundantly re-check it). A pure read: no Vault, no Odoo
  API/XML-RPC call, no discovery execution, no state mutation — proven structurally (its only
  constructor dependency is the discovery repository) and behaviorally.
- **The Odoo → generic discovery-entity mapping exists exactly ONCE**, in the pure static helper
  `OdooDiscoveryProjection.ToGenericEntities(OdooSyncPlanResponse)` under `Connectors/Odoo/`. Both
  discovery paths call it: `OdooConnectorAdapter.DiscoverCoreAsync` (live execution) and
  `OdooDiscoveryReadProvider` (persisted read). This is the correct boundary because **both paths
  project the identical source type** — an `OdooSyncPlanResponse` always produced by
  `OdooDiscoveryService` — so two copies would be two things that merely happened to agree. The
  helper is pure by construction: static, sealed, no constructors, no fields, no database, no Vault,
  no HTTP, no clock, and no source-system branching (a second connector gets its own projection next
  to its own adapter, never a branch inside this one). A structural test scans every file under
  `Connectors/Odoo/` and fails if any file other than the helper constructs a
  `ConnectorDiscoveredEntity`.
  - Mapping, pinned field-for-field: `Name` ← `model.Model`; `Group` ← `domain.Domain`;
    `Available`/`Accessible` ← the same-named persisted fields; `RecommendedForSync` ←
    `model.SyncEnabledRecommended`; `FieldCount` ← `model.AvailableFields.Count`; `Warnings` ←
    `model.Warnings`; `AccessError` ← `model.AccessError`.
  - `FieldCount` has ONE proven meaning — the count of fields discovery confirmed present. It is
    deliberately **not** available + missing; `MissingFields` names fields the model does not have.
    Pinned by a test using a model with 1 available + 1 missing field and asserting `FieldCount == 1`.
  - `Warnings`/`AccessError` are now populated on **both** paths, because `OdooDiscoveryService`
    computes both per model on the single code path the two paths share — so the domain carries one
    meaning for them rather than one path silently dropping data it holds. **This does not change
    what `POST /discovery` returns:** that route serializes `ConnectorDiscoveredEntityResponse`,
    whose field set (`name`, `available`, `accessible`, `recommended_for_sync`, `group`,
    `field_count`) deliberately excludes both and is unchanged. Domain completeness on one side, a
    frozen wire contract on the other — pinned from both sides by
    `ConnectorDiscoveryWireContractTests`.
- **A persisted status outside the accepted vocabulary is a SERVER-SIDE data-integrity fault, and is
  reported as one.** `OdooDiscoveryReadProvider` throws
  `ConnectorPersistedReadInvariantException`, which `GlobalExceptionFilter` deliberately does NOT
  map — so it reaches the default arm as **HTTP 500 `INTERNAL_ERROR` with that arm's fixed generic
  message**, while the full diagnostic (the offending status value and the snapshot id) stays
  server-side in the filter's `LogError`. It is never silently coerced to `"success"`. This
  deliberately corrects the guard's first implementation, which threw `InvalidOperationException`:
  that maps to **409 `CONFLICT`** and returns `exception.Message` verbatim, so it both mis-stated the
  fault class (nothing about the request conflicts with anything — the caller is correctly
  authenticated, correctly scoped, and can do nothing about the row) and **echoed the invalid
  persisted value and snapshot id straight back to the caller**. The exception type derives directly
  from `Exception` for exactly this reason; a filter arm must never be added for it, and it must
  never derive from `InvalidOperationException`. Pinned by unit tests (correct type, and NOT
  assignable to any mapped family) and an API test asserting 500 + `INTERNAL_ERROR` + the absence of
  the status value, the snapshot id and the internal diagnostic text from the response body. The
  same-class precedent is `VaultSecretStoreException`, whose own comment states the rule this now
  follows: detail that must be logged but never returned.
- **`ConnectorDiscoverySnapshot` and `ConnectorDiscoveredEntity` gained explicit
  `[JsonPropertyName]` snake_case attributes** — a fix, not a redesign: this is the first feature to
  actually put either type on the wire, and this API registers no `AddJsonOptions` naming-policy
  override, so ASP.NET Core's default (camelCase) would otherwise have serialized e.g.
  `recommended_for_sync` as `recommendedForSync`, contradicting this section's own documented
  response shape. Matches the sibling C+1-C1 type `ConnectorSyncRun`, which already carries the
  same attributes for the same reason.
- **The existing legacy routes, `GET /v1/connectors/odoo/discovery` and
  `GET /v1/connectors/odoo/sync-plan`, are completely unchanged** — `OdooConnectorController.cs`,
  `OdooDiscoveryService.cs`, `IOdooDiscoveryRepository.cs` and `PostgresOdooDiscoveryRepository.cs`
  all show an empty `git diff`; their existing tests all pass unmodified.
- **The pre-existing `POST /v1/connectors/{connectorId}/discovery` wire contract is unchanged.**
  Proven two ways. Structurally: `ConnectorExecutionController.cs` and `ConnectorExecutionDtos.cs`
  both show an **empty `git diff`** against the C+1-C1 base commit, and the execution route never
  serializes the generic types the `[JsonPropertyName]` fix touched — it projects into
  `ConnectorDiscoveryResponse`/`ConnectorDiscoveredEntityResponse`, which have always carried their
  own explicit snake_case attributes. Behaviorally: `ConnectorDiscoveryWireContractTests` pins the
  POST response's exact top-level field set and exact per-entity field set — transcribed literally
  from the base commit — asserts the entity carries neither `warnings` nor `access_error`, asserts
  snake_case rather than camelCase, and asserts the derived aggregate counters
  (`entities_discovered`, `entities_recommended_for_sync`) are unaffected by the shared projection
  now populating the two extra domain fields.
- 68 focused C+1-C2 tests (persisted-snapshot projection against a fake repository; the shared
  projection helper including its purity and single-source-of-truth structural guards; both
  discovery wire contracts pinned against each other; full HTTP-level tests for both new routes via
  the real DI graph and a new in-memory Odoo discovery repository fake; the persisted-invariant
  500/no-leak API tests; two new role-matrix routes; two new authorization-guard pinned actions;
  three real-PostgreSQL/RLS tests) — **all 68 passed, zero skipped.** Full `orqentra-api` regression
  suite with the RLS environment present: **1898 passed / 0 failed / 38 skipped** (the 38 remaining
  skips are the pre-existing, unrelated real-Vault-server harness — 18
  `ConnectorConfigurationVaultAcceptanceTests`, 8 `ConnectorSecretMigrationTests`, 6
  `VaultHarnessTests`, 5 `VaultFencingHarnessTests`, 1 infrastructure — **not RLS, and not
  discovery**).
- **REAL-RLS PROOF — GREEN.** The disposable `orqentra_rls_test` database (unchanged from C+1-C1)
  had the approved `infra/docker/postgres/operator/orqentra_api_grants.sql` matrix already in
  place — no reapplication needed. A **direct login** as `orqentra_api` proved
  `session_user = current_user = orqentra_api`, `rolsuper = f`, `rolbypassrls = f`. All three new
  tests — exercising the actual `PostgresOdooDiscoveryRepository.GetLatestSnapshotAsync` method,
  never hand-rolled SQL — passed: same-org/two-connector instance isolation, cross-tenant
  isolation (reusing `RealRlsHarnessCoverageTests`' existing `SeedFixtures`/`CleanupFixtures`
  fixtures), and multiple-snapshots-per-connector ordering. The pre-existing
  `odoo_discovery_snapshots`-specific tests (`OdooDiscovery_OrgAContext_CannotReadOrWriteCrossOrg`,
  `EmptyStringContext_NonNullifOdooPolicies_FailClosedWith22P02`) also passed unchanged — confirmed
  live: `relrowsecurity = t`, `relforcerowsecurity = f` (RLS enabled, not FORCE — the documented,
  deliberately-deferred hardening debt below, unchanged by this subphase). The full pre-existing
  real-RLS baseline (126 tests, all `Tenancy` suites) also passed unchanged. No RLS policy, grant,
  or schema was changed. **Re-run green after the contract-boundary corrections above** (126 passed /
  0 failed / 0 skipped): those corrections did not touch repository or query semantics —
  `PostgresOdooDiscoveryRepository.cs`, `IOdooDiscoveryRepository.cs` and `OdooDiscoveryService.cs`
  all remain at an empty `git diff` — but the harness was re-run rather than merely relied upon,
  since the read provider that calls the repository did change.

**C+1-C2 required NO migration.** The Flyway head remains **V037**; **V038 does not exist** and must
not be reserved. C+1-C2 read `odoo_discovery_snapshots` through the existing repository and the
existing RLS policy without adding an index, altering a policy, or changing a grant.

**C+1-D — frontend cutover — is COMPLETE.** The frontend reads through the connector-ID routes;
the legacy backend routes remain **live and unchanged**.

- **Zero production frontend callers** remain for `GET /v1/connectors/odoo/sync-history` and
  `GET /v1/connectors/odoo/discovery`. `getSyncHistoryOdoo` and `getOdooDiscovery` were deleted from
  `services/connectorsApi.ts`, and a structural guard in `connectorsApi.test.ts` asserts both the
  helpers' absence and that no production service module contains either route string. The guard
  inspects compiled function bodies from the service layer only, so documentation, test descriptions
  and backend C# cannot make it pass or fail.
- **Every read is addressed by the exact instance** the D6 adapter registry supplied
  (`AdapterActionRowProps.c.connector_id`). Nothing resolves a connector from `source_system`, and
  there is no source-wide fallback. New client `services/connectorReadApi.ts` holds the two generic
  reads; the Odoo-only `getOdooDiscoveryDetail` stays in the Odoo-scoped `connectorsApi.ts`, so the
  generic module contains no `/odoo/` route.
- **This fixed a real multi-instance defect, not just a route name.** Before the cutover both reads
  used source-wide routes AND the effect was keyed on `[organization]` rather than the connector, so
  two Odoo connectors in one tenant issued the same tenant-wide request and rendered identical data
  under two different connector names. The effect is now keyed on `c.connector_id` and carries the
  repository-standard `cancelled` stale-response guard, so a response for one instance can never
  land in another's state.
- **Discovery is two parallel reads, settled independently.** `loadDiscovery` issues
  `getConnectorDiscovery(id)` and `getOdooDiscoveryDetail(id)` under `Promise.allSettled`: they read
  the same persisted row and 404 together, so serialising would only double the latency to learn the
  same fact — and a detail failure must not blank an entity breakdown that arrived. The same
  `loadDiscovery` is reused for the post-`POST /discovery` refresh, so the refresh can never drift
  onto a different route or connector than the initial load.
- **The panel derives presentation from `entities[]`; no fake backend DTO is reconstructed.** A pure
  exported helper `groupDiscoveredEntities` rebuilds the group blocks, reproducing the legacy
  per-domain status rule exactly (0 accessible → `unavailable`; all accessible → `available`;
  otherwise `partial`) and preserving first-appearance order, which reproduces the legacy domain
  order because the backend already emits domains sorted by key with each domain's models
  consecutive. Recommended badges are `entities.filter(recommended_for_sync)`; the backfill model
  picker is `entities.filter(accessible && recommended_for_sync)`. `OdooSyncPlan` is neither built
  nor consumed.
- **ACCEPTED COSMETIC DELTA: recommended-badge ordering.** The legacy `recommended_next_syncs` was
  ordered by a hardcoded Odoo model ranking in `OdooDiscoveryService` (`res.partner`=1,
  `product.product`=2, …). The derived list is in generic entity order (groups by key, models in
  catalog order) instead. This affects badge-chip order only; replicating that Odoo-specific ranking
  table in React would duplicate backend domain knowledge for cosmetics, so it is deliberately not
  carried forward.
- **History: first page only, with honest truncation.** No `limit` is sent, so the server's own
  default (20) is the page size. `has_more` is read and surfaced; the parsed `cursor` is exposed by
  the client but no component stores it, because **C+1-D adds no next-page interaction** — no Load
  More, no infinite scroll, no pagination toolbar, all asserted absent by test. The route's
  `pagination.total` is null, so the page size is NOT a run count and is no longer presented as one:
  the cue reads `20+ sync runs` and the drawer subtitle `Newest 20 runs · more available` when
  `has_more` is true, and both keep their previous exact-count wording when it is false. Mutation
  refresh re-fetches page 1 and replaces the list wholesale.
- **Empty and error behaviour is unchanged.** Zero runs keeps the cue hidden; a history failure is
  still swallowed so it cannot break the connector card; an absent snapshot keeps the existing "No
  discovery snapshot found" empty state and its Run Discovery action, with no synthetic `never_run`
  status and no automatic execution. No raw backend error string is rendered.
- `getOdooSyncPlan` is **deliberately retained** — production-dead with zero callers since before
  this subphase, but carried to C+1-E so its route, its legacy DTOs and the three backend suites
  that pin the route by literal path retire together.

**C+1-D VERIFICATION GATE — GREEN.**

- **Frontend tests.** One deterministic aggregate invocation, repository-normal resolution:
  `pnpm exec vitest run --exclude 'src/__tests__/components/GlobalSearch.test.tsx'
  --exclude '**/node_modules/**' --no-file-parallelism` (vitest 2.1.9). Result: **37 files passed /
  37; 603 tests passed / 0 failed / 0 skipped; exit 0**, 281 s. **ACCURATE WORDING, BINDING:** "All
  603 executable frontend tests outside the known pre-existing `GlobalSearch.test.tsx` hang passed
  in one aggregate run." **Do NOT summarise this as "complete frontend suite"** — that file's **21
  tests remain unexecuted**.
- **GlobalSearch hang — BASELINE REPRODUCED, and it is NOT C+1-D's.** C+1-D leaves
  `GlobalSearch.test.tsx`, `GlobalSearchBox`, `useGlobalSearch`, `SeverityBadge`, `eventKpis` and
  `eventsApi` all at **zero diff**. It does touch the graph at exactly one point — `eventsApi` →
  `apiClient`, where `messageForStatus` changed from `function` to `export function` (one word, so
  the read client reuses the shared 403 copy instead of duplicating it). Rather than rest on that
  argument, the hang was **reproduced at base commit `068b8b7` in an isolated worktree** containing
  no C+1-D code at all: the file collected its 21 tests, executed **0** (`tests 0ms`), and died with
  the same tinypool "Worker exited unexpectedly" error, never reaching a summary. This upgrades the
  previous "static independence only, no baseline reproduction performed" claim in
  `docs/ORQENTRA_CONTINUITY_HANDOFF.md` to an actual baseline reproduction. The debt remains
  independent and unfixed.
- **TypeScript: ZERO new errors, four removed.** Compared with the same compiler invocation in an
  isolated worktree at `068b8b7`: **base 13 → current 9**, normalised by file + diagnostic code +
  message. The four that disappeared are all `OdooDiscoveryPanel.tsx` (`TS18047` ×2, `TS18048` ×2)
  — the `snapshot.sync_plan` null/undefined unsafety C+1-D removed by moving to the generic
  contract. `OdooActionRow.tsx`'s `TS2322 Element | null` is **pre-existing**, present at base at
  line 193 and merely shifted to 212 by added lines; `DetailDrawer.children` is
  `JSX.Element | JSX.Element[]` and rejects `null`, and `EventsPage.tsx:251` is the same error class
  against the same component. None of it is C+1-D's, and none was fixed here.
- **Production build.** `npm run build` is `tsc && vite build`, so it cannot pass at base either
  while that 13-error baseline stands — that is **not** a C+1-D regression. The bundler stage run
  standalone, `vite build`, is **exit 0** (2223 modules, 27.4 s); the >500 kB chunk notice is a
  pre-existing advisory.
- **LIVE BROWSER NETWORK PROOF: NOT AVAILABLE — no approved harness exists** (no Playwright, no
  Cypress, no smoke/E2E script; D6, the precedent frontend phase, proved itself with vitest plus
  static detectors and explicitly touched no running service). No harness was built for C+1-D and
  none was fabricated. The evidence actually held is classified exactly: **CLIENT-BOUNDARY** (fetch
  URL assertions carrying exact connector ids), **COMPONENT** (two same-source Odoo instances stay
  independent through render and refresh), and **STRUCTURAL** (zero production callers of the
  source-wide reads). Mocked-fetch, component and structural tests are **not** a live browser proof
  and are never described as one.

**C+1-D required NO backend change and NO migration.** V037 remains head; V038 does not exist. The
legacy routes `GET /v1/connectors/odoo/discovery`, `GET /v1/connectors/odoo/sync-plan` and
`GET /v1/connectors/odoo/sync-history` all remain **live and unchanged** — C+1-D removes callers
only.

---

**C+1-E — structural legacy-read guard — is COMPLETE. With it, PHASE C+1 IS COMPLETE under its
frozen scope.**

C+1 completion means: generic connector-ID history and discovery architecture exist; the typed
Odoo discovery-detail route exists; the frontend reads exclusively by exact connector id; the
three source-wide GETs have zero production callers; a permanent structural guard prevents that
reverting; and the four source-wide operational POSTs are explicitly classified out of scope and
preserved. **ACTUAL RETIREMENT OF THE THREE LEGACY GET ROUTES IS NOT A C+1 COMPLETION
REQUIREMENT** under the frozen wording — it is a separate, separately approved compatibility
decision that HAS NOT OCCURRED. **Item 10 remains IN PROGRESS:** Phase C+ holds further
workstreams beyond C+1.

**C+1-E RETIRES NOTHING.** All three source-wide GETs remain live and behaviourally unchanged, as
do the four operational POSTs, the frontend compatibility helper `getOdooSyncPlan` and the legacy
Odoo DTOs. The subphase is **tests and documentation only — zero production code changed**, on
either side. What it delivers is a permanent freeze of the caller reality C+1-D established, so the
eventual retirement is a visible, reviewable diff rather than a silent disappearance.

- **Production caller counts, asserted rather than assumed: 0 / 0 / 0.**
  `GET /v1/connectors/odoo/sync-history` — 0. `GET /v1/connectors/odoo/discovery` — 0.
  `GET /v1/connectors/odoo/sync-plan` — 0 *callers*; its route string survives only inside the
  deliberately-retained `getOdooSyncPlan`, which nothing imports or calls.
- **Frontend guard** (`connectorsApi.test.ts`) now walks the **production source tree** (`src/`
  minus `__tests__`, comments stripped) rather than only introspecting module exports. That matters:
  runtime introspection of the three service modules cannot see a **component** importing a legacy
  helper — and a component is precisely where all three legacy reads lived until C+1-D. Proven
  non-vacuous by injecting exactly that regression (`OdooActionRow` importing `getOdooSyncPlan`),
  which the guard caught and module introspection would have missed. A `finds the production source
  tree` assertion fails if the walk ever returns nothing, so the guard cannot pass vacuously.
- **Backend guards** (`ConnectorContractSafetyTests`, extending the existing structural-guard home
  rather than adding a parallel harness):
  - `SourceWideOdooRoutes_AreExactlyTheKnownCompatibilitySurface` pins the entire
    `/v1/connectors/odoo/*` inventory — verb, template and **effective** policy (action override
    unioned with the controller default). A fourth source-wide read cannot appear without editing
    this list.
  - `SourceWideOdooOperationalPosts_RemainRegisteredAndUnchangedByTheReadGuard` states the four
    execution POSTs positively, so "did the read cleanup touch execution?" has a single answer.
  - `GenericConnectorIdReads_NeverResolveASoleInstance` guards the regression that would quietly
    undo C+1 — a generic read "helpfully" falling back to the organization's sole Odoo connector
    instead of answering 404, reintroducing the exact multi-instance defect C+1-D fixed.
  - `OnlyTheLegacyOdooController_ResolvesASoleInstance` confines sole-instance resolution to the one
    controller whose routes legitimately carry no connector id.
  - `TheC1LegacyReadSet_IsExactlyThreeStillLiveActions` records that C+1 owns exactly those three
    reads, and that `GET /v1/connectors/odoo` and the config tombstone are **not** C+1's work.
  - **What is deliberately NOT asserted:** that the three GETs perform no database work. They still
    resolve a sole instance, and that is correct — they have not been retired. Asserting otherwise
    would assert an unapproved retirement.
- **Non-vacuity: 4/4 detected, all reverted.** A present marker made the source detectors fail; a
  fourth source-wide GET failed the inventory pin; weakening `backfill` from Manage to Operate
  failed the POST guard; a component-level helper import failed the frontend guard.
- **No new RLS proof required.** C+1-E adds no tenant database path and changes no query — the
  requirement in `docs/09_TESTING_RULES.md` attaches to tenant-scoped data paths, and there is no
  new or changed one here. The existing real-RLS suite stays green inside the full API run.

**FUTURE RETIREMENT — RECOMMENDATION ONLY, NOT IMPLEMENTED, REQUIRES SEPARATE APPROVAL.**
**[SUPERSEDED — approved and implemented as recommended, plus the deletion of
`GET /v1/connectors/odoo`. See "C+1 Source-Wide Read Retirement" at the end of this document.]**
Recorded so the analysis is not lost, and binding on nothing:

| Route | Recommendation | Why it differs |
|---|---|---|
| `GET /v1/connectors/odoo/sync-history` | **410 tombstone** | had live frontend callers until `ba06d83`, so stale cached bundles are plausible |
| `GET /v1/connectors/odoo/discovery` | **410 tombstone** | same |
| `GET /v1/connectors/odoo/sync-plan` | **physical deletion** | caller-traced dead *before* C+1 began, so no stale bundle can call it |

The local precedent is D5-B's configuration retirement: the route stays registered, authorization
runs **first** (so retirement never becomes a disclosure of which routes exist), the tombstone
performs **no** connector lookup, and it emits structured telemetry rather than an audit row. No
retirement error code has been created, and `contracts/error-codes.md` is untouched — a new code is
part of that separate step, not this one.

**C+1-E required NO backend change, NO frontend change and NO migration.** V037 remains head; V038
does not exist. `docs/05_API_SPEC.md` is unchanged because the API itself is unchanged.

### Scope

C+1 replaces the source-wide, sole-instance-resolved reads (`GET /v1/connectors/odoo/sync-history`,
`GET /v1/connectors/odoo/discovery`) with connector-ID-addressed generic reads. It does not touch
execution (`POST /v1/connectors/{id}/discovery` and the other three generic execution routes are
unaffected), does not implement a second connector, does not touch scheduler identity, the
data-driven mapping engine, `retry_policy`/`rate_limit_policy`/`event_type_definitions` consumption,
or any `odoo_*` table rename.

### Instance and tenant authority (unchanged rule, restated for this surface)

```
validated JWT -> trusted org claim -> connector loaded by (connectorId, organization)
  -> only then inspect persisted source_system -> dispatch/read source-specific state
```
Never: accept `organization_id` from client input; resolve `connectorId` globally before checking
tenant; choose an instance from `source_system`; pick "the first connector of a source type". A
cross-tenant connector id stays indistinguishable from a nonexistent one — both 404 `NOT_FOUND`.
`source_system` matching stays exact, ordinal, case-sensitive — no normalization, no fallback.

### Provider lifetime (corrected during design review)

`IConnectorHistoryProvider`-style and `IConnectorDiscoveryReadProvider`-style abstractions are
approved as OPTIONAL, `source_system`-keyed, exactly like `IConnectorAdapter`. Their
implementations perform per-request, tenant-scoped database reads, so — like `IConnectorAdapter`
and unlike `IConnectorConfigurationProvider` — **both the providers and their resolvers must be
SCOPED, never singleton.** A singleton resolver capturing a scoped provider is the exact captive-
dependency defect `ProductionCompositionTests.EveryRegisteredService_ResolvesFromARequestScope`
already exists to catch (see "D3C-C also fixed a PRODUCTION DI DEFECT" above for the historical
precedent). Duplicate `source_system` registrations fail deterministically at construction, matching
`ConnectorAdapterResolver`. No new `ConnectorCapabilities` flag is added — absence of a registered
provider remains the sole support signal, consistent with the existing `IConnectorConfigurationProvider`
optionality reasoning (only that reasoning carries over; its singleton LIFETIME does not).

### Generic history route

```
GET /v1/connectors/{connectorId}/sync-history      ConnectorRead
```
Response item `ConnectorSyncRun` carries exactly the existing `OdooSyncRun` fields, unrenamed field
by field, because every one is already adapter-independent: `sync_run_id`, `connector_id`,
`organization_id`, `mode`, `trigger`, `started_at`, `finished_at`, `status`, `records_fetched`,
`events_dispatched`, `duplicates_skipped`, `failed_records`, `error_message`. No per-model
breakdown is added to this generic contract.

**Pagination — cursor-based, mandatory:**
- Ordering: `started_at DESC, sync_run_id DESC` (deterministic tiebreak, no schema change needed).
- Cursor: opaque, versioned encoding of both ordering values; clients must not depend on its
  internal representation.
- `limit`: default 20, maximum 100. Fetch `limit + 1` to compute `has_more`.
- `has_more = true` -> return exactly `limit` records; `pagination.cursor` is derived from the final
  RETURNED row. `has_more = false` -> `pagination.cursor = null`.
- `pagination.total = null` — `ApiPagination.Total` is nullable and
  `contracts/standard-api-response.json`'s `pagination` object has no `required` list, so omitting
  it is using the existing contract as specified, not redesigning it. No `COUNT` query is added
  merely to populate it.
- Malformed cursor -> 422 `VALIDATION_ERROR`. Invalid limit -> 422 `VALIDATION_ERROR`. Both use the
  existing validation convention; no new `BAD_REQUEST` pagination convention is introduced.
- **No pagination-index migration in the initial implementation.** The existing
  `idx_odoo_sync_runs_org_connector` index is used as-is; an index extension is a separately
  reviewed optimization if measurement ever shows it is needed.

### Generic discovery read

```
GET /v1/connectors/{connectorId}/discovery      ConnectorRead
```
A READ of the most recently PERSISTED discovery snapshot. It does not run discovery —
`POST /v1/connectors/{connectorId}/discovery` remains the execution operation, unchanged.

Response: `connector_id`, `organization_id`, `status`, `error`, `discovered_at`, `entities[]` using
the EXISTING `ConnectorDiscoveredEntity` shape (`Name`, `Group`, `FieldCount`, `Available`,
`Accessible`, `RecommendedForSync`), extended with two small additive fields proven necessary by
auditing the actual `OdooDiscoveryPanel` frontend component: `Warnings` and `AccessError`. No Odoo
vocabulary (ORM model names, module names, domain taxonomy) is added to this generic type — the
frontend regroups the flat `entities` list by `Group` and derives any rollup/recommended-list
presentation client-side rather than the server duplicating it.

**Verified persisted status vocabulary — do not assume more than source supports.** Direct
inspection of `OdooDiscoveryService` shows exactly one call site writes a persisted snapshot
(`SaveSnapshotAsync`, reached only after `Status = "success"` is constructed); the failure path
(`FailSnapshot`, `Status = "failed"`) is returned directly to the caller of the live execution
operation and is **never persisted**. Consequently a snapshot obtained through this READ route can
currently only ever show `status = "success"`. This is recorded as a fact about today's
implementation, not a permanent constraint on the generic contract's shape.

**No discovery snapshot has ever been created for a connector -> 404 `NOT_FOUND`.** This preserves
the CURRENT approved behavior of `GET /v1/connectors/odoo/discovery` exactly (it already 404s when
`snapshot is null`). There is no synthetic `"never_run"` status value — a response body exists only
when a persisted snapshot exists.

### Odoo-specific discovery detail (approved replacement for an earlier polymorphic proposal)

```
GET /v1/connectors/{connectorId}/odoo/discovery-detail      ConnectorRead
```
The `odoo` path segment selects the SOURCE-SPECIFIC CONTRACT; it never selects the connector
instance — `{connectorId}` alone does that, and `organization_id` never appears in the path or as a
parameter. Security order is unchanged: JWT -> org claim -> connector loaded by `(connectorId, org)`
-> verify persisted `source_system == "odoo"` exactly -> read Odoo-specific detail.

Response: `odoo_version`, `api_mode`, `timezone`, `date_format` — exactly the four fields
`OdooDiscoveryPanel.tsx` actually renders from today's snapshot, verified field-by-field against the
component. Every other field the legacy `OdooDiscoverySnapshot`/`OdooSyncPlan` DTOs carry
(`modules`, `modules_detected`, `sync_type`, `priority`, `required_fields_available`,
`available_fields`, `missing_fields`, `sync_enabled_recommended`, and `OdooSyncPlan`'s duplicate
copies of `organization_id`/`connector_id`/`odoo_version`/`api_mode`/`timezone`/`date_format`) is
dead weight the panel never reads and is deliberately NOT carried forward.

A same-tenant connector whose `source_system` is not exactly `"odoo"`: **no exact existing
precedent covers this scenario** — every current route either resolves Odoo instances by filtering
`source_system == "odoo"` before load (the legacy sole-instance routes) or dispatches generically
with no source name in the path at all (the execution routes). The closest and most consistent
existing convention is 404 `NOT_FOUND` — matching how both "no discovery snapshot" and "cross-tenant
connector" already mean "this specific resource does not exist in this shape for this connector".
This is a recommendation for implementation-time review, not an assertion of settled precedent.

**No generic "detail provider" abstraction is created for this.** A future second adapter that
proves it needs its own source-specific discovery detail gets its own strongly typed route under
its own adapter namespace (e.g. `GET /v1/connectors/{connectorId}/{its-source}/discovery-detail`)
after its own review — never a shared polymorphic contract, discriminator, `object`, `dynamic`, or
`JsonElement` escape hatch. Odoo's presentation stays exactly where D6 already put it: behind the
frontend adapter-component registry.

### Error semantics (frozen)

| Case | Result |
|---|---|
| Nonexistent connector | 404 `NOT_FOUND` |
| Cross-tenant connector | 404 `NOT_FOUND`, indistinguishable from nonexistent |
| No registered adapter for the persisted `source_system` at all | existing `UNSUPPORTED_CONNECTOR_SOURCE` semantics, where applicable |
| Adapter exists, history read unsupported | 422 `CONNECTOR_OPERATION_NOT_SUPPORTED` |
| Adapter exists, discovery read unsupported | 422 `CONNECTOR_OPERATION_NOT_SUPPORTED` |
| History exists, zero records (this page or overall) | 200, empty list, `has_more: false`, `cursor: null` |
| No discovery snapshot ever created | 404 `NOT_FOUND` |
| Malformed pagination cursor | 422 `VALIDATION_ERROR` |
| Invalid pagination limit | 422 `VALIDATION_ERROR` |

No new error family is introduced. `contracts/error-codes.md` is already known to have drifted from
the runtime error vocabulary (it does not list `AMBIGUOUS_CONNECTOR_INSTANCE`,
`UNSUPPORTED_CONNECTOR_SOURCE`, `CONNECTOR_OPERATION_NOT_SUPPORTED`, or
`ODOO_LEGACY_CONFIGURATION_RETIRED`, all already in production use before C+1) — this is recorded
as pre-existing debt, not broadened or fixed here.

### Database / RLS

**No migration. No V038. No table rename. No new table. No index change. No RLS/grant/policy
change.** All five `odoo_*` tables already carry `organization_id` and `connector_id`; existing
services already query by `connectorId`. The pre-existing `FORCE ROW LEVEL SECURITY` / `NULLIF`
inconsistency between `odoo_sync_runs`/`odoo_synced_records` (hardened) and
`odoo_discovery_snapshots`/`odoo_sync_run_models`/`odoo_model_sync_state` (not hardened the same
way) remains DEFERRED debt — not folded into C+1. Implementation must still add real-PostgreSQL
restricted-runtime-role tenant-isolation tests for every new DB-backed read path, and must not
assume the discovery-read path's RLS proof is interchangeable with the already-proven
`odoo_sync_runs` tests, since the underlying policy enforcement genuinely differs.

### Execution eligibility

`IOdooExecutionConfigurationResolver` is untouched and out of scope — neither read path calls it or
contacts Odoo. It remains a later blocker for a clean second adapter only, exactly as recorded
above under "D5-C — real Odoo adoption and activation" and in
`docs/ORQENTRA_CONTINUITY_HANDOFF.md`.

### Frontend cutover (design only)

`OdooActionRow` already receives the exact connector instance via the D6 adapter registry
(`AdapterActionRowProps.c`), so no source-system-wide instance resolution is needed in the new data
calls. Planned replacement: `getSyncHistoryOdoo()`/`getOdooDiscovery()` are replaced by
connector-ID-addressed calls to the three routes above. `OdooDiscoveryPanel` and
`SyncHistoryDrawer` stay Odoo-specific presentational components — the generic framework is not
made to look like Odoo merely to reuse them, and Odoo's presentation is not forced to look
generic merely to satisfy the framework.

### Retirement ordering (unchanged)

```
generic backend routes exist (this section)
  -> frontend cutover to the connector-ID routes
  -> prove (structurally) that the legacy source-wide GET routes have no live frontend caller
  -> separately approved retirement/tombstone of GET /v1/connectors/odoo/{sync-history,discovery,sync-plan}
```
The source-wide GET reads named in "Carried debt" above remain LIVE until every step above
completes. Retirement is not part of C+1's initial implementation.

---

## Generic Execution-Eligibility Abstraction — FOUNDATION SLICE (COMPLETE)

Descriptive workstream name only. **The repository names no successor phase to C+1, and none is
invented here** — this is not C+2, C+1-F or D7.

**Foundation slice: COMPLETE.** The overall workstream —
**Generic Execution-Eligibility Abstraction — remains IN PROGRESS**: the generic test-connection
verification CAS is **NOT IMPLEMENTED**, is a recorded blocker (see below), and is the **next required
slice**; a **second connector remains BLOCKED** until it lands.

> **SUPERSEDED — the paragraph above is the foundation-slice checkpoint and was accurate when written.**
> Both of its blockers have since been delivered and pushed. The generic test-connection **verification
> CAS is DELIVERED** — orchestration `8db998b`, live cutover `2fc1433` — so the workstream is no longer
> in progress and this is no longer the next required slice. The **second production connector is
> DELIVERED**: Microsoft Dynamics 365 Business Central, canonical identity
> **`dynamics365_business_central`**, whose Sync/framework-proof slice landed in `b5c459e`. Nothing is
> blocked on either count. The repository now holds **two** production connector adapters — `odoo` and
> `dynamics365_business_central`.

What this foundation establishes, durably:

- A **central closed-generic eligibility service** exists —
  `IConnectorExecutionEligibilityService<TConfiguration>` — and the **platform invariant is enforced
  centrally**, once, for every source system.
- The source builder is **constructor-composed behind the gate**, never passed into a call, so a
  consumer holds nothing it could use to skip the invariant.
- **Builders cannot define eligibility.** They receive already-approved facts and hold no repository,
  no secret store and no connector id.
- **One ownership-row version per resolution**, so no decision is ever derived across two reads.
- The Odoo projection is **pure and shared** by the live resolver and the new builder.
- **No live consumer was switched, and there is zero HTTP or runtime behaviour change.**
- **No migration**: V037 remains head; V038 does not exist.

**This slice changes NO runtime behaviour and NO HTTP response.** The Odoo execution services still
resolve through `IOdooExecutionConfigurationResolver`; nothing in production calls the new framework.
It is registered so composition and lifetimes are proven now, and exercised only by tests.

### Why a central service rather than a shared helper

The first design had each source provider call a shared eligibility helper. That is a **convention**,
and a convention cannot be enforced by a compiler: a provider that simply forgot to call it would
compile, pass its own tests, and execute a connector mid-secret-mutation or on an unverified
revision. The corrected architecture moves the decision into the framework:

- `IConnectorExecutionEligibilityService<TConfiguration>` (Scoped) performs **one**
  `GetOwnershipRowAsync` read and
  enforces the platform invariant for every source system: the pending-mutation fence, the one-way
  verification latch, `verified_configuration_revision == configuration_revision`, schema-version
  equality with the registered configuration provider, generic unconfigured handling, and
  `credential_ref` structural resolvability.
- Only when all of that passes does it invoke
  `IConnectorRuntimeConfigurationBuilder<TConfiguration>` — a **pure, source-specific projection**
  that holds no repository, no secret store and no connector id. **There is nothing for a builder to
  bypass the invariant with**, and it cannot perform a second ownership read even if it wanted to.
- The builder receives `ApprovedExecutionFacts`, an immutable projection of **that one row version**.
  Deriving ownership across two reads can describe a state the database was never in; this makes that
  impossible by construction rather than by discipline.

**No registry was built.** A by-source-system runtime-configuration registry would only be needed by a
generic consumer wanting heterogeneous runtime configuration, and none exists — the generic layer
never reads runtime configuration. Each source registers a **closed generic pair** and its own service
injects the eligibility service for its configuration type
(`IConnectorExecutionEligibilityService<OdooRuntimeConfiguration>`), receiving that exact type back:
**no marker interface, no downcast, and no `object`, `dynamic`, `Dictionary<string, object>` or
`JsonElement` anywhere on the path.**

### The gate is encapsulated, not merely correct

An intermediate shape passed the builder **into each `Resolve` call**. The invariant was still
enforced, but the gate was **not unbypassable at the consumer boundary**: a source execution service
had to *hold* a builder in order to call the service, and anything holding a builder can call
`builder.Build(...)` directly and skip the fence, the latch, revision equality, schema matching and
credential validation entirely. Correctness that depends on a caller choosing the longer route is a
convention again — the exact failure this abstraction exists to remove.

The service is therefore **closed over its configuration type and owns its builder through
construction**:

```
source execution service
  └─ IConnectorExecutionEligibilityService<TConfiguration>        ← the ONLY thing it injects
       └─ ConnectorExecutionEligibilityService<TConfiguration>
            ├─ IConnectorConfigurationRepository
            ├─ IConnectorConfigurationProviderResolver
            ├─ IConfiguration                       (credential-reference resolution)
            └─ IConnectorRuntimeConfigurationBuilder<TConfiguration>   ← composed, never passed in
```

A consumer has nothing to call but the gate. Adding a second connector is two DI lines — its builder
and its eligibility service — and no registry.

**Visibility, honestly.** `IConnectorRuntimeConfigurationBuilder<TConfiguration>` and
`ApprovedExecutionFacts` remain public: `OrqentraApi` is a **single assembly**, so `internal` would
grant no protection against the only realistic risk (a same-assembly source service), while
foreclosing an out-of-assembly connector from ever implementing a builder — a real cost to the
framework's extensibility for no gain. What *is* narrowed is construction: `ApprovedExecutionFacts`
has a private constructor and an `internal` factory, so **no builder can mint "approved" facts** for a
connector the gate would have blocked, and `OdooRuntimeConfigurationProjection` is `internal static`.
Accidental bypass is instead made **explicit and review-visible** by permanent structural tests:
no `Resolve` method may take a builder, the concrete service must obtain one by construction, only the
framework/its builders/the composition root may name the builder contract or `ApprovedExecutionFacts`,
and no live Odoo execution service may reference any of them.

### Two intents, never a boolean

`ResolveOperationalAsync` and `ResolveDesiredForVerificationAsync`. A caller selects a legitimate
**operation**; it can never assert that the invariant does not apply. `DesiredForVerification` relaxes
**only** the latch and revision-equality clauses — the fence, schema matching and credential validity
still apply, because mid-mutation the credential is legitimately ambiguous and there is nothing
meaningful to test.

### Odoo legacy, without teaching it to anyone else

The two snapshot-dependent ownership states stay Odoo's. The generic layer knows only that a
**source-managed fallback** exists and that the generic fences permit it; it never reads a key, never
names a migration state, and never uses the contents in a decision. `SourceManagedFallbackFacts`
reuses the ownership row's existing typed shape rather than inventing a parallel DTO. A connector
whose source registers no fallback — every future connector — always sees `null` there.

Odoo's projection was **extracted** into the pure `OdooRuntimeConfigurationProjection`, shared by the
live resolver and the new builder, so there is one copy rather than two that agree today. The
extraction is mapping only: every eligibility decision stayed exactly where it was, proven by the
existing Odoo eligibility, lifecycle, adoption and runtime-hint suites passing unchanged.

### Internal block reasons — no wire change

`ConnectorExecutionBlockedReason` is internal and maps 1:1 onto meanings that already exist; no
category is invented and **nothing reaches HTTP**. `ConnectorOperationOutcome`, `docs/05_API_SPEC.md`
and `contracts/error-codes.md` are all unchanged.

| Internal | ← existing status | → existing `OdooBlockedReason` |
|---|---|---|
| `Unconfigured` | `Unconfigured` | `unconfigured` |
| `NotVerified` | `BlockedUnverified` | `not_verified` |
| `RecoveryRequired` | `BlockedRecovery` | `recovery_required` |
| `SchemaUnsupported` | `SchemaUnsupported` | `schema_unsupported` |
| `CredentialInvalid` | `Invalid` | `credential_invalid` |

### Evidence

- **Seven-state equivalence, both intents** — the new service reaches the same meaning as the live
  resolver for all seven ownership states, compared against the same rows: runnable/blocked, blocked
  reason, configuration scope, projected fields, credential reference and `CanVerify`.
- **Non-bypass** — a hostile builder that returns a valid configuration for any input is **never
  invoked** for a connector blocked by pending mutation, revision mismatch, missing latch, schema
  mismatch, unconfigured state or an unusable credential reference; nor in the verification intent
  when a mutation is pending.
- **Structural — builder purity** — no runtime builder may depend on a repository, `ISecretStore` or
  the live resolver, or mention `GetOwnershipRowAsync`; the shared projection is static, sealed and
  stateless.
- **Structural — gate encapsulation** — no `Resolve` method may declare a builder parameter or be
  generic in the configuration type, and the concrete service must obtain its builder by
  construction. Verified non-vacuous: reintroducing a builder parameter on one `Resolve` method makes
  this test fail.
- **Structural — reachability** — only `ApprovedExecutionFacts.cs`,
  `ConnectorExecutionEligibilityService.cs`, `IConnectorRuntimeConfigurationBuilder.cs`,
  `OdooRuntimeConfigurationBuilder.cs` and `OrqentraApiServiceRegistration.cs` may name the builder
  contract or the approved facts; and `OdooConnectorService`, `OdooDiscoveryService`,
  `OdooBackfillService` and `OdooSchedulerService` may name neither those nor the gate — proving no
  consumer was switched in this slice. Both verified non-vacuous by injecting a reference and
  observing the precise expected failure.
- **Suites** — 28 foundation + 12 structural tests pass; 72 focused foundation/structural/composition/
  Odoo-regression tests pass; full `orqentra-api` suite **1799 passed / 0 failed / 180 skipped /
  1979 total**. Measured against the same suite at `cdd62b6` **in the same session and environment**
  (1939 total, identical 180 skips): the delta is exactly **+40**, the two new classes and nothing
  else. The 180 skips are the infra-gated real-PostgreSQL/Vault harnesses, which are not running in
  this session; they skip identically in both runs, so the comparison is controlled.

### RECORDED BLOCKER — Generic Test-Connection Revision Verification: NOT IMPLEMENTED

`TryMarkConfigurationVerifiedAsync` is the only writer of `verified_configuration_revision`, and its
**only production caller is legacy activation** (`OdooLegacyAdoptionService.ActivateAsync`, reached
solely by `POST /v1/connectors/{id}/configuration/activate-legacy`, which requires a legacy adoption
candidate). **Ordinary `POST /v1/connectors/{id}/test-connection` does not verify anything.**

Consequence: `GenericInitialUnverified` and `GenericUnverifiedUpdate` have **no production path to
become verified**. A brand-new connector can only ever reach `GenericInitialUnverified` and would
therefore be **permanently blocked** for discovery, sync and backfill.

**SECOND CONNECTOR: STILL BLOCKED** until a generic verification path exists. A successful generic
test-connection must eventually certify the **exact revision tested** through the existing CAS — a
stale result must be discarded, never applied to a newer revision. That is its own audit/design/
implementation slice and is deliberately **not** attempted here; this foundation writes no
verification, asserted by test. The caller inventory is pinned by a test that will fail — and must be
updated deliberately — when the verification path lands, so the blocker closes on purpose rather than
by being forgotten.

**No migration.** V037 remains head; V038 does not exist. No RLS, grant or repository-query change —
the existing `GetOwnershipRowAsync` read is reused byte-for-byte, so no new real-RLS proof is required.

> **STATUS UPDATE — the blocker above is now half closed.** The generic verification path EXISTS in
> production code; it has no live HTTP consumer yet. See the next section.

---

## Generic Test-Connection Verification CAS — SLICE A (COMPLETE)

Descriptive workstream name only; no numbered phase is invented.

**Slice A: COMPLETE.** The overall workstream — **Generic Test-Connection Verification CAS — remains
IN PROGRESS**: **Slice B, the live Odoo test-connection cutover, is the NEXT REQUIRED slice and is NOT
STARTED**, and a **second connector remains BLOCKED** until it lands.

> **SUPERSEDED — the paragraph above is the Slice A checkpoint and was accurate when written.** **Slice B,
> the live Odoo test-connection cutover, was delivered in `2fc1433`**, so the Generic Test-Connection
> Verification CAS workstream is complete and is no longer the next required slice. The **second
> production connector is DELIVERED**: Microsoft Dynamics 365 Business Central, canonical identity
> **`dynamics365_business_central`**, Sync/framework proof `b5c459e`. Nothing is blocked on either count.

What Slice A establishes, durably:

- A **generic typed orchestrator** owns ordinary runtime verification, so no connector author has to
  remember to certify a tested epoch.
- The **exact tested epoch is captured before the external call** and is the only input to the
  compare-and-set; there is **no post-test re-read** and **no retry** on any rejection.
- **A change arriving during the test is caught by the write, not by the gate** — the eligibility read
  already happened, and the CAS is the fence.
- **One source identity, ordinal, at every hand-off**: persisted `source_system` ≡ builder ≡ tester.
- The **live route is unchanged**; the orchestrator has no HTTP consumer, so production verification
  behaviour is exactly what it was.
- **No migration**: V037 remains head; V038 does not exist.

**ZERO public behaviour change.** No HTTP response, status vocabulary or error code moved:
`ConnectorOperationOutcome`, `ConnectorTestConnectionResponse`, `docs/05_API_SPEC.md` and
`contracts/error-codes.md` are untouched, and `partially_succeeded` mapping belongs to Slice B. The
live route still enters through `OdooConnectorService.TestConnectionAsync`, so **nothing reachable
from an HTTP request can move the verification latch** — legacy activation remains the only path that
does in production behaviour.

### Why an orchestrator rather than "remember to call the CAS"

The same argument as the eligibility gate. "Every connector author should call
`TryMarkConfigurationVerifiedAsync` after a successful test" is a convention: connector #2 forgets,
its configuration never becomes verified, it is permanently blocked for discovery/sync/backfill, and
nothing in the build fails. `ConnectorTestConnectionOrchestrator<TConfiguration>` owns the decision,
so a source implements only its own network semantics.

```
IConnectorTestConnectionOrchestrator<TConfiguration>        ← the only thing a consumer injects
  └─ ConnectorTestConnectionOrchestrator<TConfiguration>
       ├─ IConnectorExecutionEligibilityService<TConfiguration>
       ├─ IConnectorConnectionTester<TConfiguration>        ← composed, never a method argument
       └─ IConnectorConfigurationRepository                 ← the CAS lives HERE and nowhere else
```

### The order is the safety property

```
1. resolve the DESIRED configuration        ← ONE ownership row read
2. capture ConnectorVerificationCandidate   ← BEFORE any network call
3. run the source test                      ← slow, external, racy by nature
4. compare-and-set the CAPTURED epoch       ← exactly once, never re-read, never retried
```

Step 2 before step 3 is the whole design. The forbidden alternative — test, then read the connector,
then certify what is current — certifies a configuration nobody tested. `ConnectorVerificationCandidate`
is **internal**, with a private constructor and one internal factory, so no source-specific service can
mint "this epoch was tested"; it exists only when the resolution is eligible, `CanVerify` is true, a
schema version is present and the context carries an exact connector id.

### THE GATE CANNOT SEE A LATER MARKER, AND IS NOT SUPPOSED TO

There are two pending-mutation timings and they resolve in different places:

| Timing | Who catches it |
|---|---|
| marker exists **before** the eligibility read | the **gate** — tester never invoked, CAS never called |
| marker appears **after** the read, during the test | the **CAS** — tester runs, succeeds, verification refused |

The second case cannot be caught by the gate: the read already happened, and looking again would only
move the race while reintroducing the two-row-version hazard the eligibility foundation removed. **The
post-test compare-and-set is the fence**, and it sees the row as it actually is at write time. Every
rejection — `VerificationStale`, `SecretMutationInProgress`, `NotFound` — **discards** the result. There
is no retry loop and no second CAS on any path, asserted structurally over the source.

### The tester owns the network, and only the network

`IConnectorConnectionTester<TConfiguration>` receives an already-approved typed configuration and
returns `Succeeded`, which has exactly one meaning: **the real connection and authentication test
succeeded against the live instance.** There is deliberately no mock-mode or "would-have-worked"
success on this contract — a non-network success reaching the orchestrator would certify an epoch
nobody proved.

`OdooConnectionTester` is an **extraction**, not a second implementation: the live
`OdooConnectorService.RunTestAsync` now delegates to it, so ordinary test-connection and first legacy
activation still prove the same thing through one copy. Secret presence, Vault retrieval,
auto-detect/explicit mode, runtime-hint patching, health and every message are unchanged.

**Odoo's unconfigured local-dev mock success is deliberately preserved, and deliberately OUTSIDE the
tester.** `UnconfiguredGeneric` still returns a mock success with `mock_mode: true` and wire status
`succeeded` on the live path, because that branch sits ABOVE the delegation in `RunTestAsync`. The
generic layer remains correct and unpolluted — it blocks `Unconfigured`, invokes no tester, mints no
candidate and calls no CAS — so **a future connector does not inherit Odoo's compatibility affordance**.
Translating that blocked-unconfigured outcome back into today's mock response is Slice B's job.

### The tester read boundary, and the ONE accepted exception

The binding rule is precise, and it is not "a tester performs no reads":

> **SOURCE TESTERS MUST NOT PERFORM IDENTITY, CONFIGURATION, ELIGIBILITY OR OWNERSHIP READS.**

A tester acts on the connector it was **given**. Discovering which connector it is — by id, by
listing, or by source system — would let it act on one the eligibility gate never approved. Enforced
structurally: no tester may name `IConnectorConfigurationRepository`, `GetOwnershipRowAsync`,
`TryMarkConfigurationVerifiedAsync`, `ConnectorVerificationCandidate`, `GetByIdAsync`,
`ListByOrgAsync`, `ListAllEnabledBySourceSystemAsync`, `ResolveSoleAsync`,
`TryResolveSoleConnectorIdAsync` or `RequireSoleConnectorIdAsync`.

**ACCEPTED, BOUNDED, NON-PRECEDENTIAL EXCEPTION.** `OdooConnectionTester` performs exactly one
connector read — `OdooConnectorInstance.RequireAsync` → `FindAsync(connectorId, organizationId)` —
**solely because the existing Odoo health persistence API mutates and saves a `ConnectorRecord`**, and
no repository primitive writes health without one. It is:

- **exact-instance**: both arguments come from the trusted `ConnectorExecutionContext` (JWT org, route
  connector id). No enumeration, no sole-instance resolution, no cross-tenant reach;
- **excluded from every decision that matters**: it does not determine eligibility, does not construct
  the verification candidate, does not supply the configuration revision or schema version, does not
  supply the `source_system` used for identity matching, and does not choose the CAS epoch. The
  post-test compare-and-set still uses **only** the candidate captured from the original
  ownership-row resolution;
- **permanently inventoried** by a structural test naming it as the single exception, so it stays
  review-visible and cannot silently expand.

**Future connector testers must not copy this pattern** without separate justification. Removing it
would need either a health-write primitive that takes no record, or the record threaded down from a
caller that already holds one.

### ONE SOURCE IDENTITY, ENFORCED AT EVERY HAND-OFF

A binding rule, not a convention:

```
persisted source_system  ≡  runtime builder SourceSystem  ≡  connection tester SourceSystem
```

**Exact ordinal identity — no trim, no case-fold, no alias, no normalisation.** The eligibility gate
already compares the composed builder against the row; the orchestrator now compares the composed
tester the same way, **before invoking it**. Both mismatches throw `InvalidOperationException`: since
each collaborator arrives by construction, a disagreement means DI resolved the wrong closed generic
for this connector — a composition fault, not a connector state, so it must not be given a blocked
reason or a wire value. Nothing is live, so neither reaches an HTTP response, and **no public error
code was added**.

The identity compared is the **persisted** one, carried on `ConnectorExecutionResolution<T>.SourceSystem`
from the single ownership row. It is never re-read, never taken from a request, and never inferred
from `TConfiguration` — which a miswired registration would get wrong in exactly the same way the
check exists to catch.

Without this, `IConnectorConnectionTester<T>.SourceSystem` would be decorative metadata, and a
registration naming the wrong adapter would authenticate one source's connector against another
source's client and then certify the epoch on the strength of it. Two guards pin it: a runtime test
(mismatched tester ⇒ throws, tester invocations 0, CAS calls 0) and a composition test resolving the
real graph so a miswired pair fails during development rather than on first contact with a connector.

### Health is not verification

Health is written by the source tester, where the source semantics are known, and is **independent of
the CAS outcome**: a successful test against a since-changed revision still means Odoo answered.
Execution eligibility reads no health, and no verification outcome changes health. Unchanged from
before this slice; `OdooConnectorHealth` is one shared copy rather than two.

### A narrowing that came free, and matters

`OdooConnectorService` previously held `IConnectorConfigurationRepository` for one legitimate purpose —
patching runtime hints — which also handed the live service `TryMarkConfigurationVerifiedAsync`. It now
takes the one-method `IOdooRuntimeHintStore` instead. **No Odoo execution service can reach the
verification CAS at all**, and two pre-existing guards were updated to assert the stronger property.

### Evidence

- **Races, all deterministic** (TaskCompletionSource, no sleeps): marker before the read → tester 0,
  CAS 0; marker during the test → tester ran, CAS refused once, latch untouched; revision changed
  during the test → `VerificationStale`, CAS called with the **captured** epoch 7 and never 8;
  secret mutation started *and completed* during the test → the new epoch is not certified by the old
  secret; no concurrent change → the exact tested epoch verified; failed test → CAS 0 and the older
  verified revision **not erased**; both legacy states → tester ran, CAS 0, latch still null.
- **Structural**: the CAS caller inventory is now {contract, implementation, orchestrator, legacy
  activation}; **no live consumer resolves the orchestrator**; no tester may name the configuration
  repository, the CAS, `GetOwnershipRowAsync` or the candidate; the orchestrator performs no read after
  the tester; the candidate is internal with one internal factory. Each verified non-vacuous by
  injecting the defect and observing the precise expected failure, then reverting to byte-identical
  source (SHA-256 checked).
- **Suites**: 16 orchestrator + 22 structural tests pass; 303 focused Odoo/execution/composition/guard
  tests pass; full `orqentra-api` suite **1825 passed / 0 failed / 180 skipped / 2005 total**, measured
  against the same suite at `c83d4f9` **in the same session** (1979 total, identical 180 skips) — the
  delta is exactly **+26**, the new tests and nothing else. The 180 skips are the infra-gated real
  PostgreSQL/Vault harnesses, not running in this session.

### Database

**No migration. No SQL change. No repository-query change.** The existing
`TryMarkConfigurationVerifiedAsync` primitive is reused byte-for-byte — it already checks organization,
connector, expected revision, expected schema version and marker-is-null in one statement, and already
has real-PostgreSQL race and RLS proof under the restricted runtime role
(`ConnectorConfigurationCasRlsTests`, `ConnectorSecretMutationCasRlsTests`). **REAL-RLS NOT REQUIRED**
for this slice: it adds orchestration over an unchanged primitive and no live HTTP path reaches it.
V037 remains head; V038 does not exist.


---

## Generic Test-Connection Verification CAS — SLICE B, LIVE CUTOVER (COMPLETE)

Descriptive workstream name only; no numbered phase is invented.

**THE VERIFICATION BLOCKER IS CLOSED.** Ordinary `POST /v1/connectors/{connectorId}/test-connection`
now runs through the generic orchestrator, and a successful real test certifies the exact epoch it
tested. `GenericInitialUnverified` and `GenericUnverifiedUpdate` finally have a production path to
become verified, and an activated connector whose configuration is edited or whose secret is rotated
is no longer a permanent dead end.

**Generic Execution-Eligibility Abstraction remains IN PROGRESS**: discovery, sync and backfill still
run on `IOdooExecutionConfigurationResolver`. That is finishing Odoo as the reference consumer, not a
framework gap - a new connector never touches that resolver.

### The live call graph

```
POST /v1/connectors/{id}/test-connection            [Authorize ConnectorOperate]
  ConnectorExecutionController                       <- HttpContext ENDS HERE
    tenant-safe (connectorId, organization) lookup   -> 404, nothing audited
    adapter from persisted source_system             -> 409, nothing audited
    context = org (JWT) + connectorId (route) + sub claim
            + Provenance( middleware request id , socket peer address )
    ConnectorAdapterBase capability gate             -> 422, nothing audited
      OdooConnectorAdapter                            <- source-specific code begins
        IConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration>
          * connector_test_connection_requested       FAIL-CLOSED, pre-Vault
          try
            ResolveDesiredForVerificationAsync        ONE ownership row
            ordinal tester == persisted source_system
            capture ConnectorVerificationCandidate    BEFORE the network
            OdooConnectionTester                      Vault -> auth -> hint -> health
            TryMarkConfigurationVerifiedAsync         EXACTLY ONE, no re-read, no retry
          finally
            * connector_test_connection_completed     BEST-EFFORT, every terminal path
        map outcome -> ConnectorTestOutcome           incl. Odoo unconfigured mock
  ConnectorTestConnectionResponse -> HTTP 200
```

### Audit is owned by the orchestrator, not by each connector

The audit pair was briefly designed to live in the source adapter. That would have made mandatory
auditing a CONVENTION - "every connector author must also remember to wire it" - which is the exact
failure this programme rejected for eligibility and again for verification.
`IConnectorTestConnectionAudit` is a constructor dependency of
`ConnectorTestConnectionOrchestrator<TConfiguration>`, and `TestAsync` is its only entry point, so
connector #2 receives the policy whether or not its author knows it exists.

`connector_test_connection_requested` records the action the user ASKED FOR. An event named for
verification would have been false for every state that can never verify - recovery-blocked,
unconfigured, and both source-managed fallback states. Verification is terminal metadata on
`connector_test_connection_completed`, with `source_test` and `verification` discriminators.

**Cancellation, strengthened deliberately.** The requested audit honours the request token because
nothing has happened yet. The completion attempt uses a token INDEPENDENT of the request: passing the
request token would suppress the record in exactly the case that matters most - a client that
disconnects during the external call, after a credential was spent and possibly after an epoch was
certified. It cannot hang; the driver bounds the connection and command, and no background work is
started. See `docs/03_BACKEND_RULES.md`.

**The audit payload has no free text to sanitise.** The orchestrator projects its outcome onto
`ConnectorTestConnectionAuditFacts` - closed enumerations and numbers only - so the message, the
warnings and the source version are dropped at that boundary rather than filtered later.

### Provenance transport

`ConnectorExecutionContext` gained `Provenance` (request id, socket peer address). It travels there
because that context is already the ONE value crossing controller to adapter to orchestrator, and it
already carries `ActorUserId` for the same reason; widening every generic operation signature to
serve one action would have made TestConnection the odd operation out. Populated ONLY in the
controller - `IHttpContextAccessor` appears nowhere in this service and HttpContext stops at the
controller boundary.

**Provenance is inert.** A structural test proves neither `RequestId` nor `IpAddress` appears in the
eligibility service, the verification candidate, the approved facts, any runtime builder or any
connection tester. It is never an authorization, eligibility or CAS input.

### Wire mapping

| Outcome | `status` | Notes |
|---|---|---|
| Verified | `succeeded` | The latch moved. The wire carries NO verification flag - the configuration endpoint owns that fact. |
| SucceededWithoutVerification | `succeeded` | A source-managed fallback has no epoch to certify. |
| EligibilityBlocked / Unconfigured | `succeeded` | **Odoo compatibility only** - the local-development mock message and warning, unchanged. |
| EligibilityBlocked, all other reasons | `failed` | Blocked by state, with the resolver's existing safe reason. |
| SourceTestFailed | `failed` | Health already `failed`; an older verified revision is NOT erased. |
| VerificationStale | `partially_succeeded` | + "the configuration changed while the test was running..." |
| VerificationBlockedByMutation | `partially_succeeded` | + "a credential change is in progress..." |
| VerificationConnectorMissing | `partially_succeeded` | + "the connector was not available when the result was recorded..." |

`succeeded` means THE SOURCE ANSWERED and never means "verified" - it is returned for a certified
epoch, a legacy-owned connector and the mock alike. Vault unreachable remains 503
`SECRET_STORE_UNAVAILABLE`. No new error code.

**The Odoo unconfigured mock is preserved and stays Odoo's.** The generic layer blocks it, invokes no
tester, mints no candidate and calls no CAS; the mock response is reconstructed in Odoo's own mapper.
There is no mock concept anywhere in the generic contracts, and a structural test forbids one.

### Health and runtime hints, unchanged

Health is written by the source tester and is INDEPENDENT of the verification outcome: a successful
test against a since-changed revision still means the source answered, so health stays `healthy`.
Eligibility reads no health. The runtime hint remains CAS-bound to the tested epoch, so a stale test
cannot install its dialect against a newer revision - the hint and the verification fail together, on
the same predicate, for the same reason.

### Legacy, untouched

`LegacyManaged` and `LegacyAdoptionCandidate` still run a real test, still report their existing
result, and reach no compare-and-set: `CanVerify` is false, so no candidate exists. No activation, no
adoption, no latch, no Manage bypass. `OdooLegacyAdoptionService` is unchanged.

### Frontend, shipped atomically

The previous UI branched `succeeded` versus everything-else, so `partially_succeeded` would have
rendered "Connection failed" in an error state - a red banner on a connector whose connection is
fine. It now distinguishes three outcomes, adds a `connection-warning` state, renders
`res.warnings` for test-connection (which previously discarded them, including the mock notice), and
refetches connector state after `succeeded` and `partially_succeeded` so the authoritative
configuration endpoint reports verification rather than the UI inferring it from a status.

### Old path

`IOdooConnectorService.TestConnectionAsync` is RETAINED, not removed: the still-live legacy
sole-instance route `POST /v1/connectors/odoo/test-connection` calls it, and retiring that route is
frozen out of scope. `RunTestAsync` is retained for legacy activation. Both paths converge on the one
shared `OdooConnectionTester`, and a structural test proves the adapter keeps no second ordinary path.
**Known asymmetry, recorded:** the legacy sole-instance route does not verify. Its retirement remains
a separately approved step.

### Evidence

- 27 orchestrator tests including the full race matrix, audit ordering, the fail-closed abort and the
  cancellation-independence proof; 38 structural guards; 7 wire-mapping tests; 89 frontend tests in
  the connectors page suite.
- **REAL-POSTGRESQL GATE — GREEN.** Run against the disposable `orqentra_rls_test` database as the
  actual restricted `orqentra_api` role, proved from the database's own answer rather than a
  connection-string name: `session_user = current_user = orqentra_api`, `rolsuper = f`,
  `rolbypassrls = f`, and `SELECT` on `audit_log` refused with SQLSTATE `42501` while both INSERTs
  succeed.
  - `TestConnectionVerificationLiveRlsTests` — **10 passed**. The LIVE authenticated route end to
    end: JWT and the Operate policy, tenant resolution, `PostgresConnectorRepository` for both the
    connector lookup and the ownership row, the generic eligibility service, the generic
    orchestrator, the real compare-and-set and the real audit writer. Only
    `IConnectorConnectionTester` is faked — the external Odoo/Vault seam — and a positive
    composition test asserts the host resolves the PRODUCTION orchestrator, the PRODUCTION
    `PostgresConnectorRepository` and the PRODUCTION audit writer, rather than trusting the absence
    of an override.
    Proved: `GenericInitialUnverified` at epoch 7 and `GenericUnverifiedUpdate` at epoch 6 each
    certify their EXACT tested epoch in real PostgreSQL; a sibling connector in the same
    organization is untouched; a cross-tenant connector id is 404 with tester invocations 0, no
    verification and NO audit row for either tenant; both audit events land with
    `resource_type = connector` and safe bounded content; and the STALE RACE on the live path —
    the epoch advanced to 8 while the source test was held open, the request returned
    `partially_succeeded`, and epoch 8 was left uncertified while the trail recorded
    `verification = blocked_stale` against the tested epoch 7.
  - `ConnectorTestConnectionAuditRlsTests` — **6 passed**, driving the production writer directly to
    prove the non-null `ip_address` binding that a TestServer request cannot produce.
  - Whole `Tenancy` real-RLS suite: **142 passed / 0 failed / 0 skipped.**
- Full `orqentra-api` suite with the RLS environment present: **2022 passed / 0 failed / 38 skipped**
  (the 38 are the pre-existing real-Vault-server harness, gated by its own separate environment
  variable — not RLS).
- No grant, policy or schema was changed to make any of this pass.

**No migration. No SQL change. No RLS or grant change.** V037 remains head; V038 does not exist.


---

## Generic Operational Execution FOUNDATION — COMPLETE

Descriptive workstream name only; no numbered phase is invented.

**NON-LIVE BY DESIGN. ZERO OPERATIONAL CONSUMERS.** Discovery, sync, backfill and the scheduler all
still gate themselves through `IOdooExecutionConfigurationResolver.ResolveOperationalAsync`. This
slice adds the reusable admission boundary they will move onto, proves its composition and its
guarantees, and changes **no HTTP response, no route, no query and no frontend**.

### Why not simply inject the eligibility gate into each source service

That was the shape `docs/06` previously described, and it is **objectively weaker than what the
repository can enforce**. It replaces one caller convention with another: a service that HOLDS
`IConnectorExecutionEligibilityService<T>` can decline to call it, or call it and execute on the
blocked branch anyway, and nothing in the build fails. This is the third time the same convention
has been refused — after eligibility itself and after the mandatory test-connection audit pair — and
the correction is the same each time: move the decision into the framework and leave the source
nothing to bypass it with.

### The shape

```
caller
  -> IConnectorOperationOrchestrator<TConfiguration, TRequest, TResult>
       1. eligibility.ResolveOperationalAsync         ONE ownership row read, inside the gate
       2. blocked / not found -> return               the executor is never reached
       3. ordinal executor SourceSystem == persisted  before any source code runs
       4. executor.ExecuteAsync(context,              the ALREADY-APPROVED configuration
                                approvedConfiguration,
                                request, ct)
  -> ConnectorOperationalRun<TResult>
```

There is no step 5. **Nothing is re-read after the gate** — no second ownership read, no
configuration re-fetch, no post-execution compare-and-set.

### One open generic, not one orchestrator per operation

`ConnectorOperationOrchestrator<TConfiguration, TRequest, TResult>` is registered **once**:

```csharp
services.AddScoped(typeof(IConnectorOperationOrchestrator<,,>),
                   typeof(ConnectorOperationOrchestrator<,,>));
```

A source adds **one executor registration per operation** and nothing else. No registry, no marker
interface, no downcast, and no `object`, `dynamic`, `Dictionary<string, object>` or `JsonElement`
anywhere on the path.

**`TResult` is the SOURCE's own result type, deliberately.** A generic outcome type would look
tidier but `OdooSyncResult` carries `models[]`, `skipped_models[]`, `skipped_fields[]`, `sync_mode`
and `blocked_reason`, none of which the generic sync outcome can represent — and the still-live
legacy sole-instance routes return those DTOs verbatim. A generic result would therefore force those
routes either to change their responses or to stay on a second eligibility engine. Keeping `TResult`
source-shaped is what will let the adapter, the legacy routes and the scheduler share **one** gate
while every wire response stays byte-identical. Both `TRequest` and `TResult` are opaque: the
framework never inspects either, and a structural test proves it.

### The executor contract

```csharp
public interface IConnectorOperationExecutor<TConfiguration, TRequest, TResult>
    where TConfiguration : class
{
    string SourceSystem { get; }
    Task<TResult> ExecuteAsync(
        ConnectorExecutionContext context,
        TConfiguration configuration,   // ALREADY APPROVED
        TRequest request,
        CancellationToken ct = default);
}
```

**`ConnectorRecord` does not cross this boundary, and a structural test forbids it.** It carries
broader persistence state than source execution needs — including `ues_mapping`, which holds the
frozen legacy snapshot — and admitting it would create a second path from persistence state into
source execution and weaken what "already-approved typed runtime configuration" means. It may not be
smuggled through a request or a run envelope either. A source that needs tenant-scoped persistence
takes a NARROW capability port, the way `IOdooRuntimeHintStore` already does; the sync cutover will
need such a port for its health write, and that mechanism is deliberately not pre-designed here.

### Constructor composition is not enough on its own

An executor being unable to self-approve stops it approving itself. It does **not** stop a source
service injecting an executor and calling it directly with a configuration the service built. So the
foundation adds a permanent **direct-consumer inventory**: in production,
`IConnectorOperationExecutor<,,>` may be named only by its own contract file and by the orchestrator.
`OdooDiscoveryService`, `OdooConnectorService`, `OdooBackfillService`, `OdooSchedulerService`,
`OdooConnectorAdapter` and `ConnectorExecutionController` are each named and forbidden individually,
so a violation reports the offender rather than a set difference.

### The run result carries an outcome, never the decision inputs

`ConnectorOperationalRun<TResult>` exposes eligibility, the blocked reason, a safe diagnostic and the
source's result. It does **not** expose `ConnectorOwnershipState`, the ownership row, or the approved
facts — a consumer that could see the decision inputs could re-litigate a decision already made.

**It carries no `ConfigurationRevision`, on purpose.** No current invariant needs one: operational
execution is start-time admission and writes no durable claim an epoch would fence. The two places an
executed epoch would genuinely be useful — `odoo_discovery_snapshots` and `odoo_sync_runs` — have no
column to record it in, and adding one needs a migration this workstream does not create. Carrying it
"in case" would also force a misleading value onto every blocked run, where no epoch was executed at
all and `0` would read as a real epoch.

### OD-2 — the legacy-fallback disagreement is UNREACHABLE BY CONSTRUCTION

The operational audit raised a possible disagreement: if `IsLegacyExecutionPermitted` were true while
`LegacySnapshot` were null, the live resolver would answer `unconfigured` and the generic gate
`credential_invalid` — two different wire values for one row.

**It cannot happen, and this is a property of the expression rather than a data convention:**

```csharp
public bool HasLegacySnapshot => LegacySnapshot is not null;

public bool IsLegacyExecutionPermitted
    => PendingSecretMutationId is null
       && VerifiedConfigurationRevision is null
       && HasLegacySnapshot;          // <- the implication is a CONJUNCT
```

`LegacySnapshot` is `required init`, so it cannot be removed after construction either. The
`&& row.LegacySnapshot is not null` in the eligibility service's fallback branch is therefore
provably redundant, and is retained as a defensive belt.

Proven permanently, at both levels the audit asked for:

- **Ownership level** — the whole column cross product (revision x verified x marker x snapshot) is
  swept; every row that permits fallback has a snapshot, no snapshot-less row ever permits fallback,
  and **exactly two** ownership states permit it (`LegacyManaged`, `LegacyAdoptionCandidate`) — so no
  eighth state was introduced and none was needed.
- **Eligibility level** — the same cross product is resolved through BOTH engines and compared; there
  is no combination where they disagree about runnability or about the stable public reason.

**No production behaviour was changed.** Removing the conjunct in a non-vacuity probe made all four
invariant tests fail *and* made the two engines disagree — which is what confirms the tests are the
reason the disagreement is unreachable, not decoration.

### Full live-versus-generic matrix

The seven-state theory already covered ownership. This slice adds the conditions that sit **outside**
the ownership derivation and can still refuse execution, each compared against the live authority on
meaning rather than on enum names: schema version the provider does not serve, credential reference
present but unusable, missing configuration provider, pending marker outranking an otherwise perfect
row, pending marker outranking a legacy-managed row, and cross-tenant. A total-mapping test proves
every internal blocked reason has a stable public counterpart, so a new member cannot silently reach
a wire with no reason.

### What is deliberately NOT in this slice

| Not done | Where it belongs |
|---|---|
| `OdooDiscoveryExecutor`, `OdooSyncExecutor`, `OdooBackfillExecutor` | the three cutover slices |
| Switching discovery / sync / backfill | the three cutover slices |
| Any scheduler change | inherits the gate through `SyncNowAsync` at the sync cutover |
| `reset_sync_state` eligibility gating | **APPROVED, NOT IMPLEMENTED** — the backfill cutover |
| Removing `ResolveOperationalAsync` | the backfill cutover, once its caller count reaches zero |
| A source health persistence port | the sync cutover, which is the first operation that needs one |
| `configuration_revision` on snapshots / sync runs | deferred; needs V038 or later |

### Recorded, not acted on

- **`reset_sync_state`** reaches no eligibility gate today: the gate lives in `RebuildEventsAsync`,
  not `RunBackfillAsync`. Gating it is APPROVED and will change an ineligible connector's answer from
  **200 to 409 CONFLICT**. That is a deliberate strengthening — the mode clears operational
  deduplication state under a Manage-gated action — and it is **not implemented here**. `docs/05`
  stays unedited until the backfill cutover.
- **Discovery snapshots and sync runs record no `configuration_revision`.** Adding either is an
  observability strengthening needing V038 or later, and is not a blocker for the gate cutover. No
  post-operation compare-and-set is added to compensate.
- **Scheduler, unchanged.** `PollingEnabled` is false by default in both appsettings; source-wide
  scheduler enumeration remains fenced by `NotSupportedException` in `PostgresConnectorRepository`
  pending a dedicated scheduler identity; the scheduler performs a Vault `HasSecretAsync` pre-check
  before calling `SyncNowAsync`, which is known debt for future scheduler work and was not moved.
- **Connector `enabled` is not checked by ordinary execution eligibility.** Confirmed from the code:
  no execution path consults it and `CONNECTOR_DISABLED` is unused in `orqentra-api`. Adding the
  check would change platform execution semantics and needs a separate product/security decision, so
  it is recorded rather than buried.

### Evidence

- 28 orchestrator behaviour tests, 24 structural guards, 5 composition tests, 3 new ownership
  invariant tests and 13 new equivalence tests — **122 focused tests, all passing**.
- Full `orqentra-api` suite: **1935 passed / 0 failed / 196 skipped**. The 196 are the pre-existing
  real-PostgreSQL and real-Vault harnesses, gated by their own environment variables; none of the new
  tests is environment-gated.
- **Non-vacuity proven by injection and revert**, each reverted file confirmed byte-identical by
  SHA-256: a source service holding an executor fails the named-consumer and inventory guards; a
  premature orchestrator consumer fails the no-live-consumer and old-resolver guards; disabling the
  blocked branch fails 10 orchestrator tests; `OrdinalIgnoreCase` fails the exact-identity theory;
  removing the OD-2 conjunct fails all four invariant tests and the engine-agreement sweep.
- **The open generic gets real composition coverage.** `ProductionCompositionTests` skips generic type
  definitions and `ValidateOnBuild` cannot check an unclosed generic, so a dedicated suite supplies a
  TEST-LOCAL executor to close the form and proves scoped resolution, per-scope identity, and refusal
  from the root provider. It also asserts production registers **no** executor — which is what "zero
  live consumers" means in registration terms.

**No migration. No SQL change. No RLS or grant change. No public contract change.** V037 remains head;
V038 does not exist. Real-PostgreSQL proof is **not required** for this slice — no live consumer was
switched and no query changed — and each live cutover slice carries its own mandatory real-PG gate.


---

## Odoo Discovery Cutover — COMPLETE

Descriptive workstream name only; no numbered phase is invented.

**DISCOVERY IS THE FIRST LIVE OPERATIONAL CONSUMER OF THE GENERIC ORCHESTRATOR**, and
`OdooDiscoveryExecutor` is the **first production `IConnectorOperationExecutor<,,>`**. Sync, backfill
and the scheduler are untouched and still gate themselves through
`IOdooExecutionConfigurationResolver.ResolveOperationalAsync`.

**Behaviour-preserving on the wire.** No status, message, HTTP code, route, DTO, migration or
frontend change. `docs/05_API_SPEC.md` and `contracts/` have zero diff.

### The live call graph

```
POST /v1/connectors/{connectorId}/discovery        [Authorize ConnectorOperate]
  ConnectorExecutionController.ResolveAsync
    GetByIdAsync(connectorId, org)                 READ 1  tenant boundary + adapter identity
  ConnectorAdapterBase.DiscoverAsync
    EnsureCapability(Discovery)                    422 before any Core method
      OdooConnectorAdapter.DiscoverCoreAsync       passes the EXACT context through
        OdooDiscoveryService.RunDiscoveryAsync     thin facade
          orchestrator.RunAsync(context, default(OdooDiscoveryRequest), ct)
            eligibility.ResolveOperationalAsync
              GetOwnershipRowAsync                 READ 2  the ONE eligibility row version
              builder.SourceSystem == row.SourceSystem      ordinal, throws
            NotFound -> return                     executor never reached
            Blocked  -> return                     executor never reached
            executor.SourceSystem == resolution.SourceSystem  ordinal, throws
            OdooDiscoveryExecutor.ExecuteAsync(context, approvedConfiguration, request, ct)
              Vault -> auth -> context info -> catalog walk -> sync plan -> snapshot INSERT
          NotFound -> KeyNotFoundException         -> 404, unchanged
          Blocked  -> OdooDiscoverySnapshotFactory.Failed(...)  -> 200 status failed, unchanged
          Ran      -> run.Result!
```

`POST /v1/connectors/odoo/discovery/run` resolves its sole instance in the controller, builds a
trusted context from the validated tenant, that exact instance and the subject claim, and then calls
**the same** `RunDiscoveryAsync`. It therefore inherits the gate without being redesigned, and its
response shape is unchanged.

### Three reads became two, and why the removed one was redundant

| | Before | After |
|---|---|---|
| controller tenant boundary | `GetByIdAsync` | unchanged |
| **`OdooConnectorInstance.RequireAsync` -> `FindAsync`** | **present** | **REMOVED** |
| eligibility ownership row | `GetOwnershipRowAsync` | unchanged |

The removed read supplied exactly four things, and not one of them survived scrutiny:

- **the connector id** — an echo. `FindAsync` runs `WHERE c.id = @id`, so the returned
  `ConnectorId` was always the id already passed in.
- **`AssertIsOdoo`** — superseded twice over. The persisted `source_system` now comes from the
  eligibility row and is compared ordinally **twice** against the same row version: the builder's
  identity inside the gate, then the executor's inside the orchestrator. A separate read could
  disagree with the row the decision was made on; these cannot.
- **a null check** — dead code. `RequireAsync` throws; it never returned null, so
  `FailSnapshot(..., Guid.Empty, "Odoo connector not configured")` was unreachable.
- **the 404** — the only live behaviour, and it is preserved without a read. See below.

It supplied **no** health (discovery writes none), **no** response field, and **no** configuration.

### D-3, proven before the read was removed

A non-Odoo connector cannot reach the Odoo discovery facade on either entry family:

- **Generic route** — `ConnectorAdapterResolver` is a `Dictionary<string, IConnectorAdapter>` built
  with `StringComparer.Ordinal`, keyed by each adapter's declared identity and rejecting duplicates.
  `TryResolve(connector.SourceSystem)` therefore returns *that* source's adapter or nothing (409
  `UNSUPPORTED_CONNECTOR_SOURCE`). `OdooConnectorAdapter.DiscoverCoreAsync` is unreachable for a
  connector whose persisted `source_system` is not exactly `"odoo"`.
- **Legacy route** — `OdooConnectorInstance.FindAllAsync` filters
  `.Where(c => string.Equals(c.SourceSystem, "odoo", StringComparison.Ordinal))` before the sole
  instance is chosen, so only an Odoo id can enter.

### NotFound is not a block, and this was the one real hazard

Mapping every refused run onto a failed snapshot would have turned a deletion race — **and every
cross-tenant id** — into HTTP 200 with a failure body, silently replacing a security-relevant 404.
The facade distinguishes three outcomes instead:

```csharp
if (run.Eligibility == ConnectorExecutionEligibility.NotFound)
    throw new KeyNotFoundException($"Connector {connectorId} not found");   // -> 404, unchanged
if (!run.Ran)
    return OdooDiscoverySnapshotFactory.Failed(...);                        // -> 200 failed, unchanged
return run.Result!;
```

**No re-read recovers the 404** — the run already reports it. Note `ConnectorOperationalRun.NotFound`
carries a **null** `Reason` (the eligibility service does not mint one), so the facade supplies the
message itself and never surfaces a null diagnostic.

### Trusted context, preserved on BOTH HTTP entry points

The generic route passes the controller's exact `ConnectorExecutionContext` through — organization,
connector id, actor and request provenance — instead of the pre-cutover
`RunDiscoveryAsync(context.OrganizationId, RequireConnectorId(context), ct)`, which discarded the
last two.

The legacy sole-instance route builds its own context, and it builds a **complete** one: validated
tenant, the exact resolved instance, the subject claim, and **the request's own provenance**. An
earlier draft of this slice left it at `ConnectorRequestProvenance.System`, reasoning that discovery
records no audit so the field is inert. That was the wrong meaning to establish: an authenticated
HTTP request whose trusted metadata is sitting right there would have been describing itself as
internal system execution, and the error would have been invisible until some later slice added an
audit consumer — by which time the pattern would have been copied into sync and backfill. `System`
remains correct for actual non-HTTP callers.

Both routes now use **one** helper, `HttpContext.GetConnectorRequestProvenance()` in
`Common/`, so a single request cannot look different depending on which route it arrived through.
`HttpContext` still stops at the controller boundary; the helper is a controller-boundary extension,
not a service, and there is no `IHttpContextAccessor` anywhere in `orqentra-api`. See
`docs/03_BACKEND_RULES.md` for the durable rule.

### The executor's boundary

Four dependencies: `ISecretStore`, `IOdooApiClientFactory`, `IOdooDiscoveryRepository`,
`ILogger<>`. The `IConfiguration` the old service carried was **dropped** — it was never read, and
the compiler said so (`CS9113`).

**No `ConnectorRecord` crosses the boundary**, enforced by a structural sweep now extended to the
executor. **It cannot tell a generic document from a legacy fallback**: discovery reads no
`OdooConfigurationScope`, only `Url`, `Database`, `Username`, `ApiMode`, `Timezone`, `DateFormat` and
the credential reference — all of which mean the same thing in both stores.

`OdooDiscoveryRequest` is a source-specific `readonly record struct` with no fields. The repository
has no established zero-input request type, and inventing a framework-wide unit type from a single
use case would be a generalisation on a sample of one.

### Preserved failure semantics, moved line-for-line

The execution logic was **extracted by exact line range**, not rewritten, because a code move is
precisely when exception boundaries drift. Each is pinned by a regression test:

| Semantics | Preserved behaviour |
|---|---|
| per-model failure | try/catch stays INSIDE the loop; failed model recorded with its message; later models still run; overall `status` stays `success`; snapshot still persisted |
| context-info failure | catch stays around that ONE call; no logging added; configured timezone precedence unchanged; catalog walk continues |
| snapshot persistence failure | `LogWarning` only; the successful snapshot is still returned; no HTTP failure |
| missing Vault secret | admitted by the gate, then `"No API key configured — cannot run discovery"` |
| structurally invalid credential reference | refused BY the gate; the credential store is never asked |
| Vault unreachable | `VaultSecretStoreException` still propagates to 503 `SECRET_STORE_UNAVAILABLE` |

**Known pre-existing behaviour, preserved deliberately:** the context-info catch-all also swallows
cancellation. Fixing that is out of scope for this slice and is recorded rather than silently changed.

`OdooDiscoverySnapshotFactory.Failed` exists because both sides of the admission boundary need the
same failed shape — the executor for in-flight source failures, the facade for a refused run. It is
`internal` and stays that way; the tests construct their own placeholder rather than asking for it to
be widened.

### Start-time admission, unchanged

`odoo_discovery_snapshots` still has **no `configuration_revision`**. A configuration change after
admission does not abort the run, the snapshot may still persist, and there is **no post-run
compare-and-set, no ownership re-read and no mutation polling**. The revision column remains named
deferred work requiring V038 or later.

### Structural ledger, advanced deliberately

| Guard | Change |
|---|---|
| `ThereIsStillNoProductionOperationExecutor` | **replaced** by `TheOnlyProductionOperationExecutor_IsDiscovery` — an exact set, not a deletion |
| executor purity sweeps | unchanged, and now **genuinely non-vacuous** |
| `NoProductionConsumer_ResolvesTheOperationalOrchestratorYet` | **replaced** by `OnlyMigratedConsumers_ResolveTheOperationalOrchestrator` — exact set including `OdooDiscoveryService` |
| `TheLiveOperationalConsumers_StillGateThroughTheOldResolver` | **split** into `Discovery_IsMigratedToTheOperationalOrchestrator` (positive) and `SyncAndBackfill_StillGateThroughTheOldResolver` |
| new | `TheOldOperationalResolver_HasExactlyTwoRemainingCallers`, `TheScheduler_HoldsNoOperationalExecutionDependency`, `TheDiscoveryExecutor_HoldsOnlyItsFourSourceDependencies` |
| `InstanceSafeContractTests` | context-taking methods are exempt from the parameter-shape rule and covered by a **stronger behavioural proof** that an id-less context is refused |

The old operational resolver keeps **exactly two** production callers — `OdooConnectorService` (sync)
and `OdooBackfillService` (backfill). `ResolveOperationalAsync` is **not retired**;
`ResolveDesiredAsync` and `ResolveCandidateForActivationAsync` are untouched.

### Audit / health / history

All three remain **zero** for discovery. No audit pair was added merely because a generic
orchestrator now runs the operation, blocked eligibility mutates no health, and no history row is
invented for a refused run.

### Evidence

- 21 focused cutover tests + 155 in the Tenancy real-RLS suite; **full `orqentra-api` suite 2135
  passed / 0 failed / 38 skipped** (the 38 are the pre-existing real-Vault harness on its own
  environment gate).
- **REAL-POSTGRESQL GATE — GREEN. 13 passed / 0 failed / 0 SKIPPED**, against the disposable
  `orqentra_rls_test` database as the actual restricted `orqentra_api` role, proved from the
  database's own answer: `session_user = current_user = orqentra_api`, `rolsuper = f`,
  `rolbypassrls = f`. Covered: `GenericActive` runs and persists exactly one snapshot;
  `GenericInitialUnverified`, `GenericUnverifiedUpdate`, `RecoveryRequired`, `SchemaUnsupported` and
  an unusable credential reference each return 200 `failed` with **Vault 0, network 0, snapshot 0**;
  `LegacyManaged` and `LegacyAdoptionCandidate` run through the generic gate against the fallback
  URL; a sibling connector in the same organization is untouched; a cross-tenant id is 404 with no
  snapshot for either tenant; a deletion race is 404, not a failed snapshot. Snapshot assertions read
  back **as the runtime role**, which holds `SELECT` on that table — stronger than borrowing the
  admin connection. Only the two external seams are faked, and a positive composition test asserts
  the host resolves the production orchestrator, executor, eligibility service,
  `PostgresConnectorRepository`, `OdooDiscoveryService` and `PostgresOdooDiscoveryRepository`.
- **The real database caught a fixture defect the mocks could not**: a `RecoveryRequired` row seeded
  with `verified == revision` violates V036's `connectors_pending_secret_mutation_not_verified`. The
  fixture was corrected to a row the schema permits; no production code or constraint changed.
- Executor purity proven **non-vacuous** by injecting a forbidden
  `IConnectorConfigurationRepository` as an optional parameter (so the probe compiled and the run was
  not against a stale assembly), observing `NoOperationExecutor_CanResolveOrConstructItsOwnEligibility`
  and `TheDiscoveryExecutor_HoldsOnlyItsFourSourceDependencies` both fail, then reverting to a
  SHA-256-identical file.

**No migration. No SQL change. No RLS or grant change. No public contract change. No frontend
change.** V037 remains head; V038 does not exist.

---

## Connector Health Persistence Correction — COMPLETE

Descriptive workstream name only; no numbered phase is invented. A PREREQUISITE slice: it corrects how
connector health is persisted and does **not** migrate sync onto the generic operational orchestrator.

**WHAT WAS WRONG WAS THE MECHANISM, NOT THE RULES.** Health was persisted by mutating an in-memory
`ConnectorRecord` and calling `IConnectorRepository.UpdateAsync`, whose statement names twenty-two
columns. Three defects followed, two of them already shipping:

- **S-1 — a runtime hint was erased by the health write that followed it.** `OdooConnectionTester` and
  the sync path both patch a detected dialect with a surgical `jsonb_set`, then wrote health a few
  lines later from a record read BEFORE that patch — so the whole-row rewrite carried a stale
  `ues_mapping` back over it. The hint's SQL is careful precisely to avoid this, and routing health
  through the whole-row update defeated it from outside. **No existing test caught it**: the
  runtime-hint suite proves the patch is surgical in isolation and never drives an operation that
  writes health afterwards, which is exactly the property the following write destroyed.
- **S-2 — the documented threshold model was entirely unimplemented.** Nothing incremented
  `consecutive_failures`, and the literal `degraded` appeared nowhere in connector health — only in the
  unrelated platform health subsystem. One failure wrote `failed` directly.
- **S-3 — a concurrent Manage edit was reverted** by whichever connector run finished next, silently.

### Health authority is now FIELD-LEVEL

See the ownership table under *Runtime Health Fields* above. In short: `orqentra-api` connector
execution owns the source/runtime fields; the control plane owns `disabled`; ClickHouse is
authoritative at read time for `events_ingested_today`; **`orqentra-ingest` owns no persisted
`connectors` health column**. The previous rule assigning runtime health to `orqentra-ingest` was
corrected deliberately: it was never implemented and could not be — that service has no PostgreSQL
data layer and its connector-status code was a log-only placeholder naming a `last_seen_at` column
that exists in no migration — and it is the wrong vantage point, because it sees events ARRIVING, so
it never observes an authentication refusal and a clean zero-event sync is indistinguishable from a
total credential failure from where it stands.

### What changed

- **`IConnectorHealthWriter`** at `Connectors/` — source-neutral, deliberately NOT under `Odoo/`, with
  four distinct observations and **no `ConnectorRecord` in either direction**. Implemented as a third
  contract on `PostgresConnectorRepository`, so one instance still means one connection and one RLS
  context per request while the CAPABILITY stays narrow.
- **Four column-scoped `UPDATE`s** naming only `health_status`, `last_error`,
  `last_error_occurred_at`, `consecutive_failures` and `last_successful_sync_at`. The failure
  increment and the threshold are ONE statement, so two concurrent failures cannot lose an increment.
  Predicate is `(id, organization_id)` plus `health_status <> 'disabled'` — no revision clause and no
  `source_system` clause, because health is not verification.
- **All four statements route through one helper**, `ExecuteHealthWriteAsync`, which normalises the
  affected-row answer — the shared-helper requirement in `docs/09_TESTING_RULES.md`. No `RETURNING`:
  it could not distinguish missing from cross-tenant from disabled anyway, since a statement matching
  zero rows returns zero rows.
- **`OdooConnectionTester` lost its `IConnectorRepository` entirely.** `RunAsync` now takes a
  `Guid connectorId`, and the exact-instance connector read is GONE — it existed only to obtain a
  record for the health write to mutate. What it incidentally provided is already provided upstream:
  eligibility reports a missing or cross-tenant connector as not-found before any tester runs, and the
  orchestrator compares the tester's `SourceSystem` against the ownership row's persisted value
  ordinally.
- **`OdooConnectorHealth.ApplyAsync` is deleted**, with zero references anywhere. Leaving it beside
  the narrow writer would have left the defect one call away.
- **A semantic correction to `last_successful_sync_at`:** it previously advanced only when
  `TotalDispatched > 0`, so a clean sync with no upstream changes looked stale. It now advances on any
  clean cycle — reached the source, ran the model loop, `TotalFailed == 0` — and never depends on
  event volume. A test connection never advances it.

### What deliberately did NOT change

Sync still gates itself through `IOdooExecutionConfigurationResolver.ResolveOperationalAsync`. There
is **no `OdooSyncExecutor`**, no generic operational cutover for sync, no scheduler change, no trigger
or overlap-lock redesign, and no backfill change. **The redundant operational `ConnectorRecord` read
on the sync path still exists** and is the next slice's business.

**Read counts on the sync path today, stated precisely** — this slice changed none of them:

| Path | Reads |
|------|-------|
| Generic HTTP `POST /v1/connectors/{id}/sync` | **3** — controller `GetByIdAsync`, then `OdooConnectorService`'s exact `ConnectorRecord` read, then `ResolveOperationalAsync` → `GetOwnershipRowAsync` |
| Shared `SyncNowAsync` service path alone | **2** — one `ConnectorRecord` read plus one ownership row read |
| Legacy sole-instance HTTP route | **3** relevant accesses — `ListByOrgAsync` for sole-instance resolution, the `ConnectorRecord` read, the ownership row read |
| Target AFTER the sync cutover | **2** — the controller-boundary read plus the generic eligibility ownership read |

### Evidence

- Full `orqentra-api` suite with the RLS environment ACTIVE: **2194 passed / 0 failed / 38 skipped**.
  The 38 are the pre-existing real-Vault suites on their own environment variable (29 `Secrets`,
  9 `Migration`) — **zero RLS skips**.
- **REAL-POSTGRESQL GATE — GREEN. `ConnectorHealthWriterRlsTests` 13 passed / 0 failed / 0 SKIPPED**
  against the disposable `orqentra_rls_test` database as the actual restricted `orqentra_api` role,
  proved from the database's own answer: `session_user = current_user = orqentra_api`,
  `rolsuper = false`, `rolbypassrls = false`. Covered: the threshold walk 1→11 with the reset;
  configuration fault failing at once without feeding the streak and never being downgraded; two
  CONCURRENT failures landing on 2; a runtime hint surviving all four health writes; the tester's real
  live ordering (auto-detect → hint → health) keeping both; a Manage-owned `polling_interval_sec`
  surviving every health write; a clean cycle advancing only the timestamp; a disabled connector
  absorbing every observation; sibling and cross-tenant isolation; `updated_at` moving while the
  configuration epoch does not.
- `TestConnectionVerificationLiveRlsTests` rerun because test connection changed internally:
  **10 / 0 / 0**. Tenancy real-RLS: **168 / 0 / 0**. `orqentra-ingest` jest **54 / 54** with
  `tsc --noEmit` clean.
- **Non-vacuity, every probe compiled and every revert SHA-256 byte-identical.** Injecting
  `ues_mapping` into the reachability statement failed exactly the three hint/Manage-survival tests;
  removing accumulation failed four including the concurrency test; moving the degraded boundary to 4
  failed three; dropping the disabled guard failed exactly the disabled test; reviving an in-memory
  health mutation plus a whole-row update in sync failed exactly the two new structural guards;
  re-smuggling `IConnectorRepository` into the tester failed exactly the two tester-purity guards;
  making the tester blame the connector for a Vault outage failed exactly the Vault-outage test.
- **ONE PROBE WAS VACUOUS AND IS RECORDED AS SUCH.** Deleting `AND organization_id = @org_id` from a
  health statement failed NOTHING, because RLS refuses the cross-tenant row first. That is the correct
  platform outcome, but it means the behavioural test proves RLS rather than the predicate. The
  explicit predicate is defence in depth, required even under RLS, and its presence in all four
  statements is proven separately and structurally; the cross-tenant test now also asserts the row's
  invisibility under the other tenant's context, with a positive control, so the load-bearing layer is
  visible rather than inferred.

### Classification, fixed

| Condition | Health effect |
|-----------|---------------|
| Source authenticated | reachable — streak reset, status healthy, error cleared |
| Source refused / client resolution failed | unreachable — streak +1, status by threshold |
| Valid `credential_ref`, expected secret absent | configuration fault — `failed` at once, streak untouched |
| Clean sync cycle | `last_successful_sync_at` advanced, nothing else |
| Vault infrastructure unavailable | **none** — the exception propagates; blaming the connector would turn one platform outage into a fleet of false connector failures |
| Eligibility blocked, recovery/pending, overlap skip, cancellation, downstream ingest failure, ClickHouse query failure | **none** |

**No migration. No grant. No RLS policy change. No route, response-shape, error-code, OpenAPI or
frontend change** — the frontend already renders all four status values. `docs/05_API_SPEC.md` and
`contracts/` have zero diff. V037 remains head; V038 does not exist.

**Status after this slice:** Operational Foundation DONE (`e1eadb2`); Odoo Discovery Cutover DONE
(`ce6e9b5`); **Connector Health Persistence Correction COMPLETE**; **Sync / Scheduler cutover is the
NEXT REQUIRED slice and is NOT STARTED**; Backfill NOT STARTED; Generic Execution-Eligibility
Abstraction remains IN PROGRESS; a second connector is framework-ready but deferred by sequencing;
Item 10 remains IN PROGRESS.

---

## Odoo Sync + Scheduler Cutover — COMPLETE

Descriptive workstream name only; no numbered phase is invented.

**SYNC IS THE SECOND LIVE OPERATIONAL CONSUMER** of the generic orchestrator, and `OdooSyncExecutor`
is the **second production `IConnectorOperationExecutor<,,>`** — the first one that WRITES: sync
history, a runtime hint, dedup state and connector health. Backfill is untouched and is now the only
remaining caller of `IOdooExecutionConfigurationResolver.ResolveOperationalAsync`.

**Behaviour-preserving on the wire.** No route, response shape, status, blocked reason, error code,
OpenAPI or frontend change. `docs/05_API_SPEC.md` and `contracts/` have zero diff.

### The live call graph

```
POST /v1/connectors/{connectorId}/sync             [Authorize ConnectorOperate]
  ConnectorExecutionController.ResolveAsync
    GetByIdAsync(connectorId, org)                 READ 1  tenant boundary + adapter identity
  ConnectorAdapterBase.SyncAsync
    EnsureCapability(Sync)                         422 before any Core method
      OdooConnectorAdapter.SyncCoreAsync           passes the EXACT context and request through
        OdooConnectorService.SyncNowAsync          thin funnel
          orchestrator.RunAsync(context, request, ct)
            eligibility.ResolveOperationalAsync
              GetOwnershipRowAsync                 READ 2  the ONE eligibility row version
            ordinal source-identity check          executor vs PERSISTED source_system
              OdooSyncExecutor.ExecuteAsync
                overlap lock Wait(0)               skip costs nothing
                Vault HasSecret / GetSecret
                history StartRun
                Odoo authenticate  -> runtime hint (revision-CAS-bound)
                                   -> health: source reachable
                model sync / dedup / ingest
                health: clean cycle
                history FinishRun
```

### Read counts, 3 → 2

| Path | Before | After |
|------|--------|-------|
| Complete generic HTTP sync | **3** — controller `GetByIdAsync`, service `FindAsync`, `ResolveOperationalAsync` → `GetOwnershipRowAsync` | **2** — controller `GetByIdAsync`, generic eligibility `GetOwnershipRowAsync` |
| Shared `SyncNowAsync` service path alone | 2 | **1** — the gate's ownership read |
| Legacy sole-instance route | 3 relevant accesses | **2** — `ListByOrgAsync` for sole-instance resolution, then the gate's ownership read |
| Scheduled execution below enumeration | enumerated identity + `FindAsync` + ownership read | **enumerated identity + the gate's ownership read** |

**WHY THE READ COULD GO, AND WHY IT COULD NOT GO EARLIER.** It had exactly two purposes. It supplied a
`ConnectorRecord` for the old whole-row health write — which `IConnectorHealthWriter` replaced at
`289e56f` — and it re-asserted `source_system` from a SECOND row version, which the generic gate now
establishes from ONE: the builder's identity inside the eligibility service and the executor's inside
the orchestrator, both compared ordinally against the same persisted value. The health correction was
therefore a genuine prerequisite, not sequencing preference.

### No ConnectorRecord crosses the boundary

`OdooSyncExecutor` receives only a trusted `ConnectorExecutionContext`, an already-approved
`OdooRuntimeConfiguration`, a closed `ConnectorSyncRequest` and a `CancellationToken`. Its nine
dependencies are `ISecretStore`, `IOdooApiClientFactory`, `IOdooSyncHistoryRepository`,
`OdooModelSyncOrchestrator`, `IEventRepository`, `IOdooRuntimeHintStore`, `IConnectorHealthWriter`,
`IConfiguration` and its logger. It holds no configuration repository, no connector repository, no
eligibility service, no runtime-configuration builder and no execution resolver — so it cannot re-open
the decision, cannot perform a second ownership read, and has nothing to run an unadmitted connector
with. Admitting a record would carry `ues_mapping`, including the frozen legacy snapshot, into source
execution.

`IHttpClientFactory` is deliberately NOT a dependency: `OdooModelSyncOrchestrator` already owns ingest
dispatch. The dead mock path that used one stays in `OdooConnectorService` (see below).

### The trusted context, preserved on all three entry points

| Entry point | Context |
|-------------|---------|
| Generic HTTP | The controller's EXACT instance is passed through — organization, connector, actor, middleware request id and normalised socket peer. Proven by reference identity, not field equality. |
| Legacy sole-instance HTTP | Built here from the validated tenant, the exact resolved instance, the subject claim and `HttpContext.GetConnectorRequestProvenance()` — the SAME shared helper the generic routes use. |
| Scheduler | `ForOrganization(org, enumeratedConnectorId, actorUserId: null, provenance: System)`. Genuinely non-HTTP, so `System` is the truthful value. No `IHttpContextAccessor`, no `HttpContext`, no invented request metadata. |

The adapter previously reduced the controller's context to `(organizationId, connectorId)` and
stringified the trigger, discarding the actor and the request's own provenance on the way into
execution. Provenance remains DESCRIPTIVE and is never an eligibility input.

### Semantics preserved exactly

| Condition | Outcome |
|-----------|---------|
| Blocked by state | `sync_mode: blocked`, `status: skipped`, existing `blocked_reason`; executor 0, Vault 0, network 0, history 0, health 0, ingest 0 |
| Missing / cross-tenant connector | `KeyNotFoundException` → 404, no second read |
| Overlap | `status: skipped`, `sync_mode: real`, existing in-progress message; Vault 0, history 0, health 0 |
| Valid reference, secret absent | configuration fault → health `failed` immediately, streak untouched, failed run row |
| Vault outage | exception propagates → 503; NO connector health blame |
| Source auth refused | source unreachable → streak +1 by threshold, failed run row |
| Clean cycle (`TotalFailed == 0`) | success run row, `last_successful_sync_at` advanced even with zero changes |
| Partial model failures | existing `partial_success` / `failed` mapping |
| Ingest failure alone | existing counts; NOT treated as source-unreachable |

Health semantics, thresholds, sticky `disabled` and `events_ingested_today` authority are FROZEN at
`289e56f` and are used here, not reinterpreted.

### Runtime hint and start-time admission

The hint stays revision-CAS-bound: a dialect detected for revision N is DISCARDED rather than stamped
onto N+1, because revision N may have pointed at an entirely different endpoint. Discarding is a normal
outcome and never fails the sync. Sync remains START-TIME admission — if the configuration moves during
a run, the run continues on the approved epoch, because events already produced are real observations
that a later edit cannot unmake; the NEXT operation sees N+1 and is refused if nobody verified it.
There is no post-execution eligibility reread and no verification-style compare-and-set.

### Scheduler

B-3 is implemented: the pre-eligibility credential resolution and `HasSecretAsync` check are gone,
along with the "no API key and mock polling off means skip" policy it fed — which duplicated, and could
disagree with, the gate's own `CredentialInvalid` verdict. The scheduler now resolves identity and calls
the shared funnel, and nothing else. A connector that disappears between enumeration and execution is
logged as DISAPPEARED rather than as an ordinary eligibility block, so a deletion race is not hidden in
the routine skipped noise of every tick.

**Enumeration remains fenced.** `ListAllEnabledBySourceSystemAsync` still throws
`NotSupportedException`, `Odoo:PollingEnabled` is still off by default, and no grant, role, policy or
BYPASSRLS change was made. This slice corrects execution BELOW enumeration only.

### Deliberate debt, recorded

- **The dead mock-sync path stays in `OdooConnectorService`, unreachable and unmigrated.** `syncMode`
  was the literal `"real"` at every call site, so `RunMockSyncAsync` never ran even before the cutover;
  its only caller was the branch that moved. It is NOT migrated into the executor — a second connector
  must not inherit a path that fabricates events into the real Kafka → ClickHouse pipeline — and NOT
  deleted, because reviving or removing broken behaviour is a separate decision from moving working
  behaviour. It is the only remaining reason the service injects `IHttpClientFactory`.
- Cancellation may still leave a `running` history row. Unchanged by this slice, recorded as debt.
- `reset_sync_state` gating, `configuration_revision` columns on `odoo_sync_runs`, and the
  `Enabled`-in-eligibility question all remain open.

### Evidence

- **REAL-POSTGRESQL GATE — GREEN. `SyncCutoverLiveRlsTests` 17 passed / 0 failed / 0 SKIPPED** against
  the disposable `orqentra_rls_test` database as the actual restricted `orqentra_api` role, proved from
  the database's own answer: `session_user = current_user = orqentra_api`, `rolsuper = false`,
  `rolbypassrls = false`. Covers: GenericActive running and persisting a real run row, real health and a
  `manual` trigger; every blocked state returning 200 `skipped` with Vault 0, network 0, ingest 0, run
  rows 0 and health unchanged; an unusable credential reference refused before Vault; both
  source-managed fallbacks running through the generic gate against the legacy URL; a sibling connector
  untouched in history, health and hint; a cross-tenant id 404 with nothing written for either tenant; a
  deleted connector 404 rather than a skipped run; the runtime-hint stale race N→N+1 refused while the
  run still completes; a detected hint surviving the later health writes; a clean zero-change sync
  advancing `last_successful_sync_at`; the SCHEDULED path through the production service persisting
  `"scheduled"`; and the enumeration fence still throwing.
- A dedicated live factory, with `TheHost_ResolvesTheProductionSyncChain` asserting the production
  orchestrator, executor, eligibility service, `PostgresConnectorRepository` under all three of its
  contracts, `OdooConnectorService`, `PostgresOdooSyncHistoryRepository` and `OdooRuntimeHintStore`
  POSITIVELY. The shared `ApiWebApplicationFactory` cannot prove any of this: it substitutes
  `InMemoryOdooConnectorService` and removes both `OdooModelSyncOrchestrator` and the sync executor
  registration. Faked seams are stated honestly: credential store, Odoo client, ingest HTTP and the
  ClickHouse-backed `IEventRepository`.
- `OdooSyncCutoverTests` 17 / 0 / 0, including two DETERMINISTIC overlap proofs — a sync held inside the
  executor while another contends — showing the loser spends no Vault call, writes no run row and
  records no health, and that HTTP and scheduled execution contend on the SAME lock.
- Focused suite 376 / 0 / 0, stable over five consecutive runs. Full `orqentra-api` suite with the RLS
  environment ACTIVE **2232 passed / 0 failed / 38 skipped**, twice; the 38 are the pre-existing
  real-Vault suites on their own environment variable, and there are ZERO RLS skips.
- **Non-vacuity: eight probes, every one compiled, every revert SHA-256 byte-identical.** Smuggling the
  configuration repository into the executor failed 2 guards; smuggling the connector repository failed
  1; letting the service hold an executor failed 3; reintroducing `ResolveOperationalAsync` on the sync
  path failed 2; restoring a scheduler secret-store dependency failed 1; corrupting the Scheduled
  trigger label failed 3 including the real-PG scheduled test; rebuilding a thinner context in the
  adapter failed the reference-identity test.
- **TWO PROBES FAILED HONESTLY AND ARE RECORDED.** One did not compile — an optional parameter inserted
  mid-list broke every call site, so the run was INVALID and was redone with the parameter last. One
  PASSED, which means it proved nothing: it computed an unused local instead of actually passing a
  string, and was replaced by corrupting the real label mapping. A third passing probe exposed a GENUINE
  GAP — nothing forbade an executor from taking `IConnectorRepository` — which is now guarded and
  re-probed as failing.
- **A real defect surfaced in a TEST DOUBLE and was fixed there, not in production.**
  `LegacyBackedConfigurationRepository` mutated a plain `Dictionary` from concurrent readers and could
  corrupt it. Eligibility has always run before the overlap lock, so concurrent syncs have always read
  ownership concurrently; the Vault round trip this slice removed from the pre-lock path had been
  accidentally serialising them enough to hide it. The double is now a `ConcurrentDictionary`. No
  production behaviour was changed and no test was weakened for it.

**No migration. No SQL schema, RLS policy, grant or infra change. No public contract change.** V037
remains head; V038 does not exist.

**Status after this slice:** Generic Test-Connection Verification CAS DONE (`2fc1433`); Operational
Execution Foundation DONE (`e1eadb2`); Discovery cutover DONE (`ce6e9b5`); Connector Health Persistence
Correction DONE (`289e56f`); **Odoo Sync + Scheduler Cutover COMPLETE**; **BACKFILL CUTOVER is the NEXT
REQUIRED slice and is NOT STARTED**; Generic Execution-Eligibility Abstraction remains **IN PROGRESS** —
it does not become DONE until backfill is migrated and the old operational resolver can be retired; a
second connector is framework-ready but deferred by sequencing; Item 10 remains IN PROGRESS.

### Named debt carried forward

| Debt | State |
|------|-------|
| Cancellation can leave a `running` sync-run row | Unchanged by this slice; no cleanup attempted |
| Mock sync path (`RunMockSyncAsync`) | UNREACHABLE dead code, deliberately neither migrated nor deleted |
| Scheduler cross-tenant enumeration | DEFERRED — needs a dedicated scheduler identity; the fence stays shut |
| `ConnectorRecord.Enabled` is not part of operational eligibility | DEFERRED — still open, and the sticky-`disabled` health rule does NOT address it |
| `configuration_revision` on `odoo_sync_runs` | DEFERRED — needs V038+ |
| `configuration_revision` on `odoo_discovery_snapshots` | DEFERRED — needs V038+ |
| `reset_sync_state` gating | APPROVED but NOT implemented |

## Odoo Backfill Cutover — COMPLETE

Descriptive workstream name only; no numbered phase is invented.

**BACKFILL IS THE THIRD AND LAST ORDINARY OPERATIONAL CONSUMER** of the generic orchestrator, and
`OdooBackfillExecutor` is the **third production `IConnectorOperationExecutor<,,>`**. With it, no
ordinary Odoo operation resolves its own eligibility, and
`IOdooExecutionConfigurationResolver.ResolveOperationalAsync` is **RETIRED** — removed from the
interface and its implementation, not merely left without callers. (The generic
`IConnectorExecutionEligibilityService.ResolveOperationalAsync` is the gate itself and is unaffected;
only the Odoo resolver's method of the same name is gone.) The resolver survives for the two legacy
questions the gate deliberately does not answer: `ResolveDesiredAsync` (legacy test-connection) and
`ResolveCandidateForActivationAsync` (first activation).

**One approved behaviour change: `reset_sync_state` is now gated.** It used to return from the service
BEFORE the only eligibility call existed, so a connector awaiting secret recovery, holding an
unverified epoch or storing an unsupported schema version could still have its dedup and per-model
sync state deleted. Every mode now goes through one orchestrator call. `docs/05_API_SPEC.md` records the
change under "Connector Backfill Semantics". No route, request or response shape changed, no error code
was added, and `contracts/` has zero diff.

### The live call graph

```
POST /v1/connectors/{connectorId}/backfill             [Authorize ConnectorManage]
  ConnectorExecutionController.ResolveAsync
    GetByIdAsync(connectorId, org)                     READ 1  tenant boundary + adapter identity
  ConnectorAdapterBase.BackfillAsync
    OdooConnectorAdapter.BackfillCoreAsync             EXACT context; From/To projected to their date
      OdooBackfillService.RunBackfillAsync             thin funnel
        mode + force-confirmation validation           400, before any side effect, no audit
        ResolveBackfillPlanAsync                       ONE discovery-snapshot read -> frozen plan
        WriteAuditLogAsync  backfill_started           fail-closed, BEFORE eligibility
        orchestrator.RunAsync(context, execution, ct)
          eligibility.ResolveOperationalAsync
            GetOwnershipRowAsync                       READ 2  the ONE eligibility row version
          ordinal source-identity check                executor vs PERSISTED source_system
            OdooBackfillExecutor.ExecuteAsync          exhaustive mode switch
              reset_sync_state -> ClearSyncStateForModelsAsync     no Vault, no network, no ingest
              rebuild / force  -> Vault, authenticate, fetch with plan.FieldsFor(model), ingest
```

The legacy sole-instance route `POST /v1/connectors/odoo/backfill` resolves the sole Odoo instance
(`ListByOrgAsync`, ordinal `"odoo"`), builds `ConnectorExecutionContext.ForOrganization(org,
connectorId, actorUserId, HttpContext.GetConnectorRequestProvenance())` — the same shared provenance
helper the generic routes use — converts the wire mode with `OdooBackfillModes.FromWire`, and reaches
the SAME funnel.

### Read counts

| Path | Before | After |
|------|--------|-------|
| Generic HTTP rebuild / force | **3** — controller `GetByIdAsync`, service `GetOdooConnectorAsync`, resolver → `GetOwnershipRowAsync` | **2** — controller `GetByIdAsync`, the gate's `GetOwnershipRowAsync` |
| Generic HTTP reset | 2 — controller `GetByIdAsync`, service `GetOdooConnectorAsync`; **no eligibility read at all** | **2** — controller `GetByIdAsync`, the gate's `GetOwnershipRowAsync` |
| Shared service path alone | 2 (rebuild / force), 1 (reset) | **1** — the gate's ownership read, every mode |
| Discovery-snapshot reads | 0, 1 or 2 depending on request shape and mode | **exactly 1**, before the audit |

The connector-row read's only live use was echoing back the id the caller supplied. The generic route
already selected the adapter from the persisted `source_system`, the legacy route already filters
ordinally on `"odoo"`, and the gate reports a missing or cross-tenant connector as not-found from the
same ownership row it uses for eligibility — so the read went with no loss.

### The frozen plan

`OdooBackfillPlan` (models, warnings, per-model available field sets) is resolved ONCE, before the
audit. The audit names exactly those models and the executor fetches with exactly those field sets.
Before this slice the rebuild path read the snapshot a second time for its field lists, so a
concurrent discovery run could make the trail describe one plan while execution used another
snapshot's fields. The executor has no discovery repository at all. The snapshot document itself does
not cross the execution boundary — only its field sets do.

### The audit precedes the gate — and the D-1 decision

`backfill_started` records the privileged action a ConnectorManage holder REQUESTED. It is written
fail-closed by the service, after validation and planning and BEFORE eligibility; it is never written
inside the executor, and there is no completion audit.

| Situation | Audit row | Outcome |
|-----------|-----------|---------|
| Eligible | exists | executes |
| Same-tenant, refused by state (any mode) | **exists** | refused; executor, Vault, network, ingest and every mutation 0 |
| Connector disappears after the audit, before the gate (**D-1**) | **exists — kept** | 404 `NOT_FOUND`; nothing executes |
| Audit write fails | none | 500 `INTERNAL_ERROR`; the gate is never read, nothing executes |
| Unknown or cross-tenant connector (generic) | none | 404 at the controller, before the service |
| Invalid mode / force without confirmation | none | 400, before planning |

**D-1 is approved as designed:** suppressing that row would require exactly the connector read this
slice removed, and a row recording that an action was requested is true whether or not it ran. No
connector read may be reintroduced to suppress it. `docs/03_BACKEND_RULES.md` records the ordering as
a durable rule.

### Generic and legacy refusal statuses deliberately differ

| Refusal | Generic route | Legacy route |
|---------|---------------|--------------|
| Same-tenant connector not operationally eligible | **409 `CONFLICT`** (`GlobalExceptionFilter` maps `InvalidOperationException`) | **400 `BACKFILL_FAILED`** (the legacy controller catches it) |

This divergence is pre-existing route-level mapping. It is retained as **compatibility debt** rather
than normalised inside a cutover, and both halves are pinned by regression tests in the shared factory
and in the real-PG suite.

### No ConnectorRecord crosses the boundary

`OdooBackfillExecutor` receives only a trusted `ConnectorExecutionContext`, an already-approved
`OdooRuntimeConfiguration`, a closed `OdooBackfillExecution` (mode, dry-run, from, to, frozen plan) and
a `CancellationToken`. Its seven dependencies are `ISecretStore`, `IOdooApiClientFactory`,
`IOdooSyncHistoryRepository`, `IEventRepository`, `IHttpClientFactory`, `IConfiguration` and its
logger. It holds no configuration repository, no connector repository, no discovery repository, no
eligibility service, no runtime-configuration builder and no execution resolver. It writes no health
and no sync-run history. `ClearSyncStateForModelsAsync` has exactly one production caller: this
executor.

Legacy-scoped runtime configurations carry `ConfigurationRevision = 0` through the shared
`OdooRuntimeConfigurationProjection`, as for discovery and sync.

### Two defects found and fixed in this slice

- **A REGRESSION INTRODUCED DURING THIS SLICE, CAUGHT BY A FOCUSED TEST.** The adapter at first passed
  the caller's full `From` / `To` instants through, where the pre-cutover code used their date
  component only. The `OdooDateComponent` projection is restored in
  `OdooConnectorAdapter.BackfillCoreAsync` and pinned. It deliberately preserves the pre-existing
  server-local-midnight parse behaviour; that quirk is recorded, not fixed.
- **A PRE-EXISTING PRODUCTION DEFECT, CAUGHT ONLY BY THE REAL-POSTGRESQL GATE.**
  `PostgresOdooSyncHistoryRepository.ClearSyncStateForModelsAsync` bound its model list as a bare
  `NpgsqlDbType.Array`, which Npgsql 8 refuses outright ("Cannot set NpgsqlDbType to just Array,
  Binary-Or with the element type"). **A non-dry-run `reset_sync_state` had therefore never succeeded
  against PostgreSQL** — it surfaced as a 400 carrying the driver's message. In-memory doubles cannot
  see a driver's parameter rules, so the shared factory never noticed. Both bindings are now
  `NpgsqlDbType.Array | NpgsqlDbType.Text`. This is a parameter-type correction only: no SQL text,
  schema, grant or RLS change. It is pinned by the live eligible-reset test AND by a production-wide
  structural guard, `EveryNpgsqlArrayParameter_NamesItsElementType`, which fails on any
  `NpgsqlDbType.Array` not combined with an element type (in either operand order) anywhere in
  `src/OrqentraApi`.

### Recorded deviations

- A request that names its models explicitly now reads the discovery snapshot once before the audit
  (previously zero before the audit). So a discovery-table failure now stops the request before it is
  audited, where previously an explicit-model request was audited first.
- The audit's `from` / `to` are now normalised to `yyyy-MM-dd` on both routes. For the documented
  date-only inputs they are identical to before.
- The legacy route now passes the request's cancellation token (`HttpContext.RequestAborted`) into
  backfill; before this slice it passed none, so a legacy backfill ran on after a client disconnect.
  This matches the generic backfill route and the legacy sync and discovery routes migrated before it.

### Evidence

- **REAL-POSTGRESQL GATE — GREEN. `BackfillCutoverLiveRlsTests` 22 passed / 0 failed / 0 SKIPPED**
  against the disposable `orqentra_rls_test` database as the actual restricted `orqentra_api` role
  (`session_user = current_user = orqentra_api`, `rolsuper = false`, `rolbypassrls = false`, proved
  from the database's own answer). Covers the production composition; an eligible rebuild; an
  eligible reset clearing only the target model of only the addressed connector (another model and a
  sibling connector byte-identical, audited models == executed models); eleven refused cases across
  states and modes, each 409 `CONFLICT` with the audit row present and dedup rows byte-identical; both
  source-managed fallbacks; cross-tenant 404 with no audit; **D-1** (404 `NOT_FOUND`, the audit row
  remains); an audit failure (500 `INTERNAL_ERROR`, nothing executed); a dry-run reset; and the legacy
  route's refused reset (400 `BACKFILL_FAILED`, audit present, nothing reset).
- Audit rows are read back through the admin connection because `orqentra_api` holds INSERT only on
  `audit_log` — no grant was changed to make them readable. They are scoped by `resource_id` and
  `created_at` and never deleted. The audit-failure case holds an admin `ACCESS EXCLUSIVE` lock on
  `audit_log` with a bounded `lock_timeout`; nothing is dropped or altered.
- Faked seams in the live factory, stated honestly: the credential store, the Odoo client, ingest
  HTTP, the ClickHouse-backed `IEventRepository` and the coordination store. Everything on the path
  from the controller to PostgreSQL — the repositories, the gate, the orchestrator, the executor and
  the audit — is the production composition.
- `OdooBackfillCutoverTests` (DB-free) and `BackfillBlockedStatusCompatibilityTests` (shared factory)
  cover the eligible modes, the dry-run reset, every refused state in every mode, not-found, both
  fallbacks, source-identity mismatch, missing secret, auth failure, the frozen plan's field sets, an
  audit failure stopping before the gate, one plan read, force without confirmation, a context with
  no connector id, the adapter's exact-context and date projection, the legacy controller's context
  and mode conversion, and the 409 / 400 divergence. Because the audit is inline Npgsql, post-audit
  behaviour on the DB-free path (D-1, refused-with-audit, a real reset) is proven only in the live
  suite — stated rather than simulated.
- Tenancy real-RLS suite **207 / 0 / 0**. Full `orqentra-api` suite with the RLS environment ACTIVE
  **2328 total: 2290 passed / 0 failed / 38 skipped**; the 38 are the pre-existing real-Vault suites
  on their own environment variable, and there are ZERO RLS skips.
- **Non-vacuity: seven probes, every one compiled, every revert SHA-256 byte-identical.** Smuggling
  `IConnectorRepository` into the executor, smuggling `IConnectorConfigurationRepository` into it,
  letting the service hold the executor, reintroducing `ResolveOperationalAsync` (declared and
  called), calling the reset mutation from the service, moving the audit after the orchestrator, and
  restoring one bare array binding — each failed its guards. One earlier probe did not compile (a
  wrongly qualified type name) and was recorded INVALID and redone.

**No migration. No SQL schema, RLS policy, grant or infra change. No public contract change.** V037
remains head; V038 does not exist.

**Status after this slice:** Connector Health Persistence Correction DONE (`289e56f`); Odoo Sync +
Scheduler Cutover DONE (`2bcd96d`); **Odoo Backfill Cutover COMPLETE**; the old operational resolver
method is **RETIRED**; **Generic Execution-Eligibility Abstraction DONE** — no ordinary Odoo operational
consumer resolves its own eligibility, and the old operational resolver is retired; a second connector
is framework-ready but deferred by sequencing; Item 10 remains IN PROGRESS.

### Named debt carried forward

| Debt | State |
|------|-------|
| Generic 409 vs legacy 400 `BACKFILL_FAILED` for a refused backfill | Compatibility debt, deliberately retained |
| No completion audit for backfill; `audit_log.ip_address` not written | DEFERRED |
| Reset's two DELETEs are not in one transaction, and only the first count is reported | DEFERRED |
| Adapter date projection parses as server-local midnight | Pre-existing, preserved exactly |
| `ConnectorRecord.Enabled` is not part of operational eligibility | DEFERRED |
| Mock sync path (`RunMockSyncAsync`) | UNREACHABLE dead code, unchanged |
| Cancellation can leave a `running` sync-run row | Unchanged |
| Scheduler cross-tenant enumeration | DEFERRED — the fence stays shut |
| `configuration_revision` on sync runs and discovery snapshots | DEFERRED — needs V038+ |
| Legacy sole-instance route retirement | Separate, separately approved decision |

## C+1 Source-Wide Read Retirement — COMPLETE

Descriptive name only; no numbered phase is invented. This is the final C+1 step: the frontend
exact-id cutover (C+1-D) and the caller freeze (C+1-E) were already done, and this slice retires the
source-wide Odoo READ routes they left caller-free. With it, **C+1 is DONE**.

### Final route disposition

| Route | Disposition | Replacement |
|---|---|---|
| `GET /v1/connectors/odoo/sync-history` | **authenticated 410 `ENDPOINT_RETIRED` tombstone** | `GET /v1/connectors/{connectorId}/sync-history` |
| `GET /v1/connectors/odoo/discovery` | **authenticated 410 `ENDPOINT_RETIRED` tombstone** | `GET /v1/connectors/{connectorId}/discovery` + `GET /v1/connectors/{connectorId}/odoo/discovery-detail` |
| `GET /v1/connectors/odoo` | **deleted** — router 404 | `GET /v1/connectors/{connectorId}` (identical `ConnectorResponse`) |
| `GET /v1/connectors/odoo/sync-plan` | **deleted** — router 404 | none needed; the UI consumes the generic discovery entities |
| `GET /v1/connectors/odoo/config` | D5-B tombstone, **unchanged** | `GET /v1/connectors/{connectorId}/configuration` |

**Why tombstone two and delete two.** sync-history and discovery had live dashboard callers until
`ba06d83`, so a cached bundle or an open tab can still call them — a named 410 tells that caller, and
the operator reading the log, that the route is gone on purpose. The connector-record read never had
a frontend caller at all, and sync-plan's only client helper was never imported by any component, so
a tombstone would inform nobody. Git history was checked for both, not assumed. `GET /v1/connectors/odoo`
was outside C+1's original frozen trio; its inclusion is the approved decision D-1.

The four source-wide execution POSTs (`test-connection`, `sync-now`, `discovery/run`, `backfill`) are
**untouched** and remain the only callers of sole-instance resolution.

### What a caller receives

| Caller | Tombstone | Deleted route |
|---|---|---|
| Anonymous | 401 | 401 — from the FALLBACK authorization policy, since no endpoint matches |
| Authenticated, no organization role | 403 (ConnectorRead) | 404 |
| Role but no usable `org` claim | 401 `UNAUTHORIZED` — the same answer a live legacy route gives, compared in-test | 404 |
| Valid organization member | **410 `ENDPOINT_RETIRED`**, standard envelope, `data: null`, `meta.request_id` | 404 (router, no envelope) |

**A tombstone is inert and constant.** After authorization it parses the org claim (a claim parse,
not a lookup), logs the route and the middleware request id, and answers. No connector lookup, no
sole-instance resolution, no service, repository, Vault or network access, no audit row. It answers
identically for a tenant with zero, one or several Odoo connectors — so no 404, no `[]`, and no
`AMBIGUOUS_CONNECTOR_INSTANCE` from a read any more — and its message names the replacement with a
literal `{connectorId}` placeholder, never a real id, source or organization.

### What was removed, and what deliberately was not

- `OdooConnectorController`: `Get` and `GetSyncPlan` deleted; `SyncHistory` and `GetDiscovery` are
  synchronous one-line delegations to `RetiredLegacyReadRoute`; the tolerant `ResolveSoleInstanceAsync`
  helper is gone. The constructor is unchanged — the POSTs still need all three services.
- `IOdooConnectorService.GetSyncHistoryAsync` — deleted from contract and implementation.
- `IOdooConnectorService.TryResolveSoleConnectorIdAsync` — its last production caller was the retired
  reads; deleted from the contract and inlined into `RequireSoleConnectorIdAsync`, now the single
  sanctioned legacy resolver.
- `IOdooDiscoveryService.GetLatestSnapshotAsync` / `GetSyncPlanAsync` — deleted. The contract is now
  execution only, and `OdooDiscoveryService` holds the operational orchestrator and nothing else.
- `IOdooSyncHistoryRepository.GetRecentRunsAsync` — its only production caller was the retired
  sync-history read. Deleted from the contract, the PostgreSQL implementation and the in-memory double;
  test observations moved to `GetHistoryPageAsync`, the read the generic history route uses. No
  assertion was dropped.
- Frontend: `getOdooSyncPlan` and the now-unreferenced legacy types (`OdooSyncRun`, `OdooSyncPlan`,
  `OdooDiscoverySnapshot`, `OdooDiscoveryDomain`, `OdooDiscoveryModelResult`) — deleted, with their
  tests and page mocks. No fallback was added.
- **Kept:** `OdooSyncPlanResponse`, `OdooDiscoverySnapshot` and `OdooSyncRun` on the backend (used by
  persistence, the discovery executor, the projection and the generic history provider),
  `GetConnectorAsync` (adapter and adoption) and `RequireSoleConnectorIdAsync` (the four POSTs).

### Error contract

`contracts/error-codes.md` gains one reusable code, `ENDPOINT_RETIRED` (410), and registers the
already-live `ODOO_LEGACY_CONFIGURATION_RETIRED` (410), closing a pre-existing drift where runtime
emitted a code the contract did not list. The configuration tombstone's behaviour is unchanged. No
per-route codes were created.

### Guards

- Route inventory re-pinned: the only source-wide GETs are `config`, `sync-history` and `discovery`,
  all synchronous; `Get`, `GetSyncPlan`, `ResolveSoleInstanceAsync`, a bare `[HttpGet]` and a
  `"sync-plan"` template are all asserted absent.
- Both tombstone helpers are held to one forbidden-reference list — lookup, the three Odoo services,
  repositories, secret store, `HttpClient`, `RequestServices`, `GetService`, `await`, `Async(` — and
  each retired action must be exactly an expression-bodied delegation to the read tombstone.
- No `[AllowAnonymous]` anywhere on the controller, which keeps its ConnectorRead default.
- Reflection: the retired members are absent from `IOdooConnectorService`, `OdooConnectorService`,
  `IOdooDiscoveryService` (exactly `RunDiscoveryAsync`), `OdooDiscoveryService` (one constructor
  dependency), `IOdooSyncHistoryRepository` and `PostgresOdooSyncHistoryRepository`.
- The exact-id replacements are pinned as registered ConnectorRead GETs: generic sync-history,
  generic discovery, Odoo discovery-detail, and `GET /v1/connectors/{id}`.
- Frontend: zero production files contain any of the three source-wide read paths or
  `getOdooSyncPlan`, and the live exact-id reads remain the production callers.

### A test-infrastructure defect found on the way

`ApiWebApplicationFactory.CreateHost` registers its own service swaps AFTER any
`WithWebHostBuilder(...).ConfigureTestServices` callback, so a test cannot replace a service that
factory also swaps — the replacement is silently discarded. The new tripwire tests hit exactly this:
their "zero calls" assertions passed vacuously until the suite's own anti-vacuity test (a still-live
POST in the same host must answer 409 `AMBIGUOUS_CONNECTOR_INSTANCE`) failed with 200. Fixed with an
init-only `TestOverrides` hook that runs after every swap; the retirement suite uses it and the live
POST now proves the tripwire is the service the controller really receives.

**Every override on the shared factory was then inventoried, and two pre-existing tests were proven
vacuous and repaired.** Only two tests replaced a factory-swapped service through `WithWebHostBuilder`,
both `ISecretStore`: `ConnectorExecutionEndpointTests.RejectedRequests_ExecuteNothing_AndReadNoCredential`
and `ConnectorCapabilitiesEndpointTests.CapabilitiesRequest_NeverTouchesTheSecretStore`. Probes showed
each host resolved `InMemorySecretStore`, not the test's throwing store, and that both tests stayed
green with a real `ISecretStore.HasSecretAsync` read added to the very path they guard. Both now install
their strict store through `TestOverrides` and assert the resolved instance. The execution test was
vacuous a second way: its store threw `InvalidOperationException`, which `GlobalExceptionFilter` maps
to 409 — exactly the status its orphan-connector leg expects — so it now records every call (asserted
empty) and throws an exception the filter does not map. With the store genuinely installed both tests
still pass, so neither path reads a credential: no production defect. Every other override is on a
type the factory leaves alone, on its own `WebApplicationFactory<Program>`, or configuration only.

`ApiWebApplicationFactoryOverrideTests` pins the rule by resolving marker instances from the real host:
`TestOverrides` beats the factory's singleton and scoped swaps, is the final statement of its swap
callback, runs once per host, defaults to null and never leaks; a `WithWebHostBuilder` replacement of a
factory-swapped type is discarded, and of any other type takes effect. This ordering is now a
load-bearing test-infrastructure invariant.

### Evidence

- **Retirement suite `OdooLegacyReadRetirementTests` — 18 / 0 / 0.** Tombstones: 410
  `ENDPOINT_RETIRED` with the exact fixed message, `data: null` and the caller's own
  `X-Request-ID` echoed as `meta.request_id`; no connector id, `source_system` or organization in the
  message; 401 anonymous; 403 with no organization role; 401 `UNAUTHORIZED` for a missing org claim,
  compared against a still-live legacy POST in the same host. Constancy: hosts whose Odoo services are
  tripwires answering as a tenant with zero, one or several connectors all get the identical 410 with
  zero service calls, and in those same hosts the live `sync-now` POST answers 404 and 409
  `AMBIGUOUS_CONNECTOR_INSTANCE`; each host is also asserted, by reference, to resolve the tripwire as
  all three Odoo services. Deleted routes: 404 authenticated, 401 anonymous.
- **Harness: `ApiWebApplicationFactoryOverrideTests` 7 / 0 / 0; `ConnectorExecutionEndpointTests`
  29 / 0 / 0 (full class); `ConnectorCapabilitiesEndpointTests` 12 / 0 / 0.**
- **Focused backend set — 662 / 0 / 1.** Retirement, harness, route guards, authorization matrix and
  guard, anonymous access, instance-safe contract, service tests with re-pointed history
  observations, generic history/discovery/detail reads, legacy execution POSTs and the
  discovery/sync/backfill suites. The one skip is a real-RLS harness test that runs only with the RLS
  environment, and it ran green in the full gate below.
- **Full `orqentra-api` with the RLS environment ACTIVE — 2351 total: 2313 passed / 0 failed / 38
  skipped**, with all 207 Tenancy real-RLS tests passing inside it; the 38 are the four pre-existing
  real-Vault suites on their own environment variable, with zero RLS skips. An earlier full run failed
  3 tests in `ConnectorAuthorizationGuardTests`, which still pinned the two deleted actions and a
  surface count of 35 — that guard now records the retirement (33 actions).
- **Frontend.** TypeScript: exactly the documented 9-error baseline, none in a file this slice
  touched. Vitest aggregate (known-hanging `GlobalSearch.test.tsx` excluded; its 21 tests stay
  unexecuted): **37 files / 612 tests passed, exit 0**.
- **Non-vacuity: nine probes, every one compiled, every revert SHA-256 byte-identical.**
  Harness: (7) moving the `TestOverrides` hook to the start of the factory's swap callback failed all
  nine dependent tests — the factory suite, both repaired endpoint tests and the C+1 tripwire tests;
  (8) a real `ISecretStore` read on the rejected execution path and (9) on the capabilities path each
  fail the repaired test (500 `SecretStoreTouchedException`, and 409 instead of 200) — and both had
  PASSED against the pre-repair tests, which is the vacuity proof. C+1:
  (1) the read tombstone resolving a sole instance failed the helper guard and both constancy tests;
  (2) a tombstone action reading the Odoo service failed the delegation guard among nine failures
  (the probe also displaced the route attribute, which the inventory guards caught as well);
  (3) `GET sync-plan` reintroduced and (4) the root connector-record `GET` reintroduced each failed the
  route inventory and the absence guard; (5, frontend) a production call to
  `/v1/connectors/odoo/sync-history` kept `tsc` at its baseline and failed both frontend guards;
  (6) `GetRecentRunsAsync` reintroduced on the contract and the PostgreSQL class failed the contract
  guard.

**No live-RLS suite was added, deliberately.** A tombstone performs no database work and a deleted
route performs none either, so there is no tenant-scoped query for a real-PostgreSQL proof to
exercise — `docs/09_TESTING_RULES.md` attaches that requirement to privilege-sensitive SQL, and this
slice adds none and removes one read path. The existing real-RLS suites, including the ones proving
the generic replacements, run inside the full API gate with the RLS environment active.

**No migration. No SQL schema, RLS policy, grant or infra change.** `contracts/openapi.yaml` is
unchanged: none of the retired routes was ever listed there. V037 remains head; V038 does not exist.

**Status after this slice:** generic history/discovery architecture DONE; frontend exact-id cutover
DONE; source-wide read retirement DONE — **C+1 is DONE**. Item 10 remains IN PROGRESS: the second connector, scheduler identity and its fence,
the data-driven mapping engine, and a decision on the unassigned `retry_policy`/`rate_limit_policy`/
`event_type_definitions` consumption are still open, as is the separate decision on the four legacy
execution POSTs. **Recommended next workstream: the second connector** — both of its roadmap
prerequisites (generic exact-id reads/history and generic execution-eligibility) are now met. That
workstream has since STARTED: S0 (decision, vendor verification, database design freeze) is approved
and S1 (identity, generic registration consistency, configuration provider/builder, adapter
registration) is COMPLETE — see the Business Central S1
section at the end of this document, which supersedes the "not started" status this line used to carry.
**Every open item this paragraph names was resolved by Phase C+2** — see "Phase C+2 — Item 10 Disposition
and Closeout" at the end of this document.

---

## Business Central S1 — COMPLETE

Connector #2 is **Microsoft Dynamics 365 Business Central** — the product, not the "Dynamics 365"
family. S1 is identity, generic registration consistency, configuration and adapter registration
only. **It implements no operation, performs no network I/O, reads no secret and adds no
persistence.** OAuth, test-connection, discovery, sync, V038 and the frontend are later slices.

### Identity and naming

- **Canonical `source_system`: `dynamics365_business_central`.** One constant,
  `BusinessCentralSourceIdentity.SourceSystem`, read by the descriptor, the configuration provider
  and the builder; a structural test pins that the literal appears in exactly one production file.
  Matching is exact and ordinal: `dynamics365`, `business_central`, `Dynamics365BusinessCentral`,
  `dynamics_365_business_central`, `ms_dynamics`, case variants and whitespace variants are all
  rejected at registration. No database CHECK, no migration.
- **No `api_surface` field.** Finance, Supply Chain Management and Sales will receive their own
  identities.
- **Namespace `OrqentraApi.Connectors.Dynamics365BusinessCentral`, types `BusinessCentral…`.** No
  production type is named merely `Dynamics365…`.

### Configuration schema v1

| Key | Type | Required | Secret | Mutable | Default | Rule |
|---|---|---|---|---|---|---|
| `entra_tenant_id` | String (36) | yes | no | **immutable** | — | canonical lowercase hyphenated GUID, never nil |
| `client_id` | String (36) | yes | no | mutable | — | canonical GUID |
| `environment_name` | String (1–29) | yes | no | **immutable** | — | `^[A-Za-z][A-Za-z0-9_-]{0,28}$` |
| `company_id` | String (36) | yes | no | **immutable** | — | canonical GUID |
| `sync_sales_orders` | Boolean | no | no | mutable | `true` | at least one stream enabled |
| `sync_inventory_ledger_entries` | Boolean | no | no | mutable | `true` | at least one stream enabled |
| `initial_lookback_days` | Integer (advanced) | no | no | mutable | `30` | 1–365 |
| `client_secret` | String (≤1024) | Create | **yes** | set / retain | never | cannot be cleared |

**No URL of any kind** — no `base_url`, `environment_url`, `tenant_url`, `token_url` or
`webhook_url`, and no `Uri`-typed field. Every Microsoft host is a future code constant; operators
supply identifiers that can only ever become validated path segments. Validation REJECTS rather than
reformats. `client_id` is deliberately mutable: every configuration change bumps the revision and
blocks execution until a verified test of that exact epoch, so a half-rotated client id and secret
pair can never run.

`BusinessCentralRuntimeConfiguration` carries organization, connector, tenant/client/company GUIDs,
environment, both toggles, lookback, the `CredentialReference` and the configuration revision — **no
secret, no token, no URL, no `ConnectorRecord`**, pinned structurally. The pure
`BusinessCentralRuntimeConfigurationBuilder` re-validates every rule as defence in depth and refuses a
source-managed fallback outright: Business Central never registered one.

### Adapter descriptor, and the generic descriptor extension

| Descriptor member | Business Central | Odoo |
|---|---|---|
| `SourceSystem` | `dynamics365_business_central` | `odoo` |
| `ConnectorType` | `erp` | `erp` |
| `Capabilities` | **`None`** | TestConnection, Discovery, Sync, IncrementalSync, Backfill, Polling |
| `SupportedAuthMethods` (NEW, optional) | `{ oauth2 }` | `null` — unchecked, behaviour unchanged |
| `SupportedTransportModes` (NEW, optional) | `{ polling }` | `null` — unchecked, behaviour unchanged |

`Capabilities = None` is the truth in S1, so `ConnectorAdapterBase` refuses test-connection,
discovery, sync and backfill with 422 `CONNECTOR_OPERATION_NOT_SUPPORTED` and the capabilities route
reports an empty list. The two registration sets exist because the S0 shorthand "polling requires
Sync" would have made a connector unregistrable until S5, or forced it to declare an unimplemented
capability: **transport mode is registration truth; capabilities are rollout truth.**

Health is the one adapter operation that is deliberately NOT capability-gated, and Business Central
overrides no `*CoreAsync` method — so the ADAPTER's `GetHealthAsync` would throw for it as well. That
changes nothing observable, because no production code calls it: `GET /v1/connectors/{id}/health` is
served by `ConnectorService` from the connector row's own health columns, so a Business Central
connector reports health exactly like any other. "Every connector has health" is a statement about
the RECORD, not about the adapter.

### Generic registration consistency (G-5)

Enforced in `ConnectorService`, descriptor-driven, with no source-system branch: `connector_type`
must equal the descriptor's; `auth_method` / `transport_mode` must be declared values (null set =
unchecked); `backfill_supported` / `incremental_sync_supported` may be `true` only with the LIVE
capability. The update path judges supplied fields only — contract vocabulary first (an unknown
`transport_mode` is now 422 instead of a database 500, and an unknown `auth_method` is no longer
stored silently), then the descriptor. See `docs/03_BACKEND_RULES.md` and `docs/05_API_SPEC.md`.

**Odoo compatibility:** every existing Odoo fixture sends `erp` / `polling` / `api_key` with the
booleans unset and still registers. The one fixture corrected is the test-only
`StubWinCcAdapter`, whose descriptor says `industrial` but which was registered as `erp`; it now
registers truthfully.

### Immutable configuration fields — now ENFORCED, generically

The `Immutable` flag existed since D1 but was never enforced. `ConnectorConfigurationService` now
refuses, in UPDATE mode, any write whose effective value for an immutable non-secret field differs
from the stored one — adding or removing it included — before the no-op check, the audit or any
epoch. Secret fields are never compared. No Odoo field is immutable, so Odoo is unaffected.

### Eligibility, composition and legacy isolation

- `IConnectorRuntimeConfigurationBuilder<BusinessCentralRuntimeConfiguration>` and the generic
  `ConnectorExecutionEligibilityService<BusinessCentralRuntimeConfiguration>` are registered with
  ZERO consumers. A never-legacy connector occupies only `UnconfiguredGeneric`,
  `GenericInitialUnverified`, `GenericActive`, `GenericUnverifiedUpdate` and `RecoveryRequired`.
- Both registries hold exactly `dynamics365_business_central` and `odoo`; duplicate identities still
  fail loudly; no production constructor injects a single adapter or provider.
- Odoo sole-instance resolution filters on the ordinal `odoo` identity, so an organization with Odoo
  A beside Business Central A and B still resolves exactly Odoo A — never
  `AMBIGUOUS_CONNECTOR_INSTANCE`. Odoo adopt-legacy and activate-legacy refuse a Business Central
  connector as `ODOO_ADOPTION_NOT_CANDIDATE`, before any audit, write or Odoo call. Neither
  controller changed.

### Not in S1

OAuth / HTTP client, test connection, discovery, sync, V038 or any `connector_sync_*` table, event
mapper, raw-event dispatcher, frontend, scheduler, webhooks, backfill, mapping engine, event-type
runtime enforcement, retry/rate-policy consumption, list totals. No migration, no grant, no RLS or
infra change: **V037 remains head; V038 does not exist.**

### Evidence

- **Focused Business Central S1 suite — 176 / 0 / 0**: identity and registration, the update path,
  the provider schema through every validation layer, the configuration service (immutability,
  `client_id` rotation, the secret contract, the generic probe provider, the Odoo regression),
  eligibility states and builder defence through the real gate, multi-adapter and legacy isolation,
  and the structural guards.
- **Generic registration / update validation — 197 / 0 / 0. Configuration framework — 439 / 0 / 18**
  (the 18 are the pre-existing real-Vault acceptance suite on its own environment variable).
  **Multi-instance / Odoo legacy isolation — 98 / 0 / 0.**
- **S1 real-PostgreSQL / RLS — 2 / 0 / 0**, as the direct `orqentra_api` login (session_user =
  current_user = `orqentra_api`, not superuser, not BYPASSRLS). Organization X registers Odoo A,
  Business Central A and B, and organization Y registers Business Central C, all through the
  PRODUCTION registration service; each Business Central connector is configured through the
  PRODUCTION configuration service; cross-tenant reads and writes answer NotFound with the victim
  unchanged; the raw `configuration` column never contains the secret; an immutable change is refused
  with the revision unchanged; a `client_id` rotation moves only its own connector.
- **Tenancy real-RLS — 209 / 0 / 0.**
- **Full `orqentra-api` with the RLS environment ACTIVE — 2530 total: 2492 passed / 0 failed / 38
  skipped**, with 209 Tenancy tests and all 179 Business Central tests passing inside it. The 38 are
  the four pre-existing real-Vault suites, exactly as before S1; zero RLS skips.
- **Non-vacuity: fifteen probes, every one compiled, failed its intended guard and reverted SHA-256
  byte-identical** — (1) case-insensitive adapter identity, (2) a `ClientSecret` property on the
  runtime configuration, (3) an `ISecretStore` constructor on the builder, (4) a Business Central
  branch in `ConnectorService`, (5) a mismatched `connector_type` accepted, (6) any `auth_method`
  accepted, (7) any `transport_mode` accepted, (8) a declared-but-unimplemented capability, (9)
  Business Central rows in Odoo sole-instance resolution, (10) immutability enforcement removed, (11)
  the update-path vocabulary check removed, and from the pre-commit verification pass: (12) an
  immutable field changed to a DIFFERENT value accepted (removals still caught) — 5 failures, (13) the
  SAME immutable value rejected by reference equality — 8 failures, (14) an unrelated update
  re-judging an UNTOUCHED legacy `auth_method`/`transport_mode` — 1 failure, (15) registration coupled
  to the `Sync` capability instead of `SupportedTransportModes` — 20 failures.
- **Pre-commit verification pass:** the complete source-of-truth set
  was re-read against the working tree, and four tests were added rather than any production change —
  an omitted required immutable field is refused as REQUIRED (immutability judges effective values, so
  omission is not a licence), a default-backed immutable field may be omitted but not changed, a
  refused immutable change leaves `verified_configuration_revision` and the pending marker untouched,
  and a `client_id` rotation leaves the connector `NotVerified` operationally while remaining eligible
  for the verification intent at the NEW epoch.
- **A wiring gap was caught before any gate:** the Business Central configuration provider had not
  been registered in production DI. The new production-composition test failed on it, and the
  registration was added.
- Frontend untouched; no frontend gate was required.

**Status:** Business Central S1 COMPLETE. Second connector IN PROGRESS. Item 10 IN PROGRESS.
Next slice: S2 — OAuth / client security + Test Connection — see the section below.

---

## Business Central S2 — COMPLETE

S2 is the first Business Central slice that reads a real credential, contacts Microsoft, handles an
OAuth token, writes source health and can certify a configuration epoch. It adds exactly ONE
capability: `TestConnection`.

### What was added

- **`BusinessCentralEndpointPolicy`** — the only code that builds a Microsoft URL. Two origins, both
  code constants: `https://login.microsoftonline.com` and `https://api.businesscentral.dynamics.com`.
- **`BusinessCentralTokenClient`** — one OAuth 2.0 client-credentials form POST.
- **`BusinessCentralApiClient`** — one company probe.
- **`BusinessCentralOutboundGuardHandler`** (+ a token and an API policy) — the destination fence,
  applied to EVERY request.
- **`BusinessCentralConnectionTester`** — `IConnectorConnectionTester<BusinessCentralRuntimeConfiguration>`.
- **`BusinessCentralSourceContracts`** — the redacting access-token struct, the source-result types, every
  fixed operator message, and the bounded response reader.

### Binding decisions as built

| Decision | As built |
|---|---|
| Business Central prefix | `/v2.0/{environment_name}/api/v2.0/` — **no tenant segment**. Microsoft documents it as optional, its own service-to-service sample omits it, and two Learn pages disagree about whether tenant or environment comes first. `entra_tenant_id` remains mandatory for the token path. |
| Retries | **ZERO.** No retry handler, no backoff, no sleep. 429 / 502 / 503 / 504 / 408 and timeouts each become a sanitized failed result. `retry_policy` and `rate_limit_policy` stay unconsumed. |
| Outcome projection | A Business Central-LOCAL mapping from `ConnectorTestConnectionOutcome` to `ConnectorTestOutcome`. Odoo was not refactored and no generic projection was extracted; the duplication is recorded as low-priority debt, and a third connector is where extraction earns its place. |
| Company probe | The DOCUMENTED companies COLLECTION, `?$filter=id eq {guid}&$top=1`, and success requires EXACTLY one row whose id equals the configured company. The filter is not trusted. No `salesOrders`, no `itemLedgerEntries`, no `$select` (Microsoft publishes no `companies?$select=` example). |

### The three external acts, each at most once

One Vault read → one token request → one company probe. `GetSecretAsync` is called ONCE: `null` is a
deterministic missing-secret fault and a `VaultSecretStoreException` is an infrastructure failure, so
Odoo's `HasSecretAsync`-then-`GetSecretAsync` pair — two round trips and a TOCTOU window for one
decision — is deliberately not inherited.

**No token cache of any kind.** Credentials are "never cached beyond the current request", and a token
derived from one is the same material: no static field, no `IMemoryCache`, nothing in the runtime
configuration. Two test connections make two token requests, asserted. `expires_in` is therefore not
used for control flow, so S2 has no clock and no `TimeProvider`.

### Client security

| Control | As built |
|---|---|
| Destination policy | Per-REQUEST: scheme, host, port, userinfo, IP-literal, method and path. The client states its intent through an `HttpRequestOptions` key; a request that declares none is REFUSED, so forgetting fails closed. |
| Redirects | `AllowAutoRedirect = false` on both primary handlers. Any 3xx becomes a sanitized failure and the `Location` is never dereferenced. |
| Proxy | **No override.** Deployment proxy behaviour is untouched; the invariant that matters holds by construction, because the schema has no url, host or proxy field. |
| TLS / certificates | Platform defaults. No custom validator, no pinning, no protocol list. |
| Timeouts | ONE per-operation deadline covering send, headers AND every byte of the body: a `CancellationTokenSource` linked to the caller's token, cancelled after 10 s for the token exchange and 15 s for the company probe. `HttpClient.Timeout` is INFINITE on both named clients on purpose — under `ResponseHeadersRead` it would stop at the headers, and a second timer would only race the first to classify the same stall. The caller's own cancellation still outranks it and is never rewritten as a source timeout. |
| Response size | Token 64 KiB, probe 128 KiB. A declared over-limit `Content-Length` is refused before reading, and the stream is read into limit+1 bytes so a chunked response that declares no length is caught by what actually arrives. Exactly the limit is accepted; one byte more is not. `MaxResponseContentBufferSize` is deliberately NOT set: it bounds only the buffering `HttpClient` performs under `ResponseContentRead`, so on this streamed path it would never see a byte. The reader is the size authority. |
| Vendor error text | Classification uses the machine-readable `error` field and the HTTP status ONLY. `error_description`, `error_codes`, trace and correlation ids are never parsed, never surfaced and never logged — Microsoft documents that field as "never use this field to react to an error in your code", and disclaims the stability of the AADSTS numbers too. |

### Health mapping

| Condition | Health |
|---|---|
| `credential_ref` invalid, pending mutation, unconfigured, schema mismatch, cross-tenant | **none** — the tester never runs |
| Vault outage | **none** — the exception propagates to 503 `SECRET_STORE_UNAVAILABLE` |
| Caller cancellation | **none** |
| `client_secret` absent | `RecordConfigurationFaultAsync` — failed at once, streak UNTOUCHED |
| Entra refusal / throttle / 5xx / timeout / malformed | `RecordSourceUnreachableAsync` |
| Business Central 401 or 403 | `RecordSourceUnreachableAsync`, with the actionable message: a valid token is still refused until the app registration is ENABLED in Business Central with permission sets |
| Company or environment unresolved, 408/429/502/503/504, timeout | `RecordSourceUnreachableAsync` |
| Token + company probe succeed | `RecordSourceReachableAsync` |

`RecordSuccessfulSyncAsync` is never called and `last_successful_sync_at` never moves.

### Health and verification ordering

**Unchanged from the first connector, and structurally enforced.** The tester writes health; the generic
orchestrator performs the compare-and-set afterwards. The tester holds no configuration repository and
the orchestrator holds no health writer, so neither can be reordered by a connector author.

A source success whose epoch went stale therefore still records reachability, because the source
genuinely answered — that is a fact about the SOURCE, not a claim about the new epoch. The response
separately reports `partially_succeeded` with a warning, and `verified_configuration_revision` is
untouched. Suppressing a true observation because of an unrelated concurrent edit would make a working
connector look unreachable.

### Public contract

No new error code, no Business Central-specific DTO or route. 200 + `succeeded` on a certified success;
200 + `failed` for every source failure and every state refusal; 200 + `partially_succeeded` when the
source answered but the verification was discarded; 503 `SECRET_STORE_UNAVAILABLE` for a Vault outage;
404 before any adapter for a cross-tenant or missing connector; 409 for a source with no adapter.
`Idempotency-Key` remains descriptive and unconsumed for this operation — nothing is cached and no
token is reused because a key repeats.

### Not in S2

Discovery, Sync, IncrementalSync, Backfill, Polling, Webhook, GrpcStreaming, event mapping, a history
provider, a scheduler, a raw-event dispatcher, V038, and any frontend change. Every other execution
route still answers 422 `CONNECTOR_OPERATION_NOT_SUPPORTED`.

### Evidence

CI makes ZERO Microsoft calls. Every vendor response is scripted through a recording
`HttpMessageHandler` installed BENEATH the production guard handler, so a guard test proves the
forbidden request never reached the recorder — a call counter, not just a thrown exception.

- **Focused Business Central — 318 / 0 / 0.** Identity, registration, configuration, eligibility,
  multi-adapter isolation, the structural guards, and all of S2.
- **Token client — 34 / 0 / 0**: the documented form POST and its four fields, a secret containing
  reserved characters proven URL-encoded rather than corrupted, `Bearer`/`bearer`/`BEARER` all
  accepted, seven unusable-response shapes refused, each OAuth `error` mapped to its fixed message,
  429/500/502/503 as unavailable with ONE attempt, timeout, transport failure, all five redirect
  statuses unfollowed, cancellation propagated, and the 64 KiB cap exact-limit-accepted /
  one-byte-over-refused.
- **API client and outbound guard — 61 / 0 / 0**: the documented companies collection with
  `$filter`/`$top`, no business-document endpoint, exactly-the-configured-company required (empty,
  different id and two rows all fail), 401/403 with the app-registration message, 404, 408/429/502/503/504
  each ONE attempt, malformed shapes, the 128 KiB cap, redirects, cancellation — plus nine forbidden
  token destinations and eleven forbidden API destinations, every one asserted to reach the recorder
  zero times, with positive controls proving the approved request does pass.
- **Full-response deadline and exact company query — 13 / 0 / 0**: a body that stalls after prompt
  headers is ended by the connector's own deadline for both clients and by the tester, which records
  `RecordSourceUnreachableAsync` exactly once; a caller cancelling during that stalled body propagates
  and writes no health at all; a chunked response declaring no `Content-Length` is refused one byte
  over the cap and accepted at exactly the cap, for 64 KiB and 128 KiB alike; and the outgoing probe
  carries exactly one `$filter` (`id eq <canonical guid>`, unquoted Edm.Guid) and one `$top` (`1`), no
  duplicate and no extra parameter, with the raw absolute URI pinned so framework encoding is proven
  rather than assumed. The deadlines are injected through a production seam, so no test waits 10 or 15
  real seconds, and each runs inside a five-second safety window that fails rather than hangs.
- **Connection tester and orchestration — 25 / 0 / 0**: one secret read (zero `HasSecretAsync`
  probes), one token, one probe; two independent tests make TWO token requests; a missing secret is a
  configuration fault that dials nothing; a Vault outage writes no health and contacts Microsoft zero
  times; cancellation writes no health; the captured-log assertion proves neither the fixture secret,
  the fixture token, nor Microsoft's `error_description` reaches a log line.
- **Generic Test Connection regression — 116 / 0 / 0.** **Registration and configuration — 475 passed /
  18 skipped** (the pre-existing real-Vault suite on its own environment variable). **Factory-override
  harness — 7 / 0 / 0.**
- **S2 real-PostgreSQL / RLS — 4 / 0 / 0**, as the restricted `orqentra_api` login, over the production
  adapter, orchestrator, eligibility gate, repository compare-and-set and audit writer: a success
  certifies exactly the tested epoch and leaves the other tenant's connector untouched; a cross-tenant
  test reads no credential and sends no request; a configuration that moves to epoch 2 mid-probe leaves
  `verified_configuration_revision` NULL while health still records the genuine reachability; a pending
  secret-mutation marker blocks before Vault and before Microsoft.
- **Tenancy real-RLS — 213 / 0 / 0, zero RLS skips.**
- **Full `orqentra-api` with the RLS environment ACTIVE — 2680 total: 2642 passed / 0 failed / 38
  skipped**, with all 325 Business Central tests and all 213 Tenancy tests passing inside it. The 38
  are the same four real-Vault suites as before S2 (9 + 18 + 5 + 6); the S1 baseline was 2530 / 2492 /
  0 / 38, so S2 added 150 tests and no new skip.
- **Non-vacuity: sixteen probes (P16–P30), every one compiled, failed its intended guard and reverted
  SHA-256 byte-identical** — a guard that stops checking the host; `AllowAutoRedirect = true`; the token
  written to a log; the tester probing before the secret exists; the pending-mutation fence removed; the
  verification CAS losing its revision predicate; the eligibility service learning health vocabulary; a
  static token cache; the orchestrator registration removed while the capability stays declared; a
  cross-tenant row no longer reported not-found; `RecordSuccessfulSyncAsync` called by a test
  connection; `error_description` copied into the public message; a company id other than the
  configured one accepted; each client's vendor body read moved off the operation deadline so a
  stalled body becomes unbounded — P29 on the API client, P29b on the token client, both caught by
  the slow-stream tests inside their safety window rather than by a hang; and the company filter
  quoting the GUID in the OData v2 `guid'…'` form (P30), caught by the exact outgoing-query
  assertions.
- **A real defect was found by pre-commit verification and corrected before commit:** both clients
  stream with `ResponseHeadersRead`, under which `HttpClient.Timeout` stops at the response HEADERS and
  `MaxResponseContentBufferSize` never sees a byte — so the original 10 s / 15 s client timeouts bounded
  the headers only, and a vendor that answered promptly and then stalled the body was bounded by
  nothing. The fix is Business Central-local: an injected `BusinessCentralHttpDeadlines`, one
  `CancellationTokenSource` linked to the caller's token and cancelled after the client's deadline,
  passed to `SendAsync` AND to every body read; `HttpClient.Timeout` set infinite so exactly one timer
  classifies a stall; and `MaxResponseContentBufferSize` removed rather than left to imply a protection
  it never provided. No generic HttpClient or framework code was changed.
- **A missing guard was found by probe and closed:** P22 initially PASSED, which means it proved
  nothing — no test prevented an admission or verification file from learning health vocabulary. A new
  `NoAdmissionOrVerificationFile_ReadsHealth` guard now covers the eligibility service, the verification
  candidate, the orchestrator and the approved facts, and P22 fails against it.
- Frontend untouched; no frontend gate was required.

**Status:** Business Central S2 COMPLETE. Business Central S1 COMPLETE. Second connector IN
PROGRESS. Item 10 IN PROGRESS. The Business Central CONNECTOR itself is NOT done, and no vendor or live
production enablement is claimed. S3's current state is recorded in the next section.

---

## Business Central S3 — Generic Connector Persistence — COMPLETE

S3 adds the first **source-neutral** execution persistence: migration V038, the operator grant matrix,
two generic repositories, and real-PostgreSQL proof. It is a **persistence foundation only**. No
Business Central discovery or sync executor, history provider, discovery read provider, mapper,
dispatcher, claim consumer or checkpoint consumer exists yet, and Business Central still declares
exactly one capability, `TestConnection`. **V038 was applied to the real development database on
2026-09-13 through Flyway and is FROZEN FOREVER** at SHA-256
`c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565` (Flyway checksum `485440298`).
Any later correction is **V039 or higher**, never an edit to V038. The tables are dormant: zero rows,
zero production consumers.

### What was added

- **V038** — `connector_sync_runs`, `connector_sync_checkpoints`, `connector_dispatch_claims`,
  `connector_discovery_snapshots`, plus a redundant `(organization_id, id)` unique index on
  `connectors`. Full column, key, check and grant reference: `docs/04_DATABASE_SCHEMA.md`.
- **Operator grants** — `SELECT, INSERT, UPDATE` on runs, checkpoints and claims; `SELECT, INSERT` on
  discovery snapshots; no `DELETE`, `TRUNCATE`, `REFERENCES` or sequence grant. Never in Flyway.
- **`IConnectorSyncStateRepository`** — `BeginRunAsync`, `CompleteRunAsync`, `GetCheckpointAsync`,
  `TryAdvanceCheckpointAsync`, `AcquireClaimAsync`, `MarkDispatchedAsync`, `MarkFailedAsync`,
  `GetHistoryPageAsync`.
- **`IConnectorDiscoverySnapshotRepository`** — `AppendSuccessAsync`, `GetLatestAsync`.
- Both registered **scoped** in `OrqentraApiServiceRegistration`, and **dormant**: no production
  execution path resolves either yet.

Every operation names `organizationId` **and** `connectorId` explicitly; nothing infers a sole
instance. No Npgsql, SQL, Odoo, Business Central or `ConnectorRecord` type crosses either interface.
Every operation is **one SQL statement**, so none needs a transaction and none holds a lock across a
round trip.

### Persistence is not the read model

The repositories return **persistence records** — `ConnectorPersistedSyncRun`,
`ConnectorPersistedSyncRunPage`, `ConnectorPersistedDiscoverySnapshot` — never the wire contracts
`ConnectorSyncRun` / `ConnectorHistoryPage` / `ConnectorDiscoverySnapshot`. Those carry fields the
generic tables deliberately do not store: the legacy `mode`, and a discovery `status` / `error`. A
repository that returned them would have to invent those values, and then the database would no longer
be the source of truth for what it returned. The **S5 history provider** will project `mode = "real"`;
the **S4 discovery read provider** will project `status = success` and `error = null`. Neither provider
exists yet. The history page continues from the raw `(started_at, sync_run_id)` pair, leaving cursor
encoding to the read layer.

### Checkpoint compare-and-set

Absence of a row **is** "never advanced". `TryAdvanceCheckpointAsync` is one `INSERT … ON CONFLICT DO
UPDATE`: expected version 0 inserts version 1 and can never match a stored row; expected version N
advances to N+1 only while the stored version is still N. The same statement refuses to move
`watermark_at` backwards — timestamps compare generically. Ordering at **equal** timestamps needs the
tie-breaker key, whose semantics are source-specific, so that decision stays with the caller.

### Dispatch claims: four outcomes, never a boolean

`AcquireClaimAsync` returns a closed `ConnectorClaimAcquisitionStatus`: `Acquired`,
`AlreadyDispatched`, `PermanentlyFailed`, `InFlight`. A boolean was rejected because "not acquired"
covers two terminal cases (a checkpoint may progress past them) and one live case (a stream must stop
before it). Collapsing them advances a checkpoint past a record still in flight, and if that dispatch
then fails the record is skipped silently and forever. `ClaimToken` is non-null **iff** `Acquired`, and
is the token the database committed.

**One statement, always one row.** The upsert's conflict action has **no `WHERE`**: each column is
assigned conditionally — the new value when the row is reclaimable, its own current value otherwise —
so exactly one row always returns and carries the full truth. A `WHERE reclaimable` form would return
nothing for both a terminal conflict and a fresh in-flight one, which is the ambiguity this design
exists to remove. That self-assignment is a semantic no-op only because the table carries no trigger,
which is pinned by test.

**Terminal state is classified first.** The returned row is mapped in this order: `dispatched` →
`AlreadyDispatched`; `failed` + `permanent` → `PermanentlyFailed`; `claimed` with the caller's token
**and** run → `Acquired`; anything else → `InFlight`. A row this caller previously owned still carries
its token after becoming terminal, so a token-first classifier would tell a caller that reused a token
it had acquired a finished record — re-dispatching it, or re-dispatching something the source
permanently rejected. Terminality is a property of the row, never of who is asking.

**A permanent failure is terminal for that exact key**, and never reclaimed; a new source version
produces a new key. A successful reclaim resets `status`, `claim_token`, `sync_run_id` (the new owning
run), `claimed_at`, `failure_class`, `failed_at` and `dispatched_at` together. **The lease is supplied
by the caller** as `staleAfter`, compared against database `now()`, must be positive, and has no
default: the correct value derives from the maximum legitimate per-record ownership duration, which S5
determines. A lease shorter than the gap between two competing attempts cannot serialize them — the
loser re-evaluates against the winner's brand-new claim — so S5 must derive it, never pick a token
value. Marks require the current token and `status = 'claimed'`; `false` means ownership was lost and
must never be retried as a different owner.

### Future S5 ordering (not implemented)

`AcquireClaimAsync` commits → ingest HTTP call with **no transaction open** → `MarkDispatchedAsync` or
`MarkFailedAsync`. There is no distributed transaction; crash safety rests on the lease and the stable
downstream idempotency key.

### Deferred, and recorded rather than solved

- **Claim retention** — no `DELETE` grant, job or scheduler. Pruning is safe only once the source
  algorithm proves a pruned key can never re-appear; "older than the watermark minus L" is not yet
  proven.
- **Ingest/mark crash window** — a crash after ingest accepts but before the mark leaves a reclaimable
  claim, so a later sync may re-dispatch. The key travels downstream, but validate-stage Redis dedup
  has a finite TTL. Ingest, validate, Redis and ClickHouse are unchanged.
- **Odoo convergence** onto these tables, and the weak V023–V025 policy form — separate, approved work.

### Migration safety

V038 is additive: **no DML, no GRANT, no Odoo table touched, no destructive operation.** It begins
`SET LOCAL lock_timeout = '5s'`, transaction-local so it cannot bleed into later migrations Flyway
runs on the same connection.

**V038 is a normal Flyway versioned migration.** It applies **once**, from V037, and Flyway's schema
history and checksum are what prevent any later re-execution. It is **not** re-entrant and manual
replay is **not** a desired property: no statement carries `IF NOT EXISTS`, nothing is dropped first,
and each table's policy is created exactly once. Nothing V038 owns can legitimately pre-exist on a V037
database, so an unexpected pre-existing object is schema drift and the migration **fails loudly**.
`IF NOT EXISTS` would hide exactly that — it compares names only, so it would accept a same-named
`connectors_organization_id_id_key` that is not unique, is partial, or covers other columns, and every
composite foreign key would then rest on an unreviewed shape.

**The composite FK target is a standalone unique index**, not `ALTER TABLE … ADD CONSTRAINT UNIQUE`.
PostgreSQL permits a foreign key to reference the columns of a non-partial unique index exactly as it
permits one to reference a unique constraint — measured on PostgreSQL 16: the composite FK is accepted
and a cross-tenant reference is still refused. It preserves the tenant-safe composite FKs and adds no
uniqueness involving `source_system`. Its exact catalog shape is pinned by test, because the name alone
proves nothing — and PostgreSQL matches a foreign key to a unique index by column **set**, so an
`(id, organization_id)` index would satisfy every FK and every behavioural test while not being the
approved object.

**Locks.** The index is an ordinary `CREATE UNIQUE INDEX` (`CONCURRENTLY` cannot run inside Flyway's
migration transaction): its `SHARE` lock blocks concurrent writes to `connectors` while the index is
built but permits ordinary reads. The two composite FKs referencing `connectors` take
`SHARE ROW EXCLUSIVE`, which likewise blocks writes and permits reads. Both were observed in `pg_locks`,
all locks are held until the migration commits, and `connectors` is a low-volume table.

**V038 statement allowlist.** The existing V035–V037 guard scans for DML **substrings**, which gives
false positives on `updated_at` and `ON DELETE NO ACTION`; a statement-initial verb denylist would miss
`WITH … UPDATE`. V038 is instead guarded by a fail-closed **allowlist**: comments and single-quoted
literals are stripped, any `$` (dollar quoting) is refused outright, and every top-level statement must
begin with `SET LOCAL`, `CREATE TABLE`, `CREATE INDEX`, `CREATE UNIQUE INDEX`, `ALTER TABLE`,
`CREATE POLICY` or `COMMENT ON`. Because a prefix cannot see inside a statement, `IF NOT EXISTS`,
`IF EXISTS` and a whole-word `DROP` are refused **anywhere** in an allowed statement — which is what
stops `CREATE TABLE IF NOT EXISTS` and `ALTER TABLE … DROP CONSTRAINT`. No `DROP` form of any kind is
allowed. It is a V038 guard, not a PostgreSQL parser. V038's SHA-256 is pinned by test and, since its
successful application to real development, is **frozen forever**; the V035–V037 applied-history hashes
are unchanged.

**Harness corrections.** `scripts/test-connector-config-rehearsal.ps1` assumed every migration adds a
column to `connectors` and adds no index, and keyed its verdict on that column probe — so it would have
announced "already applied" for a migration real development had never seen. It now runs for a
migration of any shape, requires every index a migration adds to be named in that migration's own SQL,
and bases its verdict on the source database's migration head. `scripts/test-connector-config-migration.ps1`
pinned `connectors`' whole index set as proof that V035–V037 added none; it now subtracts the index V038
legitimately adds, so it still fails on any unreviewed index.

**Versioned-migration harness model.** Neither script replays migration SQL by hand. Each applies the
pending chain with **one** Flyway migrate (asserting the target was actually executed), applies the
operator grant script, then runs a **second** Flyway migrate that must report no pending migration,
execute nothing, and leave every `flyway_schema_history` row byte-identical (rank, version, checksum,
installed_on, success). `flyway validate` then passes against the unchanged checksum.

### Evidence

All real-database suites ran as `orqentra_api` (`rolsuper = false`, `rolbypassrls = false`) against the
disposable `orqentra_rls_test`, **rebuilt through the fresh V001 → V038 chain** rather than patched.

- **Fresh database** (`scripts/test-connector-config-migration.ps1`, rebuild, 85 / 0) — V001 → V038 by
  one Flyway migrate that executed V038; grants applied; a second Flyway migrate reported "No migration
  necessary", executed nothing and left schema history byte-identical; V038 recorded exactly once;
  `flyway validate` passes.
- **Existing-history rehearsal** (`scripts/test-connector-config-rehearsal.ps1`, 43 passed / 1 not
  applicable / 0 failed) — real development backed up read-only and restored to a clone at V037; V038
  applied once through Flyway; every original connector column byte-identical, `connectors` not
  rewritten; grants applied; second Flyway migrate executed nothing, history byte-identical; validate
  passes against the unchanged checksum; real development still V037. The catalog proof ran against a
  `TEMPLATE` copy of that migrated clone (the RLS harness only accepts `rls_test` databases): catalog
  16 / 0 / 0, lookup + multi-instance + persistence RLS 41 / 0 / 0; the copy was then dropped.
- **Migration statement guard + V038 freeze — 55 / 0 / 0**, including zero `IF NOT EXISTS`, zero
  `IF EXISTS`, zero `DROP`, no `CONCURRENTLY`, and exact unconditional creation counts.
- **Catalog / RLS — 16 / 0 / 0**: RLS enabled and forced on all four; one fail-closed policy with both
  halves; exactly four foreign keys in the approved composite shapes; the run → connector key the other
  two tables depend on; the exact index, CHECK and grant sets; nullability and default decisions; no
  trigger; `DELETE` / `TRUNCATE` / discovery `UPDATE` refused by the database;
  **`connectors_organization_id_id_key` exact shape** — on `connectors`, unique, non-partial, no
  expression, immediate, valid, key columns exactly `(organization_id, id)` in order, no `INCLUDE`
  column; and no unique or primary-key constraint on `connectors` contains `source_system`.
- **Persistence RLS — 26 / 0 / 0**: fail-closed with no context; tenant read, write and `WITH CHECK`
  isolation; connector isolation inside one tenant; cross-tenant **and** same-tenant cross-connector
  references refused by foreign key; pooled connections carry no tenant; chronology, biconditional,
  key-shape and JSON-array CHECKs refused; revision 0 accepted; a 250-character `source_version`
  round-trips; two same-source connectors in one organization persist independently.
- **Claim concurrency — 15 / 0 / 0**: one owner for an absent key; `InFlight` to every outsider of a
  fresh claim; exactly one reclaimer of a stale or transient claim; dispatched and permanent rows never
  acquired; the lease decided by the caller's interval; an old token cannot mark after a lease loss;
  **token reuse against a terminal row still reports terminal**; a reclaim records the new owning run;
  a losing acquisition leaves a terminal row unchanged.
- **Checkpoint + run concurrency — 17 / 0 / 0**: concurrent first inserts and concurrent advances each
  produce exactly one winner; stale versions and backwards watermarks refused; equal watermarks left to
  the caller; streams independent; runs complete exactly once, including concurrently; every terminal
  status including `skipped` round-trips; keyset paging has no gaps or repeats.
- **Connector lookup / multi-instance — 15 / 0 / 0**, the unique-index test revised so it still fails if
  any unique index involves `source_system`. **Production composition — 8 / 0 / 0.**
- **Tenancy real-RLS — 287 / 0 / 0, zero RLS skips.** **Odoo — 551 / 0 / 0.** **Business Central —
  325 / 0 / 0.**
- **Full `orqentra-api` with the RLS environment ACTIVE — 2809 total: 2771 passed / 0 failed / 38
  skipped.** The 38 are the same four env-gated real-Vault suites as before S3 (`ORQENTRA_D4_VAULT_ADDR`
  / `ORQENTRA_VAULT_TEST_ADDR` unset); the S2 baseline was 2680 / 2642 / 0 / 38, so S3 added 129 tests
  and no new skip.
- **Non-vacuity: twenty probes (P1–P20), every one detected against the final state.** Code and
  migration-file probes compiled, failed their intended tests and were restored SHA-256 byte-identical;
  schema and grant probes were applied to the disposable database, failed their intended tests, and were
  reverted, after which the whole V038 suite passed 76 / 0 / 0 — FORCE RLS removed; a weak policy;
  the repository connector predicate dropped; a connector-id-only foreign key; the checkpoint version
  predicate dropped; permanent failures made reclaimable; the claim token dropped from marks; `UPDATE`
  granted on discovery snapshots; `DELETE` granted on claims; DML added to V038; a `GRANT` added to
  V038; a unique index containing `source_system`; every non-acquired conflict collapsed to
  `AlreadyDispatched`; a hardcoded lease; the reclaim run not recorded; a default restored on
  `entities`; the run → connector foreign key dropped; **token equality classified before terminal
  status**; a hidden 100-character `source_version` bound; the chronology CHECKs removed.
- **Migration-discipline probes P21–P23**, each restored SHA-256 byte-identical: **P21** the unique index
  made `CREATE UNIQUE INDEX IF NOT EXISTS` — failed the allowlist, the fail-loudly ownership test and the
  pin; **P22** a `DROP POLICY IF EXISTS` inserted — failed the allowlist, the no-DROP test, the ownership
  test and the pin; **P23** the approved name kept but the key built as `(id, organization_id)` — V038
  still **migrated successfully** (PostgreSQL matches FK targets by column set), grants applied, and
  exactly one test failed: the catalog exact-shape test. A variant adding `INCLUDE (source_system)` failed
  the exact-shape and unique-key-set tests. Probe databases were dropped. The P10 / P11 / P12 file probes
  (DML, `GRANT`, a unique key containing `source_system`) were re-run against the tightened guard and
  still fail.
- **A fixture defect was found and closed:** the shared reset cleared only the fixture's organizations,
  so deterministic idempotency keys left by earlier runs could put a test in a state its author never
  wrote. The reset now clears the four V038 tables completely (no other suite writes them), and the
  token-reuse tests assert their own preconditions.

### Real-development apply (2026-09-13)

V038 went to the real development database `orqentra` through Flyway only — no manual SQL, no
`flyway repair`. Destructive and mutating tests stayed on disposable databases; real development received
only the migration, the operator grant script and read-only verification.

- **Pre-apply.** `HEAD == origin/main == 5ba7ad6`, nothing staged; V038 SHA-256 `c84e025f…db565`; guard +
  freeze 55 / 0 / 0. Real development at V037 (history baselined at V023), no V038 row, all four tables
  and `connectors_organization_id_id_key` absent, `connectors_pkey` the only unique index;
  `orqentra_api` LOGIN, not superuser, not BYPASSRLS, no CREATEDB / CREATEROLE, no role membership.
  `flyway info`: exactly one pending migration, 038. The local API was stopped first (Odoo polling was
  already disabled), leaving zero sessions on `orqentra`.
- **Backup.** `C:\Users\hadib\orqentra-backups\orqentra-pre-v038-20260913-142302.dump`, 518,761 bytes,
  SHA-256 `b9e707d5dd1060a502edef4da4b76d87c1b7d92bf131e36834962c66cef5de1d`, taken by the rehearsal
  harness, whose restore digested identically to real development and whose rehearsal of V038 on that
  exact state passed (43 / 0 / 1 not applicable). The earlier `orqentra-pre-v038-20260913-133434.dump`
  is retained as well.
- **Pre-apply fingerprint** (read-only, digests only): every public table's row count and full-row md5
  (24 tables), every `flyway_schema_history` column, and the catalog — relations and relfilenodes,
  columns, constraints, indexes, policies, triggers, functions, comments, normalized ACLs, role posture.
- **Pre-apply validate.** Plain `flyway validate` reported exactly one finding, "resolved migration not
  applied to database: 038"; with only pending migrations ignored, 39 migrations validated.
- **Apply.** Flyway 10.22.0 `migrate`: "Migrating schema public to version 038 - connector generic
  persistence … Successfully applied 1 migration, now at version v038 (execution time 00:00.123s)".
  History row: rank 16, `038`, `V038__connector_generic_persistence.sql`, checksum `485440298` (equal to
  both rehearsals), `orqentra_dev`, success. File SHA-256 re-checked immediately: unchanged.
- **Second migrate:** "Schema public is up to date. No migration necessary"; `flyway_schema_history`
  byte-identical before and after; exactly one successful V038 row. **Post-apply validate** (no ignore
  patterns): 39 migrations validated, nothing pending.
- **Operator grants.** `infra/docker/postgres/operator/orqentra_api_grants.sql` applied by the schema
  owner through `psql` with `ON_ERROR_STOP` (exit 0); its own guard reported `orqentra_api` f / f / f / f,
  no memberships, no owned tables.
- **Direct runtime-role login.** A password (`scram-sha-256`) TCP login as `orqentra_api` — no
  `SET ROLE` — showed `session_user = current_user = orqentra_api`, `is_superuser = off`, the posture
  above, and no ownership (all new objects owned by `orqentra_dev`). `has_table_privilege`: runs,
  checkpoints and claims SELECT / INSERT / UPDATE only; discovery snapshots SELECT / INSERT only; no
  DELETE, TRUNCATE, REFERENCES or TRIGGER. The only sequence privilege the role holds is the
  pre-existing `USAGE` on `odoo_sync_run_models_id_seq`. With no tenant context every new table returns
  0 rows — and so does `connectors`, where the owner sees one — while the real connector's tenant sees
  its connector. `DELETE`, `UPDATE` on discovery snapshots and `TRUNCATE` were refused by the server
  (`permission denied`) on the empty new tables inside a rolled-back transaction.
- **Live catalog.** The V038 catalog on real development is **line-for-line identical** (119 lines) to
  the disposable `orqentra_rls_test`, where the RLS, concurrency and catalog suites pass, and to the
  existing-history clone: exact columns, types, nullability and defaults; the 20 CHECKs; exactly four
  foreign keys, all NO ACTION / NO ACTION, non-deferrable, validated, with the two `connectors`
  references resolving to `connectors_organization_id_id_key`; that index btree, unique, non-partial,
  no expression, valid, immediate, keys `(organization_id, id)` and nothing included; no unique index or
  constraint containing `source_system`, `idx_connectors_source_system` still non-unique; RLS enabled and
  forced with the `NULLIF` policy in both halves; no user trigger.
- **Existing state unchanged.** Re-running the fingerprint, every pre-existing line was identical except
  one: `connectors` internal triggers 2 → 6 — the referential-action triggers PostgreSQL creates for the
  two composite foreign keys that reference it. All 24 pre-existing tables' data digests (`connectors`
  1 row, `organizations` 2, all five Odoo tables, `audit_log`, `users`, …) were identical;
  `connectors` relfilenode unchanged; all fifteen prior history rows identical; every pre-existing
  privilege identical, so the grant script's declarative reset reproduced the approved matrix exactly.
  Odoo tables: data, structure, policies and grants identical. The four new tables hold 0 rows.
- **Application smoke.** The API was rebuilt from the current source and started through the normal
  sequence as `orqentra_api`: `/health` 200; `/health/ready` 200 with PostgreSQL, Vault and ClickHouse
  healthy; its session on `orqentra` is `orqentra_api`; an unauthenticated `/v1/connectors` returns 401;
  no `fail` / `crit` log lines. Authenticated connector reads were not exercised — no IAM-issued token
  was available non-interactively. Business Central's single `TestConnection` capability is pinned by
  the structure, registration and composition suites (37 / 0 / 0); no Microsoft call was made.
- **Disposable regression after the apply.** `orqentra_rls_test` validates against the frozen bytes;
  Tenancy real-RLS 287 / 0 / 0 (catalog 16, persistence RLS 26, claim concurrency 15, checkpoint + run
  concurrency 17, lookup 4); full `orqentra-api` with RLS active 2809 total / 2771 passed / 0 failed /
  38 skipped (the same four real-Vault gates).
- The obsolete disposable `orqentra_fresh_v038` (pre-correction V038 checksum, unreferenced, a fresh
  chain rather than a restore) was dropped.

**Status:** Business Central S3 COMPLETE. **V038 APPLIED TO REAL DEVELOPMENT and FROZEN**; real
development is at **V038**, and any later correction is V039 or higher. Business Central S1 and S2
COMPLETE. Second connector IN PROGRESS. Item 10 IN PROGRESS. The Business Central CONNECTOR itself is
NOT done: it still declares only `TestConnection`, and the S3 tables have no production consumer.
Next: **S4 — Business Central Discovery** — COMPLETE; see the S4 section below. The statements above
about S3's dormant tables and Business Central's single capability describe S3 at its own commit; S4
changes both for discovery only.

---

## Business Central S4 — Discovery — COMPLETE

S4 makes discovery the second real Business Central operation: which of the two approved entities the
configured application can read, learned with the least data the source can give, appended to the S3
`connector_discovery_snapshots` table, and read back through the existing generic discovery route. No
migration was added (**no V039**; V038 unchanged at its frozen SHA-256), no sync,
backfill, polling, scheduler, mapper, history provider or claim/checkpoint consumer exists, and no
frontend file changed. Business Central now declares exactly `TestConnection | Discovery`.

### What was added

- **`BusinessCentralDiscoveryExecutor`** — the one executor, closed over
  `IConnectorOperationExecutor<BusinessCentralRuntimeConfiguration, BusinessCentralDiscoveryRequest,
  ConnectorDiscoveryOutcome>`. Dependencies: `ISecretStore`, the S2 token client, the S2 API client,
  `IConnectorDiscoverySnapshotRepository`, a logger. **No** connector, configuration or health
  repository, no gate, no builder.
- **`BusinessCentralApiClient.ProbeEntityCollectionAsync`** — one entity-collection probe beside the
  unchanged S2 `ProbeCompanyAsync`; **`BusinessCentralEndpointPolicy.EntityCollectionProbePath`** builds
  its path from a closed entity enum.
- **`BusinessCentralDiscoveryReadProvider`** — `IConnectorDiscoveryReadProvider`, depending only on the
  snapshot repository.
- **Adapter** — `DiscoverCoreAsync` delegates to the generic operational orchestrator, exactly as
  test connection delegates to its orchestrator. The adapter holds no persistence.
- **Registration** — the executor and the read provider, both scoped. The S3 discovery store now has a
  production consumer; the sync store remains dormant.

### Admission: the generic operational path, unchanged

`POST /v1/connectors/{id}/discovery` → tenant-scoped connector lookup (another tenant's connector is
404 before anything else) → adapter capability gate → `IConnectorOperationOrchestrator` →
`ResolveOperationalAsync`: the fence, provider, configured document, schema version, verification
latch **with revision equality**, no pending secret mutation, a usable credential reference, the runtime
builder. Any refusal is a `failed` discovery carrying the gate's reason, with **no** Vault read,
Microsoft call or snapshot. Admission is decided **once, at start**: the captured configuration carries
its revision, and that revision is what the snapshot records even if the configuration changes while
the discovery runs; the next run is then refused until the new epoch is verified.

### Exactly five external acts, each at most once, in this order

| # | Act | A failure here |
|---|---|---|
| 1 | One Vault read of the client secret | Missing → `failed` (missing secret); Vault unreachable → propagates (503) |
| 2 | One Entra client-credentials token | `failed`, nothing else sent |
| 3 | The S2 company probe, same token | Any failure is **global**: `failed`, zero entity probes |
| 4 | `salesOrders` collection probe | 401/403/404 are entity facts; anything else is global |
| 5 | `itemLedgerEntries` collection probe | same as 4 |

The token is a local of the one call: two discoveries read the secret twice and request two tokens. No
retry, no cache. The company probe only establishes the baseline — token, environment and company all
work right now — before an entity refusal is read as a fact about that entity; it does **not** prove
why an entity was refused, and nothing claims it does.

### Minimal-data probe

`GET /v2.0/{environment}/api/v2.0/companies({companyId})/{salesOrders|itemLedgerEntries}?$top=1&$select=id`
— no `$expand`, `$filter`, `$orderby`, `$skip`, `$count` or business field. The S2 client rules apply
unchanged: exact host, HTTPS, GET only, redirects disabled and a 3xx refused, one linked deadline over
headers **and** body, the 128 KiB response cap, classification by status only. A 200 is accepted only
as a JSON object whose `value` is an array of at most one row, and a row only as an object with a
string GUID `id`; anything else is a response-contract failure. **Only the entity key and the HTTP
status are logged**; no row, id or body is logged, returned or persisted.

### Entity semantics (binding decisions C–F)

| Probe answer | `available` | `accessible` | `recommended_for_sync` | `field_count` | `access_error` |
|---|---|---|---|---|---|
| 200, valid collection (**including empty**) | true | true | true | **1** | null |
| 401 / 403 | true | false | false | 0 | fixed access-denied text |
| 404 | false | false | false | 0 | fixed not-available text |

`field_count = 1` means the probe's `$select=id` was accepted — it is never derived from rows,
properties or metadata. The access-denied text is deliberately broad ("Business Central refused access
to this entity. Check the app's Business Central permissions and access policies."): Microsoft documents
several ways an authenticated application can be refused, so naming a permission set as the cause would
be a guess presented as a fact. `recommended_for_sync` equals accessibility, and the configuration's
sync toggles alter nothing. Groups are `sales` and `inventory`.

### Outcome and persistence

- **Both entities produced a fact** → `succeeded` (even when neither is accessible), message
  "Discovered entity accessibility for the configured Business Central company.", `entities_discovered`
  2, `entities_recommended_for_sync` = accessible count, **`source_version` null** (API v2.0 is not a
  product version and no extra call manufactures one). Each inaccessible entity is also a top-level
  warning `"{entity}: {access_error}"`, because the frozen `POST` entity shape has no `access_error`.
- **Transient or protocol failure** — 408, 429, 5xx, any other unexpected status, a redirect, a
  timeout, a transport error, an oversized or malformed body — on the company check or either entity →
  `failed`, **no later probe, no snapshot**. A transient answer is never persisted as a durable
  inaccessible entity.
- **Append only on success, at the captured revision.** Caller cancellation after the probes persists
  nothing. `AppendSuccessAsync(organizationId, connectorId, entities, sourceVersion: null,
  configuration.ConfigurationRevision)` — one immutable row; a second success appends a second row.
- **A database failure propagates** — not a source failure and not an entity fact; reporting success
  without the durable snapshot would be untrue. It surfaces as **500 `INTERNAL_ERROR`** with the fixed
  message.

### Discovery writes no health (binding decision B)

No `IConnectorHealthWriter` in the executor, the adapter or the read provider. A successful discovery
does not advance `last_successful_sync_at`; a failed one does not record the source unreachable; a
snapshot-store failure changes no health column. Test connection (and, later, sync) remain the
operations that record reachability. Pinned structurally and measured on real PostgreSQL.

### Generic read

`GET /v1/connectors/{id}/discovery` is unchanged: tenant lookup (404) → adapter exists (409) → provider
resolves (422) → provider. The Business Central provider returns the **latest** persisted row for the
exact `(organization_id, connector_id)` on the context — never inferring a sole instance — projected as
`status = success`, `error = null`, `discovered_at` and `entities` from the row. `configuration_revision`
and `source_version` are persistence-only and not projected. No row → null → **404 `NOT_FOUND`**
"No discovery snapshot found for this connector."

### Recorded deviations

- Two pre-existing stale comments outside S4 (`ConnectorTestConnectionOutcome.cs`,
  `OdooRuntimeConfigurationBuilder.cs`) were left untouched.
- The real-RLS suite overrides the Odoo test-connection orchestrator with an unused stub, because the
  shared factory's Odoo wiring casts `IConnectorRepository` to the in-memory repository and this suite
  maps it to PostgreSQL. No production wiring changed.
- The database-failure cases simulate an Npgsql failure at the snapshot-store boundary (a wrapper around
  the real PostgreSQL store); PostgreSQL itself was not made to fail.

### Evidence

Real-database suites ran as `orqentra_api` (`rolsuper = false`, `rolbypassrls = false`) against the
disposable `orqentra_rls_test` (at V038). Real development was touched **read-only** only: still at
V038, checksum `485440298`, no V039 row, zero discovery snapshot rows. No Microsoft endpoint was
contacted by any test — every Business Central HTTP exchange is a local handler.

- **Entity probe — 73 / 0 / 0**: the exact path and `$top=1&$select=id` query and nothing else; an empty
  collection and one valid row are accessible; 401/403 → access denied and 404 → not available, each
  with its fixed text; the broad access-denied text claims no single root cause; every other status,
  a redirect (never followed), each out-of-contract body shape, oversized declared and length-less
  bodies, transport failure, client timeout and a stalled body are failures, never facts; caller
  cancellation propagates unclassified; no response content reaches a log line or a result message.
- **Executor — 59 / 0 / 0**: one secret, one token, three GETs, one append, in the approved order with an
  operation-local token; two discoveries read two secrets and request two tokens; the field-count and
  accessibility mapping for every mix of entity facts, including both collections empty; sync toggles
  change nothing; missing secret, Vault outage, token refusal and company failure (including an
  oversized company answer) stop before any entity probe and persist nothing; a transient or protocol
  failure on either entity persists nothing; append failure propagates; cancellation between probes,
  after both probes and during a body read persists nothing; no vendor payload, secret, token or
  returned id reaches the snapshot, the outcome or a log.
- **Read provider — 7 / 0 / 0**: exact projection and frozen serialized fields; null → 404 path; exact
  organization and connector; latest wins; no connector id refused.
- **Orchestration — 15 / 0 / 0** (real orchestrator and eligibility service): success at the admitted
  epoch with no health write; never verified, unverified update, pending secret mutation, unconfigured,
  schema mismatch and unusable credential reference each a failed discovery before Vault, Microsoft or
  persistence; another tenant's connector not found; a configuration change mid-run keeps the captured
  revision and blocks the next run; Vault outage, store failure and cancellation propagate with no
  snapshot and no health; sync and backfill unsupported.
- **API — 10 / 0 / 0** (full HTTP pipeline): the frozen `POST` wire shape and the projected `GET`; `GET`
  404 before any success; a second success is a second row; another tenant 404 on `POST` and `GET` before
  Vault, Microsoft or the store; two Business Central connectors in one organization read only their own
  snapshot; an unverified connector and a global source failure persist nothing; a store failure is 500
  `INTERNAL_ERROR` with the fixed message and no health write; sync and backfill 422.
- **Real-PostgreSQL discovery RLS — 9 / 0 / 0**, zero RLS skips (production HTTP stack, production
  registration and configuration services, real snapshot repository): exactly one row for exactly that
  connector and no health column change; another tenant 404 on `POST` with zero Vault, Microsoft and
  rows, and 404 on `GET` before the provider reads the store; two connectors each read their own latest
  row; a global failure appends nothing; a second success appends a second immutable row; the row records
  the admitted revision when the configuration moves mid-run; the runtime role cannot `UPDATE` or
  `DELETE` a snapshot; a store failure after source success is 500, appends nothing and writes no health.
- **Pins deliberately updated for S4**: Business Central namespace type set, capability pins (structure,
  registration HTTP, composition), adapter dependency pin, network-type file ledger, deadline call
  counts, the "no discovery" guard (now a guard forbidding sync, backfill and any S5 surface), the
  operational executor inventory and permitted references, the orchestrator consumer ledger, and the
  discovery read-provider registration set (exactly Odoo and Business Central, all scoped).
- **Business Central (all) — 500 / 0 / 0** (structure 27, registration 50, test connection 12).
  **Tenancy real-RLS — 296 / 0 / 0, zero RLS skips** (claim concurrency 15, checkpoint + run 17,
  persistence 26, catalog 16 — unchanged from S3). **Odoo namespace — 477 / 0 / 0**, Odoo discovery
64 / 0 / 0 — identical to the S3 full run under the same class grouping (the S3 "551" above used a
different grouping).
  **Composition — 14 / 0 / 0. Migration guard + V038 freeze — 55 / 0 / 0.**
- **Full `orqentra-api` with the RLS environment ACTIVE — 2989 total: 2951 passed / 0 failed / 38
  skipped**, after a clean `--no-incremental` rebuild (0 errors; warnings only in pre-existing files S4
  did not touch). The 38 are the same four env-gated real-Vault suites as S3 (`VaultHarness` 6,
  `VaultFencingHarness` 5, `ConnectorConfigurationVaultAcceptance` 18, `ConnectorSecretMigration` 9);
  S3 was 2809 / 2771 / 0 / 38, so S4 added 180 tests and no new skip.
- **Non-vacuity: twenty-two probes (P1–P22), every one detected**, each compiled, failed its intended
  tests, and was restored SHA-256 byte-identical; afterwards all 240 production `.cs` files hashed
  identically to the pre-probe state. P1 discovery admitted by desired-for-verification instead of
  operational eligibility; P2 the pending-secret-mutation fence removed from both the gate and the
  eligibility predicate; P3 revision equality dropped; P4 a second token per entity; P5 `$select` widened
  to business fields; P6 an empty 200 classified inaccessible; P7 an entity refusal made global; P8 a
  5xx classified as access denied; P9 an append before a global failure; P10 the execution controller
  given a fixed organization instead of the JWT's; P11 the snapshot store read before the tenant check on
  `GET`; P12 the append at revision + 1; P13 a health writer recording the source unreachable on a store
  failure; P14 a health writer advancing `last_successful_sync_at`; P15 a snapshot repository on the
  adapter; P16 a persistence-only field projected into `error`; P17 `Polling` advertised; P18 a raw row
  logged; P19 the company probe removed; P20 `field_count` 0 for an accessible entity; P21 the old
  permission-set-cause message; P22 the company probe kept but its failure ignored.

**Status:** Business Central S4 — Discovery COMPLETE. Business Central S1, S2 and S3 COMPLETE. Business
Central declares exactly `TestConnection` and `Discovery`. **V038 APPLIED TO REAL DEVELOPMENT and
FROZEN**, unchanged; real development is at **V038**; no V039. Second connector IN PROGRESS. Item 10 IN
PROGRESS. The Business Central CONNECTOR itself is NOT done: no sync, backfill or scheduled execution
exists. Next: the **S5 required-event-type registration prerequisite** (COMPLETE — see the section
below), then **S5 — Business Central Sync** (COMPLETE — see the section below).

---

## Business Central S5 Prerequisite — Required Event-Type Registration — COMPLETE

S5 Sync is **NOT STARTED**. This slice is the contract gate S5 must pass through first, and nothing
else: no sync executor, no raw-event dispatcher, no source paging, no claims, no checkpoints, no
history provider. Business Central still declares exactly `TestConnection` and `Discovery`, and
`POST /v1/connectors/{id}/sync` still answers **422 `CONNECTOR_OPERATION_NOT_SUPPORTED`**.

### The blocker this closes

The S5 design froze two fixed event families for Business Central — `sales_order_upserted` and
`inventory_ledger_entry_upserted`. Before this slice, nothing in production could guarantee a connector
had declared them:

- **Registration** validated `event_type_definitions` for SHAPE only — a non-empty list whose entries
  have a non-empty `event_type`. A Business Central connector declaring one unrelated type was accepted.
- **Operational eligibility** never reads event types (fence, provider, configured document, schema
  version, revision latch, credential reference), so nothing between registration and dispatch checks.
- **Downstream enforcement is permissive by construction.** `orqentra-validate`'s connector-contract
  lookup returns an empty `allowed_source_systems`, which makes its check a no-op;
  `orqentra-classify`'s event-type contract lookup returns `null` and falls through to "declared".
  Neither reads the `connectors` table.
- The only canonical spelling of the two families lived in a **test fixture**, so the emitted vocabulary
  and the declared vocabulary could drift apart without a single test failing.

A connector could therefore have reached S5 dispatch emitting event families it never declared, and
every enforcement point would have accepted them — silently, and permanently, since dispatch claims are
irreversible and no `DELETE` grant exists.

### What was added

- **`ConnectorAdapterDescriptor.RequiredEventTypes`** — an optional, ordinal, source-neutral set naming
  the event families this adapter's execution emits, plus `MissingRequiredEventTypes(...)`, which
  returns the absent ones in ordinal order rather than a boolean so a refusal can name what is missing
  without echoing anything submitted. It joins `SupportedAuthMethods` and `SupportedTransportModes` as a
  descriptor-driven registration rule, and follows their `null means unchecked` convention exactly.
- **`BusinessCentralEventTypes`** — the two families as PRODUCTION constants plus the frozen required
  set, so the descriptor, the future S5 mapper and the idempotency preimage read one definition. The
  adapter declares `RequiredEventTypes = BusinessCentralEventTypes.Required`.
- **`ConnectorService.AssertDeclaresRequiredEventTypes`** — enforced on CREATE, and on UPDATE only when
  `event_type_definitions` is supplied. No source system is named on that path; a structural guard pins
  that `ConnectorService` contains neither a Business Central identity nor either event literal.

### Semantics

| Case | Result |
|---|---|
| Both required types declared | Accepted |
| Both plus extras | Accepted — the descriptor declares a MINIMUM set, not a whitelist |
| Either one missing | Refused; nothing persisted |
| Required types present but wrong-cased | Refused — matching is ordinal, never folded or trimmed |
| One required type declared twice, the other absent | Refused; the message names what is MISSING |
| Empty list | Refused by the pre-existing shape rule, message unchanged |
| UPDATE omitting `event_type_definitions` | Accepted; stored declarations untouched and not re-judged |
| UPDATE supplying a set without a required type | Refused; stored declarations unchanged, never merged |
| Adapter with no required set (Odoo) | Unchanged in every respect |

The refusal names the field and the missing server-owned values only. A submitted event type is never
echoed.

### What this does NOT claim

Downstream event-contract enforcement is still absent: `orqentra-validate` and `orqentra-classify`
remain permissive placeholders, classify still compares declared types against `source_raw` rather than
the event-type hint, and `orqentra-ingest` still has no authentication. **All four remain recorded
platform debt and were deliberately left untouched by this slice.** What is now true is narrower and
sufficient for S5: a Business Central connector cannot be registered or updated through the supported
application path without declaring the event families its future sync will emit.

> **SUPERSEDED in part (Item 12, 2026-09-29):** `orqentra-ingest` authentication has since been DELIVERED
> and is enforced in real development. The other three items moved to **Platform Pipeline Hardening**. See
> **Item 12 — FINAL CLOSEOUT (S6)** at the end of this document.
>
> **SUPERSEDED in part (Platform Pipeline Hardening):** classify NO LONGER compares declared types against
> `source_raw`; it reads the canonical carrier `payload._source_event_type` (see "Platform Pipeline Hardening —
> classify event-type carrier"). Both downstream contract lookups remain permissive placeholders: global
> event-type enforcement is still OFF.

### Evidence

- **Business Central + ConnectorService + composition — 0 failures.** New cases: create accepts the
  required pair, accepts extras, and refuses each single-type, unrelated-type, wrong-case, and
  duplicate-without-the-other declaration; the refusal names the field and the missing types and echoes
  no submitted value; update omitting the field preserves the stored declarations while an explicit
  replacement dropping a required type is refused and changes nothing; the descriptor requires exactly
  the two production constants, pinned against independently written literals.
- **Odoo compatibility proven, not assumed**: its descriptor declares no required set, its existing
  fixture (which declares `inventory_threshold` and neither Business Central family) still registers,
  and an update may still replace its declarations with anything.
- **Non-vacuity: seven probes (P1–P7), every one detected**, each restored SHA-256 byte-identical.
  P1 a required type dropped from the descriptor; P2 the comparison made case-insensitive; P3 the CREATE
  rule skipped; P4 the UPDATE rule skipped when the field is supplied; P5 an omitted UPDATE field judged
  as an empty declaration; P6 a source-system branch added to `ConnectorService`; P7 the Business Central
  required set applied to Odoo. **P2 initially reported NOT DETECTED and exposed a genuine gap in the
  tests, not in the code** — every wrong-case case declared only ONE family, so it was refused for the
  missing one regardless of comparer. A case-wrong declaration covering BOTH families was added, for
  create and update, after which P2 detects.
- **No migration.** V038 unchanged and still `c84e025f…d565`; no V039; real development remains at V038.

**Status:** S5 required-event-type registration prerequisite **COMPLETE**. Business Central capabilities
remain exactly `TestConnection` and `Discovery`, and `POST /v1/connectors/{id}/sync` still answers 422.
Second connector IN PROGRESS. Item 10 IN PROGRESS. Next: **S5 Sync implementation** (COMPLETE — see
the section below).

---

## Business Central S5 — Sync — COMPLETE

S5 is the first Business Central slice that fetches real business records, maps them to raw events,
claims each source version, dispatches it to `orqentra-ingest`, advances durable checkpoints and serves
sync history. Capabilities become exactly `TestConnection`, `Discovery`, `Sync` and `IncrementalSync`.
**Backfill, Polling, Webhook and GrpcStreaming stay undeclared; there is no scheduler; no migration was
written and V038 is unchanged.**

### Operational flow

`POST /v1/connectors/{connectorId}/sync` (no body, `ConnectorOperate`) → tenant-scoped lookup → adapter
resolution by persisted `source_system` → the `Sync` capability gate → `SyncCoreAsync` → the generic
operational orchestrator → `ResolveOperationalAsync` → `BusinessCentralSyncExecutor`. The trigger is
server-minted `Manual`; a client cannot choose organization, source system, trigger or mode.

### The cursor, and what it does and does not promise

| Aspect | As built |
|---|---|
| Clock | ONE captured `capturedStartUtc`; the cutoff is that value, shared by both streams |
| First sync | `capturedStartUtc − initial_lookback_days` (1–365, default 30) |
| Resume | `checkpoint.watermark_at − 10 minutes`, inclusive |
| Query | `$filter=lastModifiedDateTime ge {lower} and lastModifiedDateTime le {cutoff}`, `$orderby=lastModifiedDateTime asc`, `$select={allowlist}` |
| Never sent | `$skip`, `$top`, `$expand`, `$count` |
| Headers | `Prefer: odata.maxpagesize=200` and `Data-Access-Intent: ReadWrite`, on the initial request AND every continuation |
| Tie-breaker | **always NULL** |

**Why there is no tuple cursor.** Business Central documents that `OR` cannot apply filters to two
different fields, so `t > w OR (t = w AND id > tie)` is unexpressible, and GUID relational filtering and
ordering are undocumented. Resume is therefore INCLUSIVE and duplicates are absorbed by the durable
claim ledger. An equal-timestamp cohort spanning several pages is re-read rather than stepped over,
which a 3-page-cohort test with a checkpoint after each page proves.

**The 10-minute overlap is an Orqentra reconciliation heuristic — not a Business Central guarantee.**
Read scale-out "might introduce a slight delay" and no bound is published; the underlying platform
states there is no fixed upper limit on replication lag. `Data-Access-Intent: ReadWrite` reduces
exposure to that lag but is not a guarantee either: an administrator's Database Access Intent List entry
takes precedence over the header.

**What S5 guarantees:** no connector-caused skip among rows its scans returned; inclusive re-reading
around the watermark; idempotent absorption of observable repeats; and no checkpoint advance over a
non-terminal observed row. **What it does not guarantee:** observation of a version Business Central
exposes only after it falls outside the reconciliation overlap. **This is not exactly-once.**

### Checkpoints

A watermark may only ever become the `lastModifiedDateTime` of an ACTUALLY OBSERVED row ending a
contiguous TERMINAL prefix (dispatched, already-dispatched, permanently rejected). `InFlight`, a
transient ingest failure and an uncertain mark all end that prefix. Advancement is at most once per
completed page, by compare-and-set on the version read for that stream; a lost compare-and-set is
CONTENTION — never retried, never overwritten.

**A zero-row scan moves nothing.** No checkpoint is created on a first sync and an existing row is left
byte-identical, because a wall clock cannot attest to source completeness. The cost is a repeated scan;
the alternative would be inventing source progress. A clean zero-row sync is still `success` and still
advances `last_successful_sync_at`.

### Continuation security

`@odata.nextLink` is the only vendor-supplied string this connector dereferences. Before it is followed:
HTTPS, exact host `api.businesscentral.dynamics.com`, DNS host (no IP literal), default port, no
userinfo, no traversal, and a normalized path EQUAL to the stream's own collection path — not a prefix
match, so a deeper sibling resource is refused. Scheme-relative links are refused outright. The query is
allowlisted to `$skiptoken`, `$select`, `$filter`, `$orderby`; duplicates and unknown keys fail closed;
`$select`/`$filter`/`$orderby`, when present, must equal what we sent. `$skiptoken` is opaque — never
decoded, never interpreted, **never persisted**. The request then passes through the existing outbound
guard again. Independently, EVERY row on EVERY page is re-checked against the window and the ordering
invariant, so a continuation that behaved unexpectedly still cannot widen the extraction.

### Data minimization

**salesOrders**: `id, number, orderDate, postingDate, requestedDeliveryDate, customerId, customerNumber,
currencyCode, totalAmountExcludingTax, totalTaxAmount, totalAmountIncludingTax, fullyShipped, status,
lastModifiedDateTime`. **itemLedgerEntries**: `id, entryNumber, itemNumber, postingDate, entryType,
documentNumber, documentType, sourceType, sourceNumber, quantity, costAmountActual, salesAmountActual,
lastModifiedDateTime`. Excluded deliberately: customer/bill-to/ship-to names and contacts, every address
field, phone, email, salesperson, `externalDocumentNumber`, `description`, lines, attachments,
dimensions. No `$expand` and no related-resource fetches. Record identifiers are payload facts and never
log lines; logs carry connector id, stream key, status, counts and elapsed time only.

### Idempotency

`v1|orqentra.connector.sync|{organization}|{connector}|dynamics365_business_central|{stream}|{event_type}|{record id}|{lastModifiedDateTime}|{selected-payload fingerprint}`
→ SHA-256, lowercase hex, validated against `^[0-9a-f]{64}$` before the repository call.

The **fingerprint** is SHA-256 over a length-prefixed canonical encoding of the selected business fields
(identity excluded). It closes the same-millisecond hole: timestamps are millisecond-precision and
Microsoft documents no guarantee of one modification per millisecond, so id + timestamp alone would
collapse two genuinely different versions into one claim. ONE canonicalization drives both the
fingerprint and the dispatched JSON, so `1`, `1.0` and `1.00` produce one key AND one byte-identical
request — which is what lets the ingest boundary's own key absorb a retry. A future mapper change that
alters the emitted event for unchanged selected values must bump the `v1` namespace deliberately.

### The ingest boundary

A new generic `IConnectorRawEventDispatcher` (plus its implementation and the named `connector-ingest`
client) owns the internal URL, deterministic serialization, the send, classification and disposal — and
owns no claims, checkpoints, mapping, vendor URL or health. No authentication is sent: the ingest service
enforces none, and a token nothing validates would be theatre. That gap remains recorded platform debt.

> **SUPERSEDED (Item 12 S5a, `74f2030`; live since the 2026-09-29 cutover):** this same generic dispatcher now
> acquires an organization-scoped IAM service token and sends `Authorization: Bearer`, and `orqentra-ingest`
> enforces it. See **Item 12 — FINAL CLOSEOUT (S6)**.

> **Item 11, O3a hardened this boundary.** The 15-second bound MOVED from `HttpClient.Timeout` to one
> linked deadline the dispatcher owns; the client now carries `Timeout.InfiniteTimeSpan`, redirects,
> cookies, proxy and decompression off; the dispatcher classifies delivery certainty and logs no exception
> object; and a connector may preserve its existing `event_time` wire bytes. See **The hardened dispatch
> boundary (O3a)** below. Business Central's behaviour is unchanged. **At the O3a checkpoint Odoo had NOT
> converged** — it still owned `odoo-ingest` and `OdooTransport`, which was O3b/O3c's work.
>
> **Superseded:** O3b converged Backfill, O3c converged Sync, and **O4 retired `odoo-ingest` and
> `OdooTransport.SendIngestAsync` outright**. Today EVERY reachable Odoo dispatch goes through this
> boundary, and `OdooTransport.SendAsync` survives for SOURCE-SIDE Odoo exchanges only.

| Ingest answer | Claim | Run effect |
|---|---|---|
| **202 — and only 202** | `MarkDispatched` | continue |
| 400, 413 | `MarkFailed(Permanent)` | terminal for that version; `partial_success` |
| 401, 403, 404, **any other 2xx** | `MarkFailed(Transient)` | **global abort** — a deployment fault must never poison records |
| 408, 429, 5xx, timeout, transport | `MarkFailed(Transient)` | stop the stream's prefix |
| caller cancellation | no ownership-changing mark | propagate |

There is no same-run ingest retry. An ambiguous timeout is marked transient and resent by a later run
with the SAME key; downstream dedup absorbs it inside its finite TTL, and the residual duplicate risk
beyond that window is documented rather than engineered away.

### The hardened dispatch boundary (Item 11, O3a)

O3a made the shared boundary safe enough for a claim-owning connector to converge onto in O3b/O3c. It
changed the GENERIC dispatcher only: **no Business Central production file and no Odoo production file
was touched**, and Odoo still dispatches through its own client and its own transport.

**Delivery certainty is now separate from outcome.** `ConnectorDispatchOutcome` answers "what should
happen to this record"; the additive `ConnectorDeliveryCertainty` answers "may it already have been
published?" — the question a caller must answer before it may release a dispatch claim. It is not
retryability, not source health and not a vendor taxonomy, and nothing in it claims exactly-once.

| Certainty | Meaning | When |
|---|---|---|
| `Acknowledged` | accepted and durably queued | exact HTTP 202 |
| `DefinitelyNotSent` | this attempt transmitted nothing | `NameResolutionError`; or `ConnectionError` with a **direct** `SocketException` of `ConnectionRefused` or `AddressNotAvailable`; or caller cancellation observed **before** the send |
| `PossiblyDelivered` | delivery cannot be ruled out — the conservative default, and the enum's zero value | **everything else**, including every non-202 status, the dispatcher's own deadline, and caller cancellation **after** the send began |

> **That conservative zero applies to CERTAINTY ONLY, and it does not make a default-constructed result
> safe.** `ConnectorDispatchOutcome.Accepted` is that enum's pre-existing zero value, so
> `default(ConnectorDispatchResult)` reads as an ACCEPTED verdict carrying a null message, even though its
> `Certainty` reads `PossiblyDelivered`. A zero-initialized struct is therefore **not a trustworthy dispatch
> verdict** and must never be treated as one — a claim-owning caller acting on it would mark a record
> terminally dispatched on the strength of a value nothing decided.
>
> Production does not construct one. Every result a caller sees is returned by `DispatchAsync`, and every
> result the dispatcher returns comes from one of the four factories on `ConnectorDispatchResult`, whose
> outcome/certainty pairings are pinned by permanent tests. Production code must keep obtaining dispatch
> results that way rather than relying on default struct construction.
>
> O3a deliberately did **not** redesign this legacy public result shape: reordering an existing public enum
> is a breaking change well outside a hardening slice, and the safe value to make zero is not available
> without one. The mismatched zero values therefore remain a **latent shared-contract trap** and a future
> hardening candidate, recorded here so the danger is discoverable before anyone introduces a `default` path.

**The non-delivery proof is narrow and structural.** It reads `HttpRequestError` and one DIRECT inner
exception — never a message, never a chain walk, because depth means another layer handled the failure
first and may itself have been mid-exchange. `HostUnreachable` and `NetworkUnreachable` are deliberately
excluded: the socket API permits them on a send over an already-connected socket. Unknown and future
enum values are ambiguous by default.

**A non-202 never proves non-delivery.** Ingest has no try/catch around its producer and the address may
traverse a gateway that synthesises a status, so a received code proves only that *some* endpoint answered.

**Cancellation keeps its type and gains a fact.** `ConnectorDispatchCanceledException` derives from
`OperationCanceledException`, so every existing `catch` is unaffected, and carries the certainty — which
is the one thing that cannot be reconstructed afterwards, since nothing observable distinguishes
"cancelled before the first byte" from "cancelled after ingest accepted the request".

**One timer, one attempt, no body.** The dispatcher owns ONE linked 15-second deadline covering DNS,
connect, TLS, the request body and the response headers; the client carries `Timeout.InfiniteTimeSpan` so
no second timer races it. Redirects are off because a 307/308 REPLAYS a POST body at another location —
a second delivery the connector would never learn about; cookies, proxy and decompression are off too.
One `DispatchAsync` is exactly one HTTP attempt: no Polly, no resilience handler, no manual loop. The
response body is never read, decoded, returned or logged, for any status.

**Privacy: classify then drop.** No exception object reaches `ILogger` on this boundary.
`HttpRequestException.ToString()` prints inner exceptions, and the inner one typically names the internal
ingest address and port. What survives is a closed enum and the HTTP status integer — never a URL, host,
port, body, exception text, payload or record id — so there is nothing to redact.

**`event_time` is part of event identity, not formatting.** orqentra-ingest derives
`sha256(source_system:connector_id:event_time:payload)` using the `event_time` STRING verbatim, so
changing its spelling silently re-identifies every event a connector has sent. A connector may therefore
supply the exact text to emit (`ConnectorRawEvent.EventTimeWire`, internal). It is validated before use —
bounded length, an EXPLICIT UTC designator in the text itself, an exact ISO-8601 shape, a zero UTC offset,
and the SAME INSTANT as the typed `EventTime`
to the tick — and a disagreement FAILS CLOSED, so the typed field remains the meaning and the wire text
is only its agreed spelling. Supplying nothing yields the platform's millisecond format, which is what
Business Central emits and continues to emit unchanged.

> **Why a preserved string rather than a format enum.** Odoo emits TWO spellings of the same instant
> today: its `iso8601_with_timezone` parse branch renders a `DateTime` and ends in `Z`, every other branch
> and both fallbacks render a `DateTimeOffset` and end in `+00:00`. Which appears depends on which parser
> branch ran over the source string, not on the instant — and parsing either back into a `DateTimeOffset`
> collapses the distinction, since both carry a zero offset. No enum over the typed timestamp can
> reproduce those bytes; only the original text can.

> **Why the designator is checked against the TEXT, not inferred from the parsed offset.** The `K` format
> specifier MATCHES AN EMPTY OFFSET, so a timestamp carrying no timezone at all parses and is handed the
> HOST's local offset. A zero-offset rule alone therefore rejects it on a developer machine at UTC+03 and
> ACCEPTS it in a container whose local zone is UTC — which is where this service runs. Downstream, an
> ISO-8601 string with no designator is read as LOCAL time, so the instant and the derived idempotency key
> would both be wrong. The check is textual precisely so its answer cannot depend on where the process runs.
> A test that only asserted "it throws" would have been blind to this on both host types, so the test asserts
> the DESIGNATOR refusal specifically.

**Still open, and deliberately not closed here.** Ingest authentication remains HIGH-PRIORITY Item 12
security/tenant-isolation debt — O3a neither adds it nor pretends to. Odoo's adapter declares no
`RequiredEventTypes` where Business Central does; the raw ingest contract has no `event_type` field, so
convergence does not close that gap and it remains separate Item 11 hardening work.

> **SUPERSEDED by the Item 11 RequiredEventTypes closure.** The observation was accurate at O3a and the
> `event_type` fact still holds. What changed is the verdict: Odoo's null is the CORRECT declaration, not an
> omission, and the closure is recorded below under *RequiredEventTypes (Item 11 closure)*.

### Odoo Backfill on the generic dispatcher (Item 11, O3b)

O3b converged the reachable **Odoo Backfill** dispatch path onto `IConnectorRawEventDispatcher`. **AT THE
O3b CHECKPOINT, Odoo Sync was untouched and still dispatched through its own `odoo-ingest` client and
`OdooTransport` — that was O3c's work**, and O3b deliberately left it alone so the two cutovers could be
reviewed separately. No Business Central file, no generic dispatcher file and no migration was involved.

> **SUPERSEDED.** O3c converged Sync onto the generic dispatcher, and **O4 retired the dead Odoo-specific
> ingest transport and its registration**. The sentence above describes the O3b moment, not today.

**It was a DECOMPOSITION, not a re-mapping.** `OdooModelAdapters.BuildBaseEvent` already produced the
complete seven-field ingest envelope, and Backfill used to POST that document verbatim. Convergence lifts
the fields out of that same envelope into `ConnectorRawEvent`; nothing re-authors an event.

**Identity is preserved byte for byte, because ingest hashes bytes.** `event_time` travels as
`ConnectorRawEvent.EventTimeWire` — the adapter's existing normalized string, verbatim — so both Odoo
spellings (`…0000000Z` from the `iso8601_with_timezone` branch, `…0000000+00:00` from every other branch
and both fallbacks) survive unchanged; the typed `EventTime` is parsed from that same text so O3a's
same-instant check holds. `payload` is lifted with `JsonObject.Create`, which keeps the document's own
property order, its explicit nulls and each value's raw spelling — all of which are inside
`JSON.stringify(payload)` and therefore inside the event's identity. `connector_id` was already
`Guid.ToString()`, which is the `"D"` form the dispatcher writes. A permanent test compares the dispatched
bytes against the pre-cutover algorithm, ordinally.

**Backfill keeps its own ownership model, which is NOT Sync's.**

| Rule | Detail |
|---|---|
| Dispatch-first, no pre-dispatch claim | `force_republish` and `rebuild_missing_events` exist to re-emit versions a claim already records as dispatched, so consulting dedup state before delivery would defeat the mode. A second forced republish still delivers, and simply claims nothing new. |
| Success is the CLOSED PAIR | `Outcome == Accepted` **and** `Certainty == Acknowledged`. Never `IsAccepted` alone: `Accepted` is the pre-existing ZERO value of its enum, so a default result reads as an acceptance — and an acceptance here writes a TERMINAL dispatched row. |
| Failure outcomes are not state commands | `PermanentRejected`, `ProtocolFailed` and `TransientFailed` describe the BOUNDARY, not the record; and delivery certainty is not consulted at all, because Backfill holds no prior claim to release on `DefinitelyNotSent` or retain on `PossiblyDelivered`. Everything that is not an acknowledgement writes nothing. |
| `RecordRepublishedAsync` is unchanged | It still owns the fresh claim AND the fenced `MarkDispatchedAsync`; O3b did not split it into an executor state machine. A refused claim returns silently; lost ownership warns and writes nothing. |
| Acknowledged stays acknowledged | A claim that cannot be taken, or ownership lost before the mark, is bookkeeping — never evidence of non-delivery, and never a reason for a second POST. |
| One dispatch per record per execution | No retry on any outcome, certainty, deadline or local-state failure. A re-send is a later `force_republish`, which is an intentional operator action. |
| The error surface is unchanged | Every non-acknowledgement still reports the fixed `IngestNotAcknowledged` sentence. The dispatcher's `Message`, its outcome names and its certainty names never reach a tenant-visible surface. The HTTP status is no longer logged here because it is no longer known here — the dispatcher logs it at its own boundary. |
| Platform delivery failure is not source health | Backfill writes no connector health and no sync-run row, and O3b did not give it the means to start. |

**The endpoint moved to the platform's own required setting.** Backfill's private resolver — which fell
back through `Odoo:IngestUrl`, `INGEST_BASE_URL`, `IngestBaseUrl` to `http://localhost:3001` — is deleted.
The destination is now the generic `Connectors:IngestBaseUrl`, which O3a already made required and
`ValidateOnStart`-enforced, so this creates no new runtime prerequisite. The executor no longer holds
`IHttpClientFactory`, `IConfiguration` or `OdooHttpDeadlines` at all: an executor that holds no HTTP client
and no configuration cannot resolve its own address or open its own connection.

**Still open AT THE O3b CHECKPOINT — a snapshot of that moment, not a live status list.** Odoo Sync
convergence was O3c's, and `odoo-ingest` plus `OdooTransport.SendIngestAsync` remained registered because
Sync still needed them. Ingest authentication was HIGH-PRIORITY Item 12 debt. Odoo's missing
`RequiredEventTypes` was a separate Item 11 gap. `default(ConnectorDispatchResult)` was the latent
shared-contract trap recorded above — O3b defended against it at the consumer rather than redesigning the
legacy shape.

> **WHAT HAS SINCE CLOSED.** **O3c** converged Odoo Sync onto the generic dispatcher. **O4** then retired
> `odoo-ingest`, `OdooIngestClient`, `OdooTransport.SendIngestAsync` and `OdooHttpDeadlines.Ingest`
> outright — none of them exists today. The items that remain open after O4 are ingest authentication
> (Item 12), Odoo's `RequiredEventTypes` (Item 11) and `default(ConnectorDispatchResult)`.

### Odoo Sync on the generic dispatcher (Item 11, O3c)

O3c converged the reachable **Odoo Sync** dispatch path onto `IConnectorRawEventDispatcher`. With O3b
before it, **no reachable Odoo dispatch path owns transport any more.** No Business Central file, no
generic dispatcher file, no `OdooConnectorService`, no `OdooTransport`, no `OdooOutboundRegistration`
and no migration was touched.

**SYNC IS CLAIM-FIRST, AND THAT IS WHY IT WAS THE HARDER CUTOVER.** Backfill dispatches without a prior
claim, so its only question was "is this an acknowledgement". By the time Sync calls the dispatcher it
already OWNS a fenced row in `odoo_synced_records`, and the verdict decides among three fates: close it
terminally, RELEASE it for immediate retry, or RETAIN it for lease recovery. **Mapping still happens
BEFORE the claim; the claim is still acquired before the dispatch.** That order did not move.

**TWO CLOSED PAIRS, AND NEITHER MAY BE A SINGLE FIELD.**

| Verdict | Predicate | Effect on the claim |
|---|---|---|
| Acknowledged | `Outcome == Accepted` **and** `Certainty == Acknowledged` | fenced `MarkDispatchedAsync` — terminal |
| Provably never sent | `Outcome == TransientFailed` **and** `Certainty == DefinitelyNotSent` | fenced `MarkDispatchFailedAsync` — released, reacquirable at once |
| Everything else | — | **nothing is written**; the row keeps `status = 'claimed'` and this worker's token, and the 15-minute lease decides |

`TransientFailed + DefinitelyNotSent` is the COMPLETE production-valid shape of the non-delivery proof:
the transport classifier's certainty reaches a result through `ConnectorDispatchResult.TransientFailed`
and through no other factory, so that pair is the only one the dispatcher can construct carrying
`DefinitelyNotSent`. The public record struct nonetheless PERMITS pairs nothing produces — `Accepted +
DefinitelyNotSent` most dangerously, and `default(...)` which reads as `Accepted + PossiblyDelivered`
with a null message. **A predicate reading certainty alone would accept a contradictory value as proof
of non-delivery and release a live claim on it**, so both predicates read both fields and every
contradictory pair falls through to RETAIN. Releasing wrongly publishes a duplicate, because downstream
duplicate suppression is a finite Redis window and not an exactly-once guarantee; retaining wrongly costs
one lease of delay. The asymmetry is the whole argument.

**CANCELLATION IS A SEPARATE CONTRACT, NOT A RESULT.** `ConnectorDispatchCanceledException` carries no
outcome — a cancellation is not a verdict about the event — and its certainty is the whole authority:
`DefinitelyNotSent` releases the claim and rethrows, `PossiblyDelivered` retains it and rethrows. It is
never converted into a row outcome and never swallowed. **This REPLACED a coarse pre-send check** the
orchestrator used to perform itself, which could only approximate the boundary because it ran before the
call; the dispatcher makes the same determination at the one point where it is knowable.

**IDENTITY IS PRESERVED BYTE FOR BYTE**, by the same decomposition O3b proved: `event_time` travels as
`EventTimeWire` so both Odoo spellings survive, and `payload` is lifted with `JsonObject.Create` so
property order, explicit nulls and number spellings — all inside `JSON.stringify(payload)` — are
untouched. `organization_id` and `connector_id` come from TRUSTED EXECUTION STATE and are never read back
out of the envelope, so a mapper bug cannot become a tenant-isolation bug and an organization owning
several Odoo connectors cannot lose which instance produced an event.

**THE LEASE ARITHMETIC MOVED WITH IT, IN THE SAME COMMIT.**
`OdooClaimLease.AssumedIngestTimeout` referenced `OdooHttpDeadlines.Default.Ingest`, which after O3b and
O3c bounds no claim-owning dispatch at all. It now references
`ConnectorRawEventDispatcher.DispatchDeadline`. **At the O3c checkpoint both were 15 seconds, so nothing
changed numerically** — `MaxExpectedRecordOwnership` is still 120 s inside a 900 s lease — and that is
exactly why the reference had to move rather than the number: a value assertion could not tell the two
apart. An O3c probe that repointed the property back at the Odoo deadline was **NOT DETECTED** by the value
assertion alone, which is why the permanent test pins the SYMBOL in source. No commit exists in which Sync
uses the generic deadline while the lease still points at Odoo's.

> **SUPERSEDED BY O4.** `OdooHttpDeadlines.Ingest` no longer exists, so there is no second live deadline to
> confuse this one with: `ConnectorRawEventDispatcher.DispatchDeadline` is the lease's only authority
> today. The source pin is kept regardless — it is what would catch the NEXT numeric coincidence.

**WHAT SYNC STOPPED HOLDING.** `IHttpClientFactory`, `IConfiguration`, `OdooHttpDeadlines` and
`OdooResponseLimits` are all gone from `OdooModelSyncOrchestrator`; the last two were already dead.
`OdooSyncExecutor` lost its private `IngestBaseUrl()` resolver and, with it, its whole `IConfiguration`
dependency. An orchestrator that holds no HTTP client and no configuration cannot resolve its own ingest
address, open its own connection or read a response body — those are properties of the class now, not of
its current flow, and the probes for them are constructible only by re-admitting the dependency.

**AT O3c COMPLETION, BEFORE O4, `odoo-ingest` AND `SendIngestAsync` SURVIVED DELIBERATELY.** Their one
remaining production reference was the unreachable legacy `RunMockSyncAsync` on `OdooConnectorService`, which
O3c left untouched: its retirement, and theirs, was **O4's**. `OdooHttpDeadlines` stayed for source-side
auth/metadata/data-page bounds, and `OdooResponseLimits` stays for the four API clients. The structural tests
were therefore SCOPED to the two modern files, with a companion test asserting the legacy file still
contained the vocabulary — otherwise the scoped scan would have passed merely because the words had
disappeared everywhere.

> **SUPERSEDED BY O4.** O4 subsequently retired that dead legacy path: `odoo-ingest`, `OdooIngestClient`,
> `OdooTransport.SendIngestAsync` and `OdooHttpDeadlines.Ingest` no longer exist. Modern Sync and Backfill
> remain on the generic dispatcher, and the O3c anti-vacuity anchor now uses legitimate surviving SOURCE-SIDE
> Odoo HTTP transport (`OdooTransport.SendAsync`, still reached by all three Odoo API clients). The paragraph
> above records the O3c state and must not be read as current. See **Legacy Odoo ingest retirement
> (Item 11, O4)** below.

**Evidence.** 53 new tests: the `OdooSyncDispatcherConvergenceTests` result matrix (every producible pair
plus seven contradictory ones and `default(...)` itself), the cancellation matrix driven through the REAL
dispatcher, the claim/lease matrix, byte-level identity parity against the pre-cutover algorithm, the
zero-body-read and exact-202 rules, the privacy scan, the structural cutover scans, and three production
DI composition tests. `TheSyncDispatch_ResolvesOdoosOwnIngestClient` was **inverted rather than deleted**,
so "modern Sync no longer uses `odoo-ingest`" is a property of the build. Under the RLS harness: full API
**3762 / 3724 / 0 failed / 38 Vault-gated skipped**, Odoo **994 / 994 / 0 / 0**, Business Central
**694 / 694 / 0 / 0** with zero production change, Tenancy/RLS **349 / 349 / 0 / 0** against real
PostgreSQL. **20 semantic probes, every one DETECTED by a named test and restored SHA-256 byte-identically.**

**MODERN SYNC HOLDS NO HTTP TRANSPORT CAPABILITY, AND THAT IS THE RULE THE TEST ENFORCES.**
`TheModernSyncFiles_HoldNoHttpTransportCapability` scans the two modern Sync production files for the
capability to OBTAIN an HTTP response (`IHttpClientFactory`, `HttpClient`, `HttpRequestMessage`,
`HttpResponseMessage`, `StringContent`, `SendIngestAsync`, `OdooIngestClient`, `ingestBaseUrl`,
`/v1/events`) and to READ one (`.Content`, `ReadAsStringAsync`, `ReadAsByteArrayAsync`,
`ReadAsStreamAsync`, `ReadFromJsonAsync`) — **whatever is subsequently done with the body. Reading a body
and throwing it away is still reading it.** Matching is token-aware on word boundaries, because a naive
`.Content` search also matches `SkipReason.Contention`, which is legitimate vocabulary in that very file;
a companion test pins both halves of that distinction. Each file carries its own POSITIVE CONTROL, so a
scan of an empty or wrong file cannot report every forbidden name absent and pass. The scan is **scoped to
the two modern files**, because Odoo's source-side API clients legitimately speak HTTP. The narrow scope is
proven rather than assumed by a companion test: at O3c that test asserted the then-surviving legacy path
still held `odoo-ingest` and `SendIngestAsync`; **O4 retired that path**, so the companion test now anchors
on the source-side transport that survives instead. The rule is unchanged — only the anchor moved.

**Two probe findings are worth keeping, and both were test gaps rather than production defects.** The
lease anti-drift probe was NOT DETECTED on its first run — the permanent test compared the two deadlines
by VALUE and both are 15 seconds — which is why the assertion now pins the SYMBOL in source. And a
reachable body read whose result was **silently discarded** survived all 993 tests: it logged nothing, so
no privacy rule fired, and it named none of the then-listed ingest identifiers. The sibling variant that
logged the body was caught only *because* of the logging, which meant the body-read prohibition itself was
not being enforced. Widening the rule from ingest vocabulary to transport CAPABILITY closed it; all three
variants — logged read, factory-injected read, and silently discarded read — are now DETECTED.

**Still open after O3c.** Ingest authentication remains HIGH-PRIORITY **Item 12** debt. Odoo's missing
`RequiredEventTypes` remains a separate **Item 11** gap. *(SUPERSEDED: that gap was closed as TEST-ONLY —
Odoo's null is intentional. See* RequiredEventTypes (Item 11 closure) *below.)* `default(ConnectorDispatchResult)` remains the
latent shared-contract trap — O3c defends against it at the consumer, as O3b did. Retiring
`RunMockSyncAsync`, `odoo-ingest`, `OdooTransport.SendIngestAsync`, `OdooHttpDeadlines.Ingest` and the
`OdooOutboundRegistration` comment that still describes the old posture is **O4** — now done, below.

### Legacy Odoo ingest retirement (Item 11, O4)

O4 deleted the dead Odoo-specific ingest machinery. It is **private implementation retirement only**: no
controller, route, DTO, OpenAPI contract, frontend file or migration was touched, and the source-wide Odoo
routes and their C+1 tombstones are exactly as they were.

**WHY IT COULD ONLY HAPPEN NOW.** `OdooConnectorService.RunMockSyncAsync` was a `private` method whose
**only occurrence in the entire repository was its own declaration** — zero callers in `src`, in tests, in
controllers, by reflection or by delegate. It nonetheless kept a whole island alive, and until O3b and O3c
moved Backfill and Sync onto the generic dispatcher it was not the *last* consumer of the machinery beneath
it. Deleting it cascaded cleanly:

| Removed | What it had been holding up |
|---|---|
| `RunMockSyncAsync` | the island itself |
| `IngestBaseUrl()`, `ComputeIdempotencyKey`, `BuildMockRecords`, `MapOrderToRecord`, `MockOrderData`, `MockEventBase`, `MockWriteDate`, `MappedRecord`, `JsonOpts` | helpers with no other caller (`MapOrderToRecord` was already dead *within* the dead island) |
| `IHttpClientFactory`, `IConfiguration` on `OdooConnectorService` | its last two uses — the service is down to the seven dependencies it actually needs |
| `OdooIngestClient` and the `odoo-ingest` registration | a registered client nothing resolves is O3a's silent-default hazard, so it did not outlive its caller |
| `OdooTransport.SendIngestAsync` | the method only; **`SendAsync` stays** and is how all three Odoo API clients reach the tenant's instance |
| `OdooHttpDeadlines.Ingest` | the member only; `Auth`, `Metadata`, `DataPage` and `DiscoveryOperation` are live source-side bounds and keep their values |

**`Odoo:IngestUrl` IS DELIBERATELY KEPT, AND THAT IS THE SHARPEST POINT IN THIS SLICE.** The key had two
jobs. O4 deleted the dispatch resolver — and **kept** the reader in `OdooProtectedDestinations`, which seeds
the set of Orqentra's own dependencies that a tenant-configured Odoo URL may never point at, a set that
deliberately **outranks the operator private-destination allowlist**. The two ingest keys do NOT resolve to
the same host token: the shipped `Odoo:IngestUrl` is `http://localhost:3001` (a NAME) while
`Connectors:IngestBaseUrl` is environment-supplied and typically an address or a service hostname. Dropping
the legacy key would therefore be a **strict reduction of the protected set**, not a cleanup. Both shipped
`appsettings` files keep the value, `OdooProtectedDestinations.cs` is byte-identical, and a permanent test
pins **exactly one production code reader** of the literal plus the presence of the value in **each** file
on disk — because the test host runs Development, and a probe proved that a deletion from `appsettings.json`
alone would otherwise be masked by `appsettings.Development.json`.

**THE TENANT-ISOLATION GUARD MOVED RATHER THAN DIED.** `TenantIsolationTests` reflected into the deleted
`OdooConnectorService.ComputeIdempotencyKey` to prove the `odoo_synced_records` key is organization-scoped.
The invariant is alive in the two reachable producers — `OdooModelSyncOrchestrator` and
`OdooBackfillExecutor` — so the guard now checks **each independently**, because comparing them to each
other would only prove they agree, including agreeing on being wrong. Both are probed separately.

**WHAT SURVIVES UNTOUCHED.** All O2a/O2b/O2c source-side hardening: the operator allowlist, private- and
protected-destination policy, DNS answer validation, request-local IP pinning, original host for SNI,
redirect refusal, cookies/proxy/decompression off, the source deadlines, XML DTD refusal, the fixed error
catalog and the no-exception-object logging rule. Modern Sync, Backfill and Business Central all still
dispatch through the generic boundary, which is registered exactly once.

**Evidence — every figure below is under the AUTHORITATIVE RLS HARNESS**, with
`ORQENTRA_RLS_TEST_ADMIN_CONNSTRING` and `ORQENTRA_RLS_TEST_API_CONNSTRING` set against real PostgreSQL as
the restricted `orqentra_api` role. Without those connection strings the Odoo filter still discovers 994 but
skips its 48 RLS-gated cases, so a zero-skipped claim is only meaningful with the harness named.

Full API **3762 / 3724 / 0 failed / 38 Vault-gated skipped**, Odoo **994 / 994 / 0 failed / 0 skipped**,
Business Central **694 / 694 / 0 / 0**, Tenancy/RLS **349 / 349 / 0 / 0** — a **net-zero** test delta: six
dead cases removed (five `SendIngestAsync` transport tests, one `odoo-ingest` registration test) and six
added (four retirement absence proofs, the one-reader scan, the two-key security-config proof).

**19 semantic probes, every one DETECTED, across 20 valid mutation executions.** The counts differ because
`P-O4-16` is ONE semantic probe with two required variants — 16A (Sync) and 16B (Backfill) — and both were
detected. Four attempts were INVALID before being rewritten (two did not compile, two were inert) and are
excluded from both totals; `P-O4-06c` was a VALID mutation that the permanent suite failed to detect, which
is what exposed the composed-configuration masking gap recorded above. No migration; V040 absent.

**Still open after O4.** Ingest authentication remains HIGH-PRIORITY **Item 12** debt — deleting a dead
client neither closes nor alters it. Odoo's missing `RequiredEventTypes` remains a separate **Item 11** gap.
`default(ConnectorDispatchResult)` remains the latent shared-contract hardening candidate.

> **SUPERSEDED — this is the O4 checkpoint.** "No migration; V040 absent" was true of O4 itself and true on
> 2026-09-23; **O5 has since added V040, which is APPLIED and FROZEN and is now the real-development head**.
> On `RequiredEventTypes`: the dedicated closure slice that ran after O5 determined Odoo's null is correct and
> pinned the emitted vocabulary instead — see *RequiredEventTypes (Item 11 closure)* below.
> `default(ConnectorDispatchResult)` and ingest authentication are unchanged by either slice and remain
> carried debt; see *Item 11 — FINAL CLOSEOUT* at the end of this document.

### Odoo RLS policy normalisation (Item 11, O5) — V040 APPLIED AND FROZEN *(HISTORICAL — real development is now at V041, applied 2026-09-30)*

> **STATUS: `V040` IS APPLIED TO REAL DEVELOPMENT AND IS FROZEN FOREVER.** Cut over 2026-09-24. The
> real-development migration head is **V040**; `flyway_schema_history` holds exactly one V040 row with
> checksum `1477635714`, `success = true`, execution time 20 ms. SHA-256
> `b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`. **The file must never be edited
> again — any correction is V041 or higher.**

**"O5" IS SEQUENCING SHORTHAND, NOT A HISTORICALLY NAMED ROADMAP REQUIREMENT.** The label was coined in the
O4 closeout note; the ladder only ever recorded `O5–O6 NOT STARTED`, unnamed. The substantive work, by
contrast, WAS approved and deferred before it was written — in permanent test evidence, not in a roadmap.
`RealRlsHarnessCoverageTests`'s empty-context proof named this exact fix (NULLIF plus FORCE), called it
hardening debt rather than a cutover blocker, and instructed that the test expect zero rows once it landed.

**WHAT DIVERGED.** `odoo_discovery_snapshots` (V023), `odoo_sync_run_models` (V024) and
`odoo_model_sync_state` (V025) compared against `current_setting(...)::uuid` WITHOUT `NULLIF`, carried no
explicit `WITH CHECK`, and never received `FORCE ROW LEVEL SECURITY`. `odoo_sync_runs` and
`odoo_synced_records` (V019) had all three, as do `connectors`, `audit_log` and the V038 generic tables.

**WHAT IT COST — AND DID NOT COST.** Nothing to the runtime role. `FORCE ROW LEVEL SECURITY` only ever
binds the TABLE OWNER; `orqentra_api` is not the owner, is NOSUPERUSER and is NOBYPASSRLS, so `ENABLE`
alone already governed every runtime statement. An UNSET context denied cleanly on all five. Only an
EMPTY-STRING context differed: the V019 pair returned zero rows, the other three reached `''::uuid` and
raised `22P02` — fail-closed, but a database error rather than a clean empty result. **The point of
normalising is that the safety came from facts about the ROLE, not from the policies.**

**THE MIGRATION, NOW APPLIED HISTORY.** `V040__odoo_rls_policy_normalisation.sql`, SHA-256
`b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`, Flyway checksum `1477635714`. Six
catalog-only statements: for each of the three tables an `ALTER POLICY` (never DROP/CREATE, so the policy
name and OID survive) rewriting `USING` to
`organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID` with an
**explicit identical `WITH CHECK`**, then `ALTER TABLE … FORCE ROW LEVEL SECURITY`. No GRANT, no REVOKE, no
DML, no table/column/key/index/ownership change, no policy rename, no explicit BEGIN/COMMIT.

Adding an explicit `WITH CHECK` is **not a behaviour change** — a `FOR ALL` policy with none already reuses
`USING` as its write check. Making it explicit leaves behaviour identical and makes
`pg_policies.with_check` non-null, which is what lets a test assert the shape instead of inferring it.

**REHEARSAL — disposable `orqentra_rehearsal_v040`, created from the real V039 database.** Flyway applied
one migration in **29 ms**; `validate` then passed against 41 migrations. The catalog confirmed: all five
Odoo tenant tables `relforcerowsecurity = true`; all five `qual` canonical; all five `with_check` non-null
and identical to `qual`; **all five policy OIDs unchanged** (proving ALTER, not DROP/CREATE); **all five
relfilenodes unchanged** (no heap rewrite); row counts identical on every table; `orqentra_api` grants
byte-identical to real development; `orqentra_api` still LOGIN, NOSUPERUSER, NOBYPASSRLS.

**RUNTIME AND PRODUCTION UNTOUCHED.** Zero production code files, zero grant-script files. Direct-login
`orqentra_api` remains the authoritative posture, proven by `RlsLoginPostureTests` on **`session_user`** —
not merely `current_user`, because `SET ROLE` proves RLS semantics while leaving a privileged session one
`RESET ROLE` away.

**`connector_id` IS NOT AN RLS DIMENSION AND MUST NOT BECOME ONE.** RLS is the ORGANIZATION boundary. The
connector-instance boundary is application predicates and keys — and must be, because `odoo_synced_records`
has a GLOBAL primary key on `idempotency_key` alone. Two connector instances of one tenant are inside the
same organization, so no policy could separate them. Hence `connectorId` in the idempotency preimage and in
the predicates, never in a policy.

**FOUR PERMANENT TEST PATHS WERE ULTIMATELY REQUIRED, AND TWO OF THEM WERE DISCOVERIES.** The design froze
two; implementation found two more, each pinning behaviour V040 intentionally changes:

| Path | Change | Δ |
|---|---|---|
| `RealRlsHarnessCoverageTests` | empty-context proof inverted to expect zero rows on all five tables; new catalog Fact `AllFiveOdooTenantTables_ForceRls_AndUseTheCanonicalNullifPolicyShape` | **+1** |
| `TenantIsolationTests` | existing idempotency fact extended with `connector_id` variance for both live producers | 0 |
| `OdooStateOwnershipRlsTests` *(discovery)* | `RunModelRows_WithAnEmptyOrInvalidContext_FailClosed` split: empty string → zero rows, `"not-a-uuid"` → still `22P02` | 0 |
| `V039MigrationFreezeTests` *(discovery)* | `V039_IsTheNewestMigration` re-aimed to `V039_IsFollowedOnlyByTheFrozenV040Migration`, pinning the successor sequence EXACTLY and, now that V040 is applied, its SHA-256 | 0 |

**Total discovered-case delta: +1.**

**Measured gate totals**, all under the authoritative RLS harness against a V040 test database: Odoo
**995 / 995 / 0 failed / 0 skipped**, Business Central **694 / 694 / 0 / 0**, Tenancy/RLS
**350 / 350 / 0 failed / 0 skipped**, full API **3763 total / 3725 passed / 0 failed / 38 established
Vault-gated skipped**.

**Probes: 6 semantic, 7 valid mutation executions, every one DETECTED** (`P-O5-05` has two variants, Sync
and Backfill). `P-O5-02` is the one worth remembering: removing FORCE from a table failed **only** the
catalog Fact and **no** behavioural test — which is the empirical proof that a guarantee invisible to every
behavioural test is not covered, however many tests there are.

**THE REAL-DEVELOPMENT CUTOVER.** A fresh custom-format `pg_dump` of `orqentra` was taken first
(`orqentra-pre-v040-20260924-163419.dump`, 548,800 bytes, SHA-256 `9b56392847b521b4856c77ffc3985e87c761c56f`
`d4da153daa2d0ed1654ee250`), kept outside the repository, and — this is the part that makes it a backup
rather than a file — **restored into a disposable database and proven**: head V039, no V040 row, all three
target policies in their pre-V040 shape, and row counts identical to the live baseline. Only then was V040
applied, through Flyway alone, under a 5-second `lock_timeout`, with the application stack stopped and
**zero** client sessions against `orqentra`.

Flyway migrated 039 → 040 in **20 ms** and `validate` passed afterwards against 41 migrations with no
ignore flags. Catalog verification against real development: policy **names unchanged**, policy **OIDs
unchanged** (33358, 66147, 66136), **relfilenodes unchanged**, **row counts identical** on all five tables
(60 / 110 / 33 / 14 / 193), grants and sequence grant unchanged, table owners unchanged, `orqentra_api`
still LOGIN / NOSUPERUSER / NOBYPASSRLS.

**READ-ONLY SMOKE ON REAL DEVELOPMENT, AS `orqentra_api` BY DIRECT LOGIN** (`session_user` =
`current_user` = `orqentra_api`, `rolsuper = false`, `rolbypassrls = false`): an empty organization context
now returns **zero rows on all five Odoo tenant tables with no `22P02`** — the behaviour this migration
existed to produce — while a malformed non-empty context still raises `22P02`, because `NULLIF` neutralises
only the empty string. The same-org positive control passed on every table, matching the admin's own count,
so those zeros are genuine RLS denials and not an empty database.

### Counters and run status

| Case | fetched | dispatched | duplicates | failed |
|---|---|---|---|---|
| Acquired → 202 → marked | +1 | +1 | 0 | 0 |
| AlreadyDispatched | +1 | 0 | +1 | 0 |
| PermanentlyFailed (any run's) | +1 | 0 | 0 | **+1** |
| InFlight | +1 | 0 | 0 | 0 |
| Acquired → 400/413/transient/protocol | +1 | 0 | 0 | +1 |
| Claim DB failure before acquisition | +1 | 0 | 0 | 0 |
| 202 accepted, mark lost | +1 | **+1** | 0 | 0 (not terminal) |

Status is decided by ONE policy, in precedence order: global abort → `failed`; `failed_records > 0` →
`partial_success`; a stream-scoped source or transient-ingest failure → `partial_success` if another
stream completed cleanly or this run dispatched or advanced, else `failed`; budget exhaustion →
`partial_success` **always**; contention only → `partial_success` if this run made progress, else
`skipped`. Everything complete with no failures → `success`. `skipped` is therefore reserved for safe
concurrency with no authoritative progress: a source or ingest failure can never wear it.

### Health, retries and bounds

At most ONE source reachability observation per run, written after the outcome is known — never
"reachable" early and "unreachable" later. Missing secret → configuration fault; Vault outage → none;
any source auth/transport/protocol/403/404/retry-exhaustion/window/order failure → unreachable once;
source contacted cleanly → reachable once; ingest-only or PostgreSQL-only failure, contention and
cancellation → none. `RecordSuccessfulSyncAsync` runs **only** for a `success` run.

Source retries are bounded and narrow: **429, 502, 503 only**, 3 attempts, 2 s then 8 s with ±20 %
jitter, `Retry-After` honoured when valid and ≤ 15 s (beyond that the request ends as transient rather
than retrying early), total deliberate sleep ≤ 30 s. **504 is never retried** — Microsoft's guidance is
to split the request, which server-driven paging already does — and 408 ends the stream. `retry_policy`
and `rate_limit_policy` stay unconsumed. Bounds: 60 s per page, 2 MiB per page, 200 pages per stream,
5-minute operation budget checked between pages, 5-minute claim lease (the ingest deadline is 15 s, a
pinned ratio).

### Run lifecycle

`BeginRunAsync` happens after admission and before Vault, Microsoft and ingest; a failure there means
zero of all three and no phantom run. The run stores the captured admitted revision and the Manual
trigger. On any exception or cancellation the run is closed best-effort with a **fresh 5-second cleanup
deadline** that is NOT linked to the request — a disconnecting client must not strand a `running` row,
and an unbounded token must not let cleanup hang. A hard process crash can still strand one: known debt,
and not a reason for V039. A failure in the NORMAL completion write propagates; nothing is undone, the
checkpoint is not regressed and Microsoft is not blamed.

### History

`BusinessCentralConnectorHistoryProvider` projects the generic run store onto the existing wire
contract, supplying `mode = "real"` as a constant rather than storing it; `configuration_revision` stays
behind. No runs is a 200 empty page; cross-tenant is 404 before the provider is reached. The provider
ships in the SAME slice as the capability, so `POST` and `GET` can never disagree.

### Evidence

- **Full `orqentra-api` with RLS active — 3202 total / 3164 passed / 0 failed / 38 skipped**, zero RLS
  skips (the same four env-gated real-Vault suites). The S5-prerequisite baseline was 3012 / 2974 / 0 /
  38, so S5 added 190 tests and no new skip.
- **S5 real-PostgreSQL — 10 / 0 / 0** as the restricted `orqentra_api` login: one run with two terminal
  claims and two checkpoints; cross-tenant 404 with zero Vault, Microsoft, ingest and rows; two
  connectors in one organization staying separate; a second sync reporting duplicates and dispatching
  nothing; a zero-row sync moving no checkpoint; **two concurrent first syncs dispatching a version
  exactly once**; **two concurrent zero-row syncs creating no checkpoint at all**; a permanent rejection
  staying terminal across runs; DELETE refused on runs, claims and checkpoints; and history for the
  owner only.
- Executor 38 / 0, query and continuation 33 / 0, mapping and idempotency 29 / 0, dispatcher 22 / 0,
  retry 21 / 0, run-status policy 20 / 0, history provider 8 / 0, HTTP API 8 / 0.
- **Non-vacuity: twenty probes, every one detected, each restored SHA-256 byte-identical** — disabled
  stream queried; lookback ignored; empty scan manufacturing a cutoff watermark; the ReadWrite header
  dropped; client `$skip` added; a foreign-host continuation accepted; an out-of-window row accepted;
  the order invariant removed; the fingerprint dropped from the key; decimal scale left unnormalized;
  any 2xx accepted; an already-dispatched version redispatched; a permanent failure counted as a
  duplicate; `InFlight` treated as terminal; a transient failure advancing the checkpoint; a lost
  compare-and-set overwritten; 504 retried; two reachability writes in one run; an unbounded cleanup
  token; Polling and Backfill advertised.
- **Four probes initially reported NOT DETECTED and each exposed a genuine gap in the tests, not the
  code**: the `Data-Access-Intent`/`Prefer` headers were unasserted; the checkpoint-CAS-loss path was
  untested; the bounded cleanup token was unpinned; and one probe's own mutation was behaviour-neutral.
  Three new tests closed the first three, after which every probe detects.
- **One real defect was found by the new tests and fixed**: a stream-scoped failure completed the run
  with a NULL message, leaving an operator nothing to act on. The first stream that cannot finish now
  supplies the run's reason.

**Status:** Business Central S5 — Sync **COMPLETE**. Business Central S1 COMPLETE, S2 COMPLETE,
S3 COMPLETE, S4 COMPLETE, S5 required-event-type registration prerequisite COMPLETE, S5 Sync COMPLETE.
Capabilities are exactly `TestConnection`, `Discovery`, `Sync`, `IncrementalSync`; `SupportedTransportModes`
remains `polling`. Sync is MANUAL ONLY — Backfill, Polling, Webhook and GrpcStreaming stay undeclared,
there is no scheduler, and no frontend was touched. **V038 APPLIED TO REAL DEVELOPMENT and FROZEN**,
unchanged at `c84e025f…d565`; no V039. Second connector IN PROGRESS. Item 10 IN PROGRESS.
Next phase: **S6 — NOT STARTED** (S6 is not yet named or scoped in the roadmap; it is defined by the
next approved instruction, not by this section). *(Superseded by Phase C+2: no S6 was ever defined, the
second connector is DELIVERED, Item 10 is DONE, and the next frontier is Item 11 — see the next section.)*

---

## Phase C+2 — Item 10 Disposition and Closeout — COMPLETE

Item 10 (generalize the connector framework) closes by **disposition**, not by building every generic
feature. Its completion rule: each explicit Phase C+ workstream is resolved by an approved decision —
delivered, deferred, moved or dropped — and no previously unassigned item stays unassigned. Phase C+2 made
those decisions. It changed no code, test, configuration, schema or contract; no migration was written.

### Durable decisions

**A — Odoo persistence.** The existing `odoo_*` tables do not need renaming or generalization for Item 10.
All five already carry `organization_id` and `connector_id`, and the Odoo dedup key includes `connector_id`,
so they create no multi-instance, tenant-isolation or generic-API defect. The generic V038 tables
(`connector_sync_runs`, `connector_sync_checkpoints`, `connector_dispatch_claims`,
`connector_discovery_snapshots`) are the source-neutral persistence model for new connectors, proven by
Business Central. Odoo-specific state stays as reference-connector legacy state until Item 11 decides
whether moving it is actually beneficial. Renaming tables for naming alone is not a reason.

**B — Data-driven mapping.** Item 10 does not require a generic runtime `ues_mapping` interpreter.
**Code-driven, typed adapter mapping is the approved execution mechanism**, and two adapters now use it.
`ues_mapping` remains stored, reserved-key-guarded registration metadata that execution does not read. A
data-driven mapping engine is deferred until UES versioning and mapping semantics are deliberately
designed; building one first would freeze a data format before anyone knows what it must express.

**C — Scheduler identity.** Cross-tenant scheduler enumeration is **not** a side effect of generalizing the
connector framework. It needs an explicit service identity, a tenant-routing and authority model, and very
likely a database role/grant design, in its own dedicated security frontier. Until that frontier is
approved and delivered, `ListAllEnabledBySourceSystemAsync` stays fenced — it throws unconditionally — and
must not be widened to make a scheduler work.

### Workstream disposition

| Workstream | Disposition | Destination / evidence |
|---|---|---|
| Generic connector-id reads / history | **DELIVERED** | C+1-B `d90d5c9`, C+1-C1 `f9fb460`, C+1-C2 `068b8b7`; Business Central is a second consumer |
| Source-wide read retirement | **DELIVERED** | `193c987` — deleted routes plus inert 410 tombstones |
| Four legacy Odoo execution POSTs | **MOVED TO ITEM 11** | Retirement / hardening — see below |
| Frontend connector-id cutover and adapter registry | **DELIVERED** | C+1-D `ba06d83`; D6 `770eee3`; unregistered adapters get the generic shell |
| Second connector | **DELIVERED** | Business Central S1–S5 — framework proof, see below |
| Generic configuration / execution / eligibility | **DELIVERED** | Phases A–D6; generic execution-eligibility abstraction |
| Generic Test Connection, Discovery, Sync | **DELIVERED** | Generic orchestrators; two adapters |
| Generic persistence | **DELIVERED** | V038 via S3 `1e77dd6` |
| Generic health | **DELIVERED** | `IConnectorHealthWriter`, used by both adapters |
| Generic raw-event dispatcher | **DELIVERED** | `IConnectorRawEventDispatcher`, S5 `b5c459e` |
| Semantic configuration versioning | **DELIVERED** | Configuration schema version enforced; a mismatch blocks execution |
| `odoo_*` persistence migration | **DROPPED AS AN ITEM 10 REQUIREMENT** | Decision A; remaining Odoo RLS / legacy-state hardening → Item 11 |
| Scheduler identity | **DEFERRED** | Dedicated **Connector Scheduler Identity** frontier (decision C) |
| Data-driven mapping interpreter | **DEFERRED** | Platform / Item 12 (decision B); typed adapter mapping stays approved |
| `retry_policy` | Declaration **DELIVERED**; runtime enforcement **DEFERRED** | Future policy engine (Item 12) |
| `rate_limit_policy` | Declaration **DELIVERED**; runtime enforcement **DEFERRED** | Future policy engine (Item 12) |
| `event_type_definitions` | Storage + required-type validation **DELIVERED**; global downstream enforcement **MOVED** | Item 12 pipeline work — see below |
| Raw dispatcher / Odoo convergence | **MOVED TO ITEM 11** | Odoo still dispatches inline |
| Ingest authentication | **MOVED — HIGH-PRIORITY SECURITY DEBT** | Item 12 / security |
| Validate / classify contract enforcement | **MOVED TO ITEM 12** | Pipeline work |
| DLQ alignment | **ITEM 12 PIPELINE WORK** | The DLQ lives in the pipeline, not in connectors |
| Health | **DELIVERED** | Generic writer and field-level ownership |

**No previously UNASSIGNED item remains unassigned.** `retry_policy` and `rate_limit_policy` runtime
consumption goes to a deferred policy engine; `event_type_definitions` has its registration layers
delivered and its global enforcement moved to Item 12.

### Second connector — delivered as framework proof

Microsoft Dynamics 365 Business Central: S1 `af3a20c`, S2 `5ba7ad6`, S3 `1e77dd6`, S4 `5f4f948`, S5
registration prerequisite `b8f0e34`, S5 Sync `b5c459e`. Capabilities are exactly `TestConnection`,
`Discovery`, `Sync` and `IncrementalSync`; Sync is manual only. Business Central declares no Polling,
Backfill, Webhook or GrpcStreaming capability, and a dedicated connector UI is **not** an Item 10
requirement. The proof is the framework's own rule: across all six Business Central commits, no Odoo
production file and no AI, dashboard, ClickHouse, notification, forecast, RCA or tenant-lifecycle file
changed. Every shared change was a source-neutral framework generalization.

**Live Microsoft verification** is Business Central acceptance and hardening, not Item 10 framework
completion. No phase number is assigned to it. The vendor behaviours not yet exercised against a live
tenant stay documented in the S4 and S5 sections, and each one has a fail-closed default.

### Scheduling and Polling — current truth

- **Business Central:** `SupportedTransportModes` = `polling`; the Polling execution capability is
  **false**; there is **no scheduler**; manual `POST /v1/connectors/{id}/sync` is supported.
- **Generic scheduler enumeration is fenced.** No cross-tenant scheduler identity exists. Execution *below*
  enumeration is already generic — `ConnectorSyncTrigger.Scheduled` exists and `connector_sync_runs`
  records it — but no process may list connectors across tenants.
- **A real Polling capability** for any connector requires the Connector Scheduler Identity frontier.
- **Item 11 debt:** Odoo currently advertises `ConnectorCapabilities.Polling`, and
  `GET /v1/connectors/{id}/capabilities` reports it, while its scheduler's enumeration path stays fenced
  (and `Odoo:PollingEnabled` is off by default). Not fixed here.

### Event-type contract — three layers

1. **Registration storage** — **DELIVERED.** `event_type_definitions` is stored and validated.
2. **Descriptor-required event types** — **DELIVERED** (`b8f0e34`). `ConnectorService` refuses a
   registration or explicit update that omits a type the adapter's descriptor requires.
3. **Global downstream enforcement in `orqentra-validate` / `orqentra-classify`** — **NOT YET DELIVERED;
   MOVED TO ITEM 12.** Both contract checks are permissive placeholders (global enforcement is OFF). Classify
   no longer compares declared types against `source_raw`: it reads `payload._source_event_type` (the carrier
   correction under Platform Pipeline Hardening). The CURRENT/TARGET distinction in the master
   documentation's connector invariant 4 still stands.

### Legacy Odoo execution routes

Four source-wide execution POSTs remain: `POST /v1/connectors/odoo/test-connection`, `sync-now`,
`discovery/run` and `backfill`. They have no frontend callers, they fail closed with
`AMBIGUOUS_CONNECTOR_INSTANCE` in an organization with more than one Odoo connector, and they are an
Odoo-specific compatibility surface. **Disposition: MOVED TO ITEM 11** for retirement or hardening. They are
not deleted by this closeout.

### Connector Scheduler Identity — separate future security frontier

A named frontier, **NOT STARTED**, outside Item 10, Item 11 and Item 12. Purpose: design the scheduler's
service identity; its tenant authorization and routing; cross-tenant connector enumeration; the
database-role and grant model; scheduled-execution provenance; and Polling capability truthfulness.
`ListAllEnabledBySourceSystemAsync` stays fenced until that design is approved. No migration number is
reserved for it.

### Item 11 — Harden Odoo as reference connector (NEXT, NOT STARTED) *(HISTORICAL heading — Item 11 is DONE + CLOSED, `b1df733`)*

Moved here by this closeout. This is a boundary list, **not** authorization to implement all of it; Item 11
needs its own audit first.

- retirement or hardening of the four legacy execution POSTs
- convergence onto the generic raw-event dispatcher (including the `Odoo:IngestUrl` code defaults)
- convergence onto generic runs, checkpoints and claims — only where hardening justifies it
- Polling capability truthfulness
- Odoo scheduler behaviour and hardening (coordinated with Connector Scheduler Identity)
- RLS hardening of `odoo_discovery_snapshots`, `odoo_sync_run_models` and `odoo_model_sync_state` (RLS
  enabled, not FORCE, non-`NULLIF` policies)
- retry and backfill hardening
- legacy configuration and state debt
- live Odoo verification

### Item 12 / platform — moved here

- **Ingest authentication — HIGH-PRIORITY SECURITY DEBT.** `POST /v1/events` on `orqentra-ingest` has no
  caller authentication and accepts `organization_id` from the request body. Registration-time event-type
  enforcement does not address transport authentication.
- global event-type enforcement in validate and classify
- replacing the validate and classify contract placeholders
- the classify `source_raw`-versus-event-type comparison defect
- DLQ topic alignment (validate defaults to `orqentra.dlq.pipeline`; the master documentation names
  `orqentra.validate.dlq`)
- the future data-driven mapping interpreter
- a generic `retry_policy` / `rate_limit_policy` runtime policy engine
- future Business Central connector-suite features: Backfill, dedicated UI, live acceptance, overlap
  refinement

> **SUPERSEDED (Item 12 closeout, S6):** ingest authentication is **DELIVERED** — the body `organization_id`
> is no longer authority; the token's organization is. The pipeline items above (global event-type
> enforcement, validate/classify placeholders, the classify `source_raw` defect, DLQ alignment, the mapping
> interpreter, the runtime policy engine) were **not** Item 12 deliveries: they moved to the descriptive owner
> **Platform Pipeline Hardening**. See **Item 12 — FINAL CLOSEOUT (S6)**.

**Status:** **Phase C+ RESOLVED. ITEM 10 DONE. Second connector DELIVERED AS FRAMEWORK PROOF.** V038 APPLIED
TO REAL DEVELOPMENT and FROZEN (`c84e025f…d565`); no V039. **Next: ITEM 11 — HARDEN ODOO AS REFERENCE
CONNECTOR — NOT STARTED.** Connector Scheduler Identity: NOT STARTED.
*(Superseded by Item 11 O1a: Item 11 is IN PROGRESS and V039 exists — see the next section.)*
*(Superseded again by the Item 11 FINAL CLOSEOUT at the end of this document: **Item 11 is CLOSED** and the
real-development head is **V040**, not V039. HISTORICAL — the head is now V041, applied 2026-09-30.)*

---

## Item 11, O1a — Odoo State Ownership Foundation — IMPLEMENTED AND TESTED, READY FOR FINAL REVIEW

The first subphase of Item 11 (harden Odoo as the reference connector). O1 is split: **O1a** makes the
ownership of Odoo's durable sync state provably safe; **O1b** (paged extraction and the H1 full
current-state reconciliation, both approved in design) is **NOT STARTED**. O1a changes no extraction
semantics: the incremental `since` still comes from the last `success` model state, the fetch still asks
for one bounded batch of 100, and `last_seen_write_date` is carried through unchanged — it is **not** an
active read cursor. Neither O1 nor Item 11 is complete. **O1a also corrected a pre-existing grant defect that
had stopped real syncs from saving per-model results and model state since 2026-08-17 — see "Pre-existing
defect found and corrected in O1a" below.**

> **SUPERSEDED — this section describes the O1a checkpoint.** O1b was delivered (`d09c962`), so "O1b is NOT
> STARTED" and "Neither O1 nor Item 11 is complete" are both historical: **O1 is DONE AND PUSHED and Item 11
> is CLOSED.** See *Item 11 — FINAL CLOSEOUT* at the end of this document.

### What was unsafe

Before O1a a `claimed` row was never reclaimed, so a worker that died between claim and mark stranded
that record permanently. Marks matched the organization, the key and `status = 'claimed'` — not an owner.
Model state was an unconditional upsert, and reset deleted it. Adding a lease alone would have traded a
stranded record for a worse failure: a slow worker whose claim was reclaimed could still mark it, and a
worker that read model state before a reset could write its pre-reset progress straight back.
`claimed_at` and `updated_at` cannot fence either case — they hold transaction-start `NOW()`, are not
unique, and can repeat after a database clock step. O1a introduces real tokens (V039, see
`docs/04_DATABASE_SCHEMA.md`).

### Claims: acquire, own, finish

- **Acquisition** is one statement with a caller-minted random `claim_token`: insert a `claimed` row, or
  take over a `failed` row or a `claimed` row whose **15-minute** lease has expired on the database clock,
  returning the token. No row returned → a follow-up read classifies it as `AlreadyDispatched` (terminal,
  skipped) or `InFlight` (skipped this run). PostgreSQL's row lock and re-evaluated `WHERE` guarantee one
  winner among concurrent reclaimers.
- **The lease** (`OdooClaimLease.Duration`) is sized against one record's longest legitimate ownership —
  three database commands, one ingest POST at the composed `ingest` client timeout and one connect, 205 s
  in total — with more than 4× margin. A test pins the composed client timeout to that assumption.
- **Marks are fenced.** `MarkDispatchedAsync` / `MarkDispatchFailedAsync` take the token and change the row
  only while it is still `claimed` with that token, in that organization and connector; the terminal
  transition clears the token. `false` means ownership was lost: the orchestrator re-reads the claim state
  and logs, and never overwrites another owner.
- **Legacy claims** (pre-V039 `claimed` rows, NULL token) are never markable; inside their lease they are
  `InFlight`, after it they are reclaimed with a fresh token.
- **Backfill** republishes, then records ownership through the same acquisition with its own token and
  marks only a claim it acquired. It never marks a claim another worker holds and fabricates nothing when
  its dispatch failed.

### Model state: versioned, never deleted

- First write: insert at version 1, `ON CONFLICT DO NOTHING`, no fallback update.
- Every later write: compare-and-set on the version read, incrementing it. A lost write is logged, not
  retried and not overwritten.
- **Reset** (`ClearSyncStateForModelsAsync`) runs **one transaction**: delete the models' claims, then write
  a tombstone per model (status `reset`, cursor fields NULL, version advanced; inserted at 1 when absent).
  A worker holding a pre-reset version, or one that saw no row, loses its next write instead of undoing
  the reset.
- The runtime role's `DELETE` on `odoo_model_sync_state` is **revoked** in the operator grants script; a
  deleted-and-reinserted row would hand an old version holder a brand-new, matching version (ABA).
  `DELETE` on `odoo_synced_records` stays, because reset needs it.

### Cancellation and run finalization

- **Before dispatch** — cancellation observed after a claim is acquired releases that claim (marks it
  failed with its own token, under a fresh bounded 10-second token) and propagates; the next run can retry
  it at once.
- **During dispatch** — delivery is ambiguous, so the claim is deliberately **left claimed** for lease
  recovery rather than guessed failed; the cancellation propagates.
- A client that swallows cancellation and returns does not become a source failure: every catch that
  would count one is filtered on the caller's token, and a cancelled run records no model outcome.
- **Run finalization.** Once `StartRunAsync` has created the run, any exception or cancellation before the
  run's own terminal write finalizes it `failed` with zero counters under a **fresh 10-second token not
  linked to the request** — message `cancelled` for a cancellation, a fixed sanitized message otherwise.
  A cleanup failure is logged and never masks the original exception. Finalization writes no health, so a
  cancelled run is not a source failure. A **hard process crash can still strand a `running` row**: stale
  running-row cleanup is outside O1a.
- Health behaviour is otherwise unchanged.

### Not in O1a

O1b paged extraction (page loops for Sync and Backfill, page size 200, `write_date ASC, id ASC`, the source
cutoff probe, the 30-minute overlap, H1 reconciliation, `last_seen_write_date` as a read cursor, JSON-2
paged fail-closed, the 250-page ceiling, the 10-minute budget, the 20,000-row cohort ceiling); stale
running-row cleanup; O2–O6; Connector Scheduler Identity; Item 12.

### PRE-EXISTING DEFECT FOUND AND CORRECTED IN O1a — `odoo_sync_run_models` runtime grant

**What was wrong.** `SaveModelRunsAsync` writes each per-model result with
`INSERT … ON CONFLICT (sync_run_id, model_name) DO UPDATE`. PostgreSQL requires `SELECT` on an `ON CONFLICT`
target, but from `cfd03bb` (2026-08-17, "security: enforce api runtime row level security") the operator
grants gave `odoo_sync_run_models` only `INSERT, UPDATE`, with a comment claiming no `SELECT` was needed.
Every call was refused with `42501` before it reached the model-state write, and the orchestrator logged a
warning and carried on. The defect predates O1a; O1a's end-to-end tests found it.

**Historical impact.** On real development (read-only), the 13 real runs from 2026-08-17 to 2026-09-14 have
no per-model row, and `odoo_sync_run_models` and `odoo_model_sync_state` were both last written 2026-08-14
11:47 UTC. **That history is not reconstructed**, and nothing here claims it can be: no mechanism rebuilds a
past run's per-model results. O1b's H1 reconciliation re-reads the source's *current* state; it does not
recreate past run history.

**Correction — a privilege fix, not a persistence change.** The operator grants script now gives
`odoo_sync_run_models` `SELECT, INSERT, UPDATE`. No DELETE, TRUNCATE, REFERENCES, column-level ACL or sequence
change. The statement, its `ON CONFLICT` semantics and the table's RLS policy are unchanged, and no production
code changed. Applied with `psql -f` to the disposable database and to real development, never through Flyway.

**What it changes in operation.** Real syncs persist per-model results and model state again, now through
O1a's version fence, so the incremental `since` moves again after a successful sync. That restores the
pre-cutover behaviour; it does not activate O1b's cursor (`last_seen_write_date` is still carried through,
never read). The next successful real sync moves `since` past the frozen 2026-08-14 value while the fetch is
still capped at 100 rows — the known O1 extraction gap that O1b closes.

**Read boundary.** The API has no read path on this table; the new `SELECT` exists for the conflict target.
RLS (`odoo_sync_run_models_org_isolation`, enabled, the V024 non-`NULLIF` form) remains the tenant boundary
and was not changed.

**Proof.**
- **Before and after**, on the disposable database as `orqentra_api`, with `SaveModelRunsAsync`'s statement
  shape: under the old grant the plain `INSERT` succeeds and the upsert is refused (`42501`); under the new
  grant the insert and the `DO UPDATE` branch both succeed. A cross-tenant upsert onto another organization's
  row is refused by RLS and leaves that row untouched.
- **Real PostgreSQL, as `orqentra_api`, driving the production method**: `SaveModelRunsAsync` persists the
  per-model row and then inserts model state at version 1; a later run advances it to 2 carrying
  `last_seen_write_date` through unchanged; a failed model records its row and writes no state; saving the
  same run and model twice takes the `DO UPDATE` branch (one row, updated in place) and advances the version;
  a save racing a reset never resurrects the pre-reset cursor. The read boundary: each organization reads
  only its own rows, even when addressing another's row by id; a session with no tenant context reads 0 rows;
  an empty or invalid context fails closed with `22P02`; a cross-tenant upsert is refused with `42501`; a
  second connector in the same organization keeps its own rows and its own state version.
- **Non-vacuity**: with `SELECT` revoked on the disposable database, 9 tests fail (8 with `42501` from the
  writer, 1 on the privilege assertion); with the grant restored, all pass.
- **Real development**, direct `orqentra_api` login after the apply: `odoo_sync_run_models`
  SELECT/INSERT/UPDATE/DELETE = true/true/true/false; `odoo_model_sync_state` DELETE still refused; a
  no-context read returns 0 rows; an empty context fails closed; Flyway history byte-identical and `validate`
  passing.

### Recorded deviations

- **Where the concurrency proofs ran.** The instruction asked for the real-PostgreSQL ownership proofs
  against the development database. They ran against the disposable `orqentra_rls_test` database, rebuilt
  V001→V039 with the operator grants, as `session_user = current_user = orqentra_api`, because
  `docs/09_TESTING_RULES.md` and the RLS rules forbid mutation-capable fixtures against development. The
  development database received the migration, the grants and **read-only** proofs (identity, privilege
  matrix, a refused `DELETE` on model state, a permitted rolled-back `DELETE` on claims).
- **Acquisition does not rewrite the losing row.** V038's claim acquisition always updates on conflict;
  Odoo's updates only a reclaimable row and classifies the rest with a read, so a re-scan that meets
  thousands of dispatched records (as O1b's H1 reconciliation will) produces no row writes.
- **Test seam.** `PostgresOdooSyncHistoryRepository.BeforeResetCommitForTesting` is public (the test
  project has no `InternalsVisibleTo`); only tests set it, to inject a failure between the reset's last
  statement and its commit.
- **Duplicate counter.** A record skipped as `InFlight` is still counted in `duplicates_skipped`, as
  before O1a; separating the two is not part of this slice.

### Evidence

- **V039 applied to real development once, through Flyway**: installed rank 17, checksum `-1710959514`,
  29 ms, success; a second `migrate` a no-op with the history byte-identical; `validate` passed. File
  SHA-256 `517ee6b78d9e1cacdd49f9a6e94a3245b2ad41607e8bd7a0013ad10027eb619a`; V038 unchanged at
  `c84e025f…d565`. Rehearsed first on a restored clone of development (backup SHA-256
  `f541f025…42c6`). Post-apply: 14 model-state rows all version 0, 110 claims all token NULL; indexes,
  policies and RLS flags unchanged; original-column data digests identical.
- **Direct `orqentra_api` login on development** (TCP password, no `SET ROLE`): not superuser;
  `odoo_model_sync_state` SELECT/INSERT/UPDATE yes, DELETE no — `DELETE` refused with *permission
  denied*; `odoo_synced_records` all four yes; `odoo_sync_run_models` SELECT/INSERT/UPDATE yes, DELETE no
  (after the grant correction); no-context reads return 0 rows.
- **Full `orqentra-api` with RLS active — 3294 total / 3256 passed / 0 failed / 38 skipped**, zero RLS
  skips; the 38 are the same four env-gated real-Vault suites as the S5 baseline (3202 / 3164 / 0 / 38).
- **Real PostgreSQL, `OdooStateOwnershipRlsTests` — 33 / 0 / 0** as `orqentra_api`: two first writers →
  one version-1 row; two readers of one version → one CAS winner; the version only moves forward; a reset
  invalidates a version already read and beats a writer that saw no row; a reset racing an advance, ten
  times, serializes to either order without ABA; `DELETE` refused on model state and allowed on claims;
  two claimers of an absent key and two stale reclaimers → one owner each; a fresh claim not reclaimed; a
  dispatched claim untouched; a failed claim reacquired with a new token; a stale token unable to mark
  either way; legacy NULL-token claims unmarkable, then reclaimed; terminal transitions clearing the token;
  reset deleting claims and writing the tombstone together, and an injected failure before commit leaving
  both exactly as they were; cross-tenant marks, acquisitions and state writes affecting nothing; another
  connector in the same organization isolated; and the nine `SaveModelRunsAsync` / `odoo_sync_run_models`
  tests listed under the grant correction above. All Tenancy real-PostgreSQL suites 339 / 0 / 0, including
  the updated `BackfillCutoverLiveRlsTests` (22), whose reset assertion now expects the tombstone.
- **Unit** — `OdooStateOwnershipTests` 21 / 0 (lease margin, a token per acquisition, fenced marks, legacy
  claims, stale owners, cancellation before and during dispatch, run finalization, backfill ownership),
  `OdooClaimLeaseCompositionTests` 2 / 0, `V039MigrationFreezeTests` 11 / 0 (including the
  `odoo_sync_run_models` grant shape); all Odoo-named test classes 533 / 0.
- **Non-vacuity: eleven code and grant probes, every one detected, each restored SHA-256 byte-identical
  (re-run after the grant correction with the same result), plus the `SELECT` revocation probe above** — the
  expected-version predicate removed from the CAS; the `claim_token` predicate removed from the marks; the
  lease removed; `DELETE` restored on model state in the grants file and re-applied to the disposable
  database; the reset split into two commits; the first writer falling back to an update; the tombstone
  not advancing the version; the unstarted-claim release removed; run finalization on an exception
  removed; backfill marking a claim it did not acquire; the orchestrator's during-dispatch cancellation
  catch disabled.
- **One probe initially reported NOT DETECTED and exposed a gap in the tests, not the code**: with the
  during-dispatch cancellation catch disabled, the in-memory store's own refusal of the cancelled token
  still kept the claim from being marked. The test now also runs against a store that ignores
  cancellation, so only the orchestrator's handling can pass it; the probe then detected.

**Status:** Item 11 **IN PROGRESS**. **O1a — Odoo State Ownership Foundation: IMPLEMENTED AND TESTED,
READY FOR FINAL REVIEW AND COMMIT.** **V039 APPLIED TO REAL DEVELOPMENT and FROZEN** (`517ee6b7…619a`).
Pre-existing `odoo_sync_run_models` grant defect: **CORRECTED IN O1a**. O1b —
paged extraction and H1 reconciliation: **NOT STARTED** (H1 approved, not active). O2–O6 NOT STARTED.
Connector Scheduler Identity: NOT STARTED. Item 12: NOT STARTED.
*(Superseded in part by Item 11, O1b: the extraction, cursor and status statements above describe the O1a
commit; paged extraction, the source watermark and H1 reconciliation are described in the next section.)*
*(Superseded in full by the Item 11 FINAL CLOSEOUT at the end of this document. The block above is the **O1a
checkpoint** and was accurate then: **O1 is now DONE AND PUSHED** (`a98c980` + `d09c962`), **O2–O6 are all
delivered**, and the head is **V040**, not V039. HISTORICAL — the head is now V041, applied 2026-09-30.)*

---

## Item 11, O1b — Odoo Paged Extraction, Source-Derived Cursor and H1 Reconciliation — IMPLEMENTED AND TESTED, PENDING REVIEW

The second subphase of Item 11's O1 (Odoo extraction correctness). O1a (local commit `a98c980`) made ownership of
Odoo's durable sync state provably safe; O1b makes what Sync and Backfill read correct. **O1a and O1b together
complete O1's implementation behaviour, but O1 is not done until both are reviewed, committed and pushed as
approved.** Item 11 is not complete. No migration: O1b uses the V039 schema unchanged.

> **SUPERSEDED — this paragraph describes the O1b checkpoint.** O1a and O1b were both reviewed, committed and
> pushed (`a98c980` + `d09c962`), so **O1 is DONE AND PUSHED** and **Item 11 is CLOSED**. The "no migration"
> statement remains true of O1b itself; the schema head has since moved to **V040** via O5.

**Deployment rule.** O1a must never be pushed or deployed without O1b. O1a's grant correction restored model-state
persistence, so under the pre-O1b extraction a real sync could have moved a capped, wall-clock cursor past records
it never read. O1b removes that path.

### The defect this closes

Before O1b each model was one `search_read` of 100 rows ordered `id desc`, filtered by `write_date >=` the wall-clock
`last_successful_sync_at` of the last successful run; Backfill read 500 rows the same way. Any model with more
changes than the cap silently skipped the rest, and a later cursor could step over them for good.

### The window

Each model reads ONE fixed source window per run. The lower bound is the source watermark minus 30 minutes
(inclusive), or none at all for full current-state reconciliation. The upper bound is probed from the source:
`search_read` with the lower bound, fields `id, write_date`, order `write_date desc, id desc`, limit 1. No row is a
successful zero-row window and invents no watermark. Otherwise the newest source second `S` gives the exclusive
cutoff `C = S + 1 s`. Orqentra's clock never defines either bound; rows changed while the scan runs land at or
beyond `C` and belong to a later window.

### Main pages and the single-second cohort

Main pages ask for `write_date >= L` (when there is a lower bound) and `write_date < C`, ordered
`write_date asc, id asc`, 200 rows, with no offset. Odoo displays `write_date` to the second but compares and orders by
the hidden microseconds, so:

- a **short page** is the tail: every row is processed and the window is complete;
- a **full page** ends in some second `F`: rows from earlier seconds are complete and are processed; rows of `F` are
  discarded there;
- **cohort mode** re-reads `F` by a strict id keyset — `write_date >= F`, `write_date < F + 1 s`, `id > lastId`,
  `id asc`, 200 rows — until a short page proves `F` exhausted, and the scan continues from `F + 1 s`.

No page offset, no cross-page id set and no persisted tie-breaker exist. Every response is validated against the
bounds, order and limit requested; a source that ignores them stops the model with a protocol error instead of
silently skipping rows. `records_fetched` counts each source row the logical scan processed once — the discarded
main-page rows of `F` are not counted.

### The source watermark

For an incremental model the cursor is `odoo_model_sync_state.last_seen_write_date`: Odoo's raw UTC `write_date`
string, exactly `yyyy-MM-dd HH:mm:ss`, never a normalized event time (event-time normalization, which a connector
timezone can affect, is a separate concern and is not consulted). `last_successful_sync_at` is informational only and
is never read as a cursor.

- **H1 — full current-state reconciliation** runs when the model has no state, a NULL watermark, or a watermark not in
  the approved shape (the malformed value is ignored with a safe warning and never echoed). The window has no
  `write_date` lower bound.
- **Scan progress and watermark progress are separate.** The scan continues past a record that did not finish, so
  later records still dispatch. The watermark may only advance to the newest CLOSED second — every row read — whose
  every row, and every row before it, reached a terminal claim. After the first non-terminal row it freezes for the
  rest of the run. Terminal means dispatched by this run, or already dispatched before it. Mapping failure, dispatch
  failure, `InFlight`, a claim database error, an unresolved mark and lost ownership not resolved to dispatched are
  not terminal. Odoo has no permanent-failure state, so a poison row holds the watermark: visible debt for O3.
- **Every advance uses the O1a primitives.** It is written after each page or completed cohort, with the version
  compare-and-set (a first write is the version-1 insert, with no fallback update), and adopts the returned version.
  On a lost compare-and-set the model STOPS — no blind retry, no overwrite. A reset tombstone therefore invalidates a
  running scan. A mid-run advance records status `partial_success`; the run's completion write records the final one.
- **State ownership is never reacquired.** A worker mutates `odoo_model_sync_state` only with the generation it owns:
  the version-1 insert for the absence it read, or the version its latest successful compare-and-set returned. Once a
  compare-and-set is lost, or a state write's outcome is unknown, ownership is gone for the rest of the run. The loser
  still records its per-model history (`partial_success` with progress, otherwise `skipped` with `contention`), but its
  completion write is **skipped**: it never re-reads the row, because the newer version it would find belongs to a
  worker that is still progressing. An owner's completion write uses its owned version with no fresh read; if that
  compare-and-set loses, it is logged as contention and not retried. This is structural: every per-model result must
  carry its ownership (a required field with no default), and the completion writer never reads the row — anything but
  an owned generation writes history only. So a replica that lost can never make the winner
  lose its next compare-and-set: **the winner finishes the window in the same run.** Every actual mutation still
  increments the version (O1a). Two replicas never regress the watermark, never leap it and never deliver a version
  twice; uncontrolled, they can still both stop early for a different reason — each can meet a record the other holds
  in flight, which holds the watermark by design — and the next run finishes the window.
- **H1 may span several runs.** Each run persists its safe prefix; the next resumes 30 minutes below it. A run that
  has not read its whole window with every row terminal never reports success.

**What H1 can and cannot recover.** It reconciles the current observable version of every active record still at
the source — including versions the capped sync never read, which dispatch now, while versions already dispatched
are absorbed by their claims. It cannot recreate overwritten intermediate versions, deleted records, records archived
out of `search_read`'s default `active_test`, or models outside the sync plan. No deletion or tombstone events are
inferred.

**The 30-minute overlap is a reconciliation heuristic.** It absorbs ordinary delayed visibility and replays within the
overlap, and the claims absorb the re-reads. It does not guarantee capture of a source transaction that becomes
visible more than 30 minutes behind a watermark already written, and no exactly-once or perfect-visibility claim is
made.

### Ceilings

Per model, per run: **200-row pages**, **250 pages** (main and cohort pages alike), a **10-minute budget** checked
between pages, and a **20,000-row single-second cohort ceiling**. A page or time ceiling persists the safe prefix and
ends the model `partial_success` with an explicit "incomplete, resumes" warning — never success. Exceeding the cohort
ceiling ends the model `failed` with an explicit reason, the watermark held before that second.

### Status, counters and health

Model status, first matching rule: cohort ceiling → `failed`; a source, probe, protocol, state-read or state-write
error → `partial_success` if authoritative progress occurred (a dispatch or a watermark advance), otherwise `failed`;
a lost compare-and-set → `partial_success` with progress, otherwise `skipped` with the new skip reason
`contention`; a page or time ceiling → `partial_success`; the whole window read with every row terminal (including zero
rows and all already dispatched) → `success`; other progress → `partial_success`; failed records without progress →
`failed`; only in-flight records → `skipped` (`contention`).

Run status: `success` only if every enabled model succeeded; `skipped` when every enabled model was skipped for
contention; `failed` when every non-skipped model failed and nothing was dispatched; `partial_success` otherwise. Models
without an adapter are not enabled. `RecordSuccessfulSyncAsync` now runs only for a `success` run — never for partial,
failed, skipped or cancelled runs — and claim contention, compare-and-set loss, database and ingest failures are never
recorded against the source. No page or record health writes exist.

`duplicates_skipped` counts only already-dispatched versions. A record held by another live worker is **not** a
duplicate: it is counted internally, reported through a warning, and holds the watermark. The public response shape is
unchanged; the vocabulary gained only the additive skip reason `contention`.

### Full-snapshot models

Models that intentionally have no incremental lower bound (`product.pricelist`, `product.pricelist.item`) are read as
complete paged windows with the same probe, pages and cohorts, and never write a source watermark. They read the
state row once at the start only to own the generation their completion write uses; if that read fails they still
sync, and write no completion state.

### Source client and JSON-2

`IOdooApiClient.FetchRecordsAsync` takes an explicit `order`, one of `write_date asc, id asc`,
`write_date desc, id desc`, `id asc` or `id desc`; anything else is refused before a request. XML-RPC (the
real-development protocol) and legacy JSON-RPC pass the domain, order and limit to `search_read` and are verified by
request-shape tests. **Paged extraction is not verified for `json2`**, so Sync and Backfill fail the model closed with
"paged extraction is not verified for the json2 API mode" before any source read, and the json2 client itself refuses
every order but its historical `id desc`. No capped fallback exists. No O2 concern (redirects, SSRF, timeouts, byte
caps, retries, PII) changed.

### Backfill paging

The fixed 500-row read is gone. Backfill pages its explicit range with the same scanner and ceilings:
`write_date >= floor(from)` for incremental models (full-snapshot models keep ignoring `from`, as their search domain
always did) and `write_date < floor(to) + 1 s`, which keeps `to` inclusive at the second Odoo displays; the upper edge is
probed from the source. `rebuild_missing_events` looks existing keys up **per page or cohort batch** through the
existing ClickHouse query, with the batch's own event-time span clipped to the requested range, so no set for the whole
range is ever held. Backfill never reads or writes the Sync watermark. Its claims stay dispatch-first: after a
successful dispatch it acquires with its own token and marks only a claim it acquired; `AlreadyDispatched` and another
worker's `InFlight` are left untouched; a failed dispatch fabricates nothing. Backfill and Sync may each deliver the same
version at least once; downstream dedup remains the secondary safety. A model that reached a ceiling reports
`partial_success` with a warning, and **the operation is never a silent success**: a model that could not be read, or
stopped early, keeps the overall status from `success` even with zero failed records.

### Cancellation and run finalization

Unchanged from O1a. Cancellation propagates; an owned claim whose dispatch never started is released under a fresh
bounded token; an in-flight dispatch leaves its claim for lease recovery; a watermark already persisted stays and none
is written while unwinding; the run is finalized under the fresh 10-second token with the status O1b computed. A hard
crash can still strand a `running` row.

### Recorded decisions and deviations

- **Cohort ceiling precedence.** §20's explicit rule ("model: failed") is applied even when progress occurred earlier in
  the run; the run status still reports `partial_success` when records were dispatched.
- **Rebuild-missing presence check, per page.** The per-page lookup window is the batch's event-time span clipped to the
  requested range, where it was the whole range. A present event for the same record and event type whose event-time
  day lies outside the batch's span is no longer seen, and that version is republished — an at-least-once duplicate
  absorbed by claims and downstream dedup.
- **Backfill boundaries and status.** `to` now includes its whole displayed second (sub-second rows in that second were
  previously excluded), and a failed or incomplete model no longer lets the operation report `success`.
- **Adapter search domains.** `IOdooModelSyncAdapter.BuildSearchDomain` is no longer called by Sync or Backfill; it is
  retained unchanged.
- **Test seams.** `OdooModelSyncOrchestrator` and `OdooBackfillExecutor` accept an optional `TimeProvider` and optional
  `OdooScanLimits`; production uses the system clock and the approved defaults, and a test pins the defaults. The
  backfill executor's constructor-dependency guard (`OperationalExecutionStructureTests`) now lists both, explicitly.
- **Legacy JSON-RPC** keeps paged extraction because it calls the same `search_read` with the same domain, order and
  limit; its request shape is proven by test, not against a live legacy instance.

### Not in O1b

O2–O6 (including redirect, SSRF, timeout, byte-cap, retry and PII work), a permanent-failure state for poison rows,
deletion or archive events, the known same-second same-event-type idempotency-key limitation, the connector-timezone
effect on event-time normalization, stale `running` row cleanup, Connector Scheduler Identity and Item 12.

### Evidence

- **Full `orqentra-api` with RLS active — 3395 total / 3357 passed / 0 failed / 38 skipped**,
  zero RLS skips; the skips are the four env-gated real-Vault suites.
- **Stateful mock source.** Every O1b test runs against a source that honours the AND domain, the four orders and the
  limit, hides the microseconds behind a second-precision `write_date`, hides archived records, logs every request and
  can be mutated between calls.
- **Sync (42 tests)**: 101, 200, 201 and 501 records; 450 records in one second with microseconds out of id order,
  visited by the id keyset; a 20,001-row second failing at the real 20,000 ceiling with the watermark held; H1 for a
  never-synced model, legacy `last_successful_sync_at` state and a malformed watermark; H1 dispatching the versions the
  capped sync missed while absorbing the rest; H1 spanning several runs to completion; overwritten, deleted and archived
  records not reconstructed; the inclusive 30-minute overlap; zero rows; all already dispatched; in-flight, dispatch-failure
  and mapping-failure records mid-page with later rows dispatching and the watermark held; the terminal prefix across
  pages; page and time ceilings (the budget by an injected clock); source mutation before and after a row is read; the
  cutoff second; the Odoo clock far ahead or behind; compare-and-set loss; a deterministic winner and loser (the loser
  records its history, performs no state mutation, and the winner's next compare-and-set on the version its previous one
  returned succeeds); a source failure after progress completing on the owned generation with no invented cursor; pure
  contention; a reset race whose tombstone status and version survive completion; cancellation;
  JSON-2 fail-closed; a full-snapshot pricelist; run status; health only for a successful run.
- **Backfill (13 tests)**: 501 records, a single-second cohort, page and cohort ceilings, per-page existing-key
  lookup inside the requested range, force_republish without ClickHouse, a dry run, never writing the Sync watermark,
  the inclusive `to` second, a full-snapshot model ignoring `from`, JSON-2 fail-closed, an unreadable model never
  reporting success, and Backfill racing Sync on one version (delivered at least once, marked only by the claim owner).
- **Primitives (32 tests)**: the watermark format, the closed terminal prefix, the scanner refusing responses that
  ignore limit, order, cutoff or keyset, source errors, the page ceiling counting cohort pages, and XML-RPC, legacy JSON-RPC
  and json2 order handling.
- **Real PostgreSQL, `orqentra_api`, RLS active (9 tests)**: the first watermark inserted at version 1 and each
  advance incrementing exactly the adopted version; a compare-and-set loss stopping the model with the competing state
  and its version intact and the loser's history row recorded; a reset invalidating a running scan, its tombstone status
  and version surviving the run's completion; a controlled race in which one replica loses its compare-and-set after
  real progress, records only its history, and the winner's next compare-and-set — on the version its own previous one
  returned — succeeds and finishes the same window in the same run (451 versions delivered once, every claim
  dispatched, no leap; repeated three times); two uncontrolled replicas with no duplicate delivery, no regression and
  no leap, completed by a following run; already-dispatched replay terminal while an in-flight record holds the watermark
  even though a later record dispatched; another tenant's sync and a raw cross-tenant update unable to touch this state;
  the same organization's other connector keeping its own watermark.
- **O1a regression**: `OdooStateOwnershipTests` (25), `OdooStateOwnershipRlsTests` (34) and `V039MigrationFreezeTests`
  (11) green — their `SaveModelRunsAsync` cases now pass explicit ownership, and a save racing a reset is proven never
  to adopt the tombstone; Odoo-named test classes 634 / 0; Tenancy real-PostgreSQL suites 349 / 0 / 0; the eleven O1a
  probes re-run and all detected.
- **No reacquisition path (structural)**: the run model's ownership is required, has no default and is not nullable
  (pinned by reflection); the completion writer contains no model-state read (pinned against its source); and on real
  PostgreSQL a run with `Lost` or no ownership writes its history while an existing generation stays untouched and an
  absent row is not created.
- **Non-vacuity: 22 probes, every one detected, each restored SHA-256 byte-identical** — a fixed 100-row read with no
  page loop; the main page's explicit order removed; the source cutoff removed; `last_successful_sync_at` read as the
  cursor again; the watermark advanced past non-terminal rows; H1 given a recent lower bound; the cohort id keyset
  removed; a page or time ceiling reported as success (Sync and Backfill); Backfill writing a Sync watermark; the
  compare-and-set stop disabled; `InFlight` treated as terminal; the cutoff without its extra second; json2 treated as
  verified; `InFlight` counted as a duplicate; the watermark regression guard removed; boundary-second rows processed
  from the main page without the cohort; a compare-and-set loser re-reading the latest version and performing the old
  completion write — once in the orchestrator, once in the repository (the controlled race fails: the winner's generation
  moved from 2 to 3); the null-ownership read-latest-then-advance fallback restored in the repository; the ownership
  field made optional and nullable again; and both together.

## Item 11, O2a — Odoo destination, redirect and SSRF boundary

**The problem.** Odoo is the connector whose destination IS tenant configuration, so "we built the URL
ourselves" was never true for it. Until O2a the named `"odoo"` HTTP client was never registered at all: every
Odoo call ran on HttpClient defaults — redirects followed up to 50 hops, cookies kept in a handler shared by
every tenant, the ambient proxy inherited — against any host a tenant typed, with no address policy at all.

**The boundary.** One dedicated named client, one guard handler, one decision:

- **`OdooOutboundOptions`** (`Connectors:Odoo:Outbound`) — operator-owned, application configuration only:
  `AllowedPrivateDestinations` and `AllowInsecureHttpForAllowedPrivateDestinations`. Empty and false by default,
  validated at startup so a malformed entry stops the service rather than silently authorizing or dropping a
  destination. No database table, no connector row field, no secret, nothing tenant-reachable.
  **Every entry is an EXACT ENDPOINT — host or address AND port**: `odoo.internal.acme.com:8069`,
  `odoo.internal.acme.com:443`, `10.20.30.40:8069`, `[fd00::15]:8069`. A portless entry is invalid configuration
  and is never read as "any port" or a scheme default: authorizing Odoo on one port must not authorize SSH,
  PostgreSQL, Redis or Vault on the same machine. `https://host` matches an entry of `host:443` because 443 is
  that URI's effective port; it does not match `host:8443`. No CIDR, no wildcard, no suffix or subdomain
  inheritance, no port fallback.
- **`OdooAddressRules`** — pure classification: public, private, or always denied. Loopback, unspecified,
  link-local (cloud metadata included), multicast, broadcast and non-IP families are always denied; RFC1918,
  CGNAT, IPv6 ULA and site-local are private. IPv4-mapped IPv6 is normalized before anything is decided.
- **`OdooProtectedDestinations`** — Orqentra's own dependencies, DERIVED from this service's configuration
  (PostgreSQL connection string, `Vault:Address`, ClickHouse URL, `Connectors:IngestBaseUrl`, `Odoo:IngestUrl`,
  the pipeline stage base URLs, the Kafka bootstrap list). It outranks the operator allowlist — these cannot be
  authorized even by an exact entry. Being derived, it covers what this service configures: `orqentra-api` holds
  no Redis or IAM endpoint, so those are not in the set. Tenant input still cannot reach them (they are private,
  and only an operator authorizes private), but an operator who names that exact host and port deliberately can.
- **`OdooDestinationPolicy`** — shape, then one resolution, then the strictest address class, then
  infrastructure, then the allowlist, then the scheme. It returns either a refusal CLASS or one pinned endpoint.
- **`OdooOutboundGuardHandler`** — on the `"odoo"` client, so test connection, discovery, sync, backfill and the
  scheduler all traverse it and no executor holds a bypass. A request that declares no destination is refused,
  as is one that wandered off its declared origin. Any 3xx is refused without reading or logging `Location`.
- **`OdooOutboundConnection.ConnectAsync`** — the socket dials the pinned address, so a second resolution cannot
  rebind the connection. The URI keeps its host name, so TLS validation is unchanged and stays at platform
  defaults.

**Save time.** The Odoo configuration provider now refuses a URL carrying userinfo — refused, not stripped —
alongside the existing scheme, path, query, fragment and canonical-form rules. Stored rows are never rewritten;
runtime judges them again and fails closed.

**What O2a deliberately does not do.** No response byte cap, no `ResponseHeadersRead`, no per-operation deadline,
no content-type enforcement, no broad `ex.Message` cleanup, no retry engine — O2b and O2c own those. No
migration, no grant, no schema, no persisted flag: V040 stays absent.

**Evidence.** 70 O2a tests over the real guard and real policy with only DNS and the socket faked: public
HTTPS reached and pinned; public HTTP refused; private refused, then allowed by exact operator entry, with port,
lookalike-host and subdomain cases; IPv6 ULA; IPv4-mapped allowlist entries; ten always-denied addresses refused
even when the host is allowlisted and insecure HTTP is on; IP literals classified with no resolution; mixed DNS
answers refused on the forbidden one; resolution failure and empty answers refused; rebinding proven against a
resolver that answers public then private; undeclared and off-origin requests refused; userinfo refused with
nothing echoed; five redirect statuses refused with the target receiving zero requests; Orqentra dependencies
refused by name and by address; exact-endpoint authorization — one authorized port never authorizing `:22`,
`:5432`, `:6379`, `:8200` or `:443` on the same host, the HTTPS default-port form, an IPv6 endpoint, plain HTTP
bound to its exact port, and a portless entry stopping the deployment; operator entry validation. Plus
composition tests that pin the registration
itself — redirects, cookies and proxy off, connect callback present, guard in the chain, TLS callback absent.

**Status (as at O2a):** superseded by the next section — O1 and O2a are pushed and O2b is implemented.

---

## Item 11, O2b — Odoo transport bounds: deadlines, byte ceilings and operation budgets

**The problem.** O2a decided WHERE Odoo may connect. It deliberately left HOW LONG a connection may run and HOW
MUCH it may return, and both were unbounded in practice:

- The ingest dispatch resolved the named client `"ingest"`, which **was never registered**. An unregistered name
  yields HttpClient's 100-second default, so O1's claim-lease arithmetic was sized against a bound nobody chose.
- Every source response was read with `ReadAsStringAsync` — no cap, no streaming. A hostile or broken Odoo could
  return gigabytes and the process would materialise them.
- XML-RPC responses were parsed with `XDocument.Parse`, which permits a DTD.
- O1's 10-minute model budget was checked only BETWEEN pages, so one page — or one record's dispatch — already in
  flight could run indefinitely. Discovery, which walks a 46-model catalogue, had no budget at all.

**One exchange, one deadline, one ceiling.** `OdooTransport` is the single path every Odoo request takes:

- **ONE linked `CancellationTokenSource` per exchange**, cancelled after the category deadline, covering DNS,
  connect, TLS, send, headers AND every byte of the body. Both named clients carry
  `HttpClient.Timeout = Timeout.InfiniteTimeSpan` because a second timer would race the first to classify the
  same stall — and because under `ResponseHeadersRead` that timeout stops governing at the headers anyway.
  **That was measured on this runtime, not assumed:** with a 2-second `HttpClient.Timeout` and
  `ResponseHeadersRead`, a stalled body was still being read twelve seconds later; with the same timeout and
  `ResponseContentRead` it was cancelled at 2.0 s; with an infinite timeout and a linked 2-second deadline it was
  cancelled at 2.0 s.
- **Deadlines by call category** (`OdooHttpDeadlines`): authentication 15 s, metadata 30 s, data page 60 s,
  ingest dispatch 15 s, and the whole discovery operation 5 minutes.
- **Byte ceilings by category** (`OdooResponseLimits`): authentication 256 KiB, metadata 4 MiB, data page 8 MiB,
  and an ingest-failure ceiling of 64 KiB that O2c later made DORMANT — see the O2c section: no Odoo caller asks
  for a dispatch response body any more, so that fourth ceiling now bounds nothing this connector reads. The
  three source ceilings are live. A declared over-limit `Content-Length` is refused before a byte is read; the
  stream is then read into at most cap + 1 bytes, so a chunked body that declares nothing — or a peer that lies
  about its length — is caught by what actually arrives. Exactly the cap is accepted; one byte more is not.
  Automatic decompression is off on both clients, so a ceiling is measured against the bytes on the wire.
- **Pooled memory, returned cleared.** A bounded body is a lease over a pooled array (`OdooBoundedBody`). The
  parser borrows it and the caller disposes it once it has projected what it needs; the array goes back to the
  pool with `clearArray: true` on every path — success, refusal and abandonment — because a response body holds
  tenant records, metadata and authentication answers, and the next renter must not find them.
- **Odoo's own ingest client** (`"odoo-ingest"`) — **AS BUILT BY O2b; RETIRED BY O4.** At the O2b checkpoint
  it carried an infinite timeout with redirects, cookies, proxy and decompression off. It existed separately
  because the shared `"connector-ingest"` client carried a 15-second `HttpClient.Timeout` that Business
  Central's dispatcher depended on, and that client was untouched. An accepted dispatch never read the
  response body; at the time of O2b a rejection was read under a 64 KiB diagnostic cap, and **O2c removed
  that read entirely** — every Odoo caller then left `failureBodyMaxBytes` at 0, so a rejection's body was
  never read either.
  *(Superseded: O3a moved the generic client to an infinite timeout with one dispatcher-owned 15-second
  deadline; O3b and O3c moved Backfill and Sync onto it; **O4 deleted this client and its registration**.
  The CURRENT inventory is `OdooOutboundClient` for hardened SOURCE-SIDE Odoo transport, plus the generic
  `"connector-ingest"` client that the framework dispatcher owns for event delivery.)*
- **XML is parsed with DTDs prohibited and no resolver.** Any doctype — an internal expansion as much as an
  external entity pointing at a file or a metadata address — fails closed, and reports as one fixed string
  rather than the parser's own text, which names the construct, the line and the column.

**Budgets bound work already in flight.** An enclosing budget is now a TOKEN as well as a check, linked to the
caller's, so the effective bound of every exchange under it is `min(category deadline, remaining budget)`:

- **Sync** — O1's 10-minute model budget covers the cutoff probe, every page, every cohort read and every ingest
  dispatch. A budget that ends a read reports exactly what O1 reports between pages: `partial_success`, the same
  warning, no source-health failure, and the terminal prefix already persisted stands.
- **Backfill** — the same budget over the probe, the pages and each republish.
- **Discovery** — a 5-minute operation budget over the whole catalogue walk. No model call is started after it
  expires, and a model that was never attempted is **omitted from the snapshot**, never recorded as unavailable:
  Orqentra running out of time is not a statement that the tenant's Odoo lacks the model. The snapshot is
  `partial` with one fixed message, it is still persisted (the write keeps the caller's token), and discovery
  writes no connector health at all — so a budget expiry cannot move a connector's health.

**Whose token fired decides what it means.** A caller's cancellation propagates untouched and is never reported
as a source failure. Our own deadline becomes a fixed-message `OdooTransportException`. An enclosing budget is
classified by the caller that owns it.

**And for a dispatch, WHAT CAN HAVE REACHED INGEST decides the claim** — a distinction the first O2b
implementation got wrong and this review corrected. Three outcomes, three transitions:

There are exactly two persisted outcomes, and naming them precisely matters because one of them is the
aggressive one:

- **MARKED FAILED** — the fenced update writes `status = 'failed'`, `dispatch_failed_at = NOW()` and
  `claim_token = NULL`. O1a's reclaim rule admits a failed row **without waiting for any lease**, so the next
  run may send the record again. It is a statement that the record was never delivered. (The pre-send release
  path performs this same write; it differs only in using a fresh bounded token, because the caller's is
  already cancelled.)
- **LEFT CLAIMED** — nothing is written. `status` stays `'claimed'`, the token stays this worker's,
  `claimed_at` is untouched, and only the 15-minute lease can free the row. The record is still COUNTED as
  failed in the run's totals; what is withheld is the claim.

| Outcome | What is known | Claim row |
|---------|---------------|-----------|
| **HTTP 202 Accepted** | ingest emits it only after its Kafka send resolved: the event IS enqueued | MARKED DISPATCHED (terminal, token cleared) |
| The caller or the model budget ends it BEFORE the send starts | nothing was transmitted | MARKED FAILED → reclaimable at once |
| `NameResolutionError` — the name never resolved | no destination socket existed | MARKED FAILED → reclaimable at once |
| `ConnectionError` **with a DIRECT `SocketException`** whose code is `ConnectionRefused` or `AddressNotAvailable` | a code that cannot occur once a connection exists: a RST to our SYN, or a local endpoint that could not be assigned | MARKED FAILED → reclaimable at once |
| **Any other HTTP status** — other 2xx, 3xx, every 4xx, every 5xx, anything unrecognised | an HTTP endpoint answered; WHICH endpoint, and whether the event was enqueued first, is unknown | LEFT CLAIMED → only the lease frees it |
| Everything else — our own 15-second deadline above all, and any other transport fault | AMBIGUOUS: a slow answer and a lost one are indistinguishable | LEFT CLAIMED → only the lease frees it |

**The bar is affirmative evidence that delivery was IMPOSSIBLE, and `HttpRequestError.ConnectionError` alone is
not it.** The enum is documented as a transport-level failure — broad enough to cover states this code cannot
distinguish — and a mapping that holds on one runtime is not a contract. Two things must agree before a record
is marked failed: the error kind AND a socket code that cannot occur once a connection exists, carried DIRECTLY.
That second half is what separates the two shapes .NET actually produces: a refused connect surfaces
`ConnectionError → SocketException(ConnectionRefused)`, while a connection lost after the request was written
arrives wrapped (`… → IOException → SocketException`), and the wrapped shape stays ambiguous whatever socket code
is buried inside it.

The whitelist is argued from the protocol, not from what a runtime returned in a probe. `ConnectionRefused` is a
RST answering our SYN: the connection never reached ESTABLISHED, and a reset of an established connection is a
different code. `AddressNotAvailable` is a LOCAL endpoint that could not be assigned, which fails before any
destination is contacted. **`HostUnreachable` and `NetworkUnreachable` were REMOVED during review**: they are
ICMP-derived and the socket API permits them on a send over an already-connected socket, so keeping them would
mean trusting the wrapper shape to rule out the post-send case — the very runtime-dependent reasoning this rule
exists to avoid. `SecureConnectionError` and `ProxyTunnelError` are likewise NOT proofs: a TLS fault is usually a
handshake but nothing guarantees it, and with `UseProxy = false` a proxy rule would be untested theory. Each
removal costs a delay, never a duplicate: those records wait one lease instead of retrying at once.

**EXACTLY 202 IS THE ACKNOWLEDGEMENT — and no HTTP status is a refusal.** `orqentra-ingest` declares
`@HttpCode(HttpStatus.ACCEPTED)` and returns only after `producer.send()` has resolved, so 202 is a positive
statement that the raw event was enqueued. That is the ONLY status the connector converts into a dispatched
claim: `IsSuccessStatusCode` is not used, because a 200, 201 or 204 would be somebody else's contract.

**THE RULE IS THE CONNECTOR'S, NOT ONE PATH'S.** Every Odoo → ingest dispatch obeys it: the sync orchestrator,
BACKFILL's republish, and the dead mock-sync path. Backfill matters most of the three. It dispatches WITHOUT a
prior claim and records one only afterwards, so its success write — `RecordRepublishedAsync`: acquire a fresh
claim, then mark it dispatched — produces a TERMINAL row, the one state O1 never reclaims. A 200 from an
intermediary would therefore close a record whose delivery was never proven. On any non-202 answer backfill now
writes nothing at all: the record is counted as failed, carries a bounded diagnostic, and stays republishable.
Generic 2xx checks remain only where they belong — on Odoo's OWN responses, since Odoo is a third-party server
with no 202 contract.

A generic `4xx = rejected before enqueue` / `5xx = enqueue failed` split is deliberately NOT implemented. The
ingest address is operator configuration and may traverse a gateway that synthesises or rewrites a status, so a
received code proves only that SOME endpoint answered — not what ingest did. And ingest wraps its producer in no
try/catch: a rejected `send()` surfaces as a 500 without proving the broker refused the batch, because a request
timeout can follow a successful write. Neither direction is evidence, so every non-202 leaves the claim row
untouched and the lease decides when the record is tried again.

A timeout is not evidence of non-delivery either. Marking such a record failed would write a fact Orqentra does
not have and make it immediately re-dispatchable — and duplicate suppression downstream is `orqentra-validate`'s
one-hour Redis `SETNX` window, which is a mitigation, not an exactly-once guarantee. O1a's rule governs: a fenced
claim is never marked on a guess.

**The lease arithmetic gets tighter, not looser.** `OdooClaimLease.AssumedIngestTimeout` is now the explicit
Ingest deadline (15 s) instead of the accidental 100 s, so `MaxExpectedRecordOwnership` falls from 205 s to 120 s
against an unchanged 15-minute lease: `900 ≥ 3 × 120` with far more margin than before.

**What O2b deliberately does not do.** No content-type enforcement, no retry or backoff engine, no circuit
breaker, no request-size cap, no broad `ex.Message` cleanup beyond the strings O2b itself introduces, and no
operator-configurable bound — a ceiling somebody can raise from configuration is not a ceiling. The deadlines and
limits are injected only so tests can drive millisecond and byte-sized values through the real production path.
O2c owns the remaining error surface. No migration, no grant, no schema, no persisted flag: V040 stays absent.

**Evidence.** 94 new tests — 25 in `OdooTransportBoundsTests`, 62 in `OdooOperationBudgetTests`, 7 added to
`OdooOutboundCompositionTests` — plus two lease-bound tests rewritten to the explicit deadline, two
executor-shape tests updated for the injected bounds, and five O1 tests rewritten because this slice changes
what a non-202 answer means, measured against a clean `a9b9580` worktree by test discovery
(3408 → 3502 cases, +94, nothing removed): the deadline matrix per category measured where the deadline is applied rather than
inferred from a method's duration; a body that stalls after its headers (the measured gap) ended at its deadline;
caller cancellation never classified as a source timeout; declared-length refusal proven by a body that was never
read; chunked over-cap refusal; the cap exact at 63/64/65 bytes; pooled buffers proven returned AND zeroed on
success, refusal and abandonment; ingest success bodies never read, rejections bounded, ingest timeouts and
enclosing budgets separated; XML doctypes refused with nothing resolved and no parser text leaked; oversize pages
refused in all three dialects; the discovery budget partial, omitting, persisted and never triggered by a
cancelled caller, which persists nothing;
the dispatch-claim classification, fourteen shapes over the exact exceptions .NET raises plus three
against the real runtime — a loopback port nothing listens on marks the record failed, while a peer that READS
the whole request and then resets or closes leaves the row claimed; seventeen HTTP statuses proving that only
202 writes a dispatched claim and every other answer writes nothing at all, and ten more proving the same for
backfill's terminal republish write; the per-call clamp proven by one model slower than the whole budget; sync and backfill budgets
proven over both a stalled read and a stalled dispatch, including the claim left owned when delivery is
ambiguous; composition tests pinning both clients and the untouched `"connector-ingest"` bound; and a structural
test refusing any Odoo source file that names an HTTP client by literal. Every test ends inside a safety window
that FAILS rather than letting the suite hang. 44 probes — one per guarantee, each restored byte-identically
and verified by SHA-256 — were all detected by their named test, thirteen of them aimed squarely at the claim
classification: a broad `ConnectionError`, a nested socket error accepted as direct, `ConnectionReset`,
`HostUnreachable`, `SecureConnectionError` or `ProxyTunnelError` restored as proofs, `IsSuccessStatusCode`
restored as the acknowledgement in sync AND in backfill, a non-202 recording a dispatch in either path, a
generic 4xx or 5xx special case reintroduced, and the backfill success fixture set back to 200.

### Item 11, O2c — the Odoo error surface

**The problem was not a few log statements.** A single helper, `BuildDiagnosticError(url, xmlRpcError,
json2Error)`, built `"Cannot connect to Odoo at {url}. XML-RPC: {vendor} JSON-2: {vendor}"` and sent it to the
Test Connection response, to `connectors.last_error` — which the dashboard renders in a tooltip — and, through
its only other caller, to `odoo_sync_runs.error_message` and the sync result. `OdooXmlRpcClient` threw with the
ENTIRE vendor `faultString`, bounded only by O2b's 4 MiB metadata ceiling, and that string became the
authentication error and the per-model `access_error` persisted inside a discovery snapshot's `sync_plan` JSONB.
Backfill interpolated the resolve error into an `InvalidOperationException`, which `GlobalExceptionFilter` maps
to **409 CONFLICT with the message verbatim** — publishing the tenant's Odoo URL and two vendor strings as an
HTTP response body. Backfill also put Orqentra's own ingest response body into the returned error and a log
line. Discovery's `warnings[]` array was a fourth public sink carrying the same vendor text as `error`.

**What the audit CLEARED, and it matters.** The API key never reached a log, a message or a response: it exists
only as a request credential. No Odoo log template named a URL, database, username or credential reference. The
model adapters use `TryParse` and are contractually non-throwing, so no source record reached an error string.
JSON-2 and legacy JSON-RPC already classified HTTP failures by status alone. Read-only measurement of the
development database found **zero** URL-shaped and **zero** traceback-shaped values in any historical error
column, and the gitignored local logs contained no Odoo-shaped error line — so there was future leakage to
prevent and no historical exposure to remediate.

**`OdooFailureKind` + `OdooFailureMessages` + `OdooFailure`.** Fifteen kinds, each with a current producer:
`CredentialMissing`, `AuthenticationRejected`, `AccessDenied`, `ModelAccessDenied`, `ModelNotAvailable`,
`SourceUnreachable`, `SourceTimedOut`, `SourceRequestRefused`, `ResponseTooLarge`, `ResponseMalformed`,
`DestinationRefused`, `IngestNotAcknowledged`, `MappingFailed`, `StateWriteFailed`, `Unclassified`. The catalog
DELEGATES rather than duplicates: O2b's transport text and O2a's six refusal texts are already fixed and already
correct, so the kinds that mean those facts resolve to those constants. `OdooFailure` is a CLASS and not a
record — a record's `with { Message = … }` would be the escape hatch the type exists to remove — with a private
constructor, no `Details` field, no metadata dictionary, no status property, and no factory that accepts a
string.

**THE WHOLE MODEL IS `internal`.** `OdooFailureKind`, `OdooFailureMessages`, `OdooFailure` and
`OdooXmlRpcFaultClass` are assembly-private: no assembly outside `OrqentraApi` consumes them, and a NAMESPACE IS
NOT AN ACCESSIBILITY BOUNDARY, so being used from both `Connectors.Odoo` and `Connectors.Odoo.Outbound` never
required `public`. `OdooXmlRpcFaultException` keeps the public type visibility it had before O2c — callers may
catch it, and narrowing that is a compatibility change beyond this slice — but its constructor and its
classification property are internal, so O2c adds **no public C# surface at all**. The test assembly reaches the
catalog by reflection; this repository has no `InternalsVisibleTo` and O2c does not add one, because "the test
project cannot see it" is a fact about the test project, not a reason to widen a production assembly. Three
permanent tests enforce this, including one that scans every EXPORTED type in the assembly for a public or
protected signature mentioning an internal classification type.

**The classification happens where the detail arrives.** `CheckForFault` reads the `faultString` once, decides
between `ModelNotFound`, `AccessDenied` and `Unclassified`, and throws with the CLASS: `OdooXmlRpcFaultException`
no longer has a constructor a fault string could be passed to. Legacy JSON-RPC does not read `error.message` at
all — the PRESENCE of the error member is the whole classification — and still never touches `data` or `debug`.
`BuildDiagnosticError` is deleted; `AuthFailureMessage(xmlRpcError, json2Error)` replaces it and CHOOSES the
more specific of two fixed sentences rather than concatenating, with no `url` parameter, so the leak is
unexpressible rather than merely absent.

**Backfill's ingest body is not read** — and neither is any other Odoo dispatch's. **AT THE O2c CHECKPOINT**
all three Odoo callers of `SendIngestAsync` (the sync orchestrator, backfill, and the unreachable mock path)
left `failureBodyMaxBytes` at its default of 0, so the transport returned the status and nothing else, and
backfill no longer took `OdooResponseLimits` at all. **O2b's 64 KiB ingest-failure ceiling was therefore
DORMANT for Odoo**: it still existed in `OdooResponseLimits.Default` and bounded nothing, because zero bytes
of a dispatch response were read anywhere in this connector. `OdooTransportMessages.IngestResponseTooLarge`
was removed for the same reason — nothing could produce it. The status survives as a structured log integer
because it is the input the exact-202 rule is decided from. The sentence says "did not acknowledge", never
"failed to send": O2b proved a received answer cannot establish non-delivery.

> **SUPERSEDED — AND THE PRIVACY GUARANTEE SURVIVED THE MOVE.** Those three call sites are gone: O3b and O3c
> moved the reachable Backfill and Sync dispatches onto the generic dispatcher, and **O4 deleted
> `SendIngestAsync` itself** together with the unreachable mock path. The rule did not leave with them — the
> generic dispatcher reads **zero** bytes of a dispatch response, so no Odoo dispatch body is read today
> either. `OdooTransport.SendAsync` survives for SOURCE-SIDE exchanges and keeps its own bounded-read rules.

**Seven exception-object log sites, ALL SEVEN converted.** Six were unbounded `catch (Exception)` blocks over
audit writes, a Vault existence check, a repository enumeration and the scheduler's whole per-connector
execution. The Vault one is the sharpest: `VaultSharpClient` wraps a `VaultApiException` as its INNER, and
`ex.ToString()` prints inner exceptions, so the Vault API's own error text would have reached the log through the
object even though the template was clean.

The seventh — `OdooLegacyAdoptionService`'s narrowly-typed `catch (CredentialReferenceException)` — was first
proposed as a keeper, on the ground that the type has one producer whose every throw is fixed text or an approved
environment segment. **The pre-commit review rejected that proof and was right.** `CredentialReferenceException`
exposes `(string)` and `(string, Exception)` constructors, so arbitrary caller text and an arbitrary inner
exception are structurally possible; "every throw site is safe today" is a convention a future constructor call
breaks silently, while "there is no exception object in the call" is a property. **The Odoo connector now logs
zero exception objects**, and the rule in `docs/08_SECURITY_RULES.md` records what a proof would have had to
look like.

**What O2c deliberately does not do.** No public JSON field, no DTO shape change, no new error code, no OpenAPI
change, no HTTP status change — the backfill authentication failure still throws `InvalidOperationException` and
still answers 409, with a fixed message. No `GlobalExceptionFilter` change: its `ioe.Message` / `ae.Message` /
`knfe.Message` pass-through is a PLATFORM-WIDE exposure and stays **Item 12 debt**, closed at the Odoo end by
Odoo no longer throwing anything unsafe into it. No generic framework abstraction, no Business Central change,
no frontend change — the dashboard already branches on status fields and renders message fields, so shorter
sentences need no edit. No migration, grant, schema or RLS change: **V040 stays absent.** No historical row is
modified.

**Evidence.** 31 new tests in `OdooErrorSurfacePrivacyTests`, plus four fixture assertions inverted because they
pinned the leaky behaviour and one executor-shape test updated for the removed dependency. Sentinels for the API
key, URL, host, database, username, PII, a traceback-shaped vendor fault, the internal ingest destination and
the credential-reference prefix are injected through XML-RPC faults, legacy JSON-RPC error objects, a malformed
JSON document, auto-detect failure, a per-model discovery failure, a non-acknowledged backfill dispatch and the
backfill authentication throw — and asserted absent from results, persisted health, snapshot errors, per-model
`access_error`, discovery warnings, the serialized sync plan, backfill model errors, the exception that becomes
a 409, and every channel of a captured log record including the exception object.

TWO OF THEM ASSERT AT THE DURABLE WRITE BOUNDARY, which the pre-commit review required and the first
implementation lacked: a REAL `OdooXmlRpcClient` parses a REAL fault document carrying a traceback-shaped
sentinel, the REAL `OdooSyncExecutor` and the REAL `OdooModelSyncOrchestrator` run it to completion, and the
assertions read the exact values handed to `FinishRunAsync` and `SaveModelRunsAsync` — the values that become
`odoo_sync_runs.error_message` and `odoo_sync_run_models.error`. A client result asserted before the repository
call would not have proven the durable column.

The backfill body test answers with a stream that THROWS when read, so non-collection is proven rather than
described; the XML-RPC request test first proves the API key genuinely IS in the request document before proving
no failure sink shows it. 16 probes
— raw `ex.Message` back in a log, the exception object back on the scheduler's catch, the faultString back in an
auth result and in a model probe, the same faultString driven into each of the two DURABLE columns, the 64 KiB
diagnostic body restored, the URL-bearing diagnostic restored, the configuration logged, the credential
reference surfaced, a parser exception message surfaced, the internal ingest destination named, the API key
logged, the exception object restored on the adoption log, the classification made public again, and the
closed fault class exposed through a public constructor — were all DETECTED by their named test and restored
byte-identically by SHA-256.

**Status:** Item 11 **IN PROGRESS**. **O1 — DONE AND PUSHED** (`a98c980` + `d09c962`). **O2a — Odoo destination,
redirect and SSRF boundary: DONE AND PUSHED** (`a9b9580`). **O2b — Odoo transport bounds: DONE AND PUSHED**
(`6aea5be` + `624fd08` + `7a07912`). **O2c — Odoo privacy and error surface: IMPLEMENTED AND TESTED, PENDING
REVIEW.** V039 APPLIED + FROZEN; no new migration (V040 absent, not reserved). O3–O6 NOT STARTED. Connector
Scheduler Identity: NOT STARTED. Item 12: NOT STARTED — and it now owns the `GlobalExceptionFilter` message
pass-through and the question of a source-neutral safe-failure contract.

> **SUPERSEDED — this is the O2c checkpoint status, accurate on 2026-09-20.** O2c was reviewed and pushed
> (`7434af4`), and O3, O4, O5 and the RequiredEventTypes closure have all since been delivered and pushed.
> **V040 is no longer "absent, not reserved" — it is APPLIED and FROZEN**, and it is the real-development
> head. Connector Scheduler Identity remains NOT STARTED. *(Item 12 was NOT STARTED at that time; it has
> since been delivered and is CLOSED — see **Item 12 — FINAL CLOSEOUT (S6)**.)* The authoritative Item 11
> status is the **Item 11 — FINAL CLOSEOUT** section near the end of this document.


### RequiredEventTypes (Item 11 closure) — ODOO'S NULL IS THE CORRECT DECLARATION

> **STATUS: CLOSED, TEST-ONLY. No production, API, database, grant, frontend or contract behaviour changed.**
> Odoo's `RequiredEventTypes` remains **null**, deliberately. The closure pinned Odoo's emitted vocabulary
> from real mapper behaviour and recorded the decision; it added no declaration and no constants class.

**WHAT `RequiredEventTypes` ACTUALLY IS.** `ConnectorAdapterDescriptor.RequiredEventTypes` is
**adapter-global, compile-time, minimum-set** metadata: the event families an adapter's own execution emits,
which a registration must therefore declare. It is compared **ordinally**, it is a MINIMUM and not a
whitelist (extra declarations are accepted), and **null or empty means UNCHECKED**. It is consumed at exactly
two places, both registration-time — `ConnectorService` on CREATE, and on UPDATE only when the request
carries `event_type_definitions`. There is no execution, dispatch or ingest consumption.

**WHY BUSINESS CENTRAL CAN DECLARE ONE.** Its emitted vocabulary is fixed for every tenant: two approved v1
streams, one event family each, both named once in `BusinessCentralEventTypes` and read by both the
descriptor and `BusinessCentralEventMapper`. One definition, two consumers, so drift is impossible.

**WHY ODOO INTENTIONALLY DECLARES NONE.** Odoo's emitted set is **not adapter-global — it is
discovery/module-gated per connector**. Adapters are registered globally but activated only when a tenant's
discovery sync plan marks the model available and recommended (`SyncEnabledRecommended`), so a tenant without
the Helpdesk module never emits `helpdesk_ticket_snapshot` and one without MRP never emits
`manufacturing_order_done`. `RequiredEventTypes` has no per-tenant dimension and cannot express that.
**Declaring all thirty-two as required would refuse valid Odoo tenants at registration** — and would refuse
every Odoo registration that exists today, since the local-development seed declares an empty array and the
shared registration fixture declares a single type Odoo never emits. Null means unchecked, and unchecked is
the correct answer here, not a missing one.

**WHAT WAS ACTUALLY MISSING, AND IS NOW FIXED.** Not the declaration — the vocabulary. Odoo emits **32
distinct event-type identifiers**, every one a fixed literal in `OdooModelAdapters`, reaching the wire as
`payload._source_event_type` (the raw ingest contract has no `event_type` field, so the type travels inside
the payload). **Thirty of those thirty-two were pinned by no test at all**, while
`ClickHouseEventRepository` projects that field as `event_type` — so a rename would have silently
re-identified every event of that family. `OdooEmittedEventTypeVocabularyTests` now pins it from BEHAVIOUR:
it resolves the real adapters through `OdooAdapterRegistry`, calls the real `MapRecord`, and compares the
observed set against a **test-owned** approved vocabulary. Nothing parses source text, and no second
production declaration was created — which is the point, since a second declaration is exactly the thing
that can drift.

| | |
|---|---|
| Production adapters (`OdooAdapterRegistry.All`) | **19**, count asserted |
| Conditional adapters | **9** |
| Conditional branch cases | **24** |
| Single-family adapters | **10** |
| Total mapping invocations | **34** |
| Distinct emitted event types | **32** |

The arithmetic closes exactly and is asserted: the 24 branch cases yield 23 distinct types (both `crm.lead`
truthy paths yield `opportunity_snapshot`), the 10 single-family adapters yield 9 (`product.template` and
`product.product` share `product_snapshot`), and the groups do not overlap — 23 + 9 = 32.

**TWO FACTS, BECAUSE SET EQUALITY IS NOT ENOUGH.** `OdooAdapters_EmitOnlyTheApprovedEventTypeVocabulary`
compares ordinal-sorted sequences, so addition, removal, rename and case change all fail; it also asserts the
registry count and that the case table covers the registry's model names in both directions, so an adapter
that silently stops being enumerated fails rather than shrinking the observed set unnoticed.
`EachConditionalOdooAdapter_MapsItsDocumentedBranchToItsOwnEventType` re-checks all 24 branches one at a
time. **A probe proved the second Fact is not decorative:** transposing the `sale.order` `"cancel"` and
`"sale"` arms leaves the emitted SET unchanged — the vocabulary Fact **PASSED** — while every cancelled order
was reported as confirmed, which only the per-branch Fact caught.

**THE DECISION ITSELF IS GUARDED WHERE IT ALREADY WAS.**
`BusinessCentralRegistrationTests.Odoo_DeclaresNoRequiredEventTypes_SoItsDeclarationsStayUnchecked` asserts
the null and proves CREATE and UPDATE stay unchecked. It needed no amendment, and a probe that added a
non-empty `RequiredEventTypes` to Odoo's descriptor failed it specifically on the null.

**DELIBERATELY NOT DONE.** No `OdooEventTypes` production constants class — with no second declaration there
is nothing to keep in sync, and adding one would create the drift risk this closure exists to avoid. **No
generic runtime consumption of `event_type_definitions` was added**: it is still persisted, validated only
for non-emptiness and non-blank types at registration, and read by **no** execution path.
**Validate-side/global rejection of undeclared event types remains separate debt** — `orqentra-validate` and
`orqentra-ingest` have no event-type handling and no connector-metadata access, exactly as
`contracts/connector-contract.schema.json` already states. Ingest authentication remains HIGH-PRIORITY
**Item 12** debt and is untouched.

> **SUPERSEDED in part (event-type catalog, Slice 1):** the "no `OdooEventTypes` production constants class"
> IMPLEMENTATION CHOICE is superseded; its INVARIANT is not. Runtime event-type enforcement needs a production
> catalog a registration can be checked against, so `OdooEventTypes` now exists — as the ONE production source,
> not a second copy: every Odoo mapper branch selects an entry from it, and `BuildBaseEvent` reads the
> identifier, category, subcategory and severity from the selected entry. There is still exactly one production
> declaration of the vocabulary, and the vocabulary test still never reads it. Odoo's `RequiredEventTypes`
> remains **null**; the catalog is what an Odoo registration MAY declare, never what it must. The guarding test
> is now `Odoo_DeclaresNoRequiredEventTypes_SoAnySubsetOfItsCatalogIsAccepted`. See **Event-type catalog —
> adapter declarable catalog and registration truthfulness (Slice 1)** at the end of this document.

**Evidence.** Odoo **997 / 997 / 0 failed / 0 skipped**, Business Central **694 / 694 / 0 / 0**, full API
**3765 / 3727 / 0 failed / 38 established Vault-gated skipped**; discovered-case delta **+2**. **5 semantic
probes across 5 valid mutation executions, all DETECTED**, every production mutation restored byte-exact and
re-verified by SHA-256. **Production diff ZERO.** No migration: V040 stays applied and frozen, and no V041
exists.


---

## Item 11 — FINAL CLOSEOUT (O6) — HARDEN ODOO AS REFERENCE CONNECTOR

> **ITEM 11 IS DONE / CLOSED.** This section is the authoritative current status for Item 11. Every earlier
> "Status:" block in this document is a **checkpoint** — true when written, superseded here. Where an older
> block says Item 11 is in progress, or that some slice is pending review, or that V040 is absent, read this
> section instead.

### Delivered slices

| Slice | Purpose | Commit(s) | Status |
|---|---|---|---|
| **O1** | Extraction correctness: state ownership fencing, paged extraction, source-derived cursor | `a98c980` + `d09c962` | **DONE + PUSHED** |
| **O2** | Outbound security and privacy: destination/SSRF boundary (O2a), transport bounds (O2b), error-surface privacy (O2c) | `a9b9580`, `6aea5be` + `624fd08` + `7a07912`, `7434af4` | **DONE + PUSHED** |
| **O3** | Convergence onto the generic connector → ingest dispatcher: contract (O3a), Backfill (O3b), Sync (O3c) | `30a1aad` + `c1b31f5`, `f8f8abc`, `0c45838` | **DONE + PUSHED** |
| **O4** | Retirement of the legacy Odoo-specific ingest transport and its registration | `5ab8373` | **DONE + PUSHED** |
| **O5** | Odoo RLS policy normalisation — **V040** | `899a927` | **DONE + PUSHED** |
| **RequiredEventTypes** | Odoo's null proven correct; emitted vocabulary behaviour-pinned | `1ab8c88` | **DONE + PUSHED** |
| **O6** | Final verification and documentation closeout | *this section* | **CLOSEOUT** |

### Current truth *(HISTORICAL — as of the Item 11 closeout, 2026-09-24; real development is now at V041)*

**Real development runs Flyway head V040.** `V040__odoo_rls_policy_normalisation.sql` is **APPLIED AND FROZEN
FOREVER** — SHA-256 `b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`, Flyway checksum
`1477635714`, exactly one successful history row. **V041 is ABSENT**, on disk and in history; any future
correction is V041 or higher and never an edit to V040. V038 and V039 remain frozen applied history beneath it.

**No Item 11 functional work remains.** O6 changed no production code, no test source, no migration, no grant
script, no API route, no contract and no frontend file.

**Odoo's `RequiredEventTypes` is intentionally NULL, and that is the correct declaration.** It is
adapter-global, compile-time, minimum-set metadata; Odoo's active event families are **discovery/module-gated
per connector**, so requiring all thirty-two would reject valid Odoo tenants. Business Central is the only
production adapter that declares a required set, because its vocabulary is fixed for every tenant.

**Odoo's emitted vocabulary is behaviour-pinned** — thirty-two identifiers, proven by calling the real mappers
through the real adapter registry, never by parsing source text.

**No generic `event_type_definitions` runtime engine was added.** That field is still persisted, validated at
registration only, and read by **no** execution path. Global validate-side rejection of undeclared event types
remains separate debt. **No Item 12 functionality was pulled backward.**

### Closing evidence

Migration **11 / 11**; Odoo **997 / 997 / 0 failed / 0 skipped**; Business Central **694 / 694 / 0 / 0**;
Tenancy/RLS **350 / 350 / 0 / 0**; RequiredEventTypes focused **2 / 2**; full API **3765 total / 3727 passed /
0 failed / 38 established Vault-gated skipped**, with **zero** mandatory PostgreSQL/RLS skips — measured under
the authoritative RLS harness against the disposable database as the restricted `orqentra_api` role. Mutation
evidence: O5 **6 semantic / 7 valid executions**, RequiredEventTypes **5 semantic / 5 valid executions**, all
DETECTED and all restored byte-exact.

### Carried debt — named, owned, and deliberately NOT closed here

| Debt | Item 11 blocker? | Owner |
|---|---|---|
| **`orqentra-ingest` authentication** | No | **HIGH-PRIORITY Item 12** security / tenant-isolation debt |
| `GlobalExceptionFilter` generic message pass-through | No | Item 12 / platform |
| `default(ConnectorDispatchResult)` | No | Latent generic hardening candidate; consumers already require the closed `Accepted` + `Acknowledged` pair |
| Connector Scheduler Identity / cross-tenant enumeration | No | Separate future frontier; the enumeration fence remains **shut** (`ListAllEnabledBySourceSystemAsync` throws) |
| Generic `event_type_definitions` consumption / enforcement | No | Future / Item 12 platform debt |
| Generic `ues_mapping` consumption | No | Future debt |
| `retry_policy` consumption | No | Future debt (no retry or resilience handler exists on the dispatcher, deliberately) |
| `rate_limit_policy` consumption | No | Future debt |
| `OdooTransportMessages.IngestTimedOut` residual | No | Residual cleanup debt recorded at O4 |

None of these was promoted into O6, and none is required for Item 11 closure.

### Next

**Next major roadmap item: ITEM 12.** Its sequencing is not defined here; the one already-documented
high-priority Item 12 debt is **`orqentra-ingest` authentication**. Item 12 is **NOT STARTED**.

> **SUPERSEDED — Item 12 has STARTED.** The ingest-authentication sequence is S1a/S1b (IAM service-token
> issuance and API audience/principal enforcement), S2 (the `orqentra_ingest` grant model), S3a (the
> ingest service-token verifier) and S3b (the tenant-scoped connector binding) — all pushed — and S4,
> below. Ingest authentication is still **not enforced**: that is S5.

> **SUPERSEDED AGAIN — Item 12 is DONE / CLOSED.** S4, S5a and S5b were delivered and pushed, the real-
> development cutover ran on 2026-09-29, and ingest authentication is **enforced**. See **Item 12 — FINAL
> CLOSEOUT (S6)** at the end of this document.

---

## Item 12, S4 — dispatcher authentication FOUNDATION (built, NOT wired)

> **SUPERSEDED BY S5a (`74f2030`):** the S4 provider is registered and the dispatcher sends
> `Authorization: Bearer` on every dispatch. The "unchanged / nothing registers" statements below describe
> the S4 commit (`f941b3a`) only.

The generic connector → ingest dispatcher is still the ONE place a raw event leaves `orqentra-api`
(Odoo Sync, Odoo Backfill and Business Central Sync all go through `IConnectorRawEventDispatcher`), and
therefore the one place a bearer token will be attached — with no connector-specific authentication
code, now or later.

S4 builds what S5 will attach there: `CachingIngestServiceTokenProvider` over `IamServiceTokenClient`
(`Connectors/Framework/Dispatch/IngestAuthentication/`). **`ConnectorRawEventDispatcher` is unchanged:
it takes no provider and sends no `Authorization` header**, and nothing registers the S4 types. Odoo
and Business Central call sites are untouched. The dispatcher's 15-second deadline, its delivery
certainty model, `ConnectorDispatchResult` and the Odoo claim lease are all unchanged in S4.

When S5 wires it, token acquisition happens BEFORE `SendAsync` is entered and inside the existing
15-second deadline, so every acquisition failure is structurally `DefinitelyNotSent` and a claim-owning
caller sees exactly the pairs it already understands (see `docs/08_SECURITY_RULES.md`).

---

## Item 12, S5a — the dispatcher authenticates (code complete, activated by S5b)

`ConnectorRawEventDispatcher` now takes `IIngestServiceTokenProvider` and sends
`Authorization: Bearer <service token>` on every dispatch — the ONE generic place; no Odoo or Business
Central file holds a token, a client or an IAM address, which a permanent source fence pins. The token is
requested for the event's TRUSTED `OrganizationId` inside the existing 15-second deadline, before the
request is built. Exactly one token and one POST per dispatch; an ingest 401 or 403 is an answer, never a
reason to fetch another token and resend.

**What each caller now sees before the send.** A transient acquisition failure, or the deadline expiring
during acquisition, is `TransientFailed + DefinitelyNotSent` — Odoo Sync RELEASES its claim on it (the
pair it always released on; nothing was sent). Every other acquisition failure is the new, parameterless
`ConnectorDispatchResult.ProtocolFailedBeforeSend()` (`ProtocolFailed + DefinitelyNotSent`, frozen D5):
Odoo Sync RETAINS its claim for the lease (its release predicate reads both fields), Business Central
aborts the run exactly as for `ProtocolFailed`, and Odoo Backfill writes nothing. Caller cancellation is the
typed cancellation carrying `DefinitelyNotSent`. **After** the send, every non-202 keeps its existing
conservative classification; exactly 202 is `Accepted + Acknowledged`. No Odoo or Business Central
behaviour changed — only two Odoo comments that described `DefinitelyNotSent` as reachable from one
factory were corrected.

**Activation.** S5a is committed locally only. The real-development activation — service principal,
`orqentra_ingest` role, API and ingest configuration, rebuilt ingest image — is S5b, reviewed separately,
and the S5 commits are pushed only after it succeeds.

> **SUPERSEDED — activation is DONE.** S5a (`74f2030`) and the S5b tooling (`a92e7f7`) are pushed, the
> runtime-only real-development cutover ran on 2026-09-29, and `93f9b8b` made the cutover suite phase-aware
> afterwards. See **Item 12 — FINAL CLOSEOUT (S6)** below.

---

## Item 12 — FINAL CLOSEOUT (S6) — AUTHENTICATED INGEST SECURITY WORKSTREAM

> **ITEM 12 IS DONE / CLOSED.** This section is the authoritative current status for Item 12. Every earlier
> Item 12 "built, NOT mounted / NOT wired / committed locally / pending activation" statement is a
> checkpoint — true when written, superseded here.

### Ledger — ten entries: nine Git commits and one runtime-only cutover

| Slice | Purpose | Commit | Status |
|---|---|---|---|
| **S1a** | IAM service-token issuance (`POST /v1/auth/service-token`) | `1b74188` | **DONE + PUSHED** |
| **S1b** | `orqentra-api` audience / `token_use` enforcement at authentication | `f34bad0` | **DONE + PUSHED** |
| **S2** | `orqentra_ingest` least-privilege grant model and real-PostgreSQL proof | `b1d402c` | **DONE + PUSHED** |
| **S3a** | Ingest service-token verifier | `7b1e60c` | **DONE + PUSHED** |
| **S3b** | Tenant-scoped connector binding, real RLS proof | `dd93bd0` | **DONE + PUSHED** |
| **S4** | `orqentra-api` IAM token-acquisition provider | `f941b3a` | **DONE + PUSHED** |
| **S5a** | Authenticated ingest composition: verifier and binder mounted, provider wired | `74f2030` | **DONE + PUSHED** |
| **S5b** | Operator / cutover tooling | `a92e7f7` | **DONE + PUSHED** |
| **S5 cutover** | Live real-development activation | *none — runtime-only, 2026-09-29* | **DONE** |
| **Post-cutover correction** | Phase-aware cutover-suite invariant (test-only) | `93f9b8b` | **DONE + PUSHED** |
| **S6** | Final verification and documentation closeout | *this section* | **CLOSEOUT** |

`79b1698` is pre-Item-12 documentation alignment and is **not** an Item 12 delivery commit.

### Final architecture

Authenticated service-to-service ingest with tenant/connector RLS binding:

connector → generic raw-event dispatcher (`ConnectorRawEventDispatcher`) → IAM organization-scoped service
token (cached per organization) → `Authorization: Bearer` → `orqentra-ingest` `POST /v1/events` → service-token
verifier → trusted principal → body `organization_id` must EQUAL the token's organization (equality only; the
token is the tenant authority) → connector binding (exists in the token's organization, enabled, exact
`source_system`) → transaction-local RLS read as a DIRECT LOGIN of `orqentra_ingest` → the existing Kafka
publication, keyed on the binding's identity.

**Public behaviour.** All authentication verification failures answer one generic `401` with
`WWW-Authenticate: Bearer`. Binding refusals answer the generic `403` (a foreign connector is
indistinguishable from a missing one); a malformed request identity answers `400`; a binding-database
failure answers `503`; a Kafka failure after a successful binding keeps the existing `500`. Exactly `202`
is the only dispatch acknowledgement. `GET /health` and `GET /health/ready` stay anonymous. The full status
table is in `docs/05_API_SPEC.md`; the security rules are in `docs/08_SECURITY_RULES.md`.

**Dispatcher semantics are unchanged by the cutover.** Acquisition transient failure →
`TransientFailed + DefinitelyNotSent`; acquisition protocol/configuration failure →
`ProtocolFailedBeforeSend` (`ProtocolFailed + DefinitelyNotSent`); no token refresh or replay on an ingest
401; one attempt is one POST. Odoo releases a claim only on the complete `TransientFailed + DefinitelyNotSent`
pair.

### Current truth *(HISTORICAL — as of the Item 12 closeout; real development is now at V041)*

- **Real development is S5-active.** `orqentra-ingest` runs the S5 image through
  `docker-compose.ingest-auth.yml`; the service principal (client id `orqentra-api-connector-dispatch`) is
  configured; anonymous `POST /v1/events` answers 401.
- **`orqentra_ingest` is provisioned** with the frozen posture — LOGIN, NOSUPERUSER, NOBYPASSRLS, NOINHERIT,
  NOCREATEDB, NOCREATEROLE, NOREPLICATION, no memberships, owns nothing — and exactly the approved privilege
  surface: CONNECT on the database, USAGE on schema `public`, SELECT on `connectors`. PostgreSQL's built-in
  PUBLIC defaults (for example TEMP on the database) apply to every role and are not Item 12 grants. The
  committed S2 script `infra/docker/postgres/operator/orqentra_ingest_grants.sql` remains the only grant
  authority.
- **Migration.** V040 remains the frozen head (`b216879a…c440`); V041 is absent. **Item 12 added no
  migration.**
- **No functional production code changed in S6.** S6 corrected documentation and four stale source comments,
  aligned `services/orqentra-ingest/.env.example` placeholder names, made the three disposable real-PostgreSQL
  harnesses phase-aware (`scripts/lib/ingest-dev-role-state.ps1`, proven by
  `scripts/test-ingest-dev-role-state.ps1`), and added `INGEST_AUTH_DISABLED` to the runtime tool's
  forbidden-bypass test.

### Rollback assets — retained

| Asset | Disposition |
|---|---|
| Docker image `orqentra-ingest:pre-s5` | **RETAINED** until a later operator decision explicitly closes the rollback window. Rollback restores the previous build, never an optional-auth mode, and never touches RLS, grants or the role. |
| DPAPI credential stores (`.orqentra-sp-api.xml`, `.orqentra-sp-iam.xml`, `.orqentra-pg-ingest.xml`) | **RETAINED** — live credentials, outside the repository. |
| `ingest-runtime.ps1`, `ingest-db-credential.ps1`, `ingest-service-principal.ps1` | **RETAINED** — container recreation, password rotation, principal rotation and disable. |
| `ingest-auth-cutover.ps1` (+ `lib/ingest-cutover-checks.ps1`) | **RETAINED as a ONE-SHOT HISTORICAL CUTOVER TOOL.** Its frozen-origin guard (origin/main must be the S4 commit) now refuses by design and is not weakened. |

Service tokens already issued stay valid until expiry (at most 900 seconds) after a principal is rotated or
disabled. Removing the role is a manual, recorded operator decision (`docs/08_SECURITY_RULES.md`).

### Debt disposition

| Debt | Disposition |
|---|---|
| **`orqentra-ingest` authentication** | **DELIVERED** by Item 12 |
| Global `event_type_definitions` enforcement in validate/classify | Moved to **Platform Pipeline Hardening** |
| Replacing the validate/classify permissive contract placeholders | Moved to **Platform Pipeline Hardening** |
| Classify comparing declared types against `source_raw` instead of the event type | Moved to **Platform Pipeline Hardening** — **carrier DELIVERED** (see "Platform Pipeline Hardening — classify event-type carrier"); the lookups themselves stay permissive |
| DLQ alignment (`orqentra.dlq.pipeline` vs `orqentra.validate.dlq`) | Moved to **Platform Pipeline Hardening** — still OPEN (topic naming, the DLQ record's own five-header envelope, `raw_event` payload policy) *(SUPERSEDED — DELIVERED after S6 by Platform Pipeline Hardening `017b542`–`948d2bf`: one topic `orqentra.dlq.pipeline`, a defined DLQ envelope, metadata-only records with no raw event; no DLQ consumer / review / replay tooling exists yet)* |
| Consumer structural / header verification | Platform Pipeline Hardening — **DELIVERED for `orqentra-validate`** (five raw-ingress headers, header/body organization equality, null-value and malformed-JSON refusal to the DLQ, proved against real Kafka); resolve, classify and enrich remain OPEN *(SUPERSEDED — resolve `185295b`, classify `3ec26eb` and enrich `948d2bf` are also DELIVERED)* |
| Generic `ues_mapping` interpretation | Moved to **Platform Pipeline Hardening** |
| Runtime `retry_policy` / `rate_limit_policy` policy engine | Moved to **Platform Pipeline Hardening** |
| `GlobalExceptionFilter` message pass-through | Platform debt (unchanged) |
| `default(ConnectorDispatchResult)` | Generic hardening candidate — not Item 12 closure work |
| Connector Scheduler Identity | Separate security frontier — NOT STARTED |
| IAM mixed-case `organizationId` input (minted verbatim; ingest refuses it — fails closed) | Recorded fail-closed IAM hardening debt |
| Unvalidated caller `X-Request-Id` forwarded to Kafka and logs | Pre-existing, non-Item-12 debt — **DELIVERED** by Platform Pipeline Hardening (request-ID hygiene): one canonical id per connector operation, propagated as `X-Request-Id` and canonicalized by ingest; see `contracts/kafka-message-headers.md` → "Request id" |
| `HttpContext.TraceIdentifier` used as a request id at three `orqentra-api` sites (one log line, two configuration-audit actor ids) | Carried debt — alters persisted configuration-audit semantics, needs its own review |

**Platform Pipeline Hardening** is a descriptive owner, **not** a numbered roadmap phase. None of the moved
items was implemented by Item 12, and none was pulled into S6.

### Closing evidence (S6 gate, 2026-09-29)

These counts **supersede every earlier Item 12 total** (for example S4's 3984-case API figure and S3b's
294-case ingest figure), because S5a added tests after those were recorded.

| Gate | Result |
|---|---|
| Full API, under the AUTHORITATIVE RLS harness (restricted `orqentra_api` against the disposable `orqentra_rls_test`, V040) | **4050 total / 4002 passed / 0 failed / 48 skipped** — **zero** PostgreSQL/RLS skips; the 48 are the 38 established Vault-gated cases plus the 10 S5 end-to-end cases, which run in the E2E harness below |
| Full `orqentra-ingest` Jest | **390 total / 337 passed / 0 failed / 53 skipped** — the 53 are the two real-PostgreSQL suites, run below |
| Full `orqentra-iam` Jest | **572 total / 431 passed / 0 failed / 141 skipped**; the 141 infrastructure-gated cases then ran in `test-mfa-proof-harness.ps1`: **141 / 141** |
| `test-ingest-rls-harness.ps1` (S2) | **73 / 73** |
| `test-ingest-binding-rls-harness.ps1` (S3b) | **20 / 20**; integration spec **37 / 37**, nothing skipped |
| `test-ingest-activation-harness.ps1` (S5b) | **38 / 38** |
| `test-ingest-auth-e2e-harness.ps1` (S5a) | **18 / 18**; mounted-ingest spec **16 / 16**; .NET end-to-end **10 / 10, 0 skipped** |
| `test-ingest-auth-cutover.ps1` (post-cutover) | **56 / 56** |
| `test-ingest-dev-role-state.ps1` (S6, hermetic) | **63 / 63** |
| `test-ingest-service-principal` / `-db-credential` / `-runtime` | **53 / 53**, **47 / 47**, **65 / 65** |
| `test-run-api-local` / `test-run-iam-local` / `test-start-local-dev` | **102 / 102**, **47 / 47**, **80 / 80** |

**Live real development** (read-only, after the normal `start-local-dev.ps1` restart): IAM `/v1/health`, API
`/health` and `/health/ready`, and ingest `/health` and `/health/ready` all answer 200. The IAM service-token
route is mapped (a bogus credential gets 401, not 404), and `ingest-service-principal.ps1 -Action status`
reports `configured`. `ingest-db-credential.ps1 -Action verify-role` passes, including the SCRAM direct
login. `ingest-runtime.ps1 -Action status` reports the authenticated configuration, role `orqentra_ingest`,
and the `pre-s5` snapshot present. An anonymous `POST /v1/events` answers
`401 {"statusCode":401,"message":"Unauthorized"}` with `WWW-Authenticate: Bearer`.

**Non-vacuity.** Eleven S6 mutation probes were all DETECTED and restored byte-identically (SHA-256):
- five against the shared role-state invariant (snapshot comparison, lookalike names, existence without
  posture verification, exit code without evidence, refusing the zero-role phase);
- three against the harnesses' use of it;
- three against the bypass-name guard.

The guard probes exposed a **pre-existing vacuous check**. `test-ingest-runtime.ps1` 13g scanned
`services/*/src` as a git pathspec, which matched no file. It now uses `:(glob)services/*/src/**`, and a new
anti-vacuity check, 13g-0, requires the scan to include `ingest-env.ts`.

**Environment note, not a finding.** One earlier full-API attempt aborted when the test host crashed natively
inside librdkafka (`rd_kafka_metadata`, reached from `KafkaTelemetryWarmup`). That health-telemetry code is
unchanged since `d238cd4`. The identical rerun completed cleanly with the counts above.

**Known non-blocking baseline, unchanged.** `test-start-local-stack` has a pre-existing 91/1 result that was
reproduced on the clean S5a baseline and is unrelated to S5b/S6. S6 did not run, edit or fix that suite.

### Next

Item 12 is closed. No next numbered phase is opened by this closeout: **Platform Pipeline Hardening** and
Connector Scheduler Identity are separate frontiers, and S6 does not start either.

---

## Platform Pipeline Hardening — validate delivery integrity *(migration statements below are HISTORICAL — real development is now at V041)*

*Platform Pipeline Hardening is a descriptive owner, not a numbered phase. This is its first delivered
correction; it closes an ACTIVE loss defect found by the pipeline audit, ahead of the six debts it owns.*

**The defect (confirmed from source).** `orqentra-validate` claimed its Redis dedup key with `SET NX`
BEFORE publishing. When the publish to `orqentra.pipeline.validated` (or a contract-rejection DLQ
publish) failed, the handler threw and Kafka redelivered the uncommitted record — which then found the
key and was skipped as a "duplicate". The event never reached the pipeline. A crash between the claim
and the publish lost it the same way.

**The invariant now.** The dedup key means "successfully handed off to the next durable Kafka
destination", never "validation started": `EXISTS` → contract checks → publish (validated topic or DLQ)
→ `SET key 1 EX 3600` (no NX), with the TTL starting at the handoff. Every failure before the mark
propagates and leaves the source offset uncommitted. The guarantee is at-least-once, NOT exactly-once:
an ambiguous producer failure (the default kafkajs producer cannot say whether a failed send was
written) or a failed mark may add one copy with the SAME `event_id`, because validate never mints one.
That bounded duplicate is the frozen decision in preference to silent loss. A rebalance overlap may
also let two members publish one record; no lock is added for it.

**Scope.** Production change: `services/orqentra-validate/src/validation/validation.service.ts` and
`src/redis/redis.service.ts` only. No migration (V040 frozen, V041 absent), no Kafka or Redis
configuration, no topic, and no other service changed.

**Evidence.** validate Jest **53 total / 49 passed / 0 failed / 4 skipped**; the 4 are the
environment-gated real-Kafka spec, which `scripts/test-validate-delivery-harness.ps1` runs against a
disposable broker and Redis: **4 / 4**, harness **8 / 8**, nothing skipped. It proves, against real
Kafka and Redis, that a genuinely failed send leaves the offset uncommitted and the key unwritten; that
the SAME record is redelivered and published with the SAME `event_id` once the destination exists, then
marked and committed; that a same-key record is skipped; and that with Redis stopped nothing is
published or committed until it returns. Non-vacuity: restoring claim-before-publish failed **7** unit
tests and **2** of the 4 real-Kafka tests; removing the post-publish mark failed **6** unit tests. Both
were restored byte-identically (SHA-256).

**Still open (recorded, not changed here).** *(SUPERSEDED: validate now refuses unparseable records to the canonical DLQ — `3a7dff4` / `017b542`; store delivery integrity landed as `8b58775`.)* Validate still commits and drops unparseable records.
Store delivery integrity is **CONFIRMED BY SOURCE TRACE / NOT YET RUNTIME-REPRODUCED**: a batch leaves
the buffer before its ClickHouse write, a failed write is only logged, and a later batch's offset commit
can pass the lost rows. That is the next focused reliability slice *(SUPERSEDED — landed as `8b58775`)*. The six Platform Pipeline Hardening
debts are unchanged.

---

## Platform Pipeline Hardening — store delivery integrity

*The second correction under the descriptive owner Platform Pipeline Hardening (not a numbered phase). It
closes permanent event loss in `orqentra-store`, which the validate slice recorded as NEXT.*

**Two permanent-loss mechanisms, reproduced at runtime** against disposable Kafka and ClickHouse with the
real, unmodified store code before any change. Each record committed its own `offset + 1` as it
completed, and a Kafka commit covers everything below it, so completion order decided what was
"committed":

1. A failed ClickHouse write dropped its batch from memory. A later record then committed past it, and a
   restart never replayed it.
2. With no ClickHouse failure at all, a joined record committed past an earlier record still waiting in
   the 60-second join window. A restart never replayed that record either.

**The invariant now.** Each consumer (normalized, anomalies) registers every record on receipt in a
per-partition tracker. A record becomes DONE only when its row is durably in ClickHouse, or when it is an
approved deliberate skip. A partition is committed only to the position after the highest CONTIGUOUS run
of DONE records, with one commit in flight at a time. A failed commit keeps DONE state and retries the
latest watermark.

**Rebalances are epoch-fenced.** `GROUP_JOIN` opens a new epoch for exactly the assigned partitions, and
`REBALANCING`, `STOP`, `CRASH` and `DISCONNECT` invalidate them. A completion from an older epoch marks
and commits nothing; the fence check and the commit call happen in one synchronous turn. kafkajs retries
a rejected commit internally with the generation current at retry time. That retry can only carry a
watermark computed from already-persisted records, so it is loss-safe.

**Batches.** The batch buffer is one state machine (IDLE, PENDING, FLUSHING, RETRY_WAIT). Exactly one
write is in flight. A snapshot leaves the queue only after its write succeeds. A failed or ambiguous write
retries the SAME snapshot with backoff from 200 ms doubling to a 30 s cap, indefinitely. That stalls
visibly rather than discarding (the frozen decision), and no promise can reject unhandled.

**Joins.** Join entries carry ARRAYS of source handles for both streams, so a replayed duplicate
`event_id` cannot overwrite an unresolved offset. A joined row completes both streams' records after its
write; a timed-out event completes only its own.

**Orphan anomaly rule.** An anomaly without its event waits 60 s from its own arrival, then is skipped:
no row, no retroactive update, and its offset marked done. This also applies to an anomaly arriving after
its event was stored. The skip remains recorded DLQ and data-quality debt.

**Deliberate skips keep today's policy.** An empty record, unparseable JSON or a missing `event_id` is
done at receipt; a row the writer skips for a bad timestamp is done with its batch.

**Shutdown** awaits an in-flight write and then makes a best-effort commit of the valid watermark.
Everything else stays uncommitted and replays.

**Delivery is at-least-once, not exactly-once.** A replay can write the same `event_id`, and
`orqentra.events` (`ReplacingMergeTree(processing_time) ORDER BY (organization_id, category, event_time,
event_id)`) converges such copies on merge and under `FINAL`, which the API uses. It does NOT deduplicate
on `source_idempotency_key`; the master documentation, the store README and the init SQL comment now say
so.

**Scope.** Seven production files in `services/orqentra-store/src`:
- `store/store.service.ts`
- `store/batch.buffer.ts`
- `store/join.service.ts`
- `store/interfaces/join-entry.interface.ts`
- `kafka/normalized.consumer.ts`
- `kafka/anomalies.consumer.ts`
- new `store/partition-commit-tracker.ts`

The ClickHouse writer is unchanged. There is no migration and no schema, topic, Kafka, ClickHouse or
compose change. The only change in `infra/docker/clickhouse/init/01_events_table.sql` is a comment: its
executable SQL hashes identically before and after.

**Evidence.**
- Store unit suite **112 total / 107 passed / 0 failed / 5 skipped**. The 5 skips are the
  environment-gated real-infrastructure spec.
- `scripts/test-store-delivery-harness.ps1` ran against a disposable KRaft broker (per-run cluster id)
  and a disposable ClickHouse (per-run database): spec **5 / 5**, harness **9 / 9**, nothing skipped. It
  proves scenarios A (failed write retained; a later record cannot commit past it), B (a join-window gap
  holds the commit; restart replays), C (a stale epoch after a forced rebalance commits nothing; the
  current epoch commits), D (orphan anomalies are skipped, so the partition keeps moving) and E (a failed
  Kafka commit keeps DONE; restart replays and converges).
- Non-vacuity: seven semantic mutations were all DETECTED and restored byte-identically (SHA-256):
  remove-before-write, swallow-and-drop, per-record direct commit, DONE-before-persistence, accepting a
  stale epoch, no orphan completion, and overwriting handles. The per-record commit mutation was also
  detected by the real harness in scenarios B, C and E.

**Still open (recorded, not changed here).**
- consumer backpressure: memory can grow in a long outage, but nothing is discarded;
- poison-row isolation and a DLQ: a permanently failing batch stalls;
- the equal-version replacement nuance;
- tenant scoping of the join key;
- validation of correlation and forecast records;
- the missing correlation and forecast tables;
- the wrong default events-table name;
- consumers that still commit parse failures past themselves elsewhere in the pipeline. *(SUPERSEDED for validate, resolve, classify and enrich — each now refuses parse failures to the canonical DLQ: `3a7dff4`, `185295b`, `3ec26eb`, `948d2bf`.)*

The six original Platform Pipeline Hardening debts are unchanged.

---

## Platform Pipeline Hardening — classify event-type carrier

*The third Platform Pipeline Hardening correction (a descriptive owner, not a numbered phase). It closes
only the classify carrier defect. Global event-type enforcement is NOT delivered.*

**The defect.** `orqentra-classify` checked a connector's declared event types against `source_raw`.
`source_raw` is a raw-source record reference or display label, not an event type:
- Odoo sends `"Customer: <name>"`, which is customer-facing text;
- Business Central sends `"<entity>/<guid>"`.

Neither can ever equal a declared type. The contract-violation DLQ detail and log also echoed that text.

**The canonical carrier is `payload._source_event_type`.**
- Emitted by the Odoo adapters (`OdooModelAdapters.BuildBaseEvent`) and Business Central
  (`BusinessCentralEventMapper`).
- Passed through untouched by the dispatcher and ingest, and preserved by validate, resolve and enrich
  (object spreads).
- Present in the final UES `payload`. The UES has no top-level event-type field, and none is added.
- Read back by the API as `JSONExtractString(payload, '_source_event_type')`.

No schema, UES, topic, connector or migration change was needed.

**The correction.** One source-neutral reader, `readSourceEventType` in
`services/orqentra-classify/src/classification/event-type-carrier.ts`:
- It returns the value verbatim, with no trim and no case folding.
- It returns null for a non-object payload, a missing key, a non-string or an empty string.
- It never falls back to `source_raw`.

Classify passes that value to `isEventTypeDeclared`. Its semantics:
- a null contract stays permissive;
- empty declarations stay permissive;
- a null event type with declarations is NOT declared;
- otherwise an exact, ordinal membership check.

The default classification rules reuse the same reader, and their outputs are unchanged. A contract
violation now names the event type, or "no source event type", and never `source_raw`.

**Enforcement is NOT activated.** The classify contract lookup is still the permissive placeholder, and
so is validate's, so no undeclared type is refused. Still open:
- the real validate contract lookup;
- the real classify contract lookup;
- global undeclared-type rejection;
- DLQ alignment. *(SUPERSEDED — delivered by `017b542`–`948d2bf`; the three items above remain open.)*

**Evidence.**
- classify **65 / 65**, including the carrier spec (9) and the contract spec (10), which pins ordinal
  matching, null handling, the permissive placeholder and source neutrality;
- validate **51 passed / 4 environment-gated skipped**;
- resolve **32 / 32**;
- enrich **126 / 126**.

The new validate, resolve and enrich tests prove the carrier survives each stage verbatim, with
`source_raw` visibly different from the event type. The enrich test also proves there is no top-level
`event_type`.

Non-vacuity: eight semantic mutations were all DETECTED and restored byte-identically (SHA-256):
- classify passing `source_raw`;
- validate overwriting the carrier;
- resolve dropping the payload;
- case-insensitive matching;
- a hardcoded Business Central family;
- the extractor falling back to `source_raw`;
- classify falling back to `source_raw`;
- the identical-fixture mask combined with the `source_raw` revert.

## Platform Pipeline Hardening — classify structural safe refusal

*A Platform Pipeline Hardening correction (a descriptive owner, not a numbered phase). It makes
`orqentra-classify` loss-safe at its input and moves its existing DLQ publication to the canonical record.
Global event-type enforcement is NOT delivered.*

**The defects.**
- A null value (read as `{}`), malformed JSON and every body-schema failure were logged and skipped: the
  offset committed and the record was silently lost.
- Only `request_id` was read (a UUID was minted when it was missing); the other four headers were ignored,
  and the body `organization_id` was trusted without comparing it with the header.
- The undeclared-event DLQ publication was the legacy record: a copy of the whole event (payload,
  `source_raw`), free-form text naming the event type and connector, and the unverified body organization
  as key and header.

**The correction** (`contracts/kafka-message-headers.md`, "Resolved-topic verification in `orqentra-classify`"):
- strict UTF-8 value → JSON → the five headers (`service_name` exactly `orqentra-resolve`) → body schema
  (the unchanged required fields, plus string/shape checks on the fields classify keys, emits, feeds to the
  rules or routes on) → header/body organization equality → the event-type contract check → rules → route →
  the one classified publication;
- every terminal refusal is the canonical pipeline DLQ record (`refused_by` `orqentra-classify`), awaited
  before the offset may commit; a rule-engine throw or a classified/DLQ publish failure throws and is
  redelivered, never DLQ'd;
- the existing `CONNECTOR_UNDECLARED_EVENT_TYPE` refusal keeps its name and now carries only the closed
  detail code `event_type_contract`, the verified organization and re-checked identifiers.

**Not changed.** The carrier stays `payload._source_event_type`. The contract lookup stays the permissive
placeholder — `scripts/test-pipeline-dlq-contract.ps1` fails if it is activated or classify gains a
PostgreSQL client — so global event-type enforcement is still OFF, and the undeclared refusal is proved only
with the checker stubbed. One classified topic (`orqentra.pipeline.classified`); no priority/bulk topics.

**Carried, not closed:** per-rule `match` exceptions are still swallowed (a broken rule can silently
misclassify); the rule engine logs `source_raw`; the placeholder logs organization, connector and event type;
registered-event enforcement.

**Rollout:** strict resolve (a build containing `185295b` or later) first; drain every resolved-topic record
produced by an older resolve deployment (the boundary is that cutover, not a commit); strict classify last.

## Platform Pipeline Hardening — enrich structural safe refusal

*A Platform Pipeline Hardening correction (a descriptive owner, not a numbered phase). It makes
`orqentra-enrich`, the final normalization stage, loss-safe at its input and moves its existing
final-UES DLQ publication to the canonical record. Global event-type enforcement is NOT delivered.*

**The defects.**
- A null value (read as `{}`), an empty value, malformed JSON, a primitive/array body and every missing
  required field were logged and skipped: the offset committed and the record was silently lost.
- A non-array `entities` (or one containing `null`) made the UES assembly throw on every redelivery — a
  poison loop that blocked the partition.
- A string or array `payload` was spread into an object of characters/indexes when `event_time` needed
  normalization, and that corrupted object passed the UES schema and was published.
- Only `request_id` was read (minted when missing); the other headers were ignored and the body
  `organization_id` was trusted — including by the graph step.
- The `UES_VALIDATION_FAILURE` DLQ publication was the legacy record: a copy of the whole classified event,
  free-form validator text and the unverified body organization as key and header.

**The correction** (`contracts/kafka-message-headers.md`, "Classified-topic verification in `orqentra-enrich`"):
- strict UTF-8 value → JSON → the five headers (`service_name` exactly `orqentra-classify`) → the unchanged
  14 required fields plus four structural checks (`organization_id` string, `classified_route` priority/bulk,
  `entities` an array of objects, `payload` an object) → header/body organization equality → the graph step
  (priority only) → a graph-result check → UES assembly → the real UES validation → the one normalized
  publication;
- every terminal refusal is the canonical pipeline DLQ record (`refused_by` `orqentra-enrich`), awaited before
  the offset may commit; `UES_VALIDATION_FAILURE` stays distinct from the ingress `SCHEMA_VALIDATION_FAILED` and
  carries only a closed `ues` / `ues.<top-level property>` code with the verified organization;
- the graph step throwing or returning anything but an array of strings is enrich's own failure: it throws and
  redelivers, and is never turned into a `UES_VALIDATION_FAILURE` against the source record.

**CURRENT vs TARGET.** The graph step is still a placeholder that returns `[]`; enrich has no Redis, no
Neo4j, no AGE/PostgreSQL and no backfill consumer. Graph traversal, its cache and backfill remain TARGET
architecture and will need their own evidence when built. One classified input topic, one normalized output
topic.

**Rollout:** strict classify (a build containing `3ec26eb` or later) first; drain every classified-topic record
produced by an older classify deployment (the boundary is that cutover, not a commit or the presence of five
headers); strict enrich last.

## Event-type catalog — adapter declarable catalog and registration truthfulness (Slice 1)

*The first slice of global event-type enforcement. Registration and catalog truthfulness ONLY: no pipeline
service, PostgreSQL, grant, compose, migration or data change. Downstream enforcement is still NOT live.*

**The model.** `connectors.event_type_definitions` is a connector instance's declared event-type contract — its
future runtime allowlist. Two descriptor rules now judge it at registration, independently:

- **`DeclarableEventTypes` (new)** — the adapter's CLOSED catalog of what a registration MAY declare. Every
  declared `event_type` must be a member (ordinal; no trimming, case folding or Unicode normalization). A
  SUBSET is accepted. Only `event_type` is checked: the declaration's `default_*` metadata stays
  caller-configurable. Null means unchecked.
- **`RequiredEventTypes` (unchanged)** — the MINIMUM a registration MUST declare. Every required type must be a
  catalog member (enforced when the descriptor is built, together with catalog-identifier uniqueness).

| Adapter | Declarable catalog | Required minimum |
|---|---|---|
| Odoo | the 32 identifiers its mappers can emit (`OdooEventTypes.All`) | none (null) — discovery decides per connector which models run |
| Business Central | its two families (`BusinessCentralEventTypes.Declarable`) | the same two — so there is no third type it may declare |

CREATE applies both rules. UPDATE applies them only when `event_type_definitions` is SUPPLIED; the supplied
list replaces the stored one, nothing is merged or repaired, and an omitted field leaves the stored
declarations untouched and un-rejudged. A refusal is the existing 422 `ValidationException`: it names the
field, a count and the permitted (server-owned) values, never the submitted one. `ConnectorService` names no
source system.

**One production source per adapter.** The catalog entries are the instances the mappers stamp from:
- Odoo: each branch in `OdooModelAdapters.cs` selects an `OdooEventTypes` entry; `BuildBaseEvent` takes that
  `DeclarableEventType` and emits `_source_event_type`, `_category`, `_subcategory` and `_preliminary_severity`
  from it. The metadata was moved, not invented — the per-adapter category/subcategory the mappers already
  passed, and the `info` severity every Odoo event already carried. The two identifiers emitted by more than one
  mapping case (`product_snapshot` — two adapters; `opportunity_snapshot` — two crm.lead paths) had identical
  metadata at every site, so each is one entry. The empty AI-tag default emits nothing: no Odoo event gained a
  tag field.
- Business Central: `BusinessCentralEventMapper.DefinitionFor(stream)` selects the catalog entry; the identifier,
  category, subcategory and severity are all read from it, and the entries are built from the existing
  identifier constants, which also feed the required set and the idempotency preimage.

Emitted bytes are unchanged for every Odoo mapping case and both Business Central families; pinned by
test-owned oracles over real mapper output (`OdooEmittedEventTypeVocabularyTests`, including a per-case
metadata Fact, and `BusinessCentralSyncMappingTests`). `ConnectorEventTypeCatalogTests` pins the catalog against
the same test-owned vocabulary and guards the structure the behaviour tests cannot see: no approved identifier
is re-typed in `OdooModelAdapters.cs`, `BuildBaseEvent` takes the catalog entry, and the vocabulary oracle never
reads the production catalog.

**A narrow declaration is intentional.** An Odoo connector may declare fewer types than discovery lets it emit.
Execution is not blocked (there is no execution-side declaration lookup, and ingest's 202 still makes a dispatch
claim terminal); once downstream enforcement lands, an emitted-but-undeclared type will be refused there by
design.

**Not in this slice:** existing-row and SQL-fixture repair (`[]`, `{}`, the V018 seed row), the read-only
preflight, validate/classify lookups (validate's read-only RLS-scoped PostgreSQL access is approved for a later
slice), and downstream enforcement itself.

## Event-type declaration preflight — read-only operator tool

*Tool and permanent tests ONLY: no pipeline service, migration, grant, compose, dependency or data change. V041
is still absent, and validate/classify event-type enforcement is still NOT live.*

**Purpose.** `tools/OrqentraEventTypeDeclarationPreflight` answers one question before runtime enforcement can
be switched on: *are the stored `connectors.event_type_definitions` safe to enforce?* It classifies every row it
can see and prints counts and a status per row. It performs **no repair** — it has no write statement, no fix
mode and no migration step.

**Authority.** The tool holds no event-type vocabulary. It resolves each row's `source_system` through the real
`ConnectorAdapterResolver` over the adapters the API assembly defines, and judges the declaration with that
adapter's own descriptor (`CountUndeclarableEventTypes`, `MissingRequiredEventTypes`) — the same methods
registration enforces with. A permanent test pins the tool's adapter identities to the ones the API host
registers, and a source guard proves no catalog identifier is written into the tool.

**Modes.**

| Mode | Invocation | Identity | Scope |
|---|---|---|---|
| Tenant | `--org <organization-uuid>` | the restricted API role from `ConnectionStrings__Postgres` (must be NOSUPERUSER, NOBYPASSRLS — a privileged identity is refused) | one tenant, through the transaction-local `app.current_organization_id` context under forced Row-Level Security; a row from any other tenant fails the scan |
| Fleet | `fleet` | a separately supplied operator identity from `ORQENTRA_PREFLIGHT_DB_CONNSTRING` (must bypass RLS — a restricted identity is refused, because it would see zero rows and report a false all-VALID) | every tenant |
| Fleet coverage (H1d) | `fleet-coverage` | the same operator identity (fleet only — no tenant coverage mode) | every tenant, judged on CURRENT-PLAN COVERAGE, not declaration validity — see "Runtime Event-Type H1d" below |

No role is created, `orqentra_api` gains nothing, and no connection string is ever printed.

> **A fleet run against real data requires separate, explicit authorization for that run.** The tool's
> permanent tests run fleet mode only against the disposable `orqentra_rls_test` database.

**READ ONLY, enforced by PostgreSQL.** Both modes read inside a transaction that issues `SET TRANSACTION READ
ONLY` before any query and then confirms `transaction_read_only = on`; a write reaching that transaction is
refused by the server (`25006`). The reader selects exactly `id, organization_id, source_system, enabled,
event_type_definitions` — never `credential_ref`, `configuration`, `ues_mapping` or any other column.

**Safe output.** One row per connector: `connector_id`, `organization_id`, `source_system`, `enabled`,
`json_type`, `entries`, `invalid_entries`, `unknown_types`, `missing_required`, `status` — then a per-status
summary. The stored declaration, any event-type text from it (including unknown types) and every other column
are never printed. `n/a` marks a count that does not apply; it is never shown as `0`.

**Statuses**, in frozen precedence order (the first that applies wins):

| Status | Meaning |
|---|---|
| `UNKNOWN_ADAPTER` | `source_system` resolves to no registered adapter (ordinal: `Odoo` and `odoo ` are not `odoo`). There is no catalog, so `unknown_types` and `missing_required` are `n/a`; the structural counts are still reported. The repository's `d4test` and `rehearsal_fixture` rows are this case. |
| `MALFORMED` | not a JSON array, or an entry that is not an object with a non-blank string `event_type` (the `{}` column default is this case) |
| `LEGACY_EMPTY` | `[]` — there is no valid zero-type contract |
| `LEGACY_UNKNOWN` | a declared type is not an exact ordinal catalog member (no trim, case folding or Unicode normalization) — wins over a missing required type; both counts stay visible |
| `LEGACY_MISSING_REQUIRED` | every type is known, but a type the adapter requires is absent (Business Central requires both of its families; Odoo requires none) |
| `VALID` | structurally usable, every type a catalog member, required minimum met. Duplicates are permitted, as at registration. |

**Exit codes.** `0` — the scan completed and every row is `VALID` (a completed scan with zero rows is `0`);
`1` — the scan completed and at least one row is not `VALID`; `2` — usage, configuration, database or execution
failure: no trustworthy scan exists.

**Rollout criterion.** Runtime event-type enforcement may not be enabled until an authorized fleet run over the
real data exits `0` — zero non-`VALID` rows, including zero `UNKNOWN_ADAPTER` rows. Rows found non-`VALID` are
repaired through a separately approved path; this tool never repairs them. *(Met on 2026-09-30 by the
post-repair fleet run — exit `0`, one row, `VALID`. Meeting it does not itself enable or authorize
enforcement.)*

**Repository fixtures are gated permanently.** `EventTypeDeclarationPreflightTests` classifies every connector
row the repository's test and harness fixtures seed with the tool's classifier and requires `VALID`; a fixture
that seeds a connector must be gated there, be one of the two adapterless fixtures, or spell its malformed
declaration deliberately through the test-only `ContractFixtures` helper. The four fixture regressions that
previously only a scratch check caught (`[]`, the `{}` default, a Business Central row missing a required type, a
wrong-case Odoo type) now fail that gate.

**Still open:** the V018 development seed row (`'[]'`) and any other stored non-`VALID` row are recorded debt for
the later V041 / repair decision; the two adapterless fixtures remain `UNKNOWN_ADAPTER` until that decision; and
validate/classify enforcement is not live.

## Current status — Platform Pipeline Hardening and the event-type enforcement gate

*Reconciled at functional baseline `ec07849` — the repair slice that followed is recorded in the next section (documentation-only; no
executable change). Live execution sequencing is the tracked `docs/ORQENTRA_MASTER_CLAUDE_CODE_ROADMAP.md`.*

**Delivered after the Item 12 closeout (`9fa1b80`):**

| Commit | Work | Detailed record |
|---|---|---|
| `debfa97` | validate delivery integrity | "Platform Pipeline Hardening — validate delivery integrity" above |
| `8b58775` | store delivery integrity | "Platform Pipeline Hardening — store delivery integrity" above |
| `9af2b42` | classify canonical event-type carrier | "Platform Pipeline Hardening — classify event-type carrier" above |
| `b885824` | five-header producer alignment | `contracts/kafka-message-headers.md` → "Pipeline producers (delivered)" |
| `166cb55` | request-id hygiene | `contracts/kafka-message-headers.md` → "Request id (delivered)" |
| `3a7dff4` | validate raw-ingress envelope verification | `contracts/kafka-message-headers.md` → "Raw-ingress verification in `orqentra-validate`" |
| `017b542` | canonical pipeline DLQ record (validate) | `contracts/kafka-message-headers.md` → "The pipeline DLQ"; `contracts/pipeline-dlq-record.schema.json` |
| `185295b` | resolve validated-topic verification + DLQ | `contracts/kafka-message-headers.md` → "Validated-topic verification in `orqentra-resolve`" |
| `3ec26eb` | classify resolved-topic verification + DLQ | "Platform Pipeline Hardening — classify structural safe refusal" above |
| `948d2bf` | enrich classified-topic verification + DLQ | "Platform Pipeline Hardening — enrich structural safe refusal" above |
| `fbfdfd8` | adapter declarable catalogs, registration truthfulness | "Event-type catalog … (Slice 1)" above |
| `cecb0e2` | fixture declaration alignment | folded into the preflight section above |
| `ec07849` | read-only event-type declaration preflight | "Event-type declaration preflight — read-only operator tool" above |

**What is live and what is not.** Structural/envelope verification — five headers, the exact expected
producer, header/body `organization_id` authority, strict decoding — and canonical terminal-refusal DLQ
behaviour are **delivered across validate, resolve, classify and enrich**. The **connector-declaration
lookup and runtime rejection of an undeclared `_source_event_type` are NOT LIVE**: the validate and classify
contract lookups remain permissive placeholders.

**The event-type enforcement gate (frozen):**
1. **NEXT — requires separate, explicit authorization:** a REAL-DATA, READ-ONLY `fleet` run of
   `tools/OrqentraEventTypeDeclarationPreflight`. *(SUPERSEDED — that run happened on 2026-09-30 and found one
   `LEGACY_EMPTY` row; after the repair and V041 below, the post-repair fleet run on 2026-09-30 **PASSED** —
   see the operational record at the end of the repair section.)*
2. Runtime declaration enforcement stays **BLOCKED** until an authorized fleet run exits `0` with every row
   `VALID` (including zero `UNKNOWN_ADAPTER` rows). The V018 development seed row (`'[]'`) is known in
   advance to be non-`VALID`. *(SATISFIED 2026-09-30 by the post-repair fleet run: exit `0`, every row
   `VALID`. Enforcement itself is still NOT IMPLEMENTED.)*
3. A non-zero result leads to review and an approved repair plan — **never** to automatic mutation. The
   tool itself performs no repair.
4. Any V041 / data-repair decision is a separate future slice; V041 is absent and unreserved. *(SUPERSEDED — the real-data fleet run found one `LEGACY_EMPTY` row, and the repair was then designed and implemented: see "Event-type declaration repair — operator tool and V041" below. V041 has since been applied to real development — see the operational record at the end of that section.)*
5. Only then: the validate read-only, RLS-scoped PostgreSQL contract lookup (approved, deferred), the
   classify lookup, and global undeclared-type rejection. *(Current: the data gate is satisfied and the design is
   DONE — "Runtime event-type enforcement — design and implementation plan" below: ONE validate lookup, the
   classify lookup is retired rather than wired (D1, now APPROVED). E1's database authority is DONE; runtime
   enforcement is NOT IMPLEMENTED; NEXT is E2.)*

**Still open (unchanged by this reconciliation):** no DLQ consumer / review / replay tooling; generic
`ues_mapping` interpretation; the runtime `retry_policy` / `rate_limit_policy` engine; the store residuals
recorded in the store section; the classify residuals recorded in the classify structural section;
`GlobalExceptionFilter` pass-through; `default(ConnectorDispatchResult)`; `HttpContext.TraceIdentifier`
request ids at three API sites; IAM mixed-case `organizationId` (fails closed). Connector Scheduler
Identity is NOT STARTED, and the Add Connector frontend workflow is NOT STARTED (not approved).

## Event-type declaration repair — operator tool and V041

*Implemented in `0523356`, then executed in real development on 2026-09-30 (see "Operational record"
below): the live connector is repaired (`VALID`, 24 types), real development is at V041, and the post-repair
fleet preflight PASSED (data gate satisfied). Runtime event-type enforcement is still NOT IMPLEMENTED. No
production connector code, grant, role, compose or dependency changed.*
*(When first written this section read "The tool has NOT been run against real development, V041 has NOT been
applied there, and the live Odoo connector's declaration is still `LEGACY_EMPTY`" — true until 2026-09-30.)*

**Why.** The authorized real-data fleet preflight (exit `1`, one row) found the real-development Odoo connector
`a1b2c3d4-e5f6-7890-abcd-ef1234567890` declaring `[]` — the V018 seed value. The design audit then showed two
different truthful values: the live connector's current discovery snapshot selects 14 adapter-backed models
whose complete branch vocabulary is 24 event types, while an untouched seed on a freshly built database has no
snapshot and falls back to `sale.order` only (3 types). One static value cannot serve both, so the repair has
two coordinated pieces.

**`tools/OrqentraEventTypeDeclarationRepair` — the live row (and any other legacy row, one at a time).**
- **Dry run by default**, inside a verified READ ONLY transaction; `repair --yes` writes. Exact `--org` and
  `--connector`; `--event-types` are operator-approved identifiers only — no metadata is ever accepted.
- **Identity:** only a direct login of `orqentra_api` (`ConnectionStrings__Postgres`): SUPERUSER, BYPASSRLS, a
  different role, or a SET ROLE from a privileged `session_user` are refused. Tenant context is set
  transaction-locally; another tenant's connector is indistinguishable from an absent one.
- **Authority:** the adapter from the real `ConnectorAdapterResolver`; membership, required minimum and every
  definition's metadata from that adapter's descriptor / `DeclarableEventType`; the schema version from the
  real configuration provider; ownership from `ConnectorOwnershipRow`; current and written status from the
  preflight's classifier. Identifiers are ordinal (no trim, case folding or normalization); duplicates are
  refused (a repair declares a set); the stored value is built in catalog order.
- **Gates:** the current declaration must be non-`VALID` (replacing a valid contract is registration's job);
  the connector must be `GenericActive` and operationally eligible.
- **Expected-state fence (mandatory for `repair --yes`), taken from a fresh dry run:** the latest discovery
  snapshot id (Odoo or generic, or `none`), `configuration_revision`, and the SHA-256 of the stored
  declaration. Any mismatch refuses — the approved list was derived from that state and must be re-audited.
- **The write:** row read `FOR UPDATE`; `UPDATE connectors SET event_type_definitions` ONLY, repeating every
  gate as a predicate (source, observed declaration, revision = verified revision, no pending mutation, schema
  version, latest snapshot); exactly one row; the written value must classify `VALID`; exactly one `audit_log`
  row (`connector.event_type_definitions.repaired`, safe facts only) in the same transaction, or everything
  rolls back. No new grant: `orqentra_api` already holds `UPDATE` on `connectors` and `INSERT` on `audit_log`.
- **Exit codes:** `0` eligible / repaired; `1` refused or not found; `2` usage, configuration, identity or
  execution failure.

**`V041__event_type_declaration_seed_repair.sql` — deterministic rebuilds.** Data-only. It owns exactly the
UNTOUCHED V018 seed (seed id and organization, `odoo`, `credential_ref = ''`, `'[]'`) and writes the three
`sale.order` definitions with production catalog metadata (pinned by `V041MigrationTests`). Seed absent or
already non-empty: no-op. Seed still `'[]'` but configured, re-homed or re-sourced: **RAISE** — which is what
protects real development if V041 is applied before the live repair. A fresh V001 -> V041 chain now ends with
the seed `VALID`.

**Ordering for real development (each step separately authorized):** tool dry run → `repair --yes` with the
approved 24-type list and the dry run's fence → apply V041 (a no-op on the repaired row) → one read-only fleet
preflight, which must exit `0` before runtime-enforcement design may begin.

**Recorded, not changed here:** the historical `{}` column default and a non-empty-array CHECK; the two
adapterless fixtures (`UNKNOWN_ADAPTER`); discovery re-deriving declarations when accessible models change;
`scripts/lib/ingest-cutover-checks.ps1` still requires "no V041" — correct for the completed S5 cutover, which
must not be re-run against a changed repository.

### Operational record — completed 2026-09-30 (each step separately authorized; runtime-only, no commits)

1. **Fleet preflight found `LEGACY_EMPTY`** — exit `1`, one row: the live Odoo connector
   `a1b2c3d4-e5f6-7890-abcd-ef1234567890` (organization `00000000-0000-0000-0000-000000000001`) declaring `'[]'`.
2. **Repair design audit** — read-only; 14 discovery-selected models → 24 event types for the live row; the
   untouched seed's no-snapshot fallback → 3 `sale.order` types for rebuilds.
3. **Repair implementation** — `0523356` (tool + V041, tested, pushed): the current functional baseline.
4. **Live repair dry run** — read-only, as the restricted `orqentra_api` identity: state unchanged since the
   audit; fences snapshot `b7b42c92-2ba8-4b48-8ccb-a5f562adee6b`, configuration revision `1`, declaration
   SHA-256 `4f53cda18c2baa0c0354bb5f9a3ecbe5ed12ab4d8e11ba873c2f11161202b945`; `ELIGIBLE`.
5. **Live declaration repair — SUCCESS.** `repair --yes` once, all fences re-checked under the row lock.
   Exactly one row changed (`event_type_definitions`; `updated_at` by its trigger), one atomic
   `connector.event_type_definitions.repaired` audit row. The connector now declares the 24 approved types,
   `VALID`, SHA-256 `b6e74a7a66cc69565d71d2b325ab3124ca840fd0d9cf4a1ed474008a3651f126`; source, enabled,
   schema version 1, revision 1 = verified 1, no pending mutation and `GenericActive` all unchanged.
6. **V041 real-development application — SUCCESS.** Fresh `pg_dump` first, then Flyway `-target=041 migrate`
   once: V040 → V041, checksum `2139402412`, installed rank 19, 29 ms, post-apply `validate` clean with no
   ignore flags. V041 emitted its already-repaired **no-op** path; the connector row's full fingerprint
   (`6200847e20fc4dfc36a0fb6c1bb81d24`) and every schema / index / constraint / grant / role / RLS fingerprint
   were identical before and after. **Real development's migration head is V041.**
7. **Post-repair real-data fleet preflight — PASS.** Separately authorized, run exactly once, read-only: the
   committed Release tool in `fleet` mode as the operator identity, with the session default read only and
   the tool's own `SET TRANSACTION READ ONLY`. Preconditions checked first: Flyway head V041, no failed history
   row, `validate` clean, the known row `VALID`-shaped with 24 definitions and SHA-256 `b6e74a7a…f126`, full row
   fingerprint `6200847e20fc4dfc36a0fb6c1bb81d24`. Result: **exit `0`**, `summary rows=1 VALID=1
   LEGACY_EMPTY=0 LEGACY_UNKNOWN=0 LEGACY_MISSING_REQUIRED=0 MALFORMED=0 UNKNOWN_ADAPTER=0`, `result:
   COMPATIBLE`. Every connector, Flyway-history, column, policy, RLS-flag, grant and role fingerprint and the
   `connectors` write counters were identical before and after. **The runtime event-type data gate is
   SATISFIED.**
8. **Runtime event-type enforcement design / implementation plan — DONE** (documentation-only; see the next
   section). Implementation is **NOT STARTED**; the next slice is **E1**, under separate authorization.

## Runtime event-type enforcement — design and implementation plan (DESIGN ONLY, NOT IMPLEMENTED)

*Design slice ONLY, on documentation baseline `46068c0` (functional baseline `0523356`). No production code, test,
migration, SQL, grant, role, credential, compose or configuration change was made, and nothing was activated.
Runtime event-type enforcement is **NOT IMPLEMENTED**; the validate and classify lookups are still the permissive
placeholders. Declaration data gate: **SATISFIED** (post-repair fleet preflight, 2026-09-30). Enforcement design:
**DONE** (this section). *(Update: D1–D4 were APPROVED with E1, and D4 was amended — see "E1 — validate
contract-read database authority" below. E1 is DONE; runtime enforcement is still NOT IMPLEMENTED; NEXT is
E2.)* *(Update: E2 is DONE and NOT MOUNTED — see "E2 — validate contract lookup + pure decision core" below.
Runtime enforcement is still NOT ACTIVE; NEXT is E3.)* *(Update: E3 is DONE — enforcement is MOUNTED in validate's
source but NOT DEPLOYED; real-development enforcement is NOT ACTIVE; NEXT is E4 — see "E3 — mount event-type
enforcement in validate" below.)* *(Update: E4 is DONE — classify's placeholder and synonym are retired; validate is the sole
declaration authority in source — see "E4 — retire classify declaration placeholder / synonym" below. NEXT is E5.)*
*(Update: E5 is DONE — the validate credential + runtime tooling exists and is proven only in disposable infrastructure;
real-development `orqentra_validate` is NOT PROVISIONED and E3/E4 are NOT DEPLOYED — see "E5 — validate credential +
runtime tooling" below. NEXT is H1; E6 stays BLOCKED until H1 is DONE.)* *(Update: the Runtime Event-Type H1 — Discovery / Declaration Coverage Guard design is
DONE — see that section at the end of this document; implementation NOT STARTED; NEXT is H1a.)*

### Source facts the design rests on

- **Where the lookup key lives.** Ingest publishes the raw event after the authenticated binding (Item 12): the
  service token's organization, and `PgConnectorBindingLookup` proving under RLS, as `orqentra_ingest`, that
  `connector_id` exists in that organization, is enabled, and has exactly the submitted `source_system`. Validate
  verifies the five headers, the body schema and header/body `organization_id` equality before any tenant work.
  `payload` is passed through untouched; every adapter stamps `payload._source_event_type`
  (`OdooModelAdapters`, `BusinessCentralEventMapper`). Resolve and classify spread the event onward, so
  `organization_id`, `connector_id`, `source_system` and `payload._source_event_type` reach every stage.
- **No contract version travels.** No envelope header or body field carries a configuration revision, declaration
  hash or contract version at any stage.
- **Placeholders.** Validate's `ConnectorContractService.lookup` returns a permissive contract for any non-empty
  pair (source-system list empty = accept all). Classify's `EventTypeContractService.lookupContract` always returns
  `null`, which `isEventTypeDeclared` treats as declared (and logs the unverified event type); an empty declared
  list also means "accept all".
- **Database access today.** Validate: Redis only, no PostgreSQL. Classify: no Redis, no PostgreSQL. Ingest: the
  `orqentra_ingest` direct login (NOSUPERUSER, NOBYPASSRLS, NOINHERIT, no memberships, owns nothing, table-level
  `SELECT` on `connectors`), provisioned by the operator script `infra/docker/postgres/operator/orqentra_ingest_grants.sql`
  (not Flyway), a DPAPI credential tool and a compose overlay.
- **RLS.** `connectors` has `ENABLE` + `FORCE ROW LEVEL SECURITY` and the V016 `tenant_isolation` policy on
  `NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID` — no context, no rows.
- **Delivery.** Validate and classify consume with KafkaJS `eachMessage` and auto-commit: an offset commits only
  when the handler resolves; a throw leaves it uncommitted and the record is redelivered. Every terminal refusal
  awaits its canonical DLQ publication before returning. The contiguous `PartitionCommitTracker` exists only in
  store.
- **Declarations.** Registration requires a non-empty list of objects with a non-blank `event_type`, declarable for
  the adapter and covering its required set; duplicates are not rejected. An update that carries
  `event_type_definitions` **replaces** the set — so a declaration can be narrowed at any time.
- **Vocabulary.** The canonical code is **`CONNECTOR_UNKNOWN_EVENT_TYPE`** (`contracts/error-codes.md`, 422 "Event
  type not declared in connector's event type contract"; `packages/shared-types`; validate's closed DLQ vocabulary;
  the Master Documentation's validate TARGET). Classify's DLQ vocabulary also holds **`CONNECTOR_UNDECLARED_EVENT_TYPE`**
  (detail `event_type_contract`) — a synonym that has never been produced in production.

### 1. Enforcement boundary — validate ONLY

**Validate** is the single enforcement point. At that point the organization is verified, the connector binding
was proven by ingest, and nothing tenant-derived has been produced yet. Validate's checks, in order:

1. the connector exists in the verified organization;
2. its stored `source_system` equals the event's;
3. its stored declaration is usable;
4. `payload._source_event_type` is a member of it.

**Classify does not look anything up.** Its placeholder is retired in a later slice (E4, after approval D1).
Classify keeps proving what it already proves: resolved-envelope integrity, organization agreement, and rule
classification over the carrier.

**Resolve, enrich and store** need no declaration lookup.

Why not both stages:

- Resolve runs between the two stages, and has side effects: it writes the entity cache, and in the target
  architecture canonical entities and merge proposals. A classify refusal would therefore come after work the
  refusal cannot undo.
- Without a carried contract version, a second check re-judges an already-accepted event against a possibly
  narrowed declaration. That makes it a correctness hazard, not defence in depth.
- It would double the database load, and add a PostgreSQL identity to a service that has none.
- It does not help against record injection into internal topics either. `service_name` is an integrity
  assertion, not authentication; Kafka ACLs are that control.

**Ingest was evaluated and rejected as the boundary.** Its role is authentication and binding. Refusing there would
change its HTTP contract and the dispatch-claim semantics. The Master Documentation places event-contract
validation in the normalization stages.

### 2. Lookup authority and shape

**Key:**

- the **verified `organization_id`**: the header value, equal to the body's (already checked in validate step 1b);
- the body **`connector_id`**, which ingest has bound to that organization.

The row is read under that organization's RLS context, with an explicit `organization_id` predicate as defence in
depth. A forged `connector_id` can therefore only ever match a connector of the same organization.

**Event type:** `payload._source_event_type` only, read verbatim. The lookup never uses `source_raw`, display text
or an inferred identity.

**SQL:**

```sql
SELECT source_system, event_type_definitions FROM connectors WHERE id = $1 AND organization_id = $2
```

It runs inside `BEGIN READ ONLY`, after `set_config('app.current_organization_id', $org, true)`, which makes the
tenant context transaction-local.

**Returned value:** a narrow `ConnectorEventContract`: `sourceSystem` plus a `ReadonlySet<string>` of declared
types, or `NotFound`, or `Unusable`. No other column is selected or returned.

**Structural rule:** the same as the preflight classifier.

- The declaration must be a JSON array.
- Every entry must be an object whose `event_type` is a non-blank string, kept exactly as stored.
- Any invalid entry makes the whole declaration **unusable**, and an empty array is **unusable**. The old "empty =
  accept all" behaviour is removed.
- Duplicate entries are harmless: set membership.

**Matching** is ordinal: exact code-unit equality, with no trim, case folding or Unicode normalization.

**Deliberately excluded from the contract:**

- `enabled`: ingest checks it at submission, and refusing an already-accepted event because the connector was
  disabled later would turn a declaration check into execution eligibility;
- configuration revision and verified revision;
- ownership / eligibility state;
- pending mutations.

**Missing row:** "does not exist", "belongs to another tenant" and "hidden by RLS" are all zero rows and all the
same `NotFound` outcome.

### 3. Database / RLS design (E1)

**Role:** a new direct login, **`orqentra_validate`**. Its password is validate's alone.

- **Attributes:** `LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT`.
- **Memberships and ownership:** zero memberships; owns nothing.
- **Privileges:**
  - `CONNECT` on the database and `USAGE` on schema `public`;
  - **column-level** `SELECT (id, organization_id, source_system, event_type_definitions) ON public.connectors`
    and nothing else.

  This is narrower than `orqentra_ingest`'s table-level grant: `credential_ref`, `configuration`, `ues_mapping`
  and every other column stay unreadable.

**Provisioning:**

- The grants live in a new operator script, `infra/docker/postgres/operator/orqentra_validate_grants.sql`. It
  follows the ingest pattern: a pre-grant fail-closed posture guard, revoke-then-grant, idempotent, and no
  password.
- The role is created out-of-band by a credential tool (E5).

**V042 is NOT required.** There is no schema change and no data change, and in this repository grants and roles
are operator scripts, never Flyway migrations.

**Pool:**

- a small dedicated `pg` pool: at most 5 connections (validate processes one message per partition assignment at
  a time);
- 3 s connection timeout, 3 s `statement_timeout`, and `application_name` `orqentra-validate`;
- idle errors are swallowed with a fixed message.

**Transaction handling:** one checked-out client and one transaction per lookup. The client is destroyed unless
COMMIT or ROLLBACK is observed to have ended the transaction. This is the `PgConnectorBindingLookup` discipline.

### 4. Decision matrix (validate)

| condition | validate action | classify action | DLQ? | offset commit? | transient? | reason / detail code |
|---|---|---|---|---|---|---|
| declared type | publish validated → mark dedup | normal | no | yes, after publish + mark | — | — |
| undeclared type | refuse | never sees it | yes | yes, only after DLQ publish + mark | no | `CONNECTOR_UNKNOWN_EVENT_TYPE` / `event_type_contract` |
| carrier missing | refuse | — | yes | after DLQ | no | `CONNECTOR_UNKNOWN_EVENT_TYPE` / `event_type_contract` |
| carrier empty string | refuse | — | yes | after DLQ | no | `CONNECTOR_UNKNOWN_EVENT_TYPE` / `event_type_contract` |
| carrier not a string / payload not an object | refuse | — | yes | after DLQ | no | `CONNECTOR_UNKNOWN_EVENT_TYPE` / `event_type_contract` |
| stored declaration empty | refuse | — | yes | after DLQ | no | `CONNECTOR_UNKNOWN_EVENT_TYPE` / `connector_contract` |
| stored declaration malformed | refuse | — | yes | after DLQ | no | `CONNECTOR_UNKNOWN_EVENT_TYPE` / `connector_contract` |
| duplicate stored entries | treated as one set | — | no | normal | — | — |
| connector not found under RLS (missing / foreign / hidden) | refuse | — | yes | after DLQ | no | `CONNECTOR_UNKNOWN_EVENT_TYPE` / `connector_contract` |
| stored `source_system` ≠ event's | refuse | — | yes | after DLQ | no | `CONNECTOR_UNKNOWN_EVENT_TYPE` / `body.source_system` |
| database unavailable | throw | — | **no** | **no**, redelivered | yes | none (closed log only) |
| database timeout | throw | — | **no** | **no** | yes | none |
| permission / configuration / tenant-context error, row-shape error | throw | — | **no** | **no** | yes (operator fault) | none |
| DLQ publish fails | throw | — | — | **no** | yes | — |

Notes on the matrix:

- **Precedence:** connector → source system → declaration usable → carrier and membership.
- **Detail codes:**
  - `event_type_contract` is the one additive entry in validate's closed detail vocabulary
    (`dlq_schema_version` unchanged).
  - `connector_contract` and `body.source_system` already exist in it.
- **Duplicate events** are still skipped by the existing dedup check, before any lookup.
- **Why an empty or malformed declaration is terminal, not held:**
  - Raw partitions are keyed `org:connector` and shared by tenants. Holding the partition would let one tenant's
    corrupt row stall other tenants.
  - Registration forbids both states, and the fleet preflight is the operator control that detects them.
  - Validate additionally logs the closed flag `declaration_unusable` with the connector id, so operators can
    tell this case apart from "connector not found".

### 5. In-flight contract change

Enforcing once at validate removes the validate→classify race. **A declaration change takes effect at validate
time**:

- an event already past validate is never re-judged downstream;
- a raw event not yet validated is judged against the declaration in force when validate reads it. This is the
  intended meaning of narrowing a declaration.

The design adds no envelope field. Carrying a fingerprint would touch the resolve, classify, enrich and store
schemas for no benefit once only one stage decides.

### 6. DLQ, delivery and privacy

**DLQ record:**

- **Topic:** `orqentra.dlq.pipeline`.
- **Envelope:** the canonical record, `dlq_schema_version` 1, `refused_by` `orqentra-validate`.
- **Organization and identifiers:** the record carries the verified `organization_id` (`organization_verified`
  true), with `connector_id`, `source_event_id` and `source_idempotency_key` re-checked canonical. This is
  already the case for `CONNECTOR_UNKNOWN_EVENT_TYPE`.
- **Never written:** the event type, the payload, `source_raw` and any declaration content. The schema has no
  field for any of them.

**Ordering:** DLQ publish → dedup mark → return, so the offset is commit-eligible only after both. A database
failure throws and never produces a DLQ record. This is the existing throw-and-redeliver contract (KafkaJS
retries, then the consumer restarts from the last committed offset). No retry engine is added.

**Logging:** closed fields only. Never logged: the event type value, the payload, `source_raw`, declaration JSON,
SQL, parameters, or driver / server error text.

### 7. Discovery / declaration drift

**The risk:** the stored declaration is static, but an Odoo discovery refresh plus a model-selection change can make
the adapter emit a type that is not declared.

**After enforcement:** such events are refused as `CONNECTOR_UNKNOWN_EVENT_TYPE` / `event_type_contract`. The
operator sees the DLQ record and validate's warn log, both naming the connector.

**Recovery:**

- The operator updates the declaration through the existing connector update API. That path is validated
  against the adapter catalog, and replaces the set.
- Refused events are **not** replayed automatically. Recovering them is the existing DLQ-consumer / replay debt,
  and while that debt stands, recovery depends on raw-topic retention.

**Scope:** enforcement can ship first, because the live declaration covers the audited discovery selection. The
E6 cutover re-verifies that the latest discovery snapshot is still the audited one. A discovery-coverage guard,
which would refuse a model selection whose types are undeclared (or offer an audited declaration expansion), is
**later hardening H1**. Nothing expands a declaration automatically. *(Update: designed as "Runtime Event-Type H1 — Discovery / Declaration Coverage Guard" at the end
of this document — coverage becomes an execution-admission precondition.)*

### 8. Performance

- **First implementation: no cache.** One short read-only transaction per non-duplicate event. Correctness comes
  first, and a stale cache that has missed a widened declaration would wrongly refuse events terminally.
- **Later H2:** an in-process cache keyed by `(organization_id, connector_id)`, with a short TTL. It must never
  let a stale refusal become terminal. There is no Redis for this.

### 9. Configuration and activation

**Configuration:**

- **Keys:** `POSTGRES_HOST`, `POSTGRES_PORT`, `POSTGRES_DB`, `POSTGRES_USER` (literal `orqentra_validate`) and
  `POSTGRES_PASSWORD`. They are validated at startup, like ingest's.
- **Secret delivery:** DPAPI-stored credential → one `docker compose` child environment → `${...:?}` in a compose
  overlay. There are no secrets in tracked files, and `.env` is not a source.

**Startup:**

- A read-only posture check, like ingest's, must pass: the role name, every attribute, zero memberships, owns
  nothing, the exact column `SELECT` set, no other column readable, and no write verb.
- A missing configuration or a failed posture check refuses start. There is **no permissive fallback**.

**Activation:**

- There is **no runtime feature flag**, so there is no permanent bypass. Activation is deploying the enforcing
  build with its credentials (E6), and rollback is the previous image (a documented runbook step, not a switch).
- After E3, a validate image rebuilt without database configuration refuses to start, as the ingest S5 image does.
- There is no observe-only mode. The declaration data gate already played that role over stored data, and E6
  re-runs it immediately before cutover.

### 10. Permanent test plan

**Unit tests:**

- ordinal match, including case, whitespace and Unicode-variant near-misses;
- refusal of an undeclared type;
- missing, empty and non-string carriers, and a non-object payload;
- empty, non-array and invalid-entry declarations;
- duplicate declaration entries;
- a source-system mismatch;
- precedence;
- no `source_raw` fallback: a correct type placed only in `source_raw` is refused;
- closed result and error objects that carry no value.

**Real PostgreSQL / RLS tests** (disposable cluster, as the direct `orqentra_validate` login, running the committed
grant script):

- reads its own tenant's contract;
- a foreign tenant is indistinguishable from missing;
- without context, zero rows;
- the context is transaction-local: nothing leaks to the next borrower;
- `credential_ref`, `configuration`, `ues_mapping` and `SELECT *` are denied;
- other tables are denied;
- every write verb is denied;
- `NOSUPERUSER`, `NOBYPASSRLS` and `NOINHERIT` hold, with no memberships;
- the grant script refuses a role with a non-compliant posture;
- the startup posture check refuses each deviation.

**Kafka / delivery tests** (disposable Kafka, Redis and PostgreSQL):

- an undeclared event reaches the DLQ, and its offset commits only after the DLQ publish and the dedup mark;
- a DLQ publish failure prevents the commit;
- a database outage prevents the commit, produces **no** DLQ record, and the record is redelivered after
  recovery;
- a declared event flows to the validated topic.

**Privacy tests:**

- no event type, payload, `source_raw`, declaration or credential in any log or DLQ record;
- a foreign connector produces the same outcome as a missing one.

**Mutation probes that must fail tests:**

- bypassing the lookup;
- case-insensitive comparison;
- reading `source_raw`;
- committing before the DLQ publish;
- turning a database failure into a DLQ refusal;
- removing the tenant context, or making it session-level;
- a privileged or `BYPASSRLS` role;
- a table-level or wider grant;
- ignoring a missing carrier;
- restoring "empty = accept all";
- dropping the source-system check.

**Existing suites that must stay green:**

- **validate:** `validation.service.spec`, `dlq-record.spec`, `raw-envelope.spec`,
  `structural-verification.integration.spec`, `delivery-integrity.integration.spec`, `kafka.module.spec`,
  `redis.service.spec`, `health.controller.spec`; harnesses `scripts/test-validate-structural-harness.ps1` and
  `scripts/test-validate-delivery-harness.ps1`;
- **classify:** `classification.service.spec`, `event-type-contract.service.spec`, `event-type-carrier.spec`,
  `dlq-record.spec`, `resolved-envelope.spec`, `structural-verification.integration.spec`; harness
  `scripts/test-classify-structural-harness.ps1`;
- the resolve and enrich `dlq-record.spec`, which pin cross-service vocabularies;
- `scripts/test-pipeline-dlq-contract.ps1` and `scripts/test-pipeline-producer-headers.ps1`;
- the ingest suites plus `scripts/test-ingest-rls-harness.ps1` and `scripts/test-ingest-binding-rls-harness.ps1`
  (they share the cluster-wide role namespace);
- `OrqentraApi.Tests` in full (Tenancy, Migration, including `IngestGrantScriptGuardTests` and the migration
  freezes, and the preflight / repair tests).

### 11. Implementation slices

| slice | purpose | expected files / components | tests / proof | activation | dependency |
|---|---|---|---|---|---|
| **E1** | validate contract-read database authority | new `infra/docker/postgres/operator/orqentra_validate_grants.sql`; new disposable-cluster harness `scripts/test-validate-contract-rls-harness.ps1`; a grant-script guard test in `OrqentraApi.Tests/Migration` | real-PostgreSQL privilege / RLS proofs and grant-script guards (section 10); the harness's own mutation probes | none: nothing applied to real development, no role created there | design approval |
| **E2** | validate contract lookup + pure decision core, NOT mounted | `orqentra-validate`: `pg` dependency; `PgConnectorContractLookup` (the SQL from section 2); `ConnectorEventContract` parsing; the pure decision function; carrier reader | unit tests + real-PostgreSQL integration tests as `orqentra_validate` on the disposable cluster; the placeholder stays wired, so behaviour is unchanged | none | E1 |
| **E3** | mount enforcement in validate | `validation.service.ts` (replace the placeholder); remove `ConnectorContractService`; env loader + pool + startup posture check; validate DLQ detail `event_type_contract` (the schema's validate branch + `dlq-event.interface.ts`); `test-pipeline-dlq-contract.ps1` update | Kafka / delivery / privacy tests in disposable Kafka + Redis + PostgreSQL; the mutation probes; existing validate suites | code-complete; not deployed | E2 |
| **E4** | retire classify's placeholder | remove `EventTypeContractService` and its permissive fallback and event-type log; the classify DLQ vocabulary decision; Master Documentation classify TARGET amendment | classify suites + `test-pipeline-dlq-contract.ps1`; proof that classify has no lookup | no behaviour change (already permissive) | E3 + approval **D1** |
| **E5** | credential + runtime tooling | `scripts/validate-db-credential.ps1` (DPAPI, provision-role runs the committed E1 script unmodified); compose overlay for validate; runtime tool (render / activate / rollback / status) | tool tests modelled on `test-ingest-db-credential.ps1` / `test-ingest-runtime.ps1` | none | E3 |
| **E6** | real-development cutover (runtime-only, separately authorized) | none in Git | pre-checks: fleet preflight exit 0, latest discovery snapshot == audited, V041 head, posture; then provision, grant, deploy; before/after fingerprints | **ACTIVATES** enforcement | E5 (+ E4 if approved first) **+ H1 (mandatory — approved D4 amendment)** |
| **E7** | closeout | docs | — | — | E6 |

**Later hardening:** H1, the discovery / declaration coverage guard; H2, the contract cache; the existing
DLQ-consumer / replay debt.

**Exact next slice: E1 — VALIDATE CONTRACT-READ DATABASE AUTHORITY.** It is the smallest step that everything else
depends on. It proves the least-privilege, RLS-scoped read before any service code relies on it, and it changes
no runtime behaviour.

### 12. Open decisions requiring approval — *ALL APPROVED with E1 (D4 amended); see the E1 section*

- **D1.** Enforce once, at validate, and retire classify's lookup placeholder together with its synonym
  `CONNECTOR_UNDECLARED_EVENT_TYPE`. This amends the Master Documentation's classify TARGET, and is therefore an
  architecture change.
- **D2.** The Master Documentation's validate TARGET also says refusals are "logged to the connector's sync log".
  The recommendation is to defer that. The canonical DLQ record plus validate's closed log are the record, because
  a sync-log write would give a pipeline role a write grant.
- **D3.** Approve the new runtime role `orqentra_validate` and its column-level grant.
- **D4.** Ship enforcement before the discovery-coverage guard H1, with the E6 pre-check that discovery is
  unchanged. The alternative is to require H1 first.

## E1 — validate contract-read database authority (DONE; NON-ACTIVATING)

*Infrastructure / security slice ONLY. It adds the operator grant script, its permanent guard tests and the
disposable real-PostgreSQL harness.*

*Nothing else changed:*
- *nothing was provisioned or applied in real development: no `orqentra_validate` role, grant or credential exists
  there;*
- *no `orqentra-validate` code, configuration or dependency changed;*
- *the placeholder lookup is still wired;*
- *no migration was added: V041 stays the head, and V042 is absent and unreserved.*

*Runtime event-type enforcement is **NOT IMPLEMENTED**.*

**Approved decisions (recorded with this slice).**

- **D1.** Declaration enforcement happens **once, in `orqentra-validate`**. Classify will not become a second
  declaration authority. Its permissive placeholder and the `CONNECTOR_UNDECLARED_EVENT_TYPE` synonym are
  retired in a later approved slice (E4).
- **D2.** The enforcement record is the canonical pipeline DLQ plus closed operational logging. There is **no
  sync-log write** and no pipeline database write grant.
- **D3.** A dedicated runtime identity, `orqentra_validate`, with the surface below.
- **D4 (amended).** Implementation may proceed before discovery-coverage hardening, but **real-development
  enforcement activation / cutover (E6) is BLOCKED until a discovery-coverage guard, or an equivalent enforced
  declaration-update gate, exists (H1)**. A one-time cutover check that the Odoo discovery snapshot still equals
  `b7b42c92…` is not sufficient, because discovery may change afterwards.

**The authority.** `infra/docker/postgres/operator/orqentra_validate_grants.sql` is an operator script, never
Flyway. It is:

- password-free;
- idempotent;
- **one transaction**: every GRANT, REVOKE and assertion commits together, and any failed assertion rolls the
  whole run back.

Target role: the literal `orqentra_validate`, which must already exist. The script never creates or alters a
role; E5 owns creation and the credential.

1. **Pre-grant fail-closed guard.** The script refuses a missing role and each of:
   - NOLOGIN;
   - SUPERUSER, BYPASSRLS or REPLICATION;
   - CREATEDB or CREATEROLE;
   - INHERIT;
   - any role membership;
   - ownership of the database, or of any schema, table / view / matview / foreign table / sequence, or
     function in it.

   The refusal names only the violated attribute.
2. **Normalization.**
   - `REVOKE ALL PRIVILEGES ON ALL TABLES` and `ON ALL SEQUENCES IN SCHEMA public`: a table-level revoke also
     removes column grants;
   - `REVOKE CREATE ON SCHEMA public`.
3. **Grant.**
   - `CONNECT` on `current_database()`;
   - `USAGE` on `public`;
   - **`SELECT (id, organization_id, source_system, event_type_definitions) ON public.connectors`**, and nothing
     else: no table-level SELECT, no write verb, no sequence, no function.
   - `credential_ref`, `configuration`, `ues_mapping` and every other column, including future ones, stay
     unreadable.
   - PUBLIC and DEFAULT PRIVILEGES are untouched.
4. **Effective-privilege verification.** It checks by any route — direct, PUBLIC or membership — and raises and
   rolls back on any deviation:
   - posture and memberships;
   - CONNECT, USAGE, and no CREATE;
   - no table-level privilege on `connectors`;
   - exactly the four readable columns, with no column INSERT, UPDATE or REFERENCES;
   - no table- or column-level privilege on any other relation in `public`;
   - no sequence privilege.

**Executed proof.** `scripts/test-validate-contract-rls-harness.ps1` runs in a **throwaway PostgreSQL cluster**.
Roles are cluster-wide, so the literal role cannot be created in the shared development cluster. The cluster:

- is `postgres:16-alpine` on its own labelled network, with **no published port**;
- has a per-run random owner password;
- is provably fresh: it holds no `orqentra` database;
- is never real development, and needs **no real-development credential**.

The harness runs the Flyway chain V001 → V041 and seeds two tenants. It runs the committed script
**byte-for-byte**, and every refusal and drift case re-creates the literal role. Every claim is **executed as a
direct password login** of `orqentra_validate`. It connects over the container's network address: the image
trusts loopback, and a wrong-password refusal proves the path is really `scram-sha-256`.

**100 checks, all passing:**

- **Refusals and posture:**
  - the missing role is refused, and the script creates none;
  - the compliant role is accepted;
  - posture, zero memberships, owns nothing;
  - catalog: exactly four column SELECTs and no table grant;
  - no EXECUTE on any callable SECURITY DEFINER function. The V033 resolver is refused when executed; the V033
    trigger function has PUBLIC EXECUTE, but it cannot be called outside a trigger.
- **Login and escalation:** `session_user = current_user = orqentra_validate`; a wrong password is refused;
  `SET ROLE` to the owner is refused.
- **Tenant isolation:**
  - own-tenant reads (both tenants) with `BEGIN READ ONLY`, a transaction-local `set_config(…, true)` and an
    explicit `organization_id` predicate;
  - RLS alone lists exactly the tenant's own connectors;
  - no, empty or malformed context → zero rows, or 22P02;
  - a foreign connector is invisible even when the predicate names its organization;
  - **missing and foreign produce byte-identical results.**
- **Context lifetime:**
  - after COMMIT and after ROLLBACK the context is unset and zero rows are visible on the same session;
  - a control proves a session-level context *does* leak, so the lifetime check can fail.
- **Columns:**
  - the four columns are readable;
  - `credential_ref`, `configuration`, `ues_mapping`, `SELECT *`, a whole-row reference and each of the other
    29 connector columns are refused (42501).
- **Other relations:** all 28 other relations in `public` are refused.
- **Writes:** INSERT, UPDATE, DELETE and TRUNCATE are refused, and the fixture is byte-identical afterwards.
- **Replay:** the privilege snapshot is identical after a second run.
- **Drift normalization.** A re-run removes all of the following and restores the exact approved snapshot, and
  `credential_ref` is refused again when executed:
  - table SELECT;
  - UPDATE;
  - SELECT on the forbidden columns;
  - column INSERT and REFERENCES;
  - SELECT on `users` and `organizations`;
  - CREATE on `public`;
  - sequence USAGE.
- **Refusal matrix, with nothing left behind.** Each case is refused by name, and nothing lands:
  - SUPERUSER, BYPASSRLS, REPLICATION, CREATEDB, CREATEROLE, INHERIT, NOLOGIN;
  - membership;
  - owning a table;
  - owning a schema;
  - PUBLIC widened (SELECT on `users` to PUBLIC). This case is caught by the post-grant verification, and the
    single-transaction rollback proves none of the already-issued grants survived.

**Permanent guards.** `OrqentraApi.Tests/Migration/ValidateGrantScriptGuardTests` has 15 tests that read the real
committed file, with comments and literals stripped. They pin:

- the role name;
- ON_ERROR_STOP and a single transaction, with verification before COMMIT;
- no CREATE or ALTER ROLE, no password or connection secret, no DEFAULT PRIVILEGES, no OWNER TO, no GRANT OPTION;
- only `orqentra_validate` as grantee and revokee: never PUBLIC, never another role;
- **exactly one table grant, column-level, whose column set equals the approved four**, with no forbidden column;
- no write verb, no ALL, no sequence, no function;
- only schema USAGE and a `current_database()` CONNECT;
- normalization before the grant;
- every posture, membership and ownership guard before the first privilege change;
- a verification that uses `has_column_privilege` / `has_any_column_privilege` over an approved array equal to
  the grant's columns;
- no migration naming the role;
- the harness existing, running the committed file, using no real-development credential or port, publishing no
  port, and keeping its disposability guard.

**Fixture gate.** The harness seeds connector rows, so it is registered in `EventTypeDeclarationPreflightTests`'s
permanent fixture gate (3 rows). Each seeded declaration is spelled inline and is `VALID` for its adapter: Odoo
`sale_order_created`, and Business Central's two required types. The existing gate refused the first draft,
which shared one Odoo declaration across an Odoo and a Business Central row.

**Non-vacuity.** Each mutation was applied to the committed script, or each probe to the disposable cluster, then
reverted. Every one was caught, and the script was restored byte-identically (SHA-256
`456f9c98…9f72c65`). The mutation-by-mutation record is in the table below.

| mutation / probe | caught by | result |
|---|---|---|
| M1 table-level `SELECT` on `connectors` | guards `GrantsExactlyTheFourApprovedConnectorColumns_NeverTableLevel`, `NormalizesBeforeGranting`; harness (the script's own verification raised and rolled back → 19 checks) | CAUGHT |
| M2 `SELECT credential_ref` | guards `NeverGrantsAForbiddenColumn`, `GrantsExactlyTheFour…`; harness (19) | CAUGHT |
| M3 `SELECT configuration` | same two guards; harness (19) | CAUGHT |
| M4 `SELECT ues_mapping` | same two guards; harness (19) | CAUGHT |
| M5 column `UPDATE` granted | guards `GrantsNoWriteVerb…`, `GrantsExactlyTheFour…`; harness (19) | CAUGHT |
| M6 BYPASSRLS allowed (pre- and post-check removed) | guard `RefusesEveryForbiddenPosture…BeforeAnyChange`; harness `defect 'bypassrls'` refusal + nothing-landed (2) | CAUGHT |
| M7 role membership allowed (both checks removed) | same guard; harness `defect 'membership'` refusal + nothing-landed (found 5) (2) | CAUGHT |
| M8 coordinated widening: grant AND verification array gain `credential_ref` | guards `NeverGrantsAForbiddenColumn`, `VerifiesTheEffectiveColumnSurface…`, `GrantsExactlyTheFour…`; harness catalog + executed `credential_ref` denial + column sweep (4) — independent of the script's self-check | CAUGHT |
| probe `disable-rls` | harness: RLS catalog, no-context / empty-context rows, foreign visibility, lifetime (9) | CAUGHT |
| probe `no-force-rls` | harness: RLS catalog assertion (1) — FORCE is not behavioural for a non-owner role | CAUGHT |
| probe `permissive-policy` (foreign-tenant isolation removed) | harness: policy set, foreign visibility, no-context rows, lifetime (9) | CAUGHT |
| probe `bypassrls-after-grant` | harness: posture, login identity, isolation (14) | CAUGHT |
| probe `session-context` | harness: COMMIT lifetime check (1); ROLLBACK correctly reverts even a session-level `set_config` | CAUGHT |
| probe `no-tenant-context` | harness: own-tenant reads, RLS listing, lifetime, column read (6) | CAUGHT |

**What E1 does NOT do:**

- no `pg` dependency, configuration or lookup in `orqentra-validate`;
- no change to `ConnectorContractService`, `validation.service.ts`, Kafka handling, the DLQ or classify;
- no real-development role, grant or credential.

**Next: E2 — VALIDATE CONTRACT LOOKUP + PURE DECISION CORE (NOT MOUNTED)**, under separate authorization.

## E2 — validate contract lookup + pure decision core (DONE; NOT MOUNTED)

*Implementation slice that changes NO runtime behaviour. It adds, under `services/orqentra-validate/src/contract/`,
the PostgreSQL contract lookup, the strict stored-declaration parser, the `payload._source_event_type` carrier
reader and the pure decision core, with unit tests, a real-PostgreSQL integration spec, a new disposable harness and
a permanent not-mounted guard.*

*Nothing else changed:*
- *`validation.service.ts`, `ConnectorContractService` (the permissive placeholder), the Nest module graph, Kafka,
  dedup, offsets and the canonical DLQ envelope are untouched; the placeholder is still the lookup in use;*
- *no runtime pool, no `POSTGRES_*` configuration, no compose or `.env` change;*
- *classify is untouched (E4);*
- *nothing was provisioned or applied in real development: no `orqentra_validate` role, grant or credential exists
  there, and no real-development database was contacted;*
- *no migration: V041 stays the head; V042 is absent.*

*Runtime event-type enforcement is **NOT ACTIVE**. The E6 real-development cutover stays BLOCKED by D4 until H1.*

**Components.** Plain TypeScript: no Nest decorator, no pool, no `process.env`, no logging.

| file | role |
|---|---|
| `connector-event-contract.ts` | `ConnectorEventContract` (`sourceSystem` + `ReadonlySet` of declared types); the closed `ConnectorContractLookupResult` = `Found` / `Unusable(sourceSystem, defect)` / `NotFound`; the `ConnectorContractLookup` interface E3 injects; `parseStoredDeclaration` |
| `pg-connector-contract-lookup.ts` | `PgConnectorContractLookup`, the pinned `CONNECTOR_CONTRACT_SQL`, `ConnectorContractLookupFailed` |
| `source-event-type-carrier.ts` | `readSourceEventTypeCarrier` — the one reader of `payload._source_event_type` |
| `event-type-contract-decision.ts` | `decideEventTypeContract` — the pure decision; `CONNECTOR_UNKNOWN_EVENT_TYPE` and the three detail categories as internal constants |

`pg` (`^8.12.0`, resolved 8.21.0 — the version ingest already uses) and `@types/pg` were added to
`orqentra-validate`. The lockfile change is only the validate importer's two entries; there is no second PostgreSQL
client.

**The lookup.**

- **Key:** the VERIFIED organization (envelope header = body, canonical lowercase UUID) and the body
  `connector_id`.
- **Statements**, all pinned by a test, every value a bound parameter:
  1. `BEGIN READ ONLY`;
  2. `SELECT set_config('app.current_organization_id', $1, true)` — transaction-local, never session-level;
  3. `SELECT source_system, event_type_definitions::text AS event_type_definitions FROM connectors WHERE id = $1
     AND organization_id = $2`;
  4. `COMMIT` (or `ROLLBACK` on any failure after BEGIN).
- **Narrow read.** Only the two contract columns are selected; `id` and `organization_id` appear only in the
  predicate (all four are inside the E1 grant). `credential_ref`, `configuration`, `ues_mapping`, health,
  revisions and every other column are never named.
- **`::text` (a refinement of the design's SQL, same columns).** node-postgres' jsonb type parser is
  process-global and replaceable. Reading the server's canonical JSON text and parsing it in the lookup keeps the
  declaration parser's input independent of that, and makes "not JSON text" a row-shape fault instead of a
  declaration fact.
- **One client, one transaction** — the `PgConnectorBindingLookup` discipline. The client goes back to the pool
  only after COMMIT or a successful ROLLBACK; a failed BEGIN or ROLLBACK DESTROYS it.
- **Inputs.** A non-canonical verified organization is a caller defect: it throws before a connection is taken. A
  `connector_id` that is not a canonical UUID cannot name a connector ingest bound: it is `NotFound` with no round
  trip, rather than a 22P02 the future consumer would redeliver forever.
- **Missing row.** Missing, foreign-tenant and RLS-hidden connectors are the same frozen `NotFound` value, reached
  through the same four statements and also COMMITted. Nothing records which case occurred.
- **Infrastructure failure throws.** `ConnectorContractLookupFailed` has a fixed message and a closed `failure` code
  (`organization_not_canonical`, `connect`, `begin`, `statement`, `row_shape`, `rollback`). The driver error is
  neither wrapped nor chained. Row-shape faults — more than one row, a non-text `source_system`, a missing or SQL
  NULL `event_type_definitions`, or text that is not JSON — throw too. A failure is never `NotFound`, never
  `Unusable` and never a declaration refusal: the closed result union has no error member.

**The declaration parser** treats the stored value as untrusted. Usable means a non-empty JSON array whose every
entry is an object (not null, not an array) with an OWN `event_type` that is a non-blank string. "Blank" is exactly
.NET `string.IsNullOrWhiteSpace`, the rule of the preflight classifier and of registration (the JS `\s` class
differs: it counts U+FEFF and omits U+0085). Anything else is `Unusable` with a closed defect — `not_array`,
`empty`, `entry_not_object`, `event_type_missing`, `event_type_not_string`, `event_type_blank` — and never carries
the stored JSON. The V007 column default `{}` is `not_array`; an empty array is `empty`. **The historical "empty =
accept all" is gone.** Identifiers are kept exactly; duplicates collapse into one member.

**The carrier reader** takes the event BODY and reads only `payload._source_event_type` (an own property).
Statuses: `payload_not_object` (body or payload missing / null / array / scalar), `missing`, `not_string`, `empty`,
or `present` with the value verbatim. There is no fallback to `source_raw`, any other payload field, headers or
names. **Pinned:** a whitespace-only string is a present literal — not trimmed, not `empty` — and can never match,
because a declaration containing a blank identifier is itself unusable.

**The decision core.** Pure: no SQL, Kafka, Redis, logging, DLQ or commit. Inputs: the body `source_system`, the
carrier read and the lookup result. An input outside those closed types (a caught `Error`, `undefined`, an unknown
kind, a promise) THROWS `EventTypeContractInputRejected` instead of deciding.

**Permanent precedence** — connector facts before event facts, as approved (connector → source system →
declaration usable → carrier and membership):

| # | condition | pure result | future canonical code | future detail category | sensitive value included? |
|---|---|---|---|---|---|
| 1 | connector `NotFound` under RLS (missing / foreign / hidden) | refused, `connector_not_found` | `CONNECTOR_UNKNOWN_EVENT_TYPE` | `connector_contract` | no |
| 2 | stored `source_system` ≠ body `source_system` (exact ordinal) | refused, `source_system_mismatch` | `CONNECTOR_UNKNOWN_EVENT_TYPE` | `body.source_system` | no |
| 3 | stored declaration empty or malformed (`Unusable`) | refused, `declaration_unusable` | `CONNECTOR_UNKNOWN_EVENT_TYPE` | `connector_contract` | no |
| 4 | payload not an object / carrier missing / not a string / empty | refused, `carrier_*` | `CONNECTOR_UNKNOWN_EVENT_TYPE` | `event_type_contract` | no |
| 5 | carrier present but not a declared member (including case, whitespace and Unicode near-misses) | refused, `event_type_undeclared` | `CONNECTOR_UNKNOWN_EVENT_TYPE` | `event_type_contract` | no |
| 6 | found, source matches, usable, declared | `allowed` | — | — | no |
| — | database / infrastructure failure | **not a result**: the lookup throws `ConnectorContractLookupFailed` | none (E3: no DLQ, no commit) | none | no (fixed message) |

The 48-case cross product (4 contract states × 6 carrier states × 2 source cases) is asserted against an
independently written expectation, so a reordered branch fails tests. Results carry only `outcome`, `code`, `detail`
and `cause`: never the event type, payload, `source_raw`, declaration, source systems or identifiers.
`event_type_contract` exists only as an internal constant; validate's runtime DLQ vocabulary is unchanged until E3.

**Not mounted — and guarded.** `contract-not-mounted.spec.ts` walks the import graph from `src/main.ts`. It first
proves the walk reaches `app.module.ts`, `validation.service.ts` and the placeholder. It then fails if:

- any `src/contract/` file, or the `pg` package, is reachable from `main.ts`;
- a runtime file names an E2 component;
- a component gains a Nest decorator, a `Pool` / `Client`, `process.env`, a logger, Kafka or Redis, or a non-type
  `pg` import;
- `ValidationService` stops calling `this.contracts.lookup(event.connector_id, event.organization_id)` on
  `ConnectorContractService`;
- the `AppModule` import list or the `ConnectorModule` provider changes;
- any runtime file or `.env.example` gains `POSTGRES_` / `PGPASSWORD` / `DATABASE_URL`.

E3 inverts this guard deliberately.

**Executed proof — real PostgreSQL.** `scripts/test-validate-contract-lookup-harness.ps1`:

- starts a throwaway `postgres:16-alpine` on its own labelled network, with a per-run random owner password;
- publishes ONE port, `127.0.0.1:55435`, for Jest on the host. That connection reaches PostgreSQL from the Docker
  gateway, so `scram-sha-256` applies;
- **never contacts real development**, and refuses a cluster that is not fresh;
- runs Flyway V001 → V041 (asserting no V042) and seeds two tenants with four connectors;
- creates the literal `orqentra_validate` out-of-band and applies the committed E1 grant script **unmodified**
  (SHA-256 unchanged after the run);
- runs `connector-contract-lookup.integration.spec.ts` as a direct password login of that role, through the
  production `PgConnectorContractLookup`.

**25 harness checks and 42 / 42 spec tests, nothing skipped.** The spec proves:

- identity: `session_user = current_user = orqentra_validate`, the E1 posture and zero memberships, FORCE RLS, and
  exactly the four readable columns with no table-level SELECT;
- own tenant: Found, the correct source system, parsed membership (both Business Central types, even on a disabled
  connector — `enabled` is not the contract), duplicates collapsed, and the narrow result shape;
- an end-to-end pass through the pure core: declared → allowed; undeclared, case variant, `source_raw`-only and
  source mismatch → refused;
- a foreign tenant (both directions) is the identical `NotFound` value, through the identical statement sequence, as
  a missing connector; RLS alone lists only the tenant's rows;
- no context: the contract SELECT returns zero rows, and a lookup with its context dropped answers `NotFound`;
- context lifetime: after a Found and after a NotFound lookup, the SAME physical connection (a one-connection pool)
  has no context and sees zero rows; inside the lookup the transaction is READ ONLY with the verified organization;
  a control proves a session-level context leaks;
- denials (42501): `credential_ref`, `configuration`, `ues_mapping`, `enabled`, `connector_type`,
  `transport_mode`, `SELECT *`, a whole-row reference, INSERT, UPDATE (including of a contract column), DELETE,
  TRUNCATE and another table; the fixture is byte-identical afterwards;
- failures THROW and never decide: a forbidden column or `SELECT *` slipped into the SELECT, a statement timeout
  (57014), a malformed tenant context (22P02), a wrong password and an unreachable server all throw
  `ConnectorContractLookupFailed`. Each caught error fed to the decision core throws, and afterwards the pool answers
  correctly with no leaked context on any connection.

The harness seeds connector rows, so it is registered in `EventTypeDeclarationPreflightTests`'s fixture gate
(4 rows, each declaration VALID for its adapter, one deliberately duplicated entry).

**Tests.**

- **New validate unit tests:** 212 across five suites (parser, carrier, decision, lookup against a scripted client,
  not-mounted guard).
- **Full validate Jest:** 485 total / 432 passed / 0 failed / 53 skipped. The 220 pre-existing tests pass with
  **unchanged expectations**. The 53 skips are the 11 pre-existing harness-gated cases plus the 42 real-PostgreSQL
  cases, which ran in the harness.
- **Harnesses:** `test-validate-contract-lookup-harness.ps1` 25 / 25 (spec 42 / 42);
  `test-validate-structural-harness.ps1` 8 / 8 (spec 7 / 7) and `test-validate-delivery-harness.ps1` 8 / 8 (spec
  4 / 4), both unchanged and green — the behavioural proof that the runtime path did not move;
  `test-validate-contract-rls-harness.ps1` (E1) 100 / 100.
- **Fixture gate:** `EventTypeDeclarationPreflightTests` 54 / 54, including the new harness's four rows.
- **Full API (`OrqentraApi.Tests`):** 4298 total / 3879 passed / 0 failed / 419 skipped, run in 16 namespace shards
  against a disposable loopback Kafka. The skips are the infrastructure-gated cases (real-PostgreSQL / RLS against
  `orqentra_rls_test` in the shared development cluster — deliberately not contacted in this slice — plus the
  established Vault-gated and end-to-end cases). A single-process run is aborted by a PRE-EXISTING native crash
  (`AccessViolationException` in librdkafka `rd_kafka_metadata`, reached from `KafkaTelemetryWarmup` racing test-host
  disposal); it reproduces identically on the unmodified E1 baseline `a437d03`, and is recorded as debt, not fixed
  here.

**Non-vacuity.** Each mutation was applied to production code, the suites were run, and the file was restored and
verified byte-identical (SHA-256). Two precedence mutations first "failed" only by not compiling; they were
rewritten until they compiled, and then failed on the precedence matrix. One mutation (an empty `Found` set treated
as accept-all) first SURVIVED; a test now pins that a directly constructed empty contract refuses everything.

| mutation | catching test(s) | result |
|---|---|---|
| bypass lookup (permissive contract, no query) | lookup statement sequence, NotFound and failure tests (21) | CAUGHT |
| decision allows `NotFound` | outcomes + precedence matrix (14) | CAUGHT |
| lookup answers zero rows with a permissive contract | "zero rows → the one NotFound value" | CAUGHT |
| parser: empty declaration usable (accept all) | parser `empty` + `contractFromRow` Unusable (5) | CAUGHT |
| decision: empty declared set accepts all | "a Found contract with an EMPTY declared set refuses every event" (added after it survived) | CAUGHT |
| case-fold event types (decision / parser) | ordinal membership (2) / case-distinct identifiers (1) | CAUGHT |
| trim event types (carrier / parser) | never-normalized + whitespace pin (2) / preserved-exactly + BOM (3) | CAUGHT |
| whitespace-only carrier treated as empty | whitespace pin | CAUGHT |
| `source_raw` fallback | carrier no-fallback tests (13) | CAUGHT |
| remove the source-system comparison | outcomes + matrix (26) | CAUGHT |
| case-insensitive / trimmed source comparison | exact-equality tests (3) | CAUGHT |
| precedence: carrier judged before connector facts | precedence matrix (31) | CAUGHT |
| precedence: unusable before source mismatch | precedence matrix (13) | CAUGHT |
| foreign tenant distinguishable (`NotFound` with detail) | "zero rows → the one NotFound value" | CAUGHT |
| DB exception → `NotFound` | failure tests (12) | CAUGHT |
| connect failure → `NotFound` | connect-failure test | CAUGHT |
| row-shape fault → `Unusable` | row-shape tests | CAUGHT |
| DB exception → terminal refusal (decision accepts unknown input) | infrastructure-cannot-decide tests (6) | CAUGHT |
| driver error text leaks into the thrown error | fixed-error tests (11) | CAUGHT |
| session-level tenant context | SQL pins (2) | CAUGHT |
| query a forbidden column | SQL pins (2) | CAUGHT |
| `SELECT *` | SQL pins (2) | CAUGHT |
| drop the explicit `organization_id` predicate | SQL pins (2) | CAUGHT |
| offending event type in the result | outcomes + ordinal + leak tests (14) | CAUGHT |
| raw declaration in a parse failure | parser unusable + leak tests (7) | CAUGHT |
| read an inherited carrier | own-property test | CAUGHT |
| blank rule uses the JS `\s` class | BOM test | CAUGHT |
| mount: import the lookup into `validation.service.ts` | not-mounted guard (3) | CAUGHT |
| mount: reference the core from `connector.module.ts` | not-mounted guard (2) | CAUGHT |
| mount: a `pg` Pool in `app.module.ts` | not-mounted guard | CAUGHT |
| mount: make a component an `@Injectable` provider | not-mounted guard | CAUGHT |

Re-run against real PostgreSQL (the harness, integration spec only):

| mutation | real-PostgreSQL result |
|---|---|
| session-level tenant context | CAUGHT — no-context and context-lifetime tests (5) |
| forbidden column in the SELECT | CAUGHT — 42501 makes every own-tenant read throw (16) |
| `SELECT *` | CAUGHT (16) |
| DB exception → `NotFound` | CAUGHT — permission, timeout and context failures (4) |
| no tenant context at all | CAUGHT — own-tenant reads return NotFound (10) |
| drop the explicit `organization_id` predicate | **SURVIVED by design** — RLS still hides foreign rows, so defence in depth is invisible while the policy holds; the unit SQL pin catches it |

**Next: E3 — MOUNT EVENT-TYPE ENFORCEMENT IN VALIDATE**, under separate explicit authorization. The real-development
cutover (E6) remains BLOCKED by the D4 discovery / declaration coverage dependency (H1).

## E3 — mount event-type enforcement in validate (DONE; MOUNTED IN SOURCE, NOT DEPLOYED)

*Implementation slice that CHANGES validate's committed runtime behaviour. It mounts the E2 lookup, carrier reader and
pure decision core in `orqentra-validate`, removes the permissive placeholder, adds the mandatory database
configuration, the pool and the startup posture check, and proves the mounted path end to end against disposable
PostgreSQL, Kafka and Redis.*

*It deploys and activates NOTHING:*
- *nothing was provisioned or applied in real development: no `orqentra_validate` role, grant or credential exists
  there, and no real-development database, broker or service was contacted;*
- *validate was not rebuilt, redeployed or restarted; the running real-development container is the pre-E3 image;*
- *`infra/docker/docker-compose.yml` is unchanged (credential delivery and the compose overlay are E5). Consequence,
  intended by the design: a validate image REBUILT from this source without database configuration refuses to start;*
- *classify is untouched (E4); H1 is not implemented; no migration (V041 head, V042 absent).*

*Runtime event-type enforcement is **MOUNTED IN SOURCE** but **NOT ACTIVE in real development**. The E6 cutover stays
BLOCKED by D4 until H1.*

**Startup — fail closed, before the application exists** (`src/bootstrap.ts`, run by `main.ts`):

1. `loadValidateEnv` — `POSTGRES_HOST`, `POSTGRES_PORT` (digits, 1–65535), `POSTGRES_DB`, `POSTGRES_USER` (EXACTLY
   `orqentra_validate`) and `POSTGRES_PASSWORD` are mandatory; a refusal names the variables, never a value. There is
   no default and no fallback.
2. `createContractPool` — one dedicated pool: 5 connections, 3 s connection timeout, 3 s `statement_timeout`, 30 s
   idle, `application_name` `orqentra-validate`; idle errors are swallowed through a fixed callback.
3. `assertContractDatabasePosture` — one read-only catalog query, the E1 grant script's own verification as the
   authority. Required: `session_user = current_user = orqentra_validate`; LOGIN, NOSUPERUSER, NOBYPASSRLS, NOINHERIT,
   NOCREATEDB, NOCREATEROLE, NOREPLICATION; zero memberships; owns no relation, schema, function or the database;
   CONNECT; USAGE but not CREATE on `public`; no table-level privilege on `connectors`; readable `connectors` columns
   EXACTLY `event_type_definitions, id, organization_id, source_system`; no column INSERT / UPDATE / REFERENCES; no
   privilege on any other relation; no sequence privilege; `connectors` RLS enabled AND forced. A failure names the
   property and ends the pool. Nothing is ever granted or repaired by the service.

`main.ts` creates `AppModule.forRoot(runtime)` only after all three pass; on failure it writes the requirement-only
message (or a fixed one) and exits 1. `AppModule` has no static composition.

**Wiring.** `ContractDatabaseModule.register(runtime)` provides the ONE `CONNECTOR_CONTRACT_LOOKUP` —
`new PgConnectorContractLookup(runtime.pool)` — plus the pool's shutdown and the verified status. `src/connector/`
(`ConnectorContractService`, the "empty allowlist = accept all" placeholder) is deleted.

**ValidationService** keeps every earlier stage and its order: raw value → JSON → five-header envelope → body schema →
header/body organization equality → dedup check → **contract enforcement** → late arrival → validated publish → mark.
Enforcement is:

1. `lookupContract` — `this.contracts.lookup(event.organization_id, event.connector_id)`. On failure it writes ONE
   closed error log (`lookup_failure` = the closed failure code, the verified organization, the canonical connector id,
   the request id) and RETHROWS the same error.
2. `decideEventTypeContract({ eventSourceSystem: event.source_system, carrier: readSourceEventTypeCarrier(event),
   contract })` — the E2 core, unchanged.
3. Refused → `publishToDlq(verified(decision.detail))` → `markHandedOff` → one closed warn log
   (`failure_reason`, `failure_detail_code`, `refusal_cause`, organization, canonical connector id, request id) →
   return. Allowed → the existing validated publication, schema and headers unchanged.

**Enforcement semantics, mounted:**

| condition | action | DLQ | detail | dedup | throw? | commit-eligible? |
|---|---|---|---|---|---|---|
| declared | validated publish | no | — | after the publish | no | yes |
| undeclared (incl. case / whitespace / Unicode variants) | refuse | yes | `event_type_contract` | after the DLQ | no | yes |
| carrier missing / empty | refuse | yes | `event_type_contract` | after the DLQ | no | yes |
| carrier non-string / payload not an object / whitespace-only literal | refuse | yes | `event_type_contract` | after the DLQ | no | yes |
| connector NotFound (missing, foreign, hidden — indistinguishable) | refuse | yes | `connector_contract` | after the DLQ | no | yes |
| stored declaration empty / malformed | refuse | yes | `connector_contract` | after the DLQ | no | yes |
| stored ≠ body `source_system` | refuse | yes | `body.source_system` | after the DLQ | no | yes |
| database unavailable | — | **no** | — | **no** | **yes** | **no** (redelivered) |
| statement timeout (3 s) | — | **no** | — | **no** | **yes** | **no** |
| permission fault / server error | — | **no** | — | **no** | **yes** | **no** |
| configuration or posture failure | startup refused | — | — | — | process exits 1 | consumer never exists |
| DLQ publish fails | — | attempted, failed | — | **no** | **yes** | **no** |

**DLQ.** Only `orqentra.dlq.pipeline`, the canonical record, `refused_by = orqentra-validate`, reason
`CONNECTOR_UNKNOWN_EVENT_TYPE`. `event_type_contract` was added to validate's closed detail vocabulary in
`dlq-event.interface.ts` and in validate's branch of `contracts/pipeline-dlq-record.schema.json` — additive,
`dlq_schema_version` unchanged; resolve / classify / enrich branches untouched. The record carries no event type,
payload, `source_raw`, declaration, SQL, parameter or credential: the schema has no field for any of them.

**Readiness.** `/health/ready` adds `contract_database_verified` (the startup posture result) and is ready only when
Kafka, Redis AND that are true. A per-event lookup failure is not recorded as health state: it throws for that record,
which is redelivered. Liveness is unchanged.

**Guards.** E2's `contract-not-mounted.spec.ts` was deliberately replaced by `contract-mounted.spec.ts`, which walks the
import graph from `main.ts` and fails if: the E2 components or `pg` stop being reachable; `src/connector/`,
`ConnectorContractService` or `allowed_source_systems` return; `main.ts` creates the app before
`prepareValidateRuntime`; `AppModule` regains a static composition; bootstrap's config → pool → posture order or its
pool-ending refusal changes; any provider of the lookup token other than `new PgConnectorContractLookup(runtime.pool)`
appears; ValidationService stops injecting the token, calls the lookup other than once with (verified organization,
connector id), reimplements the carrier or membership logic, marks dedup before the refusal's DLQ publish, or swallows
/ converts a lookup failure; an E2 component gains Nest wiring, configuration or logging; `.env.example` stops naming the
literal role or gains a password.

**Existing suites migrated, deliberately.** `validation.service.spec` binds the lookup token to a double returning the
closed E2 results; the "allowlist" tests became exact source-mismatch tests, the old "empty allowlist accepts any
source" test is gone (that behaviour is the removed placeholder), and the default event now carries a declared
`_source_event_type`. `kafka.module.spec` composes the real `ContractDatabaseModule` over an inert pool. The structural and
delivery-integrity specs bind the token to an explicit declaring double — they prove Kafka / Redis semantics; the
real lookup is proved by the enforcement harness.

**Executed proof — mounted, end to end.** `scripts/test-validate-enforcement-harness.ps1` starts a throwaway PostgreSQL
(Flyway V001 → V041, the literal role created out-of-band, the committed E1 grant script UNMODIFIED, a two-tenant
fixture with canaries in `credential_ref` and `configuration`), a disposable Kafka (per-run cluster id, auto-create
off) and a disposable Redis, all loopback-only, and never contacts real development. It runs
`event-type-enforcement.integration.spec.ts`, which uses the PRODUCTION `prepareValidateRuntime` and
`AppModule.forRoot` composition — real consumer, ValidationService, lookup, producer and Redis — and observes the
broker's committed group offset. The disposable owner is used only to inject faults.

- **Startup (A):** no configuration, the owner as `POSTGRES_USER`, and a wrong password are refused with
  requirement-only or fixed messages; ten drifted postures — a `credential_ref` grant, table-level SELECT, a narrowed
  grant, a column write, another readable table, BYPASSRLS, INHERIT, a membership, CREATE on `public`, RLS not forced
  — each refuse startup naming the property; the compliant posture yields a verified runtime.
- **Mounted (B):** the lookup is the real `PgConnectorContractLookup` and readiness reports the verified database; a
  declared event runs lookup → validated publish → mark → commit; an undeclared one runs lookup → canonical DLQ
  (schema-valid) → mark → commit and is never validated; seven carrier defects and a `source_raw`-only type →
  `event_type_contract`; a foreign and a missing connector give identical `connector_contract` records, while the
  org-B connector under org B is found; empty and malformed stored declarations → `connector_contract`; a source
  mismatch → `body.source_system`.
- **Transient faults hold and recover:** a narrowed grant (42501), a table lock past the 3 s statement timeout, a
  canary-raising RLS policy and a stopped PostgreSQL each THROW — no validated publish, no DLQ, no mark, the committed
  offset does not move for the hold window — and the SAME record is processed once the fault is removed. A deleted DLQ
  topic makes the refusal's publish fail: no mark, no commit; once the topic exists the record is refused, marked and
  committed.
- **Privacy:** across every DLQ record, log line and thrown error of the run, none of the seven canaries (event type,
  payload, `source_raw`, `credential_ref`, configuration, declaration JSON, PostgreSQL error text) appears, nor
  `vault://`, "password", "permission denied" or "canceling statement"; every DLQ record conforms to the schema.

**Tests.**

- **Validate Jest (full):** 618 total / 529 passed / 0 failed / 89 skipped. The 89 skips are the four
  harness-gated real-infrastructure suites (structural 7, delivery 4, E2 lookup 42, E3 enforcement 36), each of which
  ran in its harness.
- **New / changed unit coverage:** 29 enforcement tests in `validation.service.spec`, `validate-env.spec`,
  `contract-database.spec` (27 posture refusals), `bootstrap.spec`, readiness, and the 12-test mounted guard.
- **Harnesses:** `test-validate-enforcement-harness.ps1` 23 / 23 (spec 36 / 36, nothing skipped);
  `test-validate-structural-harness.ps1` 8 / 8 (7 / 7); `test-validate-delivery-harness.ps1` 8 / 8 (4 / 4);
  `test-validate-contract-lookup-harness.ps1` (E2) 25 / 25 (42 / 42); `test-validate-contract-rls-harness.ps1` (E1)
  100 / 100.
- **Shared contracts:** `test-pipeline-dlq-contract.ps1` 51 / 51; `test-pipeline-producer-headers.ps1` 17 / 17;
  classify / resolve / enrich `dlq-record.spec` 77 / 40 / 114 (no source change there).
- **API:** the fixture gate `EventTypeDeclarationPreflightTests` 54 / 54 (the new harness registered, 4 rows). Full
  `OrqentraApi.Tests` in 16 namespace shards: 4298 total / 3877 passed / 2 failed / 419 skipped with the run isolated
  from the (running) development stack — Kafka on a disposable broker, ClickHouse / Vault / ingest / stage URLs
  unroutable. The 2 failures are `OdooOutboundCompositionTests` assertions that protected destinations are DERIVED
  from the configured URLs, which the isolation itself changed; the class re-run with default URLs and only Kafka
  redirected passed 12 / 12. One shard host hit the pre-existing librdkafka native crash and passed on retry. The
  419 skips are infrastructure-gated (real-PostgreSQL / RLS against `orqentra_rls_test` in the shared development
  cluster, deliberately not contacted, plus the established Vault-gated and end-to-end cases).

**Non-vacuity.** Every mutation was applied to production code, the suites run, and each file restored and verified
byte-identical (SHA-256). None was "caught" only by a compile failure.

| mutation | permanent catching test(s) | result |
|---|---|---|
| bypass the lookup (synthesised permissive contract) | mounted guard (lookup + delegation) plus behavioural unit tests (39 failing in total) | CAUGHT |
| restore the permissive placeholder (connector_contract accepted) | mounted guard; NotFound / unusable unit tests; real PG B4 + B5 | CAUGHT |
| DB failure → NotFound | mounted guard (rethrow); 7 infrastructure-failure unit tests; real PG B7, B8, B9, B10 | CAUGHT |
| DB failure → terminal refusal (DLQ + mark + return) | infrastructure-failure unit tests (7) | CAUGHT |
| publish DLQ on DB failure, then throw | infrastructure-failure unit tests (7) | CAUGHT |
| dedup before validated publish | delivery-integrity unit tests (6) | CAUGHT |
| dedup before DLQ publish | mounted guard; delivery-integrity unit tests (15); real PG B2 | CAUGHT |
| swallow DLQ failure | mounted guard; "failed DLQ publish marks nothing" tests; real PG B11 | CAUGHT |
| case-fold event types | ordinal membership tests | CAUGHT |
| trim event types | carrier normalisation + whitespace pin | CAUGHT |
| `source_raw` fallback | carrier no-fallback tests (15) | CAUGHT |
| remove the source-system comparison | outcome + precedence tests (31) | CAUGHT |
| expose the event type in the DLQ | mounted guard; PRIVACY unit test | CAUGHT |
| expose the event type in logs | mounted guard; PRIVACY and closed-log unit tests | CAUGHT |
| widen posture: tolerate table-level SELECT | posture unit test | CAUGHT |
| widen posture: tolerate extra readable columns | posture unit test; real PG A4 (`credential_ref` grant) | CAUGHT |
| start with a wrong DB user | config + bootstrap tests (8) | CAUGHT |
| allow missing DB config (permissive startup) | bootstrap tests | CAUGHT |
| skip the posture check | bootstrap tests | CAUGHT |
| foreign-tenant visibility (explicit predicate dropped) | SQL pins; real PG B4 under `-Probe permissive-policy` | CAUGHT |
| session-level tenant context | SQL pins | CAUGHT |
| readiness ignores the contract database | readiness test | CAUGHT |
| a second (permissive) lookup provider | mounted guard; Kafka DI wiring test | CAUGHT |

**Defence in depth, executed.** `-Probe permissive-policy` (an always-true SELECT policy defeating RLS) with the
committed code: 23 / 23, 36 / 36 — the explicit organization predicate alone keeps the foreign connector invisible.
The same probe with the predicate dropped: B4 FAILS. (E2's real-PostgreSQL run could not observe this; with the probe
it is now proved.)

**What E3 does NOT do:** deploy, rebuild or restart validate; provision `orqentra_validate`, apply the E1 grants or
create a credential in real development; change compose (E5); touch classify (E4); implement H1; add a migration.

**E3 verification closeout — PASS** (documentation-only; no executable, test or runtime change). The 2 API failures
reported above were an artifact of that run's isolation: replacing service URLs with the IP literal `127.0.0.1`
moves those hosts into `OdooProtectedDestinations`' address set, while `OdooOutboundCompositionTests` asserts them by
name. With the URLs isolated as `.invalid` host names and Kafka on a disposable broker, the class passed 12 / 12 and
the full `OrqentraApi.Tests` (16 shards) **4298 total / 3879 passed / 0 failed / 419 skipped** — every skip
infrastructure-gated (real-RLS 380, D4 Vault 18, disposable Vault 11, S5a end-to-end 10). One shard host hit the
documented librdkafka native crash (WER `librdkafka.DLL @ 0x4bfd1`, `0xC0000005`; the API is unchanged since the
pre-E2 baseline except two fixture-gate entries) and was re-run in full. **E3 is DONE + PUSHED + VERIFIED** at
`f699bfd789293752501fea494cd4eba6b4f0ad18`; still NOT DEPLOYED / NOT ACTIVE in real development.

**Next: E4 — RETIRE CLASSIFY DECLARATION PLACEHOLDER / SYNONYM**, under separate explicit authorization. E5
(credential + runtime tooling) must precede any deployment, and the real-development cutover (E6) remains BLOCKED by
the D4 discovery / declaration coverage dependency (H1).

## E4 — retire classify declaration placeholder / synonym (DONE)

*Repository-only refactor. Nothing deployed, provisioned or restarted; validate's source is unchanged; no migration
(V041 head, V042 absent).*

**Audit before the change.**

| what | where | kind |
|---|---|---|
| `EventTypeContractService` (`isEventTypeDeclared`, private `lookupContract` returning `null`) and `ContractModule` | `services/orqentra-classify/src/contract/` | **obsolete authority** |
| provider wiring | `app.module.ts` imported `ContractModule`; `ClassificationService` injected the service | obsolete authority |
| the one call site | `ClassificationService` step 2: `readSourceEventType` → `isEventTypeDeclared` → refuse | obsolete authority |
| permissive behaviour | `null` contract → "declared"; empty declaration → "declared" — so the refusal branch was never reachable | obsolete authority |
| unsafe log | the `null` fallback logged `event_type` (the carrier value) on every event | obsolete authority |
| synonym | `CONNECTOR_UNDECLARED_EVENT_TYPE` (+ classify detail `event_type_contract`): classify's TS vocabulary, its schema branch, specs, README, `kafka-message-headers.md`, the DLQ contract script | obsolete authority; **no other producer** (no shared type, error-code registry or API) |
| carrier reader | `src/classification/event-type-carrier.ts` → `readSourceEventType` (verbatim, no fallback) | **legitimate** |
| carrier use | `src/rules/default-rules.ts`: ERP rules key on it (`invoice_overdue`, `activity_overdue`, `sale_order_cancelled`, …) | **legitimate** |

**After E4.**

- `src/contract/` is deleted; `ClassificationService` goes from the header/body organization check straight to the rule
  engine. There is no lookup, no membership check, no "null/empty means declared", no database and no declaration
  refusal in classify. **Validate is the sole declaration authority in committed source** (`CONNECTOR_UNKNOWN_EVENT_TYPE`
  with `event_type_contract` / `connector_contract` / `body.source_system`).
- `CONNECTOR_UNDECLARED_EVENT_TYPE` and classify's `event_type_contract` are removed from `CLASSIFY_FAILURE_REASONS`,
  `CLASSIFY_FAILURE_DETAIL_CODES` and classify's branch of `contracts/pipeline-dlq-record.schema.json`
  (`dlq_schema_version` unchanged; validate's branch untouched). Neither was aliased or replaced. Mentions that remain
  are explicitly "retired" notes.
- The event-type log line is gone with the placeholder; no classify log carries the event type, payload or `source_raw`.
- Every classify refusal is now structural and carries no organization. The DLQ builder's verified-organization
  capability stays (generic; covered by a builder test), but no classify reason uses it.
- Unchanged: the five-header resolved envelope, schema, organization authority, request-id hygiene, DLQ-before-commit,
  throw-and-redeliver for transient failures, routing and the classified publication.

**Guards.** `src/classification/declaration-authority.guard.spec.ts` (import graph from `main.ts` + code-only scans):
no `src/contract/`, no contract service / lookup / "declared" helper / membership list; no PostgreSQL or ORM dependency,
import, reachable package, `.query(` or `POSTGRES_*`; no `event_type_definitions`, `orqentra_validate`, `connectors` or
tenant-context reference; no `CONNECTOR_UNDECLARED_EVENT_TYPE`, `CONNECTOR_UNKNOWN_EVENT_TYPE` or `event_type_contract`;
the carrier is referenced only by its reader and the rule set (no direct `_source_event_type` elsewhere; the reader does
no `source_raw`, case folding, trim or normalization); the rule set still keys on it; and the service goes from the
organization check directly to `ruleEngine.evaluate`. `scripts/test-pipeline-dlq-contract.ps1`'s classify checks were
INVERTED (they used to require the placeholder): `Get-ClassifyAuthorityRefusals` refuses all of the above, with new
non-vacuity cases for a restored lookup, a permissive "is declared" check, the synonym in production or vocabulary, and a
declarations read — 54 / 54.

**Tests changed, deliberately.** The placeholder's own spec is deleted with it. Classify specs that stubbed the checker
became: an undeclared type is CLASSIFIED, never refused (unit, and at the real-broker consumer boundary in the structural
harness, test 7); the carrier is handed to the rule engine unchanged and preserved in the classified record; with the REAL
rule engine `invoice_overdue` in the carrier selects `erp.invoice.overdue.warning`, the same text only in `source_raw`
does not, and a case variant does not; no log line carries canaries. Enrich's DLQ spec kept its assertions; two labels
were corrected ("classify-only" → validate's detail / retired synonym).

**Tests.**

- Classify Jest: 343 total / 333 passed / 0 failed / 10 skipped (the harness-gated structural spec), which ran in
  `scripts/test-classify-structural-harness.ps1`: 7 / 7 checks, 10 / 10 tests.
- `test-pipeline-dlq-contract.ps1` 54 / 54; `test-pipeline-producer-headers.ps1` 17 / 17; resolve / enrich / validate
  `dlq-record.spec` 40 / 114 / 42.
- Validate (source unchanged): Jest 618 total / 529 passed / 0 failed / 89 harness-gated skips; the E3 harnesses'
  results stand (no validate byte changed; the schema edit touches only classify's branch, and validate's DLQ spec
  re-validates its branch).
- Full `OrqentraApi.Tests` (16 shards, E3-closeout isolation): 4298 total / 3879 passed / 0 failed / 419
  infrastructure-gated skips; one shard host hit the documented librdkafka crash (WER `librdkafka.DLL @ 0x4bfd1`) and was
  re-run in full.

**Non-vacuity** — each mutation applied, classify Jest and the DLQ contract script run, every file restored byte-identically
(SHA-256; the created placeholder file and directory removed):

| mutation | catching test(s) | result |
|---|---|---|
| restore the classify declaration placeholder | guard (retired placeholder); script 1n, 2q | CAUGHT |
| re-add a permissive `null => declared` path | guard (org check → rule engine directly) | CAUGHT |
| add a declaration lookup that refuses | guard (contract/"declared" helper; carrier only via reader) | CAUGHT |
| add PostgreSQL connector-declaration access | guard (no DB client; no declarations / validate role); script 1n, 2q | CAUGHT |
| emit `CONNECTOR_UNDECLARED_EVENT_TYPE` | guard; DLQ vector conformance; script 1m, 1n | CAUGHT |
| alias the synonym (classify vocabulary gains validate's code) | guard; DLQ vector conformance; script 1m, 1n | CAUGHT |
| log the actual event type | guard (direct carrier read; service shape); PRIVACY test | CAUGHT |
| rules fall back to `source_raw` | guard; real-rule-engine "source_raw only does NOT select" | CAUGHT |
| remove the rule set's carrier use | real-rule-engine "carrier selects the rule" | CAUGHT |
| carrier reader case-folds | guard (no normalization); carrier spec | CAUGHT |
| weaken resolved-envelope verification (organization mismatch passes) | guard; organization-authority test | CAUGHT |
| change canonical DLQ ordering (fire-and-forget) | "DLQ publish failure propagates", "returns only AFTER its DLQ publication" | CAUGHT |

**Next: E5 — VALIDATE CREDENTIAL + RUNTIME TOOLING**, under separate explicit authorization. H1 is NOT DONE and the
real-development cutover (E6) remains BLOCKED by D4.
*(Update: E5 is DONE — see the next section.)*


## E5 — validate credential + runtime tooling (DONE; TOOLING ONLY — NOTHING PROVISIONED OR DEPLOYED)

*Tooling and deployment preparation only. Proven in disposable infrastructure; **real-development `orqentra_validate`,
its credential and its grants are NOT PROVISIONED; E3/E4 are NOT DEPLOYED; the tools were never run against real
development**, whose compose state and database are unchanged. No migration (V041 head, V042 absent); no service
source change except one new allowlist spec.*

**Delivered.**

| file | role |
|---|---|
| `scripts/validate-db-credential.ps1` | `status \| load \| provision-role \| rotate-password \| verify-role` for the literal role `orqentra_validate` |
| `infra/docker/docker-compose.validate-db.yml` | validate's contract-database overlay — NEVER auto-merged |
| `scripts/validate-runtime.ps1` | `validate \| render \| snapshot \| barrier-capture \| barrier-status \| activate \| rollback \| status` for the validate container (barrier actions + activation gate since H1c-F5) |
| `services/orqentra-validate/src/config/runtime-environment.guard.spec.ts` | allowlist of every environment variable validate reads |
| `scripts/test-validate-db-credential.ps1`, `scripts/test-validate-runtime.ps1` (+ stubs in `scripts/test-support/`) | permanent hermetic tool tests |
| `scripts/test-validate-runtime-harness.ps1` | disposable end-to-end proof of both tools |

**The credential tool.** Modelled on `ingest-db-credential.ps1` (S5b):

- Role literal, not a parameter. Password: 48 CSPRNG bytes over a 64-symbol alphabet, stored DPAPI CurrentUser at
  `%USERPROFILE%\.orqentra-pg-validate.xml` (temp file + move), outside the repository. Never printed, never an argument,
  never in `.env` or a plaintext file, never in an exception; `load` places it only in the calling process.
- `provision-role`: refuses a stored credential, a pending rotation file, or an EXISTING role (it never ALTERs a role into
  compliance). Order: store the DPAPI credential → `CREATE ROLE orqentra_validate LOGIN NOSUPERUSER NOCREATEDB
  NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD …` over stdin with session statement logging suppressed (on
  failure the stored credential is removed and psql's output withheld) → the committed E1 grant script, byte-for-byte,
  refused unless the working file equals its `HEAD` blob → the exact E1 posture → proofs.
- Proofs connect to the postgres container's NETWORK address (scram), never 127.0.0.1, which the image trusts with any
  password: login (`session_user = current_user = orqentra_validate`, 0 connectors without tenant context), denials of
  `credential_ref`, `SELECT *`, a write, `organizations`, `SET ROLE orqentra_dev`, and a wrong password refused.
- `rotate-password`: exact posture first; the new password is staged in a pending DPAPI file, `ALTER ROLE … PASSWORD`
  only (no attribute or grant), then promoted atomically; proofs repeat and the previous password must be refused.
- `status` (no database call) / `status -IncludeDatabase`: `consistent`, `absent`, `MISMATCH` (credential without role,
  role without credential, stored password not authenticating) or `POSTURE DRIFT`. `verify-role`: posture + proofs.

**The overlay.** Only `orqentra-validate`: `depends_on` postgres healthy, `POSTGRES_HOST postgres`, port 5432, database
`orqentra`, `POSTGRES_USER: orqentra_validate` (literal), `POSTGRES_PASSWORD:
${ORQENTRA_PG_VALIDATE_PASSWORD:?…}` — no default password, no fallback role. Its LF-normalized SHA-256 is pinned in the
runtime tool and by a test, so neither changes without the other.

**The runtime tool.**

- The secret is loaded from the DPAPI store, removed from this process's environment and handed ONLY to the one
  `docker compose` child that renders or recreates `orqentra-validate` (`--no-deps`). Never an argument, `.env` or a
  generated compose file. Accepted limitation: a container's environment is visible to `docker inspect` on the host.
- Fails closed on contamination: foreign or privileged secrets in the caller's environment (`POSTGRES_PASSWORD`,
  `PGPASSWORD`, `FLYWAY_PASSWORD`, the API / IAM / ingest database passwords, IAM / Vault tokens, private keys), a pre-set
  `POSTGRES_USER` or validate password, an env file defining the validate password, and any enforcement-bypass name
  (`VALIDATE_ENFORCEMENT_DISABLED`, `SKIP_CONTRACT_POSTURE_CHECK`, …) in either. There is no permissive mode; the
  service-side allowlist spec proves validate reads no such variable.
- `snapshot` tags the current service image `:pre-e3` once (never overwritten; refused if the container is already
  enforcing). `activate`: snapshot present → clean environment and reviewed overlay → grant script committed →
  `verify-role` (child process; the owner password is read in memory from the env file for that child only) →
  `compose up -d --build --no-deps --force-recreate orqentra-validate` with the overlay → `/health/ready` with
  `contract_database_verified` → the recreated container records the literal role. Any failure stops; nothing falls
  back. `rollback -ConfirmRollbackToPreE3Image` re-tags the snapshot and recreates WITHOUT the overlay — the previous
  build, not a permissive mode of the current one. `status` reads only.
- The service image is resolved from the resolved compose model (`config --format json` → `services.orqentra-validate
  .image`), parsed in memory: `config --images <svc>` also lists dependencies' images in no stable order — the first
  harness run snapshotted the Kafka image that way.

**Disposable proof** (`scripts/test-validate-runtime-harness.ps1`; its own compose project in `%TEMP%`: containers
`orqentra-e5-*-disposable`, image `orqentra-validate-e5test:*`, Kafka `127.0.0.1:59099`, validate `127.0.0.1:3392`,
per-run owner / Redis passwords, temporary DPAPI stores; identifiers that could collide with real development are
refused before anything runs): PostgreSQL at V041 with two seeded connectors; A provision + catalog + independent scram
login + wrong password + loopback-trust control + denials; B status consistent, verify-role, rotation (old refused,
grants unchanged); P the GENUINE pre-E3 image (built from a temporary detached worktree of `f699bfd^`) runs without a
database and is snapshotted, a second snapshot refused; C the E3/E4 image without the overlay exits naming
`POSTGRES_HOST`; D activate refuses a drifted posture (`credential_ref` granted) and recreates nothing; E activate →
ready + verified, literal role, the ROTATED password, no owner password; F a declared event reaches
`orqentra.pipeline.validated`, an undeclared one reaches `orqentra.dlq.pipeline` as `CONNECTOR_UNKNOWN_EVENT_TYPE` /
`event_type_contract` from `orqentra-validate`; G status read-only, no password in any output, container log or the
PostgreSQL server log; H rollback refused without confirmation, then restores the pre-E3 image of record with no
database credential, role and credential untouched; cleanup removes containers, images and the worktree, and the
operator's real `%USERPROFILE%\.orqentra-pg-validate.xml` is unchanged (absent).

**Tests.**

- `test-validate-db-credential.ps1` 87 / 87; `test-validate-runtime.ps1` 87 / 87 (real `docker compose config` for
  rendering; stub docker / psql that record argv, stdin hashes and inherited-environment hashes).
- `test-validate-runtime-harness.ps1` (disposable): ALL 61 CHECKS PASSED.
- E1 `test-validate-contract-rls-harness.ps1` 100 / 100; E2 `test-validate-contract-lookup-harness.ps1` 25 / 25 (42
  tests); E3 `test-validate-enforcement-harness.ps1` 23 / 23 (36 tests); validate structural 8 / 8, delivery 8 / 8.
- Validate Jest 621 total / 532 passed / 0 failed / 89 harness-gated skips (includes the new allowlist spec).
- `test-pipeline-dlq-contract.ps1` 54 / 54; classify structural (E4 regression) 7 / 7 (10 tests).
- Full `OrqentraApi.Tests` (16 shards, E3-closeout isolation, rebuilt test assembly — the fixture gate lists the new
  harness): 4298 total / 3879 passed / 0 failed / 419 infrastructure-gated skips; one shard host hit the documented
  librdkafka crash (WER `librdkafka.DLL @ 0x4bfd1`) and was re-run in full.

**Non-vacuity** — 30 mutations, each applied, the catching suite run, the file restored byte-identically (SHA-256):

| mutation | caught by | result |
|---|---|---|
| credential printed by `load` / by `validate` | cred 5f; runtime 1c | CAUGHT |
| owner or role password on a command line (psql / compose) | cred 2a, 2b; runtime 10j | CAUGHT |
| password written to the compose env file | runtime 13l (env file byte-identical) | CAUGHT |
| role literal changed; login proof as the owner | cred 1b, 2g | CAUGHT |
| grant-script `HEAD` check removed (credential tool / runtime tool) | cred 15a; runtime 10s, 10t | CAUGHT |
| inline grant instead of the committed script | cred 3a, 3b | CAUGHT |
| existing role altered instead of refused | cred 6a, 6b | CAUGHT |
| password proof over trusted loopback; wrong password accepted | cred 2g | CAUGHT |
| rotation does not change the role; previous-password check removed | cred 11a, 11c; 12e (server keeps the old password) | CAUGHT |
| starts without a credential; starts after verify-role failure | runtime 2a, 2b; 10c, 10d | CAUGHT |
| overlay always merged | runtime 12e (rollback without overlay) | CAUGHT |
| bypass name dropped; owner password tolerated in the environment | runtime 6, 7; 4 | CAUGHT |
| `status` recreates the container | runtime 11c | CAUGHT |
| container role check after activate removed; overlay digest check removed | runtime 10q; 8a, 8b | CAUGHT |
| overlay: default password / role `orqentra_dev` / a second service receives the password | digest refusal; 13b; 9g | CAUGHT |
| validate reads a permissive switch | `runtime-environment.guard.spec.ts` | CAUGHT |
| harness pointed at the real postgres container / validate image / port 3002 | harness identifier guard | CAUGHT |

**Next: H1 — DISCOVERY / DECLARATION COVERAGE GUARD**, under separate explicit authorization. **E6, the real-development
cutover (provisioning `orqentra_validate`, applying the E1 grants and activating E3/E4 there), remains BLOCKED until H1 is
DONE** (D4).


## Runtime Event-Type H1 — Discovery / Declaration Coverage Guard (DESIGN DONE; IMPLEMENTATION NOT STARTED)

*Design / audit slice ONLY, on baseline `b3a5eb0` (E5). No production code, test, migration, role, grant, connector,
discovery or deployment change. Not to be confused with the unrelated historical "H1" of Item 11 O1b (full
current-state reconciliation).*

*E6, the real-development enforcement cutover, remains **BLOCKED** until the required H1 protection (H1a–H1d below) is
DONE and verified. Real-development enforcement is NOT ACTIVE. V041 is the head; **V042 is not required** by this design.*

### Why

After E6, validate refuses any event whose `payload._source_event_type` is not in the connector's stored
`event_type_definitions`. That is safe, but if a discovery or configuration change (or an adapter code change) makes a
connector able to emit a new type, the FIRST signal would be canonical-DLQ traffic. H1 makes coverage a precondition of
execution, so that drift is refused **before** extraction, never discovered through the DLQ.

### Audit facts the design rests on

**Odoo — the producible set is decided by discovery, not by configuration.**

- The Odoo configuration document (`url`, `database`, `username`, `api_key`, `api_mode`, `timezone`, `date_format`)
  has **no model selection**.
- **Sync** (`OdooModelSyncOrchestrator.RunAsync`) reads the LATEST discovery snapshot (`odoo_discovery_snapshots`,
  `ORDER BY discovered_at DESC LIMIT 1`, any status):
  - snapshot missing or `failed`: `["sale.order"]` (fallback);
  - otherwise the snapshot's `sync_enabled_recommended ∧ accessible` models (`BuildTargetModels`);
  - in both cases intersected with the 19 adapters in `OdooAdapterRegistry`, because models without an adapter are skipped.
- **Backfill** (`OdooBackfillService.ResolveBackfillPlanAsync`) freezes its own plan from one snapshot read, BEFORE the
  gate:
  - explicit `entities` are honoured **as-is**, including models the snapshot does not list;
  - otherwise the same recommended ∧ accessible rule;
  - an empty recommended set falls back to `sale.order` (sync, by contrast, syncs nothing).
- **Discovery refresh** writes only a new snapshot row. It does not touch configuration, `configuration_revision`,
  verification, health or the declaration, **yet it changes the next sync's and backfill's model set**. Discovery
  itself is gated (operational eligibility) and dispatches no events.
- **Mapping:** every Odoo branch selects an `OdooEventTypes` entry, and `BuildBaseEvent` stamps
  `_source_event_type`. Per model, the branch vocabulary is fixed in code. 19 adapters produce 32 identifiers, pinned by
  behaviour in `OdooEmittedEventTypeVocabularyTests` (24 conditional cases + 10 single-family). No production code maps
  "model → event types"; nothing reads `event_type_definitions` on any execution path.
- **The live 24.** Snapshot `b7b42c92…` has 17 recommended ∧ accessible models. Three have no adapter (`stock.move.line`,
  `stock.quant`, `calendar.event`). The remaining 14 adapter-backed models have a complete branch vocabulary of exactly
  the 24 declared types. The 8 excluded types belong to the `purchase.order`, `pos.order`, `mrp.production`,
  `project.task` and `helpdesk.ticket` models; their modules are not installed. The repair tool and V041 never computed the
  24: the tool validated an operator-supplied list against the catalog, fenced by snapshot id, revision and declaration
  hash.

**Business Central — the producible set is configuration-gated but structurally covered.**

- Two streams map to fixed types (`SalesOrders` → `sales_order_upserted`, `ItemLedgerEntries` →
  `inventory_ledger_entry_upserted`).
- The executor syncs the streams enabled by `sync_sales_orders` / `sync_inventory_ledger_entries`, and at least one must
  be enabled.
- `RequiredEventTypes` = `Declarable` = both types, enforced at registration AND on every declaration replacement.
  So `Producible ⊆ Required ⊆ Declared` always holds. A connector with one toggle off over-declares, which is safe.
  (The "emitted for every tenant" comment in `BusinessCentralEventTypes` is therefore loose wording, not a coverage
  defect.)
- Discovery is informational and never read by sync. There is no scheduler and no backfill.

**Mutation and execution paths.**

- **Declaration writers:**
  - `POST /v1/connectors` (registration);
  - `PUT /v1/connectors/{id}` — replaces the whole set when `event_type_definitions` is supplied. It runs the catalog
    and required checks, but takes no lock, uses no CAS and writes **no audit**. A declaration change never touches
    `configuration_revision` or verification;
  - the offline repair tool (CAS + audit);
  - V018 / V041.
- **Configuration** (`PUT …/configuration`): If-Match CAS, `configuration_revision + 1`. Verification moves only via
  test-connection / activate-legacy (`TryMarkConfigurationVerifiedAsync`, CAS). Execution needs
  `verified == revision` (`IsOperationallyEligible`).
- **Execution choke point:** every emitting run (Odoo sync, Odoo backfill rebuild / force-republish, BC sync) is an
  `IConnectorOperationExecutor` reachable only through `ConnectorOperationOrchestrator.RunAsync` →
  `ConnectorExecutionEligibilityService` (one row read; no re-read, no post-admission CAS). All emission goes through
  `IConnectorRawEventDispatcher`.
  - The Odoo **sync's model set is computed inside the executor, AFTER** the credential presence check and
    `StartRunAsync`.
  - The **backfill plan is computed before the gate**.
  - `OdooSchedulerService` reuses `SyncNowAsync` but is non-functional today: `Odoo:PollingEnabled=false`, and
    cross-tenant enumeration throws by design.
  - Retries and reclaims happen only inside later sync runs.
  - Test-connection and discovery emit nothing.
- **Health:** `healthy | degraded | failed | disabled`. `RecordConfigurationFaultAsync` (immediate `failed`, no streak)
  is distinct from `RecordSourceUnreachableAsync`. An infrastructure outage (Vault, DB) throws and writes no health.

### 1. `ProducibleEventTypes`

`ProducibleEventTypes(connector, plan)` is the set of identifiers the **frozen execution plan** of one run can stamp,
computed from adapter code:

- **Odoo:** the union, over the plan's models that have an adapter, of that adapter's complete branch vocabulary
  (`EmittableEventTypes`, a new per-adapter production property that selects `OdooEventTypes` entries). The plan is:
  - for sync: the latest snapshot's recommended ∧ accessible models, or `sale.order` when there is none / it failed;
  - for backfill: explicit `entities`, or the same rule with its `sale.order` fallback.

  Models without an adapter contribute nothing (they are skipped, as today). It is **not** the 32-type catalog.
  Branches are over-approximated per model (e.g. `activity_done` counts whether or not a tenant's Odoo ever reports
  it): a declared type that is never reached is safe, while an unreached branch that later fires is exactly the drift
  H1 must prevent.
- **Business Central:** the types of the enabled streams (`EnabledStreams(configuration)`).
- **Generic boundary:** the adapter computes its producible set for a frozen plan; a source-neutral framework
  authority decides coverage. A plan that cannot be computed (unknown model shape, adapter registry inconsistency) is
  `UnableToDetermineCoverage`, never "covered".

### 2. The invariant

> **No run may begin source work unless `ProducibleEventTypes(plan) ⊆ Declared(connector)`, where `Declared` is the
> stored declaration parsed by the same strict rules validate uses (a non-empty array of objects with non-blank string
> `event_type`, ordinal, no normalization), read in the same row read as the eligibility facts.**

- **Over-declaration** (declared ⊋ producible) is ALLOWED. It is what the repair, BC toggles and widen-first all rely
  on. It is never a refusal, though a future report may show it as information.
- **Under-declaration** (a producible type not declared) is a deterministic configuration / contract defect: refuse
  before source work.
- **A malformed or empty declaration** is `UnusableDeclaration` and refused. Validate would refuse every event anyway.
- **Catalog drift:**
  - every `EmittableEventTypes` entry must be a catalog entry (descriptor invariant + test);
  - a declared identifier that left the catalog is caught by the existing registration and preflight `LEGACY_UNKNOWN`
    rules, not by H1;
  - an adapter that gains a branch changes `ProducibleEventTypes` with no data change, and the admission guard then
    refuses that connector until it is widened (§9).

Exact equality is NOT required.

### 3. Where it must run (minimum durable set)

| transition | can change producible set? | current guard | H1 guard required? | proposed enforcement point |
|---|---|---|---|---|
| registration | sets the declaration (no snapshot yet → sale.order fallback for Odoo) | catalog / required | yes (advisory) | none mandatory; admission decides. Optional coverage info in the response |
| declaration update (`PUT /connectors/{id}`) | narrows / widens Declared | catalog / required only; no lock / CAS / audit | **yes** | refuse a replacement that drops a type producible by the CURRENT plan inputs; row lock + observed-declaration predicate; fail-closed audit (H1c) |
| configuration update | Odoo: no (no selection); BC: toggles (always covered) | revision CAS, re-verification | no separate guard | admission |
| discovery refresh | **YES** (Odoo plan follows the latest snapshot) | none | yes — but NOT by blocking discovery | discovery stays observation; its response reports coverage (newly producible undeclared types); admission refuses the run |
| verification / promotion | no (Odoo); BC toggles only | CAS | no | admission |
| manual sync (generic + legacy) | executes the plan | eligibility | **yes** | admission, before `HasSecretAsync` / `StartRunAsync` (H1b) |
| scheduler | same path as manual sync | eligibility (scheduler non-functional) | **yes** (inherits) | same as manual sync — through `SyncNowAsync` → executor |
| backfill (incl. explicit entities) | executes the frozen plan | eligibility | **yes** | on the frozen plan, before audit / gate side effects and before Vault (H1b) |
| retries / reclaims | only inside a later sync | — | inherits | — |
| test-connection, discovery | emit nothing | — | no | — |
| adapter code deploy | **YES** (new branch / model) | vocabulary tests | **yes** | permanent per-adapter tests (H1a) + fleet coverage preflight before deploy / E6 (H1d) + admission fails closed at runtime (H1b) |

The **execution-admission guard is the authority** (it sees the exact plan that will run, in the same row read as the
declaration). The mutation-time and discovery-time checks are early, operator-friendly refusals and reports. They are
not trusted to be complete, because a discovery insert does not lock the connector row.

### 4. Safe expansion (widen-first)

1. Discovery reports new recommended models, and its response shows the coverage result: the newly producible
   undeclared types.
2. The operator widens the declaration (`PUT /connectors/{id}` with the full new set). It is validated against the
   catalog, written under a row lock with an observed-declaration predicate, and a fail-closed
   `connector.event_type_definitions.updated` audit row is written with safe facts (old / new counts and hashes, added /
   removed identifiers).
3. The next run's admission sees `Producible ⊆ Declared` and proceeds.

If a run is attempted before step 2, it is refused before any source work. No event is emitted, and nothing reaches the
DLQ. No atomic "candidate configuration + declaration" API is needed: Odoo has no model selection to stage, and BC is
structurally covered. Widening first never under-declares.

### 5. Safe shrink

Shrinking the declaration is never needed for safety; over-declaration is the safe state. Rules:

- A declaration replacement must still cover `ProducibleEventTypes` for the CURRENT plan inputs (latest snapshot or
  fallback), or it is refused.
- **In-flight runs:** a run admitted under the old declaration may still emit a type after a later narrowing. Validate
  then DLQs those events (safe, but the drift H1 exists to prevent). Recommended (decision D-H1-3): refuse a narrowing
  while any run of that connector is non-terminal within its lease (Odoo `odoo_sync_runs` `running`, generic
  `connector_sync_runs` `running`, younger than the 15-minute claim lease), so a stale row cannot block forever.
- Order for removing a model: the model leaves the plan first (a discovery refresh no longer recommends it, or it is no
  longer named in a backfill); then, after no run is in flight, the declaration may shrink.

### 6. Discovery semantics

- A refresh observes and persists; it does NOT select and is NOT blocked by H1. Refusing to persist a snapshot would hide
  the truth the operator needs.
- **When coverage is recalculated:**
  - at every run admission, from the plan frozen for that run;
  - at declaration replacement, from the current plan inputs;
  - in the discovery response, as a report.
- **Missing snapshot:** the `sale.order` fallback is the plan (3 types).
- **Latest snapshot `failed`:** the same fallback. This pins today's behaviour, including the fact that a newer failed
  snapshot shadows an older good one; recorded, not changed.
- **`partial` snapshot:** its listed models.
- There is no staleness timer. A snapshot is the plan input until a newer one exists.

### 7. Adapter-code evolution

- **Permanent tests (H1a):**
  - every Odoo adapter declares `EmittableEventTypes`;
  - its `MapRecord` behaviour over the existing case table yields EXACTLY that set (both directions);
  - a source scan proves every `OdooEventTypes.*` reference in an adapter class is in its own set;
  - the union over the registry equals the catalog (32);
  - every set is a catalog subset;
  - BC: every `BusinessCentralSyncStream` value maps to a `Required` entry, and enabled-stream sets ⊆ Required.

  A new branch, a new model adapter or a renamed type fails a test before merge.
- **Fleet coverage preflight (H1d):** the read-only declaration preflight gains a coverage mode. Per connector it
  computes the producible set from the latest snapshot (or fallback) with the CURRENT build's adapters and reports
  `UNDER_COVERED` (missing identifiers only). It runs against the target build before any adapter deploy and is
  mandatory immediately before E6.
- **Runtime:** admission recomputes from the running code on every run. A deploy that widens a model's vocabulary
  therefore refuses that connector's runs (configuration fault, no DLQ) instead of emitting.

Configuration guards alone are NOT sufficient, because code can widen the vocabulary with no data change.

### 8. Execution admission guard

- **Placement:** a source-neutral step at the start of `IConnectorOperationExecutor.ExecuteAsync` for emitting
  operations, fed by:
  - the adapter's frozen plan;
  - the declaration, added to the eligibility service's single `GetOwnershipRowAsync` read (no extra query, same row
    snapshot as the revision facts).
- **Odoo sync:** the plan (snapshot read + `BuildTargetModels` / fallback + registry intersection) moves BEFORE
  `HasSecretAsync` / `StartRunAsync` and is passed into `OdooModelSyncOrchestrator`, which stops re-reading the
  snapshot. One read, as backfill already does.
- **Odoo backfill:** the existing frozen plan (explicit entities included) is checked right after it is resolved, so the
  refusal precedes the `backfill_started` audit and Vault. `reset_sync_state` emits nothing and is exempt.
- **BC sync:** enabled streams, checked before `BeginRunAsync` and Vault.
- **Cost:** one set comparison per RUN (at most 32 identifiers); nothing per record, and nothing in the pipeline.
- **On refusal:**
  - no run row, no Vault read, no vendor call, no dispatch;
  - `RecordConfigurationFaultAsync` (decision D-H1-5);
  - a closed warn log (connector id, organization, missing count);
  - the operation result carries the error code below.

### 9. Failure semantics

| condition | deterministic / transient | action | API / error code | health effect | audit |
|---|---|---|---|---|---|
| covered | — | proceed | — | — | — |
| declaration missing a producible type | deterministic | refuse run / refuse declaration replacement | `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE` (409) with the missing identifiers | run: configuration fault; replacement: none | replacement refusal: no write, audit `…updated` not written; backfill keeps its own audit order (refusal precedes it) |
| declaration unusable (malformed / empty) | deterministic | refuse | same code, reason `declaration_unusable` | configuration fault | — |
| discovery snapshot missing / failed | deterministic (fallback plan) | evaluate the `sale.order` plan | — / code if uncovered | as above | — |
| selected model without adapter | deterministic | excluded (skipped, as today) | — | — | — |
| `EmittableEventTypes` not a catalog subset / adapter inconsistency | deterministic (code defect) | `UnableToDetermineCoverage` → refuse; also a startup-time descriptor invariant | same code, reason `coverage_undeterminable` | configuration fault | — |
| database / snapshot read failure | transient | throw (500 / 503 as today) | existing | none | — |
| configuration unverified / pending secret mutation | existing gate | existing refusal (before H1) | existing codes | existing | existing |

Coverage defects never become event-DLQ traffic: the run never starts.

### 10. Security / privacy

- Tenant-scoped reads only (the existing RLS paths and the organization from the token).
- Errors return only catalog identifiers (adapter vocabulary, not tenant data) and counts. No model names, field lists,
  configuration, URLs or credentials.
- No bypass flag, force mode, environment switch or override.
- Declaration replacements become audited (H1c). Today they are not.

### 11. Concurrency

- **Admission:** the declaration is read in the same row read as revision / verified / pending, and the plan is frozen
  before source work. There is no re-read during the run.
- **Declaration replacement:** `SELECT … FOR UPDATE`, then `UPDATE … WHERE event_type_definitions = @observed`, in one
  transaction with the audit row.
- **Discovery insert vs declaration replacement:** not serialized. The admission guard is the backstop.
- **Declaration narrowing vs an in-flight run:** D-H1-3.
- **Configuration revision:** unchanged semantics. A declaration change does not need re-verification, because
  coverage, not connectivity, is what it affects.

### 12. Persistence

No new state. `ProducibleEventTypes` is derived from the frozen plan and adapter code on each run. A persisted coverage
fingerprint would add a second truth that adapter deploys silently invalidate. **V042 is not required.**

### 13. Current fleet

- **Real-development Odoo connector `a1b2c3d4…`:** plan = 14 adapter-backed models of `b7b42c92…` → 24 producible =
  24 declared → **COVERED** (exact).
  - Evidence: committed docs plus a read-only catalog check made during this audit
    (`BEGIN READ ONLY … ROLLBACK`; latest snapshot still `b7b42c92…` `success`, revision 1 = verified 1, no pending
    mutation).
  - A re-run of discovery that finds newly installed modules would make it under-covered until widened, by design.
- **Fresh-database seed:** no snapshot → `sale.order` fallback (3) = V041's 3 → COVERED.
- **Business Central fixtures:** both types declared → COVERED for every toggle combination.
- **Test fixtures:** some Odoo fixtures declare a single type that the `sale.order` fallback does not cover. H1b must
  update those that execute; this is expected test churn.
- **Later:** a read-only real-development coverage preflight (H1d) is required as an E6 precondition.

### 14. Permanent test plan

- **Coverage authority:**
  - subset / missing / unusable / undeterminable;
  - ordinal (case variant ≠ declared);
  - no catalog-all shortcut: a 32-type answer for a 14-model plan fails;
  - empty plan → covered vacuously only when the plan is empty by rule (sync with no recommended models).
- **Odoo producible set:**
  - per-adapter exact sets;
  - inaccessible / unrecommended / adapterless models excluded;
  - sale.order fallback;
  - explicit backfill entities;
  - the live 14-model fixture → the exact 24.
- **BC:** each toggle combination ⊆ Required.
- **Mutation (H1c):**
  - narrowing below producible refused (nothing written, no audit);
  - widening accepted and audited;
  - lost-update race on the declaration refused;
  - narrowing during an active run refused (if D-H1-3).
- **Execution (H1b):**
  - manual, legacy, scheduler and backfill refused before Vault / vendor / `StartRunAsync` / dispatch;
  - a covered connector runs unchanged;
  - no event emitted;
  - configuration fault written;
  - a stub vendor proves zero calls.
- **Discovery:**
  - a refresh adding a recommended model → next sync refused until widened;
  - a refresh changing nothing → still covered;
  - missing / failed snapshot pinned.
- **Adapter evolution:** the §7 tests.
- **Security:** no model names / config / secrets in errors or logs; cross-tenant connector indistinguishable.
- **Mutation probes:**
  - skip the guard on sync / legacy sync / scheduler / backfill;
  - compare against the catalog instead of the plan;
  - drop a branch from `EmittableEventTypes`;
  - ignore explicit backfill entities;
  - allow narrowing below producible;
  - remove the observed-declaration predicate;
  - check after `HasSecretAsync`;
  - add a bypass variable.
- **Existing gates:** the vocabulary tests, catalog tests, preflight / repair tests and the full API aggregate.

### 15. Slices

| slice | purpose | expected files / components | tests / proof | runtime activation | dependency |
|---|---|---|---|---|---|
| **H1a** | coverage authority + producible-set calculation + adapter-evolution invariants | `Connectors/Framework/EventTypes/` coverage authority (pure); `IOdooModelSyncAdapter.EmittableEventTypes` + `OdooProducibleEventTypes`; BC enabled-stream producible set | unit + behaviour + source-scan tests (§7, §14 coverage); probes | NONE (not mounted; a guard proves nothing calls it yet) | — |
| **H1b** | execution admission guard | eligibility row read gains the declaration; Odoo sync plan frozen before Vault / StartRun; backfill check after plan freeze; BC before BeginRun; error code + configuration fault | execution tests with stub vendor / Vault; fixture updates; probes; full API | ACTIVE in the API build (the API is not redeployed in real development by this slice) | H1a |
| **H1c** | declaration mutation guard + audit | `ConnectorService.UpdateAsync` declaration path: lock, observed predicate, coverage, fail-closed audit; discovery response coverage report | mutation / race / audit tests; probes | API build | H1a (H1b recommended first) |
| **H1d** | fleet coverage preflight | `tools/OrqentraEventTypeDeclarationPreflight` coverage mode (`UNDER_COVERED`), read-only | tool tests + RLS tests; E6 runbook precondition | operator tool only | H1a |
| **H1e** | closeout | docs; E6 precondition list updated | full gates | — | H1a–H1d |

**Exact next slice: H1a — COVERAGE AUTHORITY + PRODUCIBLE-SET CALCULATION.** *(Update: H1a is DONE and NOT
WIRED — see "Runtime Event-Type H1a" below; NEXT is H1b.)*

- It is pure and non-activating.
- Every later slice consumes its answer, and its adapter-evolution tests close the code-drift path immediately.
- It changes no runtime behaviour, so it carries no fleet risk.

### 16. Open decisions requiring approval

- **D-H1-1:** whole-run refusal (recommended) vs per-model exclusion of under-covered models.
- **D-H1-2:** a new stable code `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE` (409, with missing catalog identifiers and
  reason `missing_types | declaration_unusable | coverage_undeterminable`). Recommended, because
  `CONNECTOR_UNKNOWN_EVENT_TYPE` is a per-event pipeline refusal and should not be overloaded for a pre-execution
  refusal.
- **D-H1-3:** refuse declaration narrowing while a run is in flight within its lease (recommended) vs accept the
  residual (validate DLQs).
- **D-H1-4:** keep explicit backfill `entities` "honoured as-is" but coverage-checked (recommended) vs also restrict them
  to the snapshot's recommended set.
- **D-H1-5:** a coverage refusal records a configuration fault (`failed`, no streak) (recommended) vs no health write.

**Recorded, not changed by H1:**

- `enabled` is not enforced on the manual / backfill paths;
- `PUT /connectors/{id}`, enable and disable are whole-row last-writer-wins and rewrite health columns from a stale read;
- the BC "every tenant" comment;
- a newer `failed` snapshot shadows an older good one.


## Runtime Event-Type H1a — coverage authority + producible-set calculation (DONE; NOT WIRED)

*Pure, non-activating slice of the Runtime Event-Type H1 — Discovery / Declaration Coverage Guard. No execution
admission, sync, backfill, scheduler, Business Central execution, connector update, declaration write, discovery,
health or audit behaviour changed. No database, migration, role or configuration change. V041 is the head; V042 is
absent. E6 remains BLOCKED.*

### Approved decisions, as recorded with H1a

| decision | status |
|---|---|
| **D-H1-1** | APPROVED — whole-run refusal when coverage is incomplete; no selective model skipping |
| **D-H1-2** | APPROVED — `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE`, HTTP 409, for run / configuration coverage refusal. It never overloads the per-event `CONNECTOR_UNKNOWN_EVENT_TYPE`. H1a defines the constant; nothing returns it yet |
| **D-H1-3** | APPROVED WITH A SAFETY AMENDMENT — see below |
| **D-H1-4** | APPROVED — explicit backfill entities stay honoured as requested and must be coverage-checked against their frozen plan, never filtered through discovery |
| **D-H1-5** | APPROVED — an under-coverage refusal is a CONFIGURATION fault, never a source / vendor outage. H1a classifies only and writes no health |

**D-H1-3 safety amendment.** A future declaration narrowing (H1c) must be refused while ANY execution can still
legitimately emit a type being removed. The 15-minute run / claim lease may serve as that boundary ONLY if H1c proves
that an expired run is technically fenced from further event publishing. If expired executions can still emit, lease age
alone is not sufficient. H1a implements no run-state locking; this requirement passes to H1c unchanged.

### What exists

- **`Connectors/Framework/EventTypeCoverage/`** — source-neutral and pure (no database, Kafka, Vault, HTTP, logging,
  health or audit):
  - **`StrictEventTypeDeclaration.Parse(storedJson)`** reads the stored column the same way validate's
    `parseStoredDeclaration` does:
    - a non-empty JSON array whose every entry is an object with an own non-blank string `event_type`;
    - blank means `string.IsNullOrWhiteSpace`;
    - identifiers are kept exactly; only EXACT duplicates collapse, so case variants stay distinct.

    The closed defects (`NotArray`, `Empty`, `EntryNotObject`, `EventTypeMissing`, `EventTypeNotString`,
    `EventTypeBlank`) match validate's codes and precedence. There is no "empty = allow all".
  - **`ProducibleEventTypes`** — either determined (identifiers only; an empty set is a legitimate non-emitting plan) or
    undeterminable (`PlanInvalid` / `AdapterInconsistent` — a deterministic plan or adapter defect, never an
    infrastructure error).
  - **`EventTypeCoverageAuthority.Evaluate(declaration, producible)`** checks `Producible ⊆ Declared`, ordinal. Its
    closed outcomes are `Covered | MissingDeclarationTypes | UnusableDeclaration | UnableToDetermineCoverage`, with
    frozen precedence (unusable → undeterminable → missing → covered). Missing identifiers are returned ordinal-sorted.

    The result is API-safe by construction: outcome, missing catalog identifiers, closed defect / reason. It carries no
    model names, configuration, URLs, credentials, field lists or stored JSON.
  - **`EventTypeCoverageRefusal`** — the D-H1-2 code / 409, the reasons `missing_types | declaration_unusable |
    coverage_undeterminable`, and the D-H1-5 classification `ConfigurationFault`.
- **Odoo:**
  - **`IOdooModelSyncAdapter.EmittableEventTypes`** — each of the 19 production adapters lists exactly the
    `OdooEventTypes` entries its mapper selects (its complete branch vocabulary, over-approximated).
  - **`OdooProducibleEventTypes.ForFrozenPlan(models)`** takes the caller-frozen model list exactly as supplied (sync's
    recommended ∧ accessible set or `sale.order` fallback; backfill's explicit entities) and returns the union of the
    adapters' sets. It never returns the catalog and never reads discovery.
    - Models without an adapter contribute nothing, because both emitting paths skip them (`continue`) before mapping;
      that premise is pinned by a test. They are listed in an INTERNAL diagnostic (`UnsupportedModels`) that is never
      part of the API-safe result.
    - A null plan or a blank model is `PlanInvalid`. An adapter whose set is empty or outside the catalog is
      `AdapterInconsistent`.
  - **Results:** the audited 17-model snapshot plan (14 with adapters) gives exactly the live 24 types; the fallback
    gives exactly the 3 `sale.order` types.
- **Business Central:** **`BusinessCentralProducibleEventTypes.ForConfiguration / ForStreamToggles`** — the enabled
  streams' identifiers via `BusinessCentralEventMapper.EventTypeFor`.
  - A test invokes the executor's own private `EnabledStreams` for all four toggle combinations and requires the same
    answer.
  - No enabled stream is `PlanInvalid`.
  - The required minimum (both families) covers every valid combination.
  - The stale "both families are emitted for every tenant" comments in `BusinessCentralEventTypes`,
    `BusinessCentralConnectorAdapter` and the vocabulary test were corrected: a single-stream connector over-declares,
    which is safe.

### The code-evolution invariant (active in CI)

`OdooEmittableEventTypesTests` makes adapter / mapper drift fail CI before any deployment:

- **Behaviour, both directions.** The real `MapRecord` over the vocabulary test's branch case table yields EXACTLY each
  adapter's `EmittableEventTypes`. A branch whose type is not listed fails, and a listed type no branch produces fails.
- **Behaviour, exploratory.** 3,000 deterministic generated records per adapter (every branch key; a pool of plausible
  and implausible values) never produce a type outside the adapter's set. This catches a NEW branch the case table does
  not know about, provided the generated values reach it.
- **Source, defence in depth.**
  - The `OdooEventTypes.*` entries each adapter class's mapper code names (the declaration line excluded) equal its set.
  - No adapter constructs an entry (`new DeclarableEventType`, `Define(`).
  - This proves which entries the code NAMES, not what it does at runtime. It backs up, and never replaces, the
    behavioural proofs.
- **Catalog relationship.** Every set holds the catalog's own instances. The union over all 19 adapters equals the
  32-entry catalog (verified against source: today there is no catalog-only entry). Every entry has exactly one owning
  model, except `product_snapshot` (`product.template` + `product.product`).

**What it cannot prove:**

- that a branch reachable only with values no case and no generated record supplies stays inside the set (the source
  scan covers that branch if it selects a catalog entry);
- anything about a declaration stored in a database (H1d).

### Not wired

`EventTypeCoverageNotWiredTests` scans every production C# file of the API and every operator tool (comments
stripped). It fails if any H1a symbol, the namespace or the error code appears outside its defining files, or if the
composition root mentions coverage. H1b / H1c / H1d must amend its allowlist in their own reviewed slices.

### Evidence

- Focused H1a suites (`EventTypeCoverageAuthorityTests`, `EventTypeCoverageNotWiredTests`,
  `OdooEmittableEventTypesTests`, `BusinessCentralProducibleEventTypesTests`, `OdooEmittedEventTypeVocabularyTests`):
  116 / 116.
- Full `OrqentraApi.Tests` (16 shards, E3-closeout isolation; includes the Odoo, Business Central, catalog,
  vocabulary, preflight / repair and fixture-gate suites): 4411 total / 3992 passed / 0 failed / 419 infrastructure-gated skips.
- **Non-vacuity — 14 mutations, all CAUGHT, every file restored byte-identically:**
  - a new mapper branch without metadata;
  - a metadata entry no branch produces;
  - a removed entry;
  - case-folded declaration membership (two variants);
  - the whole catalog returned;
  - one selected adapter ignored;
  - an explicit backfill entity filtered;
  - a blank model treated as safe;
  - a disabled Business Central stream included;
  - an enabled stream omitted;
  - the subset comparison bypassed;
  - an empty declaration accepted;
  - the authority referenced from the Odoo sync executor.

  The first pass MISSED case-folded membership (case variants silently collapsed). A test now pins that only
  exact duplicates collapse.
- **Pinned lists amended, deliberately.** `BusinessCentralStructureTests` pins the namespace's exact type list and
  file count. The first full run failed on exactly those two pins (2 failures, the new
  `BusinessCentralProducibleEventTypes`), which was added to both as a reviewed H1a entry; the re-run is the result above.
- **Recorded:** the repository `.gitignore` entry `coverage/` matches a `Coverage/` source folder on Windows
  (case-insensitive), so the H1a folders are named `EventTypeCoverage/`.

**Next: H1b — EXECUTION ADMISSION GUARD**, under separate explicit authorization. H1c and H1d are NOT STARTED. E6
remains BLOCKED until H1b, H1c, H1d and the H1 closeout are DONE and verified. *(Update: H1b is DONE — see the next
section; NEXT is H1c.)*


## Runtime Event-Type H1b — execution admission guard (DONE; ACTIVE IN COMMITTED SOURCE, NOT DEPLOYED)

*The H1a authority is now MOUNTED at run admission in committed source. No declaration writer, discovery response,
operator tool, migration, role, credential or deployment changed. Real-development enforcement is NOT ACTIVE (E3/E4
not deployed, the API not redeployed by this slice). V041 is the head; V042 is absent. **H1c is NOT STARTED, so the
declaration-replacement / in-flight narrowing race is still OPEN; H1d and the H1 closeout are NOT STARTED; E6 is
BLOCKED.***

### The admission order (every emitting run)

`ConnectorOperationOrchestrator.RunAsync`:

1. operational eligibility — ONE ownership-row read, which now also returns `event_type_definitions`;
2. blocked / not found → return (nothing is frozen);
3. ordinal source-identity check;
4. **`executor.FreezePlanAsync`** — read-only: no Vault, vendor, run row, claim, cursor or dispatch;
5. **coverage** — if the frozen plan emits, `IConnectorEventTypeCoverageAdmission.AdmitAsync(declaration-from-step-1,
   producible)`, once per run;
6. `executor.ExecuteAsync` with the approved configuration and the **frozen request** (never the caller's original).

- `FreezePlanAsync` is a REQUIRED member of `IConnectorOperationExecutor`, so a new executor cannot forget it (compile
  error).
- `ConnectorRunPlan<TRequest>` is `Emitting(frozenRequest, producible)` or `NonEmitting(request)`.
- The declaration is strictly parsed by H1a's `StrictEventTypeDeclaration` from the SAME row read as the revision
  facts (`ConnectorOwnershipRow.EventTypeDefinitionsJson`; a row built without it parses as unusable — fail closed).
  There is no second connector query.

| executor | plan | producible |
|---|---|---|
| `OdooSyncExecutor` (manual, legacy route, scheduler — all via `OdooConnectorService.SyncNowAsync`) | **moved earlier**: `OdooModelSyncOrchestrator.FreezePlanAsync` reads the latest snapshot ONCE, before the lock, Vault and the run row; `OdooSyncPlan` keeps the unchanged policy (latest by `discovered_at` whatever its status; missing / `failed` → `sale.order` fallback; recommended ∧ accessible; first entry's fields) | `OdooProducibleEventTypes.ForFrozenPlan(plan.TargetModels)` |
| `OdooBackfillExecutor` rebuild / force-republish / dry run | the plan already frozen by `OdooBackfillService` (explicit `entities` honoured as requested, D-H1-4) | `ForFrozenPlan(request.Plan.Models)` |
| `OdooBackfillExecutor` `reset_sync_state` | — | **non-emitting** (clears dedup state only; no Vault, source or dispatch) |
| `BusinessCentralSyncExecutor` | the approved configuration's stream toggles | `BusinessCentralProducibleEventTypes.ForConfiguration` |
| `OdooDiscoveryExecutor`, `BusinessCentralDiscoveryExecutor` | — | **non-emitting** |

**The frozen plan runs:**

- The Odoo sync request is now `OdooSyncExecution { Request, Plan }`. `ExecuteAsync` refuses to run without a frozen
  plan, and `OdooModelSyncOrchestrator.RunFrozenAsync` runs exactly its models and field sets, reading no snapshot.
- A discovery snapshot that lands after admission changes the NEXT run only.
- The snapshot-reading `RunAsync` overload remains for direct model-sync tests; no production file calls it (guarded).

### Refusal

- **Error:** `ConnectorEventTypeCoverageIncompleteException` → `GlobalExceptionFilter` → **409
  `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE`** (D-H1-2).
  - The message carries the closed reason (`missing_types | declaration_unusable | coverage_undeterminable`) and the
    missing catalog identifiers, ordinal-sorted.
  - It carries no model name, configuration, URL, credential, field list or stored JSON.
  - It is not an `InvalidOperationException`, so the legacy backfill route's 400 `BACKFILL_FAILED` mapping does not
    relabel it; both routes answer 409.
  - The scheduler logs it through its existing closed catch.
- **Health:** `RecordConfigurationFaultAsync` (D-H1-5) with a fixed sentence plus the reason — never a
  source-unreachable observation. A failing health write is logged by exception type and the 409 stands.
- **Side effects:** none before the refusal — no Vault presence check or read, no source client, no run row, no claim,
  no cursor / dedup mutation, no dispatch, therefore no pipeline event and no validate DLQ record.
- **Transient failures** (snapshot / database read at plan freeze) THROW unchanged — never a 409, never a health write.

### `backfill_started` — the one approved exception

The `backfill_started` audit is a fail-closed **REQUEST-INTENT** audit. It is intentionally written BEFORE eligibility
and coverage: it records that an operator requested a backfill, including requests later refused by state or by coverage.

It is the sole approved exception to the earlier shorthand "no backfill audit before coverage". It is not source work,
a run row, a dispatch, a Vault read, vendor contact, a cursor / state mutation or a pipeline publication — all of
which remain coverage-gated.

### Fixture reconciliation (tests only)

Test connectors that never declared what they ran now declare the SMALLEST TRUTHFUL set, derived from H1a
(`CoverageTestSupport.OdooDefinitionsForPlan` / `SaleOrderFallbackDefinitions` / `BusinessCentralRequiredDefinitions`),
never all 32 types:

- **Odoo service / sync / backfill / missing-credential / Vault-runtime / state-ownership / request-id / paged-sync
  rigs:** plan = `sale.order` (no-snapshot fallback or explicit) → `sale_order_cancelled`, `sale_order_confirmed`,
  `sale_order_created`.
- **Business Central record builder:** the required pair.
- **Real-PostgreSQL sync and backfill harnesses:** `['sale_order_created']` → the three `sale.order` types.
- **In-memory configuration doubles:** now carry the record's declaration into the ownership row, as the real
  statement does.

**Intent preserved:**

- Two run-finalization tests that used a discovery fault as their "after run start" failure now fail at the credential
  read, because H1b moved discovery before the run row.
- A new test pins a discovery failure at plan freeze as transient (no run row, no Vault).
- `OdooSyncDispatcherConvergenceTests`' positive anchor follows the real call (`modelSync.RunFrozenAsync`).

### Hang prevention

Contention tests waited unboundedly for a run to reach the source; an admission refusal left the host hung.
`TestStageWaits.ReachAsync` bounds every such wait (10 s) and fails with the run's own exception if it ends first.
`TestStageWaitsTests` proves both the early-refusal and the no-progress cases fail instead of hanging.

### Evidence

- **New tests:**
  - `ExecutionAdmissionCoverageTests` — the real chain:
    - covered fallback runs the frozen plan with one discovery read and one admission;
    - missing / unusable / undeterminable refusals with zero source side effects and a configuration fault;
    - a wider discovery plan is refused until declared;
    - snapshot failure is transient;
    - the discovery race;
    - explicit / multi-entity / adapterless backfill;
    - `reset_sync_state` is exempt;
    - the scheduled trigger;
    - 409 mapping and five planted canaries.
  - `BusinessCentralSyncApiTests` — over HTTP: under-coverage returns 409 before run / Vault / Entra / dispatch; the
    toggle-specific producible set; the required pair covers every combination.
  - `EventTypeCoverageWiringGuardTests` replaces H1a's not-wired guard: orchestrator order, the one row read, every
    executor classified, `reset_sync_state` the only exempt backfill mode, the Odoo plan never re-derived, every entry
    path through the funnel, coverage symbols only at admission (not per record, discovery or declaration writers),
    no bypass.
  - `BackfillCutoverLiveRlsTests.ACoverageRefusedBackfill_IsAudited_Refused409_AndChangesNothing` — real PostgreSQL,
    infrastructure-gated.
- **Full `OrqentraApi.Tests`** (16 shards, E3-closeout isolation): 4442 total / 4022 passed / 0 failed / 420 infrastructure-gated skips.
- **Non-vacuity:** 26 mutations, all CAUGHT, every file restored byte-identically:
  - skip H1 on Odoo sync;
  - coverage after execution;
  - snapshot recomputed after coverage;
  - whole catalog instead of the plan;
  - one adapter ignored;
  - under-coverage allowed;
  - 200 instead of 409;
  - the wrong code;
  - a snapshot failure turned into a 409;
  - Vault before coverage;
  - explicit backfill exempted;
  - explicit entities filtered;
  - the scheduler trigger exempted;
  - legacy route and scheduler bypassing the funnel;
  - Business Central guard skipped;
  - a disabled stream included;
  - the refusal swallowed (events reach the pipeline);
  - a model-name canary exposed;
  - a bypass environment variable;
  - an empty declaration accepted;
  - fixtures missing a `sale.order` or Business Central required type;
  - the request audit removed;
  - a run row before coverage;
  - an unbounded contention wait.

**STILL OPEN — H1c.** H1b reads ONE declaration at admission. A `PUT /v1/connectors/{id}` that narrows the declaration
while a run is in flight is not prevented yet (H1c: locked, audited replacement, and the D-H1-3 in-flight rule).
H1 is NOT complete and E6 is NOT safe.

**Next: H1c — DECLARATION REPLACEMENT GUARD + AUDIT + DISCOVERY COVERAGE REPORT**, under separate explicit
authorization. H1d and the H1 closeout are NOT STARTED; E6 remains BLOCKED. *(Update: H1c was BLOCKED — no
cross-process fence existed; Option B, a V042 fencing generation verified by ingest, was approved and designed — see
"Runtime Event-Type H1c-F1" below. NEXT is H1c-F2.)*


## Runtime Event-Type H1c-F1 — event-type fencing protocol (DESIGN DONE; NOT IMPLEMENTED; V042 NOT CREATED)

*Design / audit only, on `4a70f784`. No code, migration, grant or real-development change. **H1c was BLOCKED** under the
lock architecture (the only per-connector execution lock is an in-process `SemaphoreSlim` on Odoo sync; backfill and
Business Central have none; claim leases are reclaimable but never stop an old executor from publishing).*

**Decision.** **Option B** — a persisted fencing generation carried by every emitting run and verified by ingest — is
APPROVED. Option A (a PostgreSQL advisory lock on a pinned connection) is REJECTED: if the lock connection drops while
the executor lives, events can still be emitted after a narrowing commits.

### Pipeline boundaries (from source)

```
API run admission ──HTTP POST /v1/events──► ingest ──raw Kafka──► validate ──validated Kafka──►
 (one ownership-row read)                  (binding SELECT in BEGIN READ ONLY … COMMIT, THEN publish)
```

- **API dispatcher.** It sends `Authorization` and `X-Request-Id`.
  - 202 → Accepted.
  - 400 / 413 → PermanentRejected.
  - 401 / 403 / 404 → ProtocolFailed.
  - Anything else, **including 409**, → TransientFailed + PossiblyDelivered.
- **Ingest.**
  - It reads only `Authorization` and `X-Request-Id`. Unknown body fields are stripped (`whitelist: true`).
  - The binding (`SELECT enabled, source_system FROM connectors WHERE id=$1 AND organization_id=$2`, tenant context
    transaction-local) **commits before** the Kafka publish.
  - It stamps six headers (the five mandatory ones plus `event_id`) and never returns 409 today.
- **Validate.**
  - It verifies exactly the five mandatory headers and ignores others.
  - It reads the CURRENT declaration (`source_system, event_type_definitions`) per non-duplicate event.

### 1. Fence representation

A **monotonic `BIGINT` generation**, not a secret: a UUID gives no ordering and a token adds nothing that tenant-scoped
reads do not already give. It is protocol state, not routine user data.

- Initial value 1.
- `+1` on every declaration replacement that is NOT provably widen-only (any removal, a mixed add+remove, or an
  unparsable old / new value).
- Widen-only and equal replacements do NOT advance it.
- Overflow is not a concern (+1 per narrowing).

### 2. Persistence (proposed V042 — not created)

**`connectors.event_type_fence_generation BIGINT NOT NULL DEFAULT 1 CHECK (… >= 1)`.**

**`connector_event_type_declaration_generations`:**

| column | type / rule |
|---|---|
| `organization_id` | UUID NOT NULL |
| `connector_id` | UUID NOT NULL REFERENCES connectors(id) ON DELETE CASCADE |
| `fence_generation` | BIGINT NOT NULL CHECK ≥ 1 |
| `event_type_definitions` | JSONB NOT NULL — the declaration of that generation |
| `declaration_sha256` | TEXT NOT NULL CHECK `^[0-9a-f]{64}$` — `sha256(event_type_definitions::text)`, the repair tool's canonical jsonb-text hash |
| `opened_at` | TIMESTAMPTZ NOT NULL DEFAULT now() |
| `superseded_at` | TIMESTAMPTZ NULL |

- PRIMARY KEY `(organization_id, connector_id, fence_generation)`.
- ENABLE + FORCE RLS, with `tenant_isolation` keyed on `app.current_organization_id`, exactly like `connectors`.

**History IS required (proof).** In the race "ingest accepts X under G1 → narrowing commits G2 → validate consumes X",
validate needs G1's declaration. The current row holds only G2's, so X would be DLQ'd although it was legitimately
accepted.

**Maintained by triggers on `connectors`** — the only way to cover EVERY writer (registration, the whole-row PUT,
enable / disable, the repair tool, V018 / V041, raw SQL). The functions are SECURITY DEFINER, owned by a NOLOGIN owner,
with a pinned `search_path`:

- **AFTER INSERT** → history row for generation 1.
- **BEFORE UPDATE OF `event_type_definitions`:**
  - equal → nothing;
  - provably widen-only (old ⊆ new as sets of non-blank string `event_type`, both well-formed) → widen the CURRENT
    generation's row in place (it only ever grows);
  - otherwise → set the new generation to `OLD.event_type_fence_generation + 1`, stamp `superseded_at` on the old row,
    and insert the new row.
- No role may write the history table directly.
- A superseded row is immutable. The current row may only grow; the trigger refuses a shrinking in-place write.

### 3. Run admission (H1b, extended)

The single ownership-row statement also selects `event_type_fence_generation`, so the declaration, the generation and
the connector identity come from ONE row version. The frozen plan's coverage is evaluated against that declaration.

The orchestrator mints an immutable `ConnectorEventTypeFence(generation)` for the admitted run. The dispatcher's
`DispatchAsync` takes it as a REQUIRED parameter (compile-enforced on all three emitting executors). There is no mid-run
refresh: every event of the run carries the admission generation.

### 4. Declaration replacement (H1c, after the fence exists)

One transaction:

1. tenant context and `SELECT … FOR UPDATE` of the connector row;
2. strict-parse the observed and candidate declarations;
3. catalog / required checks;
4. candidate coverage against the CURRENT executable plan (snapshot / fallback, or Business Central streams);
5. `UPDATE … WHERE event_type_definitions = @observed` — the trigger advances the generation on narrowing;
6. fail-closed `connector.event_type_definitions.updated` audit: old / new generation, hashes, counts, added / removed
   identifiers;
7. COMMIT.

**Narrowing no longer waits for runs. It SUPERSEDES them:**

- every later event of a run admitted at the old generation is refused by ingest (409), and the run aborts;
- events accepted before the commit are judged by validate against their own generation's declaration.

This REPLACES the D-H1-3 "refuse while a run is active" rule; the run lease is no longer part of the safety argument.
Widening never disturbs running executions.

### 5. Transport

- **API → ingest:** a new request header `X-Orqentra-Event-Type-Fence: <decimal generation>`, from the admitted fence
  only. Never a body field: the dispatcher's body is fixed and ingest strips unknown fields.
- **Ingest → raw Kafka:** a new raw-hop header `event_type_fence_generation`, stamped by ingest from the value it
  VERIFIED — never copied blindly.
- **Validate:** requires it on the raw topic, as a sixth mandatory raw-ingress header. Downstream hops (validated /
  resolved / classified) do NOT carry it.
- **Affected:** ingest producer and its header-set spec; validate `raw-envelope.ts` and its specs; validate
  structural / delivery / enforcement integration specs and harnesses; `contracts/kafka-message-headers.md`;
  `packages/shared-events` / `shared-types` raw-hop docs; `scripts/test-pipeline-producer-headers.ps1`,
  `test-pipeline-dlq-contract.ps1`, `test-validate-runtime-harness.ps1`, `test-validate-enforcement-harness.ps1`.

### 6. Ingest verification

The existing per-event binding SELECT adds `event_type_fence_generation` — no extra query, and the existing table-level
SELECT covers the column, so there is no grant change. After `enabled` and `source_system`:

| condition | class | result | raw publish |
|---|---|---|---|
| header = current | — | publish with the verified generation stamped | yes |
| header < current (stale) / header > current (unknown) | terminal | **409**, fixed body | no |
| header missing / malformed / repeated / not a canonical positive decimal | terminal | **409**, fixed body | no |
| connector missing / foreign / RLS-hidden | existing | 403, byte-identical | no |
| DB unavailable / timeout | transient | 503 (existing) | no |

There is no DLQ at ingest (nothing was accepted), and no cache: a cached generation could accept a stale run.

The dispatcher maps **409 → a new terminal `FenceRejected` outcome** (DefinitelyNotSent). Odoo sync releases the claim
and ABORTS the run; backfill aborts; Business Central marks the claim transient and stops the run. Ingest returns 409
only for the fence.

### 7. Validate semantics

**Architecture A — immutable generation-bound history.** The lookup becomes ONE statement:
`SELECT c.source_system, h.event_type_definitions::text FROM connectors c JOIN connector_event_type_declaration_generations h ON h.organization_id = c.organization_id AND h.connector_id = c.id WHERE c.id=$1 AND c.organization_id=$2 AND h.fence_generation=$3`,
with the same transaction-local tenant context and explicit predicate.

- Validate judges each event against the declaration of the generation INGEST VERIFIED, never against "whatever is
  current now".
- An unknown generation (no row) → `CONNECTOR_UNKNOWN_EVENT_TYPE` / `connector_contract`, with a new closed cause
  `fence_generation_unknown`.
- A missing / malformed raw header → the existing `ENVELOPE_HEADER_MISSING` / `ENVELOPE_HEADER_MALFORMED`.

**Defence in depth is preserved.** Validate still parses the declaration strictly and checks membership. It now checks
it against the contract the event was accepted under, which is strictly more precise.

**Rejected alternatives:**

- B (ingest stamps a hash, validate resolves it) needs the same history plus a second key.
- C (skip membership for older generations) weakens validate.

### 8. Acceptance boundary (verify → publish race)

**"Accepted" means ingest's binding read observed generation G as current.** That read and the publish are not atomic:
the transaction commits, then Kafka is published.

Race: verify G1 → narrowing commits G2 → ingest publishes the G1 event. Under Architecture A this is SAFE BY
CONSTRUCTION:

- the event is stamped G1 and validate judges it against G1's declaration, which declared X;
- no event whose verification STARTS after the commit can carry G1, because a READ COMMITTED read after the commit
  sees G2 → 409.

A lock held through the Kafka publish is therefore unnecessary. It would also reintroduce the dropped-connection
weakness, and a late publish of a G1-verified event is correct under G1 anyway.

The guarantee is: **after a narrowing commits, no event is NEWLY accepted under a superseded generation, and every
accepted event is judged against the declaration it was accepted under.** It needs nothing beyond V042: no outbox, no
lock across Kafka.

### 9. Retry / crash

- **Dispatcher retry with the same generation:** accepted while current; refused (409) after a narrowing. Duplicates of
  an already-accepted event are deduplicated by validate (Redis `dedup:` + `source_idempotency_key`).
- **Unknown Kafka outcome:** the retry follows the rule above; any copy that was published carries G1 and is judged
  under G1.
- **API run crash:** emission stops.
- **API database connection lost mid-run:** the run keeps its G1; ingest refuses it after a narrowing. This is the case
  Option A could not close.
- **Ingest crash after the read, before publish:** nothing published; the retry re-verifies.
- **Ingest crash after publish:** the dispatcher sees Unknown → retry → dedup.
- **Declaration transaction crash:** rolled back with its trigger effects.
- **Validate redelivery:** re-reads the same generation's row (a superseded row is immutable; the current row only
  grows) → deterministic, or newly covered.

### 10. Grants / RLS

| identity | change |
|---|---|
| `orqentra_api` | no direct history privilege; triggers write as the NOLOGIN owner. Its existing connectors UPDATE drives them. The audit insert already exists. |
| `orqentra_ingest` | **none**: the table-level SELECT on `connectors` covers the new column. Its grant script's "no other table" assertion stays true. |
| `orqentra_validate` | **E1 v2**: `SELECT (organization_id, connector_id, fence_generation, event_type_definitions)` on the history table. Its connectors column grant is unchanged (4 columns). Requires the posture SQL in validate, the E5 credential tool's expected posture, and the E1 / E5 harnesses to change in lockstep. |

All reads are tenant-scoped (RLS + explicit predicate). A foreign or missing connector, or a missing generation, is
indistinguishable. With no tenant context, zero rows → fail closed. There is no BYPASSRLS role on any path.

### 11. Fleet initialization (V042)

`DEFAULT 1` gives every existing connector generation 1. One history row per connector copies its current declaration
(the real-development Odoo connector: generation 1 = its 24 types). Nothing is authorized or invalidated, because
nothing consumes the fence until F3–F5 deploy.

Fresh databases: the INSERT trigger creates generation 1. Forward-only; the rollback posture is "do not apply" — no
down-migration.

### 12. Error / audit / observability

- **Run coverage:** `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE` (409, API).
- **Per-event:** `CONNECTOR_UNKNOWN_EVENT_TYPE` (validate DLQ).
- **Ingest fence refusal:** bare 409 (ingest has no error-code vocabulary), surfaced by the API run as a closed failure
  "event-type fence superseded".
- **Audit:** `connector.event_type_definitions.updated` with old / new generation.
- **Metrics / log fields:** fence refusals, malformed fences, fence DB failures, generation advances — with connector and
  organization only. Never the declaration.

### 13. Performance

| point | added work |
|---|---|
| admission | one column in an existing read |
| ingest | one column in the existing binding SELECT — no extra round trip, no cache |
| validate | the existing SELECT becomes a primary-key JOIN — no extra round trip |
| declaration PUT | trigger work |

A cache of superseded generations would be safe later (H2), because they are immutable. Caching the current generation
is not: it only grows, so a stale copy could wrongly refuse.

### 14. Permanent test plan (to be built in the slices)

- **Run / declaration:** a run freezes G1; narrowing advances to G2; widening keeps G; mixed add+remove advances; equal
  is a no-op; an unparsable value advances.
- **Ingest:** current accepted; stale / future / missing / malformed refused with 409 and no publish; DB unavailable →
  503; a foreign connector stays 403.
- **Acceptance race:** deterministic barriers around verification vs the narrowing commit vs the publish; the G1 event
  is judged under G1.
- **Already-accepted:** G1 accepted → G2 commits → validate consumes G1 → validated, not DLQ'd.
- **Crash / retry:** every boundary in §9.
- **Real-PostgreSQL:** RLS, grants, the trigger under every writer, and E1 v2 posture.
- **Mutation probes:**
  - fence check removed;
  - stale accepted;
  - body / header-copied generation trusted;
  - current declaration used instead of the generation's;
  - narrowing without advance;
  - widening that advances;
  - tenant predicate removed;
  - grant broadened;
  - fence logged;
  - fence cached;
  - publish after a stale verification.

### 15. Slices — every one fail-closed if deployed alone

1. **H1c-F2 — V042 fence persistence** (preceded by **H1c-F2a — fence owner bootstrap, DONE**: the NOLOGIN owner role
   is an operator prerequisite that V042 asserts, never creates — see "Runtime Event-Type H1c-F2a" below):
   - the column, the history table, RLS, ownership transfer to the NOLOGIN owner, SECURITY DEFINER triggers, the backfill;
   - migration / RLS / trigger tests.

   Nothing consumes it yet; inert.
2. **H1c-F3 — API fence propagation:**
   - the eligibility read returns the generation;
   - the orchestrator mints the fence;
   - `DispatchAsync` requires it and sends the header;
   - 409 → `FenceRejected` + run abort.

   Old ingest ignores the header.
3. **H1c-F4 — ingest fence enforcement:**
   - verify, then stamp the raw header;
   - 409 on mismatch, missing or malformed.

   Requires F3 first: deployed before it, ingest refuses every event (fail-closed — an outage, never an unsafe
   acceptance).
4. **H1c-F5 — validate generation-bound enforcement:**
   - the mandatory raw header and the JOIN lookup;
   - E1 v2 grants / posture;
   - E5 tool;
   - harnesses.

   Requires F4: deployed before it, validate DLQs every event (fail-closed).
5. **H1c — declaration replacement guard + audit + discovery coverage report** (narrowing now safe).
6. **H1d — fleet coverage preflight**, then the **H1 closeout**.

The E6 deployment order becomes **V042 → API → ingest → validate** (after H1c-F2a: **fence-owner bootstrap → V042 →
API → ingest → validate**).

**Exact next slice: H1c-F2 — V042 FENCE PERSISTENCE.**

### 16. Open decisions requiring approval

- **DF-1:** trigger-maintained history, owned by a new NOLOGIN owner role (V042 creates it) with SECURITY DEFINER
  functions (recommended) — vs API-maintained history with a direct API write grant.
- **DF-2:** widening keeps the generation and grows the current history row in place (recommended) — vs every change
  advancing the generation, which would abort runs on widening.
- **DF-3:** ingest answers 409 for every fence defect (mismatch / missing / malformed), with a new dispatcher outcome
  `FenceRejected` that aborts the run (recommended) — 400 would make Business Central mark claims Permanent.
- **DF-4:** validate's unknown-generation refusal reuses `CONNECTOR_UNKNOWN_EVENT_TYPE` / `connector_contract`, with a
  new closed cause `fence_generation_unknown` (recommended).
- **DF-5:** narrowing SUPERSEDES in-flight runs (they abort at ingest) instead of waiting for them. This replaces the
  D-H1-3 amendment's lease rule.
- **DF-6:** the raw-hop header name `event_type_fence_generation`, and the request header
  `X-Orqentra-Event-Type-Fence`.

*H1d and E6 remain BLOCKED. Real-development enforcement is NOT ACTIVE. V042 is NOT CREATED.* *(Update: V042 was
created and frozen by H1c-F2 — see "Runtime Event-Type H1c-F2" below; it is not applied to real development.)*

## Runtime Event-Type H1c-F2a — event-type fence owner bootstrap (DONE; ROLE NOT CREATED IN REAL DEVELOPMENT; V042 NOT CREATED)

**Why this slice exists.** H1c-F2 (V042) was first BLOCKED. The F1 design gives the per-generation declaration history
to SECURITY DEFINER trigger functions, owned by a NOLOGIN role. No such role existed. The Flyway identity
(`orqentra_dev`) is SUPERUSER and BYPASSRLS in development, so the functions cannot be left owned by it: a privileged
definer is an escalation path, and it would write the RLS-forced history while bypassing RLS.

**Decision — ordering (b), prerequisite-first (APPROVED).**

- The role `orqentra_event_type_fence` must exist before V042 runs.
- V042 will:
  - refuse to run if the role is absent or has drifted, by embedding the posture contract below;
  - create the fence objects;
  - grant only what its functions need;
  - transfer function ownership to the role inside the migration.
- **Rejected alternatives:**
  - functions owned by the Flyway identity and "repaired" later;
  - any interim state in which the triggers run with the wrong owner.

**What was added.**

| Artefact | Purpose |
|---|---|
| `infra/docker/postgres/operator/orqentra_event_type_fence_grants.sql` | Operator bootstrap. One transaction. Creates the role when it is absent, with exactly `NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT` and no password. If the role exists, the script **refuses** dangerous drift and never repairs it. The only drift it normalizes is `INHERIT → NOINHERIT`, because that change only removes privilege. It then asserts the posture contract. |
| The delimited **posture contract** (`-- BEGIN/END EVENT-TYPE FENCE ROLE POSTURE CONTRACT`) | Read-only. It reads only `pg_roles` and `pg_auth_members`. It fails if the role is absent, if any of the seven attributes is set, or if the role has any membership. V042 will embed it byte-for-byte, and a permanent test will compare the two copies. |
| `scripts/test-event-type-fence-role-harness.ps1` | A disposable real-PostgreSQL proof. It uses a labelled `postgres:16-alpine` container on its own network with no published port, and runs Flyway V001→V041. **71/71 checks pass.** |
| `EventTypeFenceRoleBootstrapGuardTests` (5 static guards) | Pins the attribute set, the refusals, and the absence of grants, objects and ownership transfers. Also pins that the contract only asserts, that no V042 migration exists, and that no production source names a V042 object or the role. |

**What the script refuses (fail closed; drift is never repaired):**

- LOGIN, SUPERUSER, BYPASSRLS, CREATEDB, CREATEROLE or REPLICATION;
- a password;
- any membership, in either direction — the role being a member, or any role (for example a runtime role) being a
  member of it;
- ownership of any relation, schema, database or type, or of any function other than the future
  `public.event_type_fence_*` functions;
- any explicit privilege on tables, columns, schemas (other than `public` USAGE), the database, or default ACLs.
  The one exception is V042's exact history-table grants, which keeps a rerun after V042 green.

**What the script never does:**

- grant anything in advance;
- create a table, function, trigger or placeholder object;
- transfer ownership;
- name, alter or revoke any other role;
- set, read back, request, store or emit a password.

It reads `pg_authid` only to test that the password column is null. The script needs the migration identity or a
superuser; with anything less, it fails closed.

**Harness coverage:**

- a fresh create, with the exact posture;
- an idempotent rerun, with the catalog unchanged;
- each dangerous attribute planted and refused, with the refusal leaving the role unchanged;
- INHERIT normalized to NOINHERIT;
- membership in both directions refused;
- a password refused;
- a table grant, a column grant, schema CREATE, and unrelated table, sequence or function ownership, each
  refused;
- the stand-in `orqentra_api`, `orqentra_ingest` and `orqentra_validate` roles left byte-identical;
- no V042 object exists afterwards;
- the contract alone refuses an absent role and an INHERIT role.

**Mutation probes.** 21 probes were run, and every one was caught by the static guards, the harness, or both:
- the role created LOGIN, INHERIT, or with a password;
- each of the six attribute refusals removed;
- the INHERIT normalization removed;
- the password, membership, ownership and privilege checks each neutralized;
- a runtime role made a member;
- a broad table grant added;
- unrelated ownership transferred;
- idempotency broken;
- a V042 object created early by the script;
- a V042 migration file added.

The first pass surfaced two overlaps that hid single-layer coverage:
- The `pg_type` arm also caught table ownership, so removing the `pg_class` arm went unnoticed. A sequence-ownership case was added; a sequence has no row type and no ACL.
- The posture contract also refused memberships. The harness now matches the bootstrap's own refusal text, and the guard pins every ownership and privilege arm together with its connective. All files were restored byte-identically.

**State after F2a:**

- The role exists only as repository operator tooling. **It has NOT been created in real development.** The script
  was never run against the real cluster.
- **V042 is NOT CREATED.** No fence column, history table, function or trigger exists. *(Superseded by H1c-F2:
  V042 is created and frozen in source, not applied to real development.)*
- No runtime source changed: API, connector execution, H1b admission, dispatcher, ingest, Kafka headers, validate,
  declaration PUT, discovery, health and audit are all untouched.
- The E6 operator order gains one step: **fence-owner bootstrap → V042 → API → ingest → validate**.
- **Gate carried to F5 — raw-Kafka pre-fence backlog.** Raw events accepted before F4 carry no
  `event_type_fence_generation` header, and F5 makes that header mandatory. Before F5 is deployed, the raw topic must
  be drained, or the pre-fence backlog accounted for. Otherwise validate dead-letters those events (fail-closed, but a
  visible loss). F5 must state and test this gate.

**Next: H1c-F2 — V042 FENCE PERSISTENCE**, under separate explicit authorization. F3, F4, F5, the H1c declaration
guard, H1d, the H1 closeout and E6 are NOT STARTED or BLOCKED.

## Runtime Event-Type H1c-F2 — V042 event-type fence persistence (DONE; FROZEN IN SOURCE; NOT APPLIED TO REAL DEVELOPMENT)

V042 (`migrations/postgresql/V042__event_type_fence_persistence.sql`, SHA-256 `5eca24010a0278c082f69197fee8ba7a411e31ccd169433d91da8eb6816b5225`, frozen) is the
persistent half of the H1c-F1 protocol. **Nothing reads it yet.** The API (F3), ingest (F4) and validate (F5) consume
it in later slices that each need separate authorization.

### 1. Ownership-transfer gate (passed)

- **Rule.** In PostgreSQL 16, `ALTER FUNCTION … OWNER TO r` requires one of:
  - SUPERUSER; or
  - the ability to `SET ROLE r`, plus `CREATE` on the schema for `r`.
- **The supported authority passes.** The only migration identity in repository tooling and in real development is
  `orqentra_dev` (docs/04), the SUPERUSER schema owner. It transfers ownership directly. **No temporary schema CREATE
  is needed, and none is granted.**
- **The planned non-superuser `orqentra_migrator` cannot run V042** (it is not created, and terraform is a
  placeholder). It would need a SET membership in `orqentra_event_type_fence`, which the F2a contract forbids.
- **V042 refuses such an identity explicitly.** The refusal runs right after the prerequisite contract, before any
  object exists, and the harness proves it. This is fail-closed: the migration is unavailable to that identity, but it
  is never unsafe.
- **Recorded production prerequisite.** A future non-superuser migrator needs an approved decision first, for example
  an operator superuser step for V042.

### 2. Schema

| Object | Shape |
|---|---|
| `connectors.event_type_fence_generation` | `BIGINT NOT NULL DEFAULT 1`, `CHECK (>= 1)` (`connectors_event_type_fence_generation_check`). Uses a constant default, so there is no table rewrite. |
| `connector_event_type_declaration_generations` | Columns: `organization_id`, `connector_id`, `fence_generation`, `event_type_definitions JSONB`, `declaration_sha256` (lowercase hex, CHECKed), `opened_at`, and `superseded_at` (NULL means current; `>= opened_at`). |
| PK | `(organization_id, connector_id, fence_generation)`. |
| FK | `(organization_id, connector_id) → connectors (organization_id, id)`, reusing V038's `connectors_organization_id_id_key` with no new key. It is `ON DELETE NO ACTION`, as for every V038 child. Connectors are disabled, never hard-deleted. Deleting one means deleting its history first. Test cleanups now do this child-first, exactly as they already did for V038's tables. |
| One current row | Enforced by `UNIQUE (organization_id, connector_id) WHERE superseded_at IS NULL`. |
| RLS | ENABLED + FORCED, with the V038 `tenant_isolation` shape (`NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID`) for both USING and WITH CHECK. |

### 3. Classification

The classification uses the **effective set**: the distinct `event_type` identifiers of a usable declaration.
- Comparison is ordinal: no trim, no case folding, no aliasing, no Unicode normalization.
- "Usable" means exactly what it means for H1a `StrictEventTypeDeclaration` and validate's `parseStoredDeclaration`.
- The blank character class is byte-identical to validate's `BLANK`, and a guard pins this.

| Change | Result |
|---|---|
| Stored JSON text literally unchanged, even if malformed | Nothing happens: no advance and no history write. |
| Object key order (jsonb stores one form) | Literally unchanged, so as above. |
| Reordered array, duplicates, a widening (both usable, new ⊇ old) | The generation is kept. The current history row is rewritten in place, with its declaration and hash updated. |
| Narrowing, mixed add+remove, or either side unusable | Generation + 1. The current row is superseded (frozen) and a new current row opens, with one shared timestamp. **Malformed data is never "safe widening".** |
| Generation already at 2^63−1 and an advance is needed | Refused (`numeric_value_out_of_range`). A widening at that maximum still works. |

### 4. Trigger architecture (smallest safe split)

| Function (all `public.event_type_fence_*`, owned by `orqentra_event_type_fence`, `SET search_path = pg_catalog`, `REVOKE ALL FROM PUBLIC`) | Kind | Role |
|---|---|---|
| `event_type_fence_classify_connector_write()` | `BEFORE INSERT OR UPDATE ON connectors`, SECURITY DEFINER | Decides `NEW.event_type_fence_generation` and writes nothing. It refuses any writer that sets the generation, an INSERT that does not start at 1, and an UPDATE that changes `id` or `organization_id`. |
| `event_type_fence_record_connector_write()` | `AFTER INSERT OR UPDATE ON connectors`, SECURITY DEFINER | Writes the history inside the connector's transaction. If the history write fails, the connector write rolls back. |
| `event_type_fence_guard_history_write()` | `BEFORE INSERT OR UPDATE ON` history, invoker | The immutability guard for every writer, including the trigger pathway and the superuser. A superseded row never changes. A current row may only be superseded as it stands, or widened in place to a usable superset. Identity columns never change. The hash must equal the hash of the declaration. |
| `event_type_fence_declared_set(jsonb)` | Helper | Returns the effective set, or NULL when the declaration is unusable. |
| `event_type_fence_declaration_sha256(jsonb)` | Helper | Computes the hash. |

**Order inside V042:**
1. Embedded F2a posture contract, byte-for-byte.
2. The authority check.
3. The column.
4. The table, index, RLS and policy.
5. Create, harden and **transfer** the five functions.
6. Grant the fence owner exactly `USAGE` on `public` and `SELECT, INSERT, UPDATE` on the history table.
7. Assert the posture (owners, `SECURITY DEFINER` flags, `search_path`, no foreign EXECUTE, exact history ACL, no
   schema CREATE, no connectors privilege, role posture).
8. Create the history guard trigger.
9. **Backfill.**
10. Create the connector triggers.
11. Assert the backfill.

No trigger exists while a function is still owned by the migration identity. A trigger function cannot be called
directly at all, so there is no callable mutation API.

**Writers covered.** Every writer is covered, because the triggers are on the table itself: the API, the repair tool
(proved: a repair advances the generation by one), raw or privileged SQL, `COPY`, upserts and future writers. Only
a superuser who deliberately suspends triggers (`session_replication_role = replica`) can bypass them, and such a
superuser can bypass anything.

### 5. Tenant context

The record trigger **inherits** `app.current_organization_id`. A context that differs from the connector's
organization is refused (`insufficient_privilege`). Only when no context is set does the trigger set it, and only for
the history write: it sets it transaction-locally to `NEW.organization_id` and restores the prior value.

This is safe for the following reasons:
- **No-context writes come only from privileged identities.** `connectors` RLS is FORCED, so a connectors write
  without a context reaches the AFTER trigger only for a superuser or BYPASSRLS identity, which can already write any
  row.
- **The organization cannot be rewritten to escape the tenant.** The BEFORE trigger and the composite FK both refuse
  it.
- **Trigger functions cannot be invoked directly.**
- **The adversarial cases are proved.** For a runtime role:
  - a cross-tenant UPDATE is indistinguishable from a missing id, so there is no oracle;
  - an INSERT into another tenant is refused;
  - a no-context INSERT is refused, and a no-context UPDATE touches nothing;
  - direct history DML, direct function calls and a `search_path` hijack (shadow schema and `pg_temp`) all fail.

### 6. Epoch backfill

V042 is the fencing epoch:
- Every existing connector gets generation 1 and exactly one current generation-1 row.
- The declaration is copied exactly, including legacy `{}` and `[]` and non-ASCII values.
- The hash is the repair tool's.
- One migration-transaction timestamp covers the whole epoch.
- No earlier history is inferred.

### 7. Hash

The hash is `encode(sha256(convert_to(event_type_definitions::text, 'UTF8')), 'hex')`. It uses the built-in
`pg_catalog.sha256`: no extension, no grant, and it cannot be shadowed. It is byte-identical to
`RepairPlanner.Sha256Of`. This is proved two ways:
- by the harness, against .NET SHA-256 over multi-byte UTF-8;
- by a DB-backed test that calls the repair tool's own method.

No fencing decision reads the hash.

### 8. Not mounted (unchanged runtime)

| Question | Answer |
|---|---|
| API reads fence | NO |
| Dispatcher sends fence | NO |
| Ingest checks fence | NO |
| Kafka carries fence | NO |
| Validate reads history | NO |
| Declaration PUT guard active | NO |
| Discovery report changed | NO |

`EventTypeFenceRoleBootstrapGuardTests` pins that no production source outside V042 and the F2a script names the fence
objects or the role.
- **Runtime grants:** none were added.
- **`orqentra_ingest`:** its existing **table-level** `SELECT` on `connectors` now covers the new column. This is
  recorded, not broadened; ingest reads it only from F4.
- **`orqentra_validate`:** its column-level grant does not cover the new column.

### 9. Tests

- **`scripts/test-event-type-fence-persistence-harness.ps1`:** 214 checks, on a disposable cluster with no
  published port. It covers:
  - the fresh V001→V042 chain and the V041→V042 upgrade;
  - refusals for a missing owner, LOGIN, BYPASSRLS, SUPERUSER, INHERIT, both membership directions and a
    non-superuser migrator;
  - second migrate and `flyway validate`;
  - the schema and posture, and the F2a bootstrap accepting the post-V042 posture;
  - the backfill, hash parity and 40 parity vectors;
  - classification cases B–P, raw writers, atomicity, immutability, the BIGINT boundary, RLS and attacks.
- **`EventTypeFencePersistenceGuardTests`:** static pins plus the vector table through `StrictEventTypeDeclaration`
  and a DB hash-parity test.
- **DB-backed suites:** the Tenancy, Migration and Connectors suites ran green against a disposable V042 database.
  Real development was not used.
- **Mutation probes:** 30 probes were run, and every one was caught. Each probe was judged by the structural guards, with the frozen-hash pin excluded, and by the real-PostgreSQL harness. Files were restored byte-identically.

The probes were:
- the prerequisite contract removed or weakened;
- the authority check removed;
- a function left migration-owned;
- PUBLIC EXECUTE restored;
- an unsafe `search_path`;
- the owner given BYPASSRLS;
- a schema CREATE retained;
- RLS, FORCE RLS or the policy removed;
- the generation made nullable, given a default other than 1, or left without its CHECK;
- a backfill row omitted;
- the INSERT or UPDATE trigger removed;
- a reorder or a widening incrementing the generation;
- a narrowing or a mixed change failing to increment;
- a malformed change classified as widening;
- the current row not widened;
- the old row not superseded;
- a superseded row left mutable;
- two current rows allowed;
- a trigger failure swallowed;
- the hash broken;
- a runtime role given a history grant;
- production source consuming the fence.

Four of these probes are caught by the harness alone: reorder, not widened, not superseded, and the swallowed failure.

### 10. Debt and gates recorded by F2

- **Local real-development cluster harnesses.** These harnesses migrate a database on the local real-development
  cluster (`localhost:5433`) to head:
  - `test-ingest-rls-harness.ps1`
  - `test-mfa-proof-harness.ps1`
  - `test-iam-rls-harness.ps1` (when run without a target)
  - `test-connector-config-migration.ps1`
  - `test-connector-config-rehearsal.ps1`

  They will **refuse at V042** until the fence owner exists on that cluster (an E6 operator step). They fail closed
  and were not run: real development is out of bounds.
- **Disposable harnesses pinned to V041.** The six disposable ingest/validate harnesses, which were written as
  V001→V041 proofs, now pass `-target=041`. So does the F2a harness, which proves the bootstrap before V042. F4 and F5
  re-target them.
- **E6 operator order:** fence-owner bootstrap → V042 → API → ingest → validate.
- **Raw-Kafka pre-fence backlog gate (mandatory before F5).** Raw events accepted before F4 carry no
  `event_type_fence_generation` header. Before validate requires that header, the backlog must be drained or
  accounted for. A valid old backlog must never be dead-lettered merely because validate was upgraded.

**Next: H1c-F3 — API FENCE PROPAGATION** *(done — see "Runtime Event-Type H1c-F3" below)*, under separate explicit authorization. F4, F5, H1c declaration completion,
H1d, the H1 closeout and E6 remain NOT STARTED or BLOCKED.

## Runtime Event-Type H1c-F3 — API fence propagation (DONE IN COMMITTED SOURCE; NOT DEPLOYED)

**What changed.**
- Every emitting API run now freezes its connector's V042 fence generation at admission.
- It carries that generation, unchanged, to every ingest dispatch, as `X-Orqentra-Event-Type-Fence`.
- The API dispatcher reserves ingest HTTP 409 for the future fence refusal.

Ingest does not enforce or stamp the fence yet (that is F4). Validate does not read the history yet (F5).

> **F3 MUST NOT BE ACTIVATED AS AN ISOLATED PRODUCTION STEP.** The current ingest ignores the extra header, so
> deploying F3 alone is harmless. But it is not a fence: a stale run is still accepted until F4 refuses it, and
> validate still judges events against the current declaration until F5. Operational cutover remains gated on the
> full chain (F4, F5, H1c declaration completion, H1d, the H1 closeout), in the E6 order: fence-owner bootstrap →
> V042 → API → ingest → validate.

### 1. One read, one freeze

**The read.** `PostgresConnectorRepository.GetOwnershipRowAsync`, the H1b ownership statement, now also selects
`c.event_type_fence_generation`, right beside `c.event_type_definitions::text`.
- The generation and the declaration are one row observation.
- No second connector query exists.
- `orqentra_api`'s existing table-level `SELECT` already covers the column, so no grant changed.

**The freeze.** `ConnectorExecutionEligibilityService` makes the fence there, and only there (a structural guard pins
this), with `ConnectorEventTypeFence.FromPersisted(row.EventTypeFenceGeneration)`. It sits beside the strictly parsed
declaration in the resolution.

The orchestrator order is:
1. Eligibility: the frozen declaration and frozen fence.
2. `FreezePlanAsync`.
3. H1b coverage of that declaration.
4. `ExecuteAsync(context, configuration, frozenRequest, fence, ct)`.

**No refresh.** Nothing re-reads the generation after admission: not after the plan, Vault, the run row, a vendor
call, a page, a claim or a dispatch. A declaration narrowing committed mid-run advances the persisted generation, but
the admitted run keeps its frozen value (F4 will refuse it). The next run reads the new one.

**Fail-closed state.** A null, zero or negative persisted generation raises `ConnectorEventTypeFenceStateException`:
- it is not assumed to be 1;
- it is not repaired;
- it is not a coverage refusal and not a source failure.

The exception is deliberately neither `InvalidOperationException` nor `ArgumentException`, so the global filter
answers 500, the infrastructure arm. A pre-V042 database fails the ownership statement itself, which is also
fail-closed.

### 2. The fence value

`ConnectorEventTypeFence` (`Connectors/Framework/EventTypeFence/`):
- It is a sealed class with a private constructor, so there is no `default` and no implicit generation.
- It holds only `Generation` (>= 1) and `HeaderValue`, the invariant base-10 digits.
- `ToString()` never renders the number.

### 3. The contracts (enforced by the compiler, pinned by reflection)

- **Dispatch:** `IConnectorRawEventDispatcher.DispatchAsync(ConnectorRawEvent, ConnectorEventTypeFence, ConnectorRequestProvenance, CancellationToken)`.
  The fence is required and non-nullable. There is no overload, no default and no header dictionary.
- **Execution:** `IConnectorOperationExecutor.ExecuteAsync(context, configuration, request, ConnectorEventTypeFence fence, ct)`.
  Every executor receives it. Non-emitting ones (discovery, `reset_sync_state`) have no dispatcher and never use it.
- **Every production dispatch** passes its run's frozen fence: Odoo sync's `fence`, Odoo backfill's `fence` and
  Business Central's `run.Fence`. The three call sites are an exact inventory, so a new emitting executor must be
  added there deliberately.
- **Funnels:** the scheduler, the legacy and generic routes and the Business Central adapter all converge on the same
  orchestrator. None of them can mint a fence.

### 4. Transport

- **Exactly one header:** `X-Orqentra-Event-Type-Fence: <generation>`, built only in `ConnectorRawEventDispatcher`
  from the run's fence.
- **Never in** a query parameter or the body (the body is byte-identical across generations).
- **Unchanged:** `Authorization`, `X-Request-Id` and the payload schema.
- **Same value on every attempt** of the run; the dispatcher still has no retry of its own.
- **No caller control.**
  - No controller, DTO, middleware or filter touches the fence.
  - An HTTP test sends a forged header and fence-like body fields on the public sync route and proves:
    - only the persisted generation reaches the internal header;
    - neither value appears in the response, an event body or the run history.
- **Never logged:** a guard pins that no production log call takes the fence or its generation as an argument.

### 5. 409 → `FenceRejected`

`ConnectorDispatchOutcome.FenceRejected` is a new closed outcome, appended last.
- **Pairing:** its factory pairs it only with `DefinitelyNotSent`, because the ingest contract refuses a fence before
  any raw publish. The current ingest never answers 409 (verified), so the mapping is truthful today.
- **Scope:** it applies only to the event-ingest dispatcher. Every other status keeps its mapping exactly; this is
  pinned by an 18-status theory.
- **Run reason:** a refused run closes with `ConnectorEventTypeFenceMessages.Superseded`
  (`event_type_fence_superseded: …`). The reason never includes the generation.

| Path | On `FenceRejected` |
|---|---|
| Odoo sync | The claim is **released**, using the same fenced write as the affirmative never-sent pair. The model and the whole run stop. No later row, page or model runs, and the stopped page writes no watermark, so the cursor never passes the refused record. The run ends `failed` with the closed reason and **no health write**. The next run resends it under the new generation. A contradictory pair (`FenceRejected` with `PossiblyDelivered`) is not a refusal and retains. |
| Odoo backfill | The backfill stops: no later record, page or model. Nothing is written, because backfill holds no claim, so every unsent record stays republishable by a new backfill. Status `failed` with the closed reason. The `backfill_started` request-intent audit is unchanged and never carries the fence. |
| Business Central | The claim is marked **Transient**, the existing "not sent, retry later" class, never Permanent. The checkpoint cannot pass the record. The whole run stops: `EventTypeFenceSuperseded` is a global abort, so the run is Failed. Health is **never** set to source unreachable, because the vendor answered. |

### 6. Tests and probes

Tests:
- `EventTypeFencePropagationTests`. It runs the real orchestrator, eligibility, Odoo sync executor and model sync, and
  covers:
  - the value object and transport;
  - the 409 mapping and the full status theory;
  - no logging;
  - the single read and the paginated freeze barrier;
  - corrupt generations;
  - `FenceRejected` handling for sync and backfill;
  - `reset_sync_state`.
- `EventTypeFenceWiringGuardTests`, the permanent guards.
- Business Central executor fence tests, and the HTTP caller-control canary in `BusinessCentralSyncApiTests`.
- `EventTypeFenceOwnershipReadRlsTests`, which is DB-backed: the real repository as `orqentra_api` on disposable V042
  reads generation 1, sees 2 after a committed narrowing, and is invisible to another tenant.

Existing pins were updated deliberately:
- the factory set and enum order (`FenceRejected` appended);
- the 409 rows removed from three status theories (409 now has its own contract);
- the executor parameter pin;
- the orchestrator call string;
- the expected dispatch header set;
- the F2 production-source guard (only the API ownership read may name the generation column).

Mutation probes: 27 probes were run, and all 27 were caught; every file was restored byte-identically. The probes were:
- the generation omitted from the ownership SELECT;
- a second generation read added;
- generation 1 used as a default;
- the generation refreshed mid-run;
- a different fence used on later pages;
- the fence made optional on dispatch;
- the fence omitted by Odoo sync, by backfill, or by Business Central;
- the fence object rebuilt;
- a scheduler bypass;
- the header omitted, renamed, or duplicated;
- the fence placed in the body;
- an inbound header trusted;
- 409 mapped to transient, or marked PossiblyDelivered;
- a same-run retry after `FenceRejected`;
- `FenceRejected` treated as a source failure;
- the fence logged;
- ingest, raw Kafka, or validate modified early;
- V042 changed;
- V043 created.

### 7. Unchanged by F3

| Area | Changed by F3? |
|---|---|
| ingest production code | No |
| raw Kafka headers | No |
| validate | No |
| E1 / E5 | No |
| declaration PUT | No |
| discovery | No |
| V042 | No (`5eca2401…5225`) |

V043 does not exist. Nothing was deployed or applied to real development.

**Recorded debt:**
- **Raw-Kafka pre-fence backlog.** Before F5 makes `event_type_fence_generation` mandatory on raw Kafka, a valid
  pre-F4 backlog must be drained or accounted for. It must never be dead-lettered merely because validate was
  upgraded.
- **Non-superuser `orqentra_migrator`.** A future non-superuser migrator needs an approved ownership-transfer model
  before it may run V042, or any successor with the same ownership pattern.

**Next: H1c-F4 — INGEST FENCE ENFORCEMENT** *(done — see "Runtime Event-Type H1c-F4" below)*, under separate explicit authorization. F5, H1c declaration completion,
H1d, the H1 closeout and E6 remain NOT STARTED or BLOCKED.

## Runtime Event-Type H1c-F4 — ingest fence enforcement (DONE IN COMMITTED SOURCE; NOT DEPLOYED)

**What changed.** `orqentra-ingest` now:
1. requires the API's `X-Orqentra-Event-Type-Fence`;
2. compares it with the connector's current V042 generation, which it reads in its existing binding statement;
3. rejects anything else with one fixed **409** before Kafka is touched;
4. stamps every accepted raw event with the **verified** generation as the raw header `event_type_fence_generation`.

> **F4 MUST NOT BE ACTIVATED INDEPENDENTLY.** Validate is still generation-unaware until F5. Ingest may accept and
> stamp G1, the declaration may then advance to G2, and today's validate would judge the event against the
> *current* declaration. F5's generation-bound history lookup closes that gap. The operational cutover stays gated
> on F5, the H1c declaration completion, H1d and the H1 closeout, in the E6 order: fence-owner bootstrap → V042 →
> API → ingest → validate.

### 1. Ordering: the fence never outranks authentication or binding

| Step | Check | Failure answer |
|---|---|---|
| 1 | `ServiceTokenGuard` | 401 |
| 2 | `ValidationPipe` | 400 |
| 3 | The S3b binder (organization equality, connector id, source system; then the tenant-scoped read for existence, enabled and source match) | 403 / 400 / 503 |
| 4 | The fence (only for a **successful** binding) | 409 |
| 5 | Kafka publish | — |

- A foreign connector, even with its real generation, gets the existing byte-identical 403. That is the same answer as
  a missing connector, so the fence is never a connector-existence oracle.
- A database failure stays 503, never 409.
- The order is pinned by mounted HTTP tests (auth, binding, source mismatch and disabled, each combined with good and
  bad fences) and by a source guard.

### 2. Parsing

The header is read from Node's **raw header list**, which keeps every occurrence.

| Input | Result |
|---|---|
| Two headers in any letter case | `repeated` |
| A proxy-joined `a, b` value | `repeated` |
| Nothing | `missing` |
| Anything other than canonical `[1-9][0-9]{0,18}` with a value of at most `9223372036854775807` | `malformed` |

`malformed` covers zero, a sign, a leading zero, inner whitespace, a decimal point, an exponent, non-ASCII digits,
and values above BIGINT.

- **Exact integers.** No generation ever passes through a JavaScript `Number`. It is a canonical decimal string,
  range-checked with `BigInt`, and compared as a string. A test pins `9007199254740993` (which `Number` would round)
  and `9223372036854775807`.
- **Surrounding whitespace.** Optional whitespace around a field value is not part of the value (RFC 9110 §5.5), and
  Node's parser removes it before the application sees the header.

### 3. One read, no cache, no history, no grant

The existing binding statement now selects `event_type_fence_generation::text`:

`SELECT enabled, source_system, event_type_fence_generation::text AS event_type_fence_generation FROM connectors WHERE id = $1 AND organization_id = $2`

It runs in the same read-only transaction, under the same transaction-local tenant context and RLS. The binding and
the current generation are one database observation, made per event:
- there is no second query, no cache and no history read;
- a non-canonical persisted value is corrupt state and fails as 503;
- `orqentra_ingest`'s existing table-level `SELECT` on `connectors` covers the column, so **no grant changed**.

The harness proves the role's privileges are byte-identical before and after, and that it holds nothing on
`connector_event_type_declaration_generations`.

### 4. The 409 (DF-3)

The response is one fixed body: `{"statusCode":409,"message":"Conflict","error":"event_type_fence_rejected"}`.
- **Indistinguishable defects:** missing, repeated, malformed, stale and future all get it.
- **Nothing leaks:** it names no generation, and never says whether the fence was stale or future.
- **Logging:** only the closed category (`missing` / `repeated` / `malformed` / `mismatch`) is logged, never a value.
- **Kafka is never called on a 409**, which is what makes the API's `FenceRejected` / `DefinitelyNotSent` truthful.

**409 on `POST /v1/events` is reserved for this refusal.** An audit found no other 409 in ingest, and a permanent
guard pins that only the fence module can produce one. A Kafka failure after a valid fence keeps its existing
non-409 failure answer.

### 5. The raw Kafka header

- **One new raw-hop header,** `event_type_fence_generation`: the **persisted** generation that verification proved
  equal to the request's. It is not the raw request bytes; a verified-fence type makes publishing without verification
  a compile error.
- **Wire form:** canonical ASCII decimal bytes, pinned through KafkaJS's own record encoder and decoder.
- **Inventory:** the raw message carries exactly seven headers — the five-header envelope, `event_id`, and the fence.
- **Unchanged:** the body. It is byte-identical for generation 1 and for BIGINT max. A body-supplied fence field is
  stripped by the `ValidationPipe` and is never stamped.
- **Validate:** pre-F5 validate verifies only its five mandatory headers and ignores extras, so a fenced message is
  never refused for the new header. A compatibility spec pins this; production validate is unchanged.

### 6. The verify → narrow → publish race (expected, and safe after F5)

1. A request carrying G1 is verified against G1 in a committed read.
2. Another session's narrowing advances the connector to G2.
3. The paused publish resumes.

**The event is published at G1.** There is no re-read, no lock held across Kafka, and no outbox. This is proved with
deterministic barriers twice: in-process, and on real PostgreSQL with an owner session advancing the generation
through V042's trigger. In both, the next G1 request is 409 with no publish, and G2 is accepted and stamped G2. F5's
validate will judge each event against the declaration of the generation it carries.

### 7. Tests and probes

- **`event-type-fence.spec.ts`:**
  - the parser matrix;
  - exact BIGINT handling;
  - the fixed 409;
  - KafkaJS wire bytes;
  - guards for 409 exclusivity, no `Number`, one read, no cache, no history, ordering, and no logged generation.
- **`event-type-fence.mounted.spec.ts`:** real app, guard, `ValidationPipe`, binder and controller over raw HTTP. It
  covers:
  - the outcome matrix with zero publishes;
  - BIGINT values;
  - the ordering matrix;
  - the foreign-equals-missing check;
  - a database failure answering 503;
  - body invariance;
  - the barrier race;
  - Kafka failure;
  - retry;
  - log and response canaries.
- **`event-type-fence.integration.spec.ts`**, run by **`scripts/test-ingest-fence-harness.ps1`**: a disposable
  cluster with F2a, Flyway to V042, and the real `orqentra_ingest` role with its committed grant script. No
  real-development contact, not even read. It covers posture and RLS, the real race, BIGINT generations stored in the
  database, cross-tenant behavior and a real database failure.
- **Validate:** `raw-envelope.fence-compat.spec.ts`.
- **API guards:** the F2 and F3 production-source guards now admit ingest as the generation reader. Validate
  production code stays fence-free until F5.

Mutation probes: 28 probes were run, and all 28 were caught; every file was restored byte-identically. The probes were:
- the fence header not required;
- a duplicate accepted;
- a comma-joined value accepted;
- a malformed value accepted;
- a leading zero accepted;
- the value parsed through `Number`;
- a value above BIGINT accepted;
- a second database query added;
- the generation cached;
- the connector binding bypassed;
- the source-system check removed;
- a fence-specific answer given for a foreign connector;
- a stale or a future generation accepted;
- a 409 that still publishes;
- a 409 that exposes the generation;
- a database failure turned into a 409;
- the raw header omitted, renamed, or duplicated;
- the raw request value stamped without database equality;
- the fence added to the body;
- a re-read before publish;
- the history table queried;
- a broad history grant added;
- validate production code changed;
- V042 modified;
- V043 created.

Two of them, the binding bypass and the fence in the body, are refused by the TypeScript compiler itself.

### 8. The raw-Kafka backlog gate — MANDATORY BEFORE F5 ACTIVATION

Once F4 is activated, every raw event it accepts carries `event_type_fence_generation`; events accepted before F4
activation do not. F5 will make the header mandatory. **Before F5 is activated, the pre-F4 raw backlog must be proven
drained, or otherwise safely transitioned.** A valid pre-F4 event must never be dead-lettered merely because validate
was upgraded. F4 deliberately implements no dual-mode validate.

### 9. Unchanged by F4

| Area | Changed by F4? |
|---|---|
| API production code | No |
| Validate production code | No |
| Declaration PUT | No |
| Discovery | No |
| E1 / E5 | No |
| V042 | No (`5eca2401…5225`) |

V043 does not exist. Nothing was deployed, migrated or applied to real development.

**Next: H1c-F5 — VALIDATE GENERATION-BOUND CONTRACT ENFORCEMENT** — DONE since (see the next section).

## Runtime Event-Type H1c-F5 — validate generation-bound contract enforcement (DONE IN COMMITTED SOURCE; NOT DEPLOYED)

**What changed.** `orqentra-validate` now:
1. REQUIRES the raw-hop `event_type_fence_generation` header that F4 ingest stamps;
2. looks the contract up for EXACTLY that generation, from V042's immutable `connector_event_type_declaration_generations`;
3. never reads the connector's current declaration and never compares the event's generation with the current one;
4. cannot be activated (through `scripts/validate-runtime.ps1`) until the pre-F4 raw backlog is proven drained.

### 1. The race it closes

| Step | What happens |
|---|---|
| A–C | The connector is at G1; ingest accepts event X under G1; the raw record carries `event_type_fence_generation: 1`. |
| D–E | The declaration narrows; V042 opens G2 and freezes G1 (superseded, immutable). |
| F–H | Validate consumes X afterwards, reads G1's history row, and X validates if G1 declared its type. |

Never: "the current declaration (G2) removed the type, so X is refused". Proved deterministically in
`event-type-enforcement.integration.spec.ts` F2 (the production AppModule takes X, its lookup is held, the owner narrows
through the real trigger, the lookup is released and asked for generation 1) and end to end in
`tools/raw-backlog-barrier/f4-f5-activation.integration.spec.ts`.

### 2. The raw header

| Input | Result |
|---|---|
| `1` … `9223372036854775807`, canonical (`[1-9][0-9]{0,18}`, BigInt range check) | accepted, carried as the exact decimal string |
| absent | `ENVELOPE_HEADER_MISSING` / `event_type_fence_generation` |
| empty, `0`, `-1`, `+1`, `01`, whitespace, `1.0`, `1e3`, non-ASCII digits, > BIGINT max, a non-Buffer value | `ENVELOPE_HEADER_MALFORMED` / `event_type_fence_generation` |
| repeated (KafkaJS decodes two record headers with one key as an array — proved with its own record codec and a real broker) | `ENVELOPE_HEADER_MALFORMED` / `event_type_fence_generation` |

It is checked with the other raw headers, before the body is used, before dedup and before any lookup; a duplicate
idempotency key never bypasses it. A pre-F4 record is refused BY DESIGN: there is no "missing means generation 1" and
no "missing means the current declaration" — either would reopen the race.

### 3. The one statement

```sql
SELECT c.source_system, h.event_type_definitions::text AS event_type_definitions
  FROM connectors c
  LEFT JOIN connector_event_type_declaration_generations h
    ON h.organization_id = $2 AND h.connector_id = c.id AND h.fence_generation = $3
 WHERE c.id = $1 AND c.organization_id = $2
```

Inside `BEGIN READ ONLY` with the transaction-local tenant context; RLS forced on both tables; explicit organization
predicates on both. One round trip per non-duplicate event, whatever the outcome.

| Row | Result | Decision |
|---|---|---|
| none (missing, foreign, hidden — any generation) | `NotFound` | `connector_contract` / `connector_not_found` |
| connector, no history row for the generation | `GenerationUnknown` | `connector_contract` / `fence_generation_unknown` |
| connector + history row, unusable declaration | `Unusable` | `connector_contract` / `declaration_unusable` |
| connector + usable history row | `Found` | carrier → membership, exactly as E2 |

Precedence: connector not found → source-system mismatch (against the connector's authoritative `source_system`) →
generation unknown → declaration unusable → carrier → membership. Every refusal is the canonical
`CONNECTOR_UNKNOWN_EVENT_TYPE`; no number, chronology or declaration is carried. A superseded generation is as valid
as the current one; a current generation widened in place (V042's only same-generation change) answers its widened
declaration, which can only add types. Database failure, timeout or a role/RLS fault still THROWS — no DLQ, no dedup
mark, no offset commit.

### 4. The validate role, F5 posture

| Relation | Columns (SELECT only) |
|---|---|
| `connectors` | `id`, `organization_id`, `source_system` |
| `connector_event_type_declaration_generations` | `organization_id`, `connector_id`, `fence_generation`, `event_type_definitions` |

The E1 grant of `connectors.event_type_definitions` is revoked (re-running the script normalizes it away);
`connectors.event_type_fence_generation`, the history hash and timestamps are never granted; no table-level grant, no
write, no sequence. `orqentra_validate_grants.sql` refuses a database without V042 before changing anything. Startup
(`contract_database_verified`) and `scripts/validate-db-credential.ps1` require exactly this posture; V041, the old E1
grant, a table-level or widened grant, a missing history column or unforced RLS all refuse.

### 5. The raw-backlog activation barrier — MANDATORY, FAIL-CLOSED

`services/orqentra-validate/tools/raw-backlog-barrier/` (operator tooling; excluded from the image):

- **Capture** records the cluster id, the raw topic pattern, the literal consumer group `orqentra-validate`, a creation
  time (metadata only) and every raw partition's log-start / log-end offsets, with an integrity hash. It never
  overwrites an artifact. No broker address or credential is stored.
- **Verify** requires the same cluster, pattern and group, EXACTLY the captured partition set (a new topic or partition
  refuses), and a COMMITTED group offset ≥ the barrier on every partition (BigInt). A partition that held no record
  below its barrier at capture needs none; any other missing offset refuses. Kafka errors and corrupt artifacts refuse.
- **Why offsets are proof:** validate runs KafkaJS `eachMessage` (autoCommit, one partition at a time); an offset is
  resolved only after `eachMessage` resolves — i.e. after the durable validated/DLQ handoff — and only resolved offsets
  are committed.
- **Runtime integration:** `scripts/validate-runtime.ps1 -Action barrier-capture` (refused while `orqentra-ingest` is
  running, checked before AND after the read — a capture that raced an ingest start is discarded), `-Action
  barrier-status`, and `-Action activate`, which builds the current (F5) source and is REFUSED without a DRAINED proof
  — before any credential is loaded. No force, skip or environment bypass exists.

**E6 operational order (required for the barrier to be valid):** legacy (unfenced) ingest quiesced → barrier captured
→ F4 ingest authoritative → the pre-F5 validate drains past the barrier → F5 activates. A rolling state in which old
and F4 ingest both produce after the capture is NOT safe. Never reset the validate group's offsets in between.

### 6. Downstream

Validated, classify and store hops are unchanged: the fence is consumed by validate and never forwarded, logged,
written to a DLQ record, a metric or health. Validate remains the single per-event contract enforcement point.

### 7. Proofs (all disposable; real development never contacted)

| Harness | Scope |
|---|---|
| `scripts/test-validate-contract-rls-harness.ps1` | V041 refusal, E1→F5 normalization, column + row security on both tables |
| `scripts/test-validate-contract-lookup-harness.ps1` | the production lookup: current / superseded / widened / unknown / unusable generation, tenancy, failures |
| `scripts/test-validate-enforcement-harness.ps1` | production AppModule: the already-accepted race, no-rescue both ways, unknown generation, structural fence refusals, downstream headers |
| `scripts/test-validate-fence-harness.ps1` | the barrier CLI on real Kafka (below / equal / above, real consumer group, wrong cluster / group, corrupt, new topic / partition, unreachable) and the F4 → F5 activation end to end |
| `scripts/test-validate-runtime.ps1`, `scripts/test-validate-db-credential.ps1` | the E5 tools at the F5 posture and the activation gate (hermetic) |
| `scripts/test-validate-runtime-harness.ps1` | the E5 tools against a disposable compose project, including the barrier with the genuine pre-E3 image |

### 8. Not done by F5

The declaration replacement PUT (row lock, CAS, `event_type_definitions.updated` audit, discovery coverage report),
H1d, the H1 closeout and E6. V042 unchanged (`5eca2401…5225`); V043 does not exist. Nothing was deployed or applied
to real development; no live barrier was captured.

**Next: H1c — declaration replacement guard + audit + discovery coverage report**, under separate explicit
authorization.

## Runtime Event-Type H1c — declaration replacement guard + audit + discovery coverage report (DONE IN COMMITTED SOURCE; NOT DEPLOYED)

H1b refuses a RUN whose frozen plan the stored declaration does not cover. F1–F5 make an in-flight run safe against a
declaration that narrows under it. H1c closes the remaining door: the EDIT itself. A `PUT /v1/connectors/{id}` that
supplies `event_type_definitions` can no longer leave the connector's current plan uncovered, lose a concurrent edit, or
change the declaration without an audit record.

### 1. The order of checks

1. **The existing 422 validation, first and unchanged** — request shape, catalog membership, required types, metadata.
2. **Strict parse** of the candidate (`StrictEventTypeDeclaration`, the H1a parser).
3. **Coverage against the CURRENT NORMAL plan** — `Producible ⊆ Candidate` through `EventTypeCoverageAuthority`, the
   same authority H1b admits runs with. Under-cover → **409 `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE`** (closed reason +
   ordinal-sorted missing identifiers). Nothing is written: no field, no generation, no history, no audit, and no health
   write (`RecordConfigurationFaultAsync` is a RUN fault; a refused edit is not a run).
4. **One PostgreSQL transaction** (`PostgresConnectorRepository.TryReplaceDeclarationAsync`): transaction-local tenant
   context → tenant-scoped `SELECT … FOR UPDATE` → CAS (the locked `event_type_definitions::text` AND
   `event_type_fence_generation` must be what the operation observed) → ONE `UPDATE` of the declaration plus only the
   supplied descriptive fields, guarded by the same CAS predicates → V042's triggers → the resulting generation READ
   BACK and verified against the change's classification → `connector.event_type_definitions.updated` audit on the same
   connection → COMMIT. Any failure, including the audit insert, rolls back everything.

### 2. The current normal plan

Each adapter registers one `IConnectorCurrentPlanCoverageSource`; the generic service resolves it by the persisted
`source_system` and never names a source (a composition test pins one source per registered adapter).

| Source | Current normal plan | Read |
|---|---|---|
| Odoo | `OdooSyncPlan.FromSnapshot(latest snapshot)` — recommended ∧ accessible models, or the `sale.order` fallback when no snapshot exists or the latest failed — then `OdooProducibleEventTypes` (models without an adapter contribute nothing) | one `GetLatestSnapshotAsync`; no Odoo, Vault or discovery call |
| Business Central | the streams the STORED configuration enables (`sync_sales_orders`, `sync_inventory_ledger_entries`, server defaults when omitted) → `BusinessCentralProducibleEventTypes` | none beyond the ownership row; no Microsoft, Entra or Vault call |

This is the plan H1b would freeze for the next normal sync. Explicit future backfill entities are not part of it
(D-H1-4): a backfill is coverage-checked when it is admitted. The plan is observed once, before the transaction; a
discovery snapshot committed in between changes the NEXT run, which H1b admits — the backstop.

### 3. Widen / same set / no-op / narrow

| Change | V042 | Audit |
|---|---|---|
| exact no-op (stored text identical) | nothing | none |
| same effective set (metadata, order, duplicates) | generation kept; current history row rewritten in place (new hash) | yes, `added_count = removed_count = 0` |
| widening (usable superset) | generation kept; current history row rewritten in place | yes |
| narrowing, mixed, or an unusable old declaration | generation + 1; old history row superseded, new current row | yes |

The C# classification exists only to VERIFY the trigger; the generation is never written by application code.

### 4. Concurrency

- **Stale writer:** a writer whose observed declaration/generation is no longer current gets the existing **409
  `CONFLICT`** (`ConnectorDeclarationConflictException`) and writes nothing — including an ABA revert (identical text
  under a newer generation) and a writer that waited on the row lock while another committed.
- **No false conflicts:** `updated_at`, health, `configuration_revision` and every other column are outside the CAS, so a
  concurrent health write never fails an edit and survives it.
- **The whole stale record is never written.** The declaration statement names only the declaration and the supplied
  fields; server-owned `ues_mapping` entries are carried from the LOCKED row. The whole-row `UpdateAsync` (a
  declaration-free PUT, enable, disable) no longer names `event_type_definitions`, so it can never carry an older
  declaration back over a committed replacement.
- **No run coordination.** No sync-run query, lease-age check, run wait, advisory lock, scheduler check or "no active
  run" rule. A safe narrowing commits immediately; a run admitted under the old generation is refused by ingest at its
  next dispatch (F4), and events ingest already accepted are judged under their own generation (F5).

### 5. The audit

`connector.event_type_definitions.updated`, `resource_type = 'connector'`, `actor_user_id` from the `sub` claim, in the
connector's tenant. `changes` holds ONLY `old_fence_generation`, `new_fence_generation`, `old_declaration_sha256`,
`new_declaration_sha256`, `old_event_type_count`, `new_event_type_count`, `added_count`, `removed_count`,
`added_event_types`, `removed_event_types` (ordinal-sorted catalog identifiers) and `request_id` — never the
declaration JSON, `default_*` metadata, configuration, URLs, credentials, `source_raw` or discovery model fields.

### 6. Discovery coverage report

`POST /v1/connectors/{id}/discovery` returns `event_type_coverage`: `covered` | `incomplete` (+ ordinal-sorted
`missing_event_types`) | `declaration_unusable` | `undeterminable`, or `null` when the discovery was refused or failed.
A discovery executor implements `IConnectorNextRunPlanReporter` (Odoo: the plan its new snapshot gives the next sync;
Business Central: the enabled streams); the orchestrator judges it against the declaration its gate ALREADY read — no
second read, no write. Discovery never widens the declaration, advances the fence, disables the connector or writes
health because of it, and an `incomplete` report does not fail the discovery. The legacy
`POST /v1/connectors/odoo/discovery/run` route is unchanged and carries no report.

### 7. Proofs

- Unit: `ConnectorDeclarationReplacementServiceTests` (classification, refusals, routing, plan sources, wire mapping,
  leak canaries), `DeclarationReplacementHttpTests` (the real HTTP pipeline: actor = JWT `sub` + echoed request id,
  422 first and not echoed, both 409 envelopes), `DiscoveryCoverageReportTests`, adapter-level reports in `OdooDiscoveryCutoverTests` and
  `BusinessCentralDiscoveryOrchestrationTests`, the composition test, and the wiring guards.
- Real PostgreSQL, disposable V042 cluster, as the literal `orqentra_api` role under its UNMODIFIED grant script:
  `scripts/test-declaration-replacement-harness.ps1` → `DeclarationReplacementRlsTests` **18/18** (widen,
  same-set, no-op, narrow + supersession + next ownership read, mixed, under-cover, audit-failure rollback, stale
  writer, ABA, row-lock wait, concurrent health write, stale whole-row write, reserved metadata, tenant isolation,
  discovery persistence vs the fence, the PUT end to end). With `-FullTenancy` every real-PostgreSQL Tenancy suite on
  the same V042 database: **392/392 (0 skipped)**.
- Mutation probes: **21 mutation probes, all caught on valid runs (12 unit/guard, 9 on real PostgreSQL; L09 first SURVIVED — RLS masked the lock read's explicit tenant predicate — until an RLS-bypassing test was added)**, each restored byte-identically.
- API aggregate: **4188 passed / 0 failed / 440 env-gated skipped (validate 688, ingest 455 unchanged)**.

### 8. Not done by H1c

H1d (fleet coverage preflight), the H1 closeout and E6. V042 unchanged (`5eca2401…5225`); V043 does not exist; no grant
changed. Nothing was deployed or applied to real development; no live barrier was captured. F3/F4/F5 and H1c are
committed source only.

**Next: H1d — fleet coverage preflight**, under separate explicit authorization.

## Runtime Event-Type H1d — fleet coverage preflight (DONE IN COMMITTED SOURCE; REAL-DATA SCAN NOT RUN)

H1b refuses an under-covered run at admission and H1c refuses an under-covering edit. Neither looks at the connectors
nobody is touching — and code changes (an adapter that learns a new event type, a discovered Odoo model that becomes
adapter-backed), configuration changes (a Business Central stream toggled on) and discovery refreshes can leave a stored
declaration behind the plan the next run would execute. H1d is the operator's read-only proof, across the fleet, that
`ProducibleEventTypes(current normal plan) ⊆ DeclaredEventTypes` holds for every connector right now.

### 1. Invocation and authority

`orqentra-event-type-declaration-preflight fleet-coverage`, with the operator identity in
`ORQENTRA_PREFLIGHT_DB_CONNSTRING` (SUPERUSER or BYPASSRLS; a restricted identity is refused — exit `2`). It is a
SEPARATE gate: `fleet` keeps its declaration-validity meaning and output unchanged. There is no tenant coverage mode
(the restricted API role cannot read discovery snapshots, and no grant is added for a tool).

### 2. One snapshot, read only

One connection, one `REPEATABLE READ` transaction made `READ ONLY` (the existing reader's
`BeginReadOnlyTransactionAsync`, confirmed `transaction_read_only = on`). The connector rows AND every plan input are
read inside it, so a declaration and its plan are one database instant. Rows: every connector — disabled ones included
(a disabled connector can be re-enabled) — ordered by `organization_id, id`. Columns: `id, organization_id,
source_system, enabled, event_type_definitions, configuration` (configuration only because a plan source may need it;
never printed). The history, the fence, `credential_ref`, `ues_mapping`, health and sync state are never read.

### 3. The plan is the production plan

The generic tool code names no source. It resolves the PRODUCTION `IConnectorCurrentPlanCoverageSource` for the
persisted `source_system` from `ConnectorCurrentPlanReadOnlyScan` — the host's plan sources, with their persisted inputs
bound to the scan transaction (a composition test pins the same identities, the same types, one per adapter):

- **Odoo** — `OdooCurrentPlanCoverageSource` over `OdooDiscoveryReadOnlyScanReader`: the latest snapshot by the SHARED
  production filter (`PostgresOdooDiscoveryRepository.LatestSnapshotFilter`), then `OdooSyncPlan.FromSnapshot` (no
  snapshot or a failed latest → the `sale.order` fallback, exactly `sale_order_created`, `_confirmed`, `_cancelled`;
  otherwise recommended ∧ accessible models) and `OdooProducibleEventTypes` (models without an adapter contribute
  nothing). Only `model`, `accessible` and `sync_enabled_recommended` are loaded from the snapshot.
- **Business Central** — `BusinessCentralCurrentPlanCoverageSource` over the stored stream toggles (server defaults
  when absent). The producible set is toggle-specific (1 or 2 types). Because Business Central REQUIRES both families
  in a VALID declaration, a VALID Business Central row covers every toggle combination; a declaration missing an
  enabled stream's type is already `LEGACY_MISSING_REQUIRED` → `DECLARATION_UNUSABLE`.

No Vault, vendor, discovery, sync, backfill, run row, dispatch or Kafka call exists on this path.

### 4. Statuses and precedence

The existing declaration classification is kept per row (`declaration_status`); coverage is evaluated only for a
`VALID` declaration, through `StrictEventTypeDeclaration` and `EventTypeCoverageAuthority`.

| `coverage_status` | Meaning | Gate |
|---|---|---|
| `UNKNOWN_ADAPTER` | no registered adapter for `source_system` | fail |
| `DECLARATION_UNUSABLE` | the declaration is not `VALID` (malformed, empty, catalog-invalid, missing required) or not strictly usable — never evaluated, never covered | fail |
| `PLAN_UNDETERMINABLE` | no plan can be derived safely from persisted state (unreadable stored configuration; a plan the adapter cannot interpret). Never used for a missing or failed Odoo snapshot (that is the fallback) or for an unsupported model | fail |
| `COVERAGE_INCOMPLETE` | a type the current plan can emit is not declared; the missing catalog identifiers are printed, ordinal-sorted | fail |
| `COVERED` | the current plan is covered | pass |

(The H1 design called the incomplete case `UNDER_COVERED`; it ships as `COVERAGE_INCOMPLETE`, matching the run-refusal
code `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE`.)

### 5. Output and exit codes

Per row: `connector_id, organization_id, source_system, enabled, declaration_status, coverage_status,
declared_entry_count, producible_event_type_count, missing_event_type_count, missing_event_types` (`n/a` when not
applicable). Then `summary rows_examined=… COVERED=… COVERAGE_INCOMPLETE=… DECLARATION_UNUSABLE=… PLAN_UNDETERMINABLE=…
UNKNOWN_ADAPTER=…` and a result line. Exit `0` only if every row is `COVERED` (zero rows: `0`, the tool's existing
policy); `1` if a completed scan found any other status; `2` on usage, configuration or database failure. Never printed:
the declaration, configuration, URLs, credentials, discovery model or field names, snapshot JSON, fence generation,
history or the connection string. No repair option exists.

### 6. Proofs

- Unit (`FleetCoveragePreflightTests`): fallback, failed snapshot, discovered plan, unsupported model, the
  recommended/accessible filter, Business Central toggles and defaults, every unusable declaration, unknown adapter,
  undeterminable plan, code evolution (an adapter gaining an emittable type; a discovered model becoming adapter-backed),
  the report, exit codes, the CLI and structural guards; the composition test in `ProductionCompositionTests`.
- Real PostgreSQL, disposable V042 cluster (`scripts/test-fleet-coverage-preflight-harness.ps1`): the
  `FleetCoveragePreflightRlsTests` suite against a dedicated `fleet_coverage_rls_test` database, then the BUILT tool
  binary (covered → 0, under-covered → 1 while `fleet` still → 0, restricted identity / missing variable → 2, nothing
  written) — **disposable V042 harness 32/32 checks, FleetCoveragePreflightRlsTests 11/11, every Tenancy real-PostgreSQL suite 392 passed with the H1c harness**.
- Mutation probes: **30 mutation probes, all caught on valid runs (M10 first did not compile and was rewritten; M19 first SURVIVED — the bad-invocation test was vacuous — until it was made to require a usage refusal)**, each restored byte-identically.
- API aggregate: **4229 passed / 0 failed / 451 env-gated skipped (transport-deadline timing flakes rerun alone)**.

### 7. Operational sequence (documentation only — nothing here was run against real development)

source H1d implementation DONE → ONE separately authorized REAL-DATA READ-ONLY `fleet-coverage` scan against real development → it must exit `0` → only then may the H1 closeout be authorized. Exit `1`: the H1 closeout stays BLOCKED until every failing connector is fixed through the audited declaration PUT (never by the tool) and a new authorized scan exits `0`. Exit `2`: no trustworthy result; the H1 closeout stays BLOCKED.

### 8. Not done by H1d

The real-development scan (NOT RUN), the H1 closeout and E6. F3/F4/F5 remain NOT DEPLOYED; V042 is not applied to real
development; no live Kafka barrier has been captured; V043 does not exist; no role or grant changed.

**Next: ONE separately authorized REAL-DATA READ-ONLY H1d fleet coverage scan.**

### 9. Real-data gate result

**H1d REAL-DATA READ-ONLY FLEET COVERAGE GATE — PASSED** (separately authorized; 2026-10-02 14:46:53–14:46:54 UTC; operational, read only, no source change). The Release build of `tools/OrqentraEventTypeDeclarationPreflight` from commit `ce3d51ab` (`ce3d51abde42205a1948ae41a47e5f924b958ed5`, built from the clean tree) ran `fleet-coverage` exactly once against real development (`orqentra-postgres`, database `orqentra`, Flyway head `041`, no V042 artifact) as the fleet operator identity (SUPERUSER), inside the tool's `REPEATABLE READ` + `SET TRANSACTION READ ONLY` transaction with the session also defaulted to read only. **Exit `0`; `rows_examined=1`; `COVERED=1`, `COVERAGE_INCOMPLETE=0`, `DECLARATION_UNUSABLE=0`, `PLAN_UNDETERMINABLE=0`, `UNKNOWN_ADAPTER=0`.** The only connector (the live Odoo connector in organization `…0001`, enabled, `VALID`, 24 declared entries) covers its current normal plan (24 producible types, 0 missing). A safe aggregate fingerprint (connector rows, discovery snapshots, audit rows, Flyway history) was identical before and after. No connector, declaration, discovery or credential changed; no Vault, vendor or Kafka contact; V042 still NOT APPLIED; F3/F4/F5 still NOT DEPLOYED; no live Kafka barrier captured.

**H1d is complete: implementation DONE and the real-data gate PASSED. Next: H1 CLOSEOUT**, under separate explicit
authorization. E6 remains BLOCKED. *(Update: the first closeout was BLOCKED by two test-determinism failures, remediated
in `e069f88`; the rerun PASSED — see "Runtime Event-Type H1 — FINAL CLOSEOUT" below.)*

## Runtime Event-Type H1 — FINAL CLOSEOUT (DONE + VERIFIED; NOT DEPLOYED)

**The invariant, as delivered.** No emitting connector run begins source work unless `ProducibleEventTypes(frozen
plan) ⊆ DeclaredEventTypes` (H1b admission over the H1a authority, before Vault, vendor work, run rows and dispatch —
the one approved exception is the backfill request-intent audit), and a declaration change can never cause an event
ingest already accepted to be judged against a newer declaration: the run freezes its declaration and V042 fence
generation from ONE ownership read (F3), ingest verifies that fence before publishing and stamps the verified
generation on the raw event (F4), and validate judges the event against the immutable history row of exactly that
generation (F5). A stale run is refused by ingest at its next dispatch (no waiting, no lease rule, no advisory lock).
Declaration edits are coverage-checked, CAS-guarded, V042-fenced and audited in one transaction (H1c); discovery
reports coverage without mutating anything; the read-only fleet preflight proves the whole fleet (H1d) and passed on
real data.

**Authorities (one each).** Strict declaration `StrictEventTypeDeclaration` (validate's `parseStoredDeclaration` is
the per-event enforcer's own parser and agrees with all 40 shared parity vectors); coverage
`EventTypeCoverageAuthority`; plans `OdooCurrentPlanCoverageSource` / `BusinessCentralCurrentPlanCoverageSource`;
declaration persistence `PostgresConnectorRepository.TryReplaceDeclarationAsync` + V042; fence verifier ingest;
per-event contract enforcer validate (classify, resolve, enrich and store read no declaration); fleet coverage
`fleet-coverage`.

**RUNTIME EVENT-TYPE H1 — DONE + VERIFIED** (final closeout rerun, 2026-10-02/03, at `e069f88`; documentation-only commit `docs: close runtime event type h1`). H1 design (`b3ac500`), H1a coverage authority (`7654985`), H1b run admission (`4a70f78`), H1c — fencing design F1 (`b25fb23`), fence-owner bootstrap F2a (`ab02864`), V042 F2 (`aebc43a`), API propagation F3 (`34f4f4a`), ingest enforcement F4 (`f89aacb`), validate generation-bound enforcement F5 (`7c78749`) and the declaration replacement guard / audit / discovery report (`25a563b`) — H1d fleet coverage implementation (`ce3d51a`), the H1d real-data gate PASSED (`7bc3d62`: exit 0, 1 row, COVERED=1, real development at V041, nothing mutated — accepted evidence, not rerun), and the test-determinism remediation (`e069f88`) after the first closeout attempt was BLOCKED. The rerun gate, from a clean baseline with nothing else running, had ZERO assertion failures: F2a 71 checks; V042 214; F4 21 (spec 8); E1 134; E2 31 (spec 62); E3 27 (spec 59, including the already-accepted G1-event proof); validate structural 8, delivery 8; barrier harness 3/3 fresh-broker cold starts, 23/23 each, test 3 reaching `group_offset_missing`; E5 runtime 125, credential 101, compose 76; classify 7 (spec 10), store 9 (spec 5); H1c harness 18 + Tenancy on disposable V042 392 (11 skips = the fleet-coverage suite, covered by the H1d harness); H1d harness 32 (spec 11); jest ingest 455 / validate 693 / classify 333 / store 107; API H1a 114, H1b 50, F3 53, H1c 50, H1d 108, Odoo 1016, Business Central 718, migration 186, WallClockTiming guards 3, 5/5 timing-stress iterations (1696 passed / 0 failed each), and two full API aggregates from a clean bin/obj rebuild, 4232 passed / 0 failed / 451 env-gated skipped each. **Not deployment:** real development is still at V041; V042 is NOT APPLIED; `orqentra_event_type_fence` is NOT CREATED live; F3 (API fence propagation), F4 (ingest enforcement) and F5 (validate generation-bound enforcement) are NOT DEPLOYED; the F5 validate grants and the validate credential are NOT PROVISIONED; no live raw-Kafka barrier has been captured; no service was restarted by the closeout. Recorded non-blocking debt: a permanent cross-language pin feeding `EventTypeFenceParityVectors.json` to validate's `parseStoredDeclaration` (40/40 agreement checked ad hoc at closeout); a future non-superuser `orqentra_migrator` needs a separately approved ownership-transfer model before it can run V042's SECURITY DEFINER pattern. **NEXT: E6 — REAL-DEVELOPMENT RUNTIME EVENT-TYPE CUTOVER**, under separate explicit authorization and in its committed order (fence-owner bootstrap → V042 → exact roles / grants / credentials → coordinated API / ingest / validate deployment → legacy-ingest quiescence → raw-Kafka barrier capture → old-validate drain proof → F5 activation → readiness verification, with its rollback / stop conditions). E6 is NOT STARTED.

## E6-P1 — REAL-DEVELOPMENT CUTOVER PREFLIGHT + EXECUTION PLAN (READ ONLY — PASSED; NO MUTATION)

*Operational, separately authorized, 2026-10-03, at `e55c5bb` (documentation-only record). **E6 is IN PROGRESS, but
nothing in real development was mutated.** V042 is still NOT APPLIED (head V041); `orqentra_event_type_fence` is still
NOT CREATED; F3 / F4 / F5 are still NOT DEPLOYED; the F5 validate role, grants and credential are still NOT
PROVISIONED; no raw-Kafka barrier has been captured. **E6-P2 — the cutover execution — requires separate explicit
authorization.***

### Accepted live facts (read only; no secret, credential, payload or declaration recorded)

- **Repository:** `e55c5bb` = `origin/main` = remote, 0/0, clean. V040 `b216879a…c440`, V041 `b28eac28…3f38`, V042
  `5eca2401…5225` (frozen bytes), no V043.
- **Environment identity:** Docker Compose project `docker` (`E:\orqentra\infra\docker`), network `docker_orqentra-dev`;
  container `orqentra-postgres` (PostgreSQL 16.14, system identifier `7649818963451138082`, database `orqentra`, host
  port 5433); Kafka `orqentra-kafka` (`confluentinc/cp-kafka:7.6.1`, cluster id `0HiIGPWVTGef2LFn6Qw9Gg`, host listener
  `localhost:29092`).
- **Database:** Flyway head `041` (checksum `2139402412`), zero failed rows, no V042+ row; no
  `connectors.event_type_fence_generation`, no `connector_event_type_declaration_generations`, no `event_type_fence_*`
  function; roles `orqentra_event_type_fence` and `orqentra_validate` ABSENT; `orqentra_ingest` = LOGIN, NOSUPERUSER,
  NOBYPASSRLS, NOINHERIT, no membership, table-level `SELECT` on `connectors` only (the committed S2 matrix — it covers
  V042's new column without a grant change); `orqentra_api` unchanged (NOSUPERUSER, NOBYPASSRLS). Migration identity
  `orqentra_dev` = SUPERUSER + BYPASSRLS, the installer of V039–V041 — **exactly the F2-supported ownership-transfer
  model** (V042 transfers the fence functions to the NOLOGIN owner inside the migration; the non-superuser
  `orqentra_migrator` debt is not relevant to P2). Zero client sessions on `orqentra`; database 12 MB.
- **Deployed runtime (immutable image IDs; the images carry no commit label, so the version was proven from image
  CONTENT):** `orqentra-ingest:local` `sha256:c8a17210…aa1c5971` (built 2026-09-28T21:30Z = the S5 authenticated ingest;
  no `event_type_fence` code → **pre-F4**); `orqentra-validate:local` `sha256:e486208d…f4738af5` (built 2026-08-14; the
  permissive `dist/connector` placeholder, no PostgreSQL → **pre-E3 / pre-F5**); `orqentra-classify:local`
  `sha256:947b2aee…66644603` (pre-E4 placeholder whose lookup always returns null → always permissive; not part of E6);
  `orqentra-store:local` `sha256:ff49e842…8f47690e`. **The API is NOT RUNNING** (no process, port 5000 closed) and IAM is
  not running; the API has no persistent deployment — `scripts/run-api-local.ps1` builds the working tree at launch, so
  any launch from `e55c5bb` IS the F3 API. **F3 / F4 / F5 deployed: NO.** Snapshots: `orqentra-ingest:pre-s5` exists
  (the pre-AUTHENTICATION image); `orqentra-validate:pre-e3` does NOT exist yet.
- **Fresh H1d gate:** `fleet-coverage` from the committed tool built Release at `e55c5bb`, once, as the fleet operator
  identity, session default read only + the tool's `REPEATABLE READ READ ONLY` transaction: **exit 0**,
  `rows_examined=1`, `COVERED=1`, every other status 0 (the live Odoo connector, enabled, `VALID`, 24 declared, 24
  producible, 0 missing). No Vault / vendor / Kafka contact, no repair. (The wrapper's own before/after fingerprint was
  defective — empty on both sides — so it proved nothing; a separate safe aggregate fingerprint taken after the scan
  was identical at the end of P1.)
- **Connector work:** the only scheduler is `OdooSchedulerService` inside the API process (`Odoo:PollingEnabled=false`
  in both appsettings files and forced false by the launcher; enumeration is fenced); no worker outside the API; the
  TypeScript Odoo module posts to ingest and is not running. Stopping the API stops all connector emission.
- **Raw producers:** exactly one — the `orqentra-ingest` container (one replica, `restart: unless-stopped`). No other
  code path produces to `orqentra.raw.events.*`.
- **Kafka:** raw topics `orqentra.raw.events.{collaboration,erp,industrial,infrastructure,security}`, 3 partitions
  each (15). Group `orqentra-validate` Stable, 1 member, RoundRobin. Committed = log-end on `erp/0` 185, `erp/1` 630
  (log-start 609), `erp/2` 183 — lag 0; the other 12 partitions are empty (log-start = log-end = 0) with no committed
  offset — the barrier records them as **vacuous** by design. No unexpected raw topic. `orqentra.dlq.pipeline` log-end
  0/0/226 (historical baseline for the P2 smoke delta). Offsets read as exact strings; never a JavaScript Number.
- **Barrier tooling vs live topology:** the committed tool's own read functions report cluster id
  `0HiIGPWVTGef2LFn6Qw9Gg`, pattern `^orqentra\.raw\.events\.`, 15 partitions, all canonical; the composed group is the
  literal `orqentra-validate`; the CLI reaches `localhost:29092` (a probe was refused only on a non-existent artifact;
  no artifact was written). No bypass exists. Captured now, it would be immediately DRAINED (3 committed, 12 vacuous).
- **Pre-F5 validate drain capability (from the running image's compiled code):** consumer group from
  `KAFKA_CONSUMER_GROUP` (`orqentra-validate`); `eachMessage` awaits the validation and its awaited Kafka publish
  (KafkaJS autoCommit commits only resolved offsets); it reads only the `request_id` header, so a fenced record is
  processed exactly like an unfenced one. **Pre-existing caveat (fixed in E3 source, not deployed):** this build marks
  dedup BEFORE publishing, so a publish failure followed by redelivery would be skipped and committed — during the P2
  drain, any validate publish error is a STOP.
- **Health:** ingest, validate, resolve, classify, enrich and store `/health` + `/health/ready` 200 / ready; PostgreSQL
  ready; Kafka ready; the API intentionally stopped. No pre-existing degraded state.

### Tooling inventory (exact commands; no secret ever on a command line)

| Step | Command / path |
|---|---|
| Backup (before V042) | `pg_dump -Fc` of `orqentra` inside `orqentra-postgres` as the owner → `%USERPROFILE%\orqentra-backups\orqentra-pre-v042-<ts>.dump`, SHA-256 recorded, restored into a disposable database and proven (head V041, row counts) — the V040 / V041 convention; 247 GB free |
| Fence-owner bootstrap | `infra/docker/postgres/operator/orqentra_event_type_fence_grants.sql` piped to `psql -U orqentra_dev -d orqentra -v ON_ERROR_STOP=1 -f -` in `orqentra-postgres`; one transaction; idempotent; creates `NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT`, no password, no membership; refuses drift (only INHERIT is normalized); after V042 it accepts the owner's exact function ownership + history grants |
| V042 | `docker run --rm -e FLYWAY_PASSWORD --network host -v E:\orqentra\migrations\postgresql:/flyway/sql:ro flyway/flyway:10 -url=jdbc:postgresql://localhost:5433/orqentra -user=orqentra_dev -connectRetries=10`, with `validate -ignoreMigrationPatterns=*:pending` (before), `-target=042 migrate` (once), `validate` (after, no ignore flag); image = Flyway OSS 10.22.0; `FLYWAY_PASSWORD` set in memory from `infra/docker/.env` and forwarded by name |
| Validate role + F5 grants + credential | `scripts/validate-db-credential.ps1 -Action provision-role` (one-way: refuses an existing role or stored credential; DPAPI store `%USERPROFILE%\.orqentra-pg-validate.xml` written first; committed `orqentra_validate_grants.sql` byte-identical to HEAD; the grant script refuses a database without V042), then `-Action verify-role` |
| Validate snapshot | `scripts/validate-runtime.ps1 -Action snapshot` (tags the pre-E3 image `orqentra-validate:pre-e3`; `activate` refuses without it) |
| Barrier capture / status | `scripts/validate-runtime.ps1 -Action barrier-capture` (refused while the `orqentra-ingest` container runs — checked before AND after the read; never overwrites `%USERPROFILE%\.orqentra-validate-raw-barrier.json`) / `-Action barrier-status` |
| Ingest F4 | `scripts/ingest-runtime.ps1 -Action activate` (builds the working tree = F4 and recreates ONLY ingest with the S5 overlay; proves `/health` 200 + anonymous 401) |
| API F3 | `. .\infra\docker\vault\bootstrap-local.ps1 -Action api-token`; `. .\scripts\api-db-credential.ps1 -Action load`; `.\scripts\run-api-local.ps1` (builds HEAD); IAM through `scripts/run-iam-local.ps1` |
| Validate F5 | `scripts/validate-runtime.ps1 -Action activate` (snapshot → committed grant script → barrier DRAINED → clean environment → reviewed overlay → credential → verify-role → build + recreate ONLY validate → `/health/ready` `contract_database_verified` → container `POSTGRES_USER=orqentra_validate`) |

**Configuration diff (names only):** API — none (F3 added no setting); ingest — none (F4 reads the generation in its
existing binding statement); validate — `POSTGRES_HOST`, `POSTGRES_PORT`, `POSTGRES_DB`, `POSTGRES_USER` (literal
`orqentra_validate`), `POSTGRES_PASSWORD`, supplied ONLY by the reviewed overlay `docker-compose.validate-db.yml` through
`validate-runtime.ps1` (`.env` may not define the password). Missing: none. Every secret has a DPAPI-backed injection
path.

### E6-P2 execution order (validated against the tools and the disposable rehearsal)

1. **A — freeze legacy emission.** Prove the API is not running (no process hosting `OrqentraApi`, port 5000 closed,
   zero `orqentra_api` sessions) and keep it stopped; IAM stays stopped, so no new service token exists. With no API
   process, no in-flight API → ingest request can exist.
2. `docker compose stop orqentra-ingest`; prove the container's `State.Running=false`, port 3001 closed, zero
   `orqentra_ingest` sessions; no other raw producer exists.
3. `validate-runtime.ps1 -Action snapshot`; pin the pre-F4 ingest image ID (`docker tag sha256:c8a17210…
   orqentra-ingest:pre-f4`, forensic retention only). The pre-F5 validate KEEPS RUNNING.
4. **B — database.** Backup + restore proof.
5. Fence-owner bootstrap; assert the exact owner posture.
6. Flyway pre-validate, `-target=042 migrate` exactly once, post-validate.
7. Verify the checksum, the column, the history table, RLS forced, the five functions owned by the fence owner, the
   epoch backfill (one history row per connector), `orqentra_ingest` / `orqentra_api` unchanged, no V043.
8. **C — validate authority (inert).** `provision-role`, then `verify-role` (exact F5 posture: three `connectors`
   columns, four history columns, no table-level SELECT, no write). Do NOT activate.
9. **D — barrier.** `barrier-capture` with legacy ingest stopped; record only the closed line.
10. **E — fenced production.** `ingest-runtime.ps1 -Action activate` (F4); readiness = `/health`, anonymous 401, and
    the running image contains `dist/events/event-type-fence.js`.
11. Start IAM, then the API (F3) through the launcher; API `/health`. The pre-F5 validate remains active and drains both
    kinds of record. The fenced transport is proved by the smoke (step 15).
12. **F — drain.** `barrier-status` until `BARRIER_DRAINED` (committed next offset ≥ barrier on every non-vacuous
    partition). Never a timer; never reset the validate group's offsets.
13. **G — F5.** `validate-runtime.ps1 -Action activate` (replaces the pre-F5 container; refused without the drained
    barrier).
14. Require `contract_database_verified` and the container's recorded `POSTGRES_USER=orqentra_validate`.
15. **H — verify.** ONE separately authorized execution of the existing live Odoo connector. Prove H1b admission, the API
    sends exactly one fence header, ingest 202, raw records carry `event_type_fence_generation`, validate resolves that
    history generation, events reach `orqentra.pipeline.validated` and continue downstream.
16. No unexpected 409, no `ENVELOPE_HEADER_MISSING`, no new contract refusal, `orqentra.dlq.pipeline` delta 0; no fence
    value, credential or declaration in any log or DLQ record.
17. A fresh read-only `fleet-coverage` exits 0.

**Critical ordering answers.** *API stopped before V042:* YES — it already is, and it stays stopped from Phase A (the
migration convention is zero client sessions, and an F3 API paired with legacy ingest after capture would produce
unfenced records). *Legacy ingest stopped before the barrier:* YES — `barrier-capture` refuses otherwise, checked
before and after the read. *F4 before the barrier:* NO — the same refusal covers any running `orqentra-ingest`. *F3
before F4 readiness:* NO — legacy ingest ignores the fence header (rehearsed) and a stopped ingest only fails runs.
*Old validate during the drain:* YES — it is the only consumer that accepts unfenced records. *F5 before the drain:* NO —
`activate` is refused without `BARRIER_DRAINED`, with no bypass. *Validate grants / credential before the drain:* YES —
inert until activation; the grant script needs only V042. *Connector execution while quiesced:* none is possible (no
API, no scheduler, ingest stopped); it resumes only through F3 → F4 in Phase H.

### Stop / rollback boundaries

- **Before V042:** `docker compose start orqentra-ingest` (same container, recorded environment, unchanged image); the
  API stays as it was (stopped). Nothing else changed.
- **After V042, before the barrier:** V042 is FORWARD-ONLY — never down-migrate; a correction is V043 under separate
  authorization. The deployed pre-F4 ingest works on V042 (rehearsed) and may be restarted; the pre-F5 validate does not
  read PostgreSQL. A provisioned `orqentra_validate` is inert and stays (provision-role never re-provisions).
- **After barrier capture:** the artifact is bound to cluster `0HiIGPWVTGef2LFn6Qw9Gg`, the raw pattern, group
  `orqentra-validate`, the 15-partition set and THIS attempt. It stays valid only while no unfenced producer has run
  since capture. If legacy ingest is ever restarted after capture, the artifact must be RETIRED (moved out of the
  barrier path) before anything else, and a later attempt captures a new one; it is never reused, edited or recaptured
  to force activation.
- **After F4 / F3 start, before the drain:** stop the API and `docker compose stop orqentra-ingest`; the pre-F5 validate
  keeps draining; fix forward. **No committed tool restores the authenticated pre-F4 ingest:** `ingest-runtime.ps1
  -Action activate` always rebuilds the working tree, and its `rollback` restores `orqentra-ingest:pre-s5` — the
  pre-AUTHENTICATION, unfenced image. **`ingest-runtime.ps1 -Action rollback` is FORBIDDEN for E6.** A full return to
  the legacy runtime would require retiring the barrier first and is outside the committed tooling.
- **After F5 start:** `validate-runtime.ps1 -Action rollback -ConfirmRollbackToPreE3Image` restores the pre-E3
  (permissive) validate; F3 / F4 stay; the artifact remains valid for a later re-activation only if no unfenced producer
  has run. Never run pre-F4 ingest while F5 is active.
- **Forbidden in every phase:** resetting or seeking the validate group's offsets; a rolling legacy + F4 ingest state;
  recapturing or editing the barrier to unblock activation; down-migrating V042; `ingest-runtime.ps1 -Action rollback`.

### Disposable order rehearsal — 63/63 PASSED (scratch script, never committed; real development untouched)

Its own PostgreSQL, Kafka (KRaft, 15 raw partitions in the live shape) and Redis on loopback-only ports, labelled and
removed afterwards. The **deployed** pre-F4 ingest and pre-F5 validate images ran by immutable image ID (read-only
use); F4 ingest and F5 validate were built from `e55c5bb` under throwaway tags (removed; the real `:local` tags never
moved). Sequence and results: V041 legacy runtime (unfenced events validated; **legacy ingest IGNORES a fence header —
202**) → an unconsumed unfenced backlog → legacy ingest stopped → **V042 refused without the owner** → committed F2a
bootstrap (idempotent; exact posture) → V042 once, `validate` clean, epoch backfill, five functions owned by the owner →
**pre-F4 ingest still serves on V042 before capture** → `orqentra_validate` + the committed F5 grant script (exact
columns, no table-level privilege) → `BARRIER_CAPTURED partitions=15`, a second capture `artifact_exists`, status
`group_offset_below_barrier` → F4 ingest: missing / stale fence 409, current fence 202, exactly one raw record carrying
the header → the deployed pre-F5 validate drained unfenced + fenced records (`BARRIER_DRAINED partitions=15
vacuous=14`, DLQ empty) → F5 validate `contract_database_verified` → a declared fenced event validated, an undeclared
one `CONNECTOR_UNKNOWN_EVENT_TYPE` in the DLQ, no `ENVELOPE_HEADER_MISSING`, no password or fence value in the F4 / F5
logs; real-development containers identical before and after. The first run reported 3 failures caused by the scratch
script's own exit-code capture (the printed verdicts were correct); the wrapper was fixed and a clean full rerun passed.
Not rehearsed here (covered elsewhere): the F3 .NET API itself (F3 suites; API → ingest is proved by the P2 smoke) and
the PowerShell tool wrappers (the E5 harnesses).

**Real-development mutation during E6-P1: NONE** — no database write, role, grant, migration, credential, restart,
deployment, Kafka produce, offset change, barrier, connector, discovery or sync change. The safe aggregate fingerprint
(connectors, discovery, audit, Flyway, `orqentra%` roles and grants) was identical from after the scan to the end of
P1; container image IDs and start times, validate offsets and the consumer-group list were identical. (Compile-only
side effect: building the preflight tool rebuilt the API's Release output as a project reference; no process started.)

**E6-P1 READ-ONLY CUTOVER PREFLIGHT PASSED. NEXT: E6-P2 — REAL-DEVELOPMENT RUNTIME EVENT-TYPE CUTOVER EXECUTION —
requires separate explicit authorization.**

## E6-P2A — QUIESCE + BACKUP + V042 + INERT VALIDATE POSTURE (DONE — FIRST LIVE-MUTATING E6 STEP)

*Operational, separately authorized, 2026-10-03, at `2a17209` (documentation-only record). It deliberately stopped at
the last checkpoint BEFORE the raw-Kafka barrier.*

**Live state now:** **V042 APPLIED** (head 042); **fence owner PROVISIONED**; **F5 `orqentra_validate` role, grants and
credential PROVISIONED BUT INERT**; **API DOWN**; **legacy ingest STOPPED**; **old (pre-E3 / pre-F5) validate RUNNING**;
**F3 / F4 / F5 NOT DEPLOYED**; **barrier NOT CAPTURED**; no connector smoke, sync, backfill or discovery refresh.

**Sequence (each step verified before the next).**

1. **Baseline + identity, before any mutation.** `2a17209` = `origin/main` = remote, 0/0, clean; V040 / V041 / V042
   hashes exact, no V043; the F2a / F5 operator SQL and the E5 tools byte-identical to HEAD. Live identity identical to
   E6-P1 (database `orqentra`, system id `7649818963451138082`, head 041, Kafka cluster `0HiIGPWVTGef2LFn6Qw9Gg`,
   compose project `docker`, ingest `c8a17210…` running as the one raw producer, API / IAM down, 0 client sessions,
   raw lag 0).
2. **Legacy ingest stopped:** `docker compose --env-file .env -f docker-compose.yml -f docker-compose.override.yml stop
   orqentra-ingest` from `infra/docker`. (Naming `docker-compose.ingest-auth.yml` too is refused by compose — the
   overlay's `${…:?}` secret interpolation is evaluated even for `stop` — so the base files are used, the same set the
   runtime tools use to address the container; nothing changed on that refusal.) Proven: `State.Running=false`
   (`exited`, restart policy `unless-stopped` keeps it stopped), no container for the service, nothing listening on
   3001 or 5000, no API / node process, 0 `orqentra_ingest` / `orqentra_api` sessions, raw log-end offsets unchanged.
3. **Retention references (no restart):** `validate-runtime.ps1 -Action snapshot` → `orqentra-validate:pre-e3` =
   `sha256:e486208d…f4738af5` (the deployed old validate); `docker tag` of `sha256:c8a17210…aa1c5971` →
   `orqentra-ingest:pre-f4` (the authenticated pre-F4 image; reference only).
4. **Safe pre-V042 fingerprint** — 19 components: connector count, a control digest over non-secret connector columns
   (ids, source, type, enabled, health, failures, configuration revisions, sync / error timestamps, `updated_at`,
   counters, transport, pending mutation), the declaration digest and entry count (never printed), discovery snapshot
   counts (33 / 0), `audit_log` count (324) and latest timestamp, sync runs / checkpoints / claims, Odoo sync runs /
   model state / synced records, organizations, Flyway ≤ V041, runtime role and grant digests. Configuration content
   was not hashed.
5. **Backup:** `pg_dump -Fc` of `orqentra` inside `orqentra-postgres` as the owner, copied to
   `%USERPROFILE%\orqentra-backups\orqentra-pre-v042-<UTC timestamp>.dump` (outside the repository, not tracked), the
   in-container copy removed; **552,949 bytes, SHA-256
   `7ff3f198020a49cb67de7ec3893831bb22eed434a8ad61d989533615beb3f26e`**; 71 GB free on that volume.
6. **Restore proof:** a disposable `postgres:16-alpine` (no published port, own label, per-run password never printed),
   `pg_restore --no-owner --no-privileges --exit-on-error` exit 0; head 041, 0 failed rows, no V042 artifact; all 17
   data components of the fingerprint identical to live (the two role / grant digests are excluded because roles are
   not restored); container removed.
7. **Fence owner:** the committed `orqentra_event_type_fence_grants.sql` piped to `psql -U orqentra_dev -d orqentra -v
   ON_ERROR_STOP=1` in `orqentra-postgres` — exit 0; a second (idempotency) run exit 0. Posture: NOLOGIN, NOSUPERUSER,
   NOBYPASSRLS, NOCREATEDB, NOCREATEROLE, NOREPLICATION, NOINHERIT, no password, no membership, owned nothing, no
   grant, no schema CREATE (USAGE only through PUBLIC).
8. **Flyway** (OSS 10.22.0, `docker run --rm -e FLYWAY_PASSWORD --network host -v …\migrations\postgresql:/flyway/sql:ro
   flyway/flyway:10 -url=jdbc:postgresql://localhost:5433/orqentra -user=orqentra_dev`, the password forwarded by
   name from memory): `info` → V042 the only pending; pre-`validate -ignoreMigrationPatterns=*:pending` → 43 validated;
   **`-target=042 migrate` → "Successfully applied 1 migration … now at version v042" (252 ms)**; post-`validate` (no
   ignore flag) → 43 validated. History: 042 checksum `-525464683`, success, installed by `orqentra_dev`; 0 failed;
   no V043. No down-migration was attempted.
9. **V042 catalog (live):** `connectors.event_type_fence_generation` bigint NOT NULL DEFAULT 1 CHECK `>= 1`; history
   table with PK `(organization_id, connector_id, fence_generation)`, composite FK to `connectors(organization_id, id)`
   (NO ACTION), the partial unique current-row index `WHERE superseded_at IS NULL`, the generation / SHA-256 / chronology
   CHECKs; RLS ENABLED + FORCED, permissive `tenant_isolation` policy on `app.current_organization_id`; five
   `event_type_fence_*` functions owned by `orqentra_event_type_fence`, `search_path=pg_catalog`, no PUBLIC EXECUTE,
   the two connector trigger functions SECURITY DEFINER; triggers `event_type_fence_classify` (BEFORE) /
   `event_type_fence_record` (AFTER) on `connectors` and `event_type_fence_guard` on the history; the owner holds exactly
   history SELECT / INSERT / UPDATE, owns 5 functions and no relation, no schema CREATE; no runtime role holds any
   history privilege. Checked from the catalog only — no live declaration was changed to exercise a trigger.
10. **Epoch backfill:** 1 connector at generation 1; 1 history row, current, generation 1, 0 superseded; binding parity
    (organization / connector) true, no orphan; the copied declaration equals the stored one and its hash equals V042's
    canonical hash — which is the documented live declaration SHA (`b6e74a7a…f126`). Nothing printed.
11. **Application data after V042:** all 19 fingerprint components IDENTICAL (including `connectors.updated_at`). The
    only changes are V042's: the column, the history table + one row, the functions / triggers / policy, the owner's
    grants, the Flyway row.
12. **Validate posture (inert):** `scripts/validate-db-credential.ps1 -Action provision-role` (credential stored
    DPAPI-encrypted first; role created; committed F5 grant script applied unmodified; exact posture; scram direct login
    over the container network address; 11 denials incl. the current declaration, the current generation, `SELECT *`
    on both tables, writes and role escalation; wrong password refused) and `-Action verify-role` (same proof) both exit
    0; `status -IncludeDatabase` = consistent. Catalog cross-check: LOGIN, every other attribute false, no membership,
    owns nothing, column SELECT exactly `connectors(id, organization_id, source_system)` and history
    `(organization_id, connector_id, fence_generation, event_type_definitions)`, no table-level privilege, no sequence
    right, no schema CREATE.
13. **End state:** old validate is the same container (`e486208d…`, same start time), no `POSTGRES_*` in its
    environment, `/health/ready` ready; group `orqentra-validate` Stable, committed = log-end (185 / 630 / 183), lag
    0; raw log-end offsets unchanged; 8 consumer groups (unchanged); no barrier artifact; nothing listening on 3001 /
    5000; 0 client sessions.

**Operator notes.** (a) Two scratch-helper defects were caught before they touched anything: a PowerShell
single-element `switch` result splatted as characters (Flyway rejected the argument), and `$ErrorActionPreference =
'Stop'` turning native stderr into a terminating error — both fixed before the first Flyway call reached the database.
(b) The exit code is captured before output filtering (the E6-P1 lesson).

**Stop boundary now:** V042 is forward-only. Because NO barrier exists yet, the retained authenticated pre-F4 ingest
(`orqentra-ingest:pre-f4`, still the `:local` image and the stopped container) remains a valid resume target on V042 —
by `docker compose … start orqentra-ingest` only, under separate authorization; `ingest-runtime.ps1 -Action rollback`
stays forbidden. The provisioned `orqentra_validate` is inert (no running service uses it).

**NEXT — REQUIRES SEPARATE EXPLICIT AUTHORIZATION: E6-P2B — LIVE RAW-KAFKA BARRIER + F4 INGEST + F3 API + OLD-VALIDATE
DRAIN** (E6-P1 order steps 9–12). F5 activation (P2C) and the connector smoke stay BLOCKED until the barrier is
captured and drained.

## E6-P2B — LIVE RAW-KAFKA BARRIER + F4 INGEST + F3 API + OLD-VALIDATE DRAIN (DONE — BARRIER CROSSED)

*Operational, separately authorized, 2026-10-03, at `0000ad1` (documentation-only record).*

**Live state now:** V042 APPLIED; fence owner PROVISIONED; F5 `orqentra_validate` role / grants / credential
PROVISIONED BUT INERT; **barrier CAPTURED + `BARRIER_DRAINED`**; **legacy pre-F4 ingest STOPPED and FORBIDDEN for the
rest of this cutover attempt**; **F4 ingest DEPLOYED + READY**; **IAM RUNNING + READY**; **F3 API DEPLOYED + READY**;
scheduler DISABLED; **old pre-F5 validate RUNNING + READY** (unchanged); **F5 NOT ACTIVE**; connector smoke, sync,
backfill and discovery NOT RUN.

**Sequence and evidence.**

1. **Preconditions (read only):** `0000ad1` = `origin/main` = remote, 0/0, clean; migrations and the runtime /
   barrier tools byte-identical to HEAD. Flyway 042, 0 failed, no V043; fence owner exact (owns the 5 functions, no
   relation, no membership); `orqentra_validate` exact F5 column grants, no table-level grant; credential status
   `consistent`; old validate `e486208d…` started 07:42:33Z with no `POSTGRES_*`, ready; no barrier artifact. (The
   stopped legacy container shows `Exited (137)`: P2A's `compose stop` reached its 10 s grace and killed it; with the API
   down it had no work.)
2. **Hard quiescence gate:** nothing listening on 3001 / 5000 / 3010 / 3101; no API, IAM or node process; 0 running
   containers for the ingest service or from `orqentra-ingest:local` / `:pre-f4`; 0 database sessions; scheduler only
   inside the stopped API. Kafka cluster `0HiIGPWVTGef2LFn6Qw9Gg`, the 5 raw topics × 3 partitions, group
   `orqentra-validate` Stable with 1 member; committed = log-end `erp/0` 185, `erp/1` 630, `erp/2` 183 (lag 0); 12
   empty partitions with no committed offset.
3. **The ONE live barrier:** `scripts/validate-runtime.ps1 -Action barrier-capture` → `BARRIER_CAPTURED partitions=15`
   at **2026-10-03T09:00:23.588Z** → `%USERPROFILE%\.orqentra-validate-raw-barrier.json` (2,511 bytes). **File SHA-256
   `95ce145040ebb5ffffdefd2550fdbd3eabe046e7e90beb43d5ea78b7d1018c6c`; internal integrity hash
   `bafb2f2e349eed4776fce753ba29a2aa1b419fe22d2c3c1693502b6265a23d72`.** Parsed with the committed
   `parseBarrierArtifact`: integrity OK, cluster / pattern / group exact, 15 partitions whose barrier offsets equal the
   pre-capture log-ends exactly (`erp` 185 / 630 / 183, every other partition 0; `erp/1` log-start 609); no secret-like
   field. Immediate `barrier-status`: `BARRIER_DRAINED partitions=15 vacuous=12`. **From this moment the legacy-ingest
   return path is CLOSED.**
4. **F4 ingest:** `scripts/ingest-runtime.ps1 -Action activate` (09:01:33–09:01:46Z) → `/health` 200, anonymous
   `POST /v1/events` 401 (`WWW-Authenticate: Bearer`). Running image `sha256:1e4e5751a83950f628b51df52702cc92129fd5a4d3f364cd2ea54dcd51450339`
   (`orqentra-ingest:local`; its layers came from the build cache of the identical E6-P1 rehearsal build — only
   documentation changed between `e55c5bb` and HEAD), container started 09:01:41.86Z, healthy, ready, one replica;
   `dist/events/event-type-fence.js` and the generation-reading binding lookup present; `POSTGRES_USER=orqentra_ingest`;
   no startup error (the only warning is the tool's own anonymous probe). `orqentra_ingest` reads the generation
   through its existing table SELECT and has NO history access. `orqentra-ingest:pre-f4` (`c8a17210…`) and `:pre-s5`
   remain as references only; nothing runs from them. Raw log-end offsets unchanged after F4 started.
5. **IAM:** started by the operator through `scripts/start-local-dev.ps1 -SkipDockerStack -SkipFrontend` in an
   interactive terminal, because `bootstrap-local.ps1 -Action mfa-transit` is deliberately human-gated (`Type CONFIRM`)
   — the agent never answers that prompt. The orchestrator reported "Nothing bound port 3101 within 150s" (the IAM
   build took ~2.6 min) and stopped BEFORE its API step; IAM itself completed startup and has answered `/v1/health` 200
   since **09:08:45.748Z** (node PID 8888 on 127.0.0.1:3101). Re-running the orchestrator was avoided: it would mint a
   new IAM Vault token under the running IAM.
6. **F3 API:** started on its own with the reviewed sequence in ONE detached process (a scratch wrapper, not
   committed): `. bootstrap-local.ps1 -Action api-token -VaultAddress http://127.0.0.1:8210`; `. api-db-credential.ps1
   -Action load`; `run-api-local.ps1 -Port 5000 -VaultAddress http://127.0.0.1:8210 -IamBaseUrl http://127.0.0.1:3101`
   (the launcher loads the JWT public key and the service principal's API half itself and builds HEAD). OrqentraApi.dll
   built 09:13:06.68Z; `dotnet` PID 9944 started 09:13:07.43Z, listening on 127.0.0.1:5000; **`/health` 200 at
   09:13:12.04Z**, `/health/ready` 200; the binary carries the F3 `X-Orqentra-Event-Type-Fence` literal and
   `ConnectorEventTypeFence`; log: `Odoo scheduler disabled (Odoo:PollingEnabled = false)`, empty stderr, no fence
   identifier logged; one `orqentra_api` session on the V042 database.
7. **Ordering pin:** F4 ready 09:01:46Z → IAM healthy 09:08:45Z → API healthy 09:13:12Z. **F4 was ready before the F3
   API existed.**
8. **No connector activity:** the P2A 19-component application-data fingerprint (connectors, declaration digest,
   discovery, audit, sync runs / checkpoints / claims, Odoo sync state, Flyway, runtime roles / grants) is IDENTICAL
   after IAM + API started; raw log-ends unchanged; `orqentra.dlq.pipeline` 0 / 0 / 226 unchanged; every connector
   still at the epoch generation with one history row.
9. **Drain:** final `barrier-status` → **`BARRIER_DRAINED partitions=15 vacuous=12`** (3 partitions with explicit
   committed offsets ≥ barrier, 12 vacuous by the tool's own rule, 0 below the barrier, 0 unexpected). Group Stable,
   the same member id as in E6-P1 (`orqentra-validate-c68e3806…`), committed = log-end 185 / 630 / 183, lag 0. Artifact
   hash unchanged. No seek, reset, manual commit, dummy event or barrier edit.
10. **F5 inert:** `orqentra_validate` posture and credential still `consistent`; the only validate container is the old
    one (no `POSTGRES_*`, same start time); no F5 process exists.

**Failure posture from now on (fix forward only):** stop the API and `docker compose … stop orqentra-ingest`, keep the
old validate running, preserve the barrier artifact and V042. Never start `orqentra-ingest:pre-f4`, never run
`ingest-runtime.ps1 -Action rollback`, never recapture / edit / delete the barrier, never reset the validate group's
offsets.

**Runtime processes (local development, detached):** IAM — wrapper PID 16104, node PID 8888, log
`logs/local-dev/iam.out.log`; API — wrapper PID 6640, dotnet PID 9944, log `logs/local-dev/api-e6p2b.out.log`
(untracked).

**NEXT — REQUIRES SEPARATE EXPLICIT AUTHORIZATION: E6-P2C — F5 VALIDATE ACTIVATION + CONTROLLED END-TO-END SMOKE +
CUTOVER VERIFICATION** (E6-P1 order steps 13–17).

## E6-P2C — F5 VALIDATE ACTIVATION + CONTROLLED SMOKE (first smoke INCONCLUSIVE: 0 events)

*Operational, separately authorized, 2026-10-03, at `242668f`. No commit was made by this attempt.*

1. **Preconditions:** live state = the P2B record (barrier `95ce1450…8c6c`, `BARRIER_DRAINED partitions=15 vacuous=12`,
   integrity OK; Flyway 042; fence owner and `orqentra_validate` exact; credential consistent; F4 / IAM / F3 ready; old
   validate unchanged). One `auth.login.success` (admin, organization `…0001`) at 09:24:13Z after P2B — an IAM login,
   not connector activity.
2. **F5 activation:** `scripts/validate-runtime.ps1 -Action activate` (09:30:17–09:33:47Z) printed `BARRIER_DRAINED`,
   passed `verify-role` (exact F5 posture, scram login, 11 denials), rebuilt ONLY validate from HEAD with the reviewed
   overlay and required `contract_database_verified`. Running image `sha256:5b15aa142120acbf8ba5fcafe3e2fef5581f4a69dbd37e731f534c18bccbb094`
   (built 09:32:47Z; `dist/contract/` present, the old `dist/connector/` placeholder gone), container started
   09:33:19.34Z, `POSTGRES_USER=orqentra_validate`; one group member (`orqentra-validate-a066996e…`, all 15 partitions;
   the old member `c68e3806…` gone), lag 0; no startup error. `orqentra-validate:pre-e3` retained (rollback evidence).
   Post-activation `barrier-status` still `BARRIER_DRAINED`; DLQ unchanged.
3. **Smoke attempt 1:** the operator ran a one-shot wrapper (password typed by the operator; no token printed; single
   use). Its first launch failed at IAM login (`AUTH_TOKEN_INVALID`) BEFORE any sync: the wrapper hard-coded the V018
   seed company name `Integration Test Org`, but organization `…0001` had been renamed to `Int` through the GUI (an
   accepted operator change; IAM resolves the company name before the password). The wrapper was corrected (company
   name only); no credential, account or IAM data was changed. The one sync then ran: request
   `e6p2c-smoke-d93803e8c56f`, run `a065ec0c-cbc5-4082-8836-16262e1e18f4`, HTTP 200 `succeeded`, **52 fetched / 0
   published / 52 duplicates / 0 failed**. Ingest received no `POST /v1/events`; every Kafka offset was unchanged.
   **Result: E6-P2C BLOCKED — CONTROLLED SMOKE PRODUCED NO EVENT** (every source record had already been dispatched).
   F5 stayed live (healthy; no rollback needed).

## E6-P2C-R1 — CONTROLLED SMOKE DATA PREPARATION + SINGLE RETRY (DONE) → E6 DONE + VERIFIED

*Separately authorized fix-forward, 2026-10-03, at `242668f`.*

**Emission audit (committed source + persisted state).** The Odoo normal sync is incremental per model:
`BuildSearchDomain` reads `write_date >= watermark − 30 min` (`WatermarkOverlap`), and each row's claim key is
`SHA-256(org:connector:odoo:model:recordId:eventType:writeDate)` in `odoo_synced_records`. The first smoke re-read 52
rows inside the overlap windows of 10 models (`account.move` 8, `account.move.line` 18, `account.payment` 3,
`product.product` 1, `product.template` 1, `res.partner` 2, `sale.order` 7, `sale.order.line` 6, `stock.move` 3,
`stock.picking` 3; 4 models empty), every one with an already-dispatched key. Any saved Odoo edit gives the record a
new `write_date`, so it falls inside the next window AND produces a new key. Chosen target: `product.template` id 3
(the most recently written test product). `OdooProductTemplateAdapter` always emits exactly one type,
`product_snapshot` — declared in both the current declaration and the generation-1 history row (checked as booleans) —
and carries no personal data; the field `description` ("Internal Notes") has no sales, stock or accounting effect and
was left in place.

**Human source change:** the operator saved ONE edit — the Internal Notes of product template 3 — once, through the
Odoo UI. Claude made no Odoo change and requested no credential. (The new `write_date` was not read independently:
that needs the vendor credential; the sync outcome is the verification.)

**The single retry** (preconditions re-proven: barrier unchanged + drained, all services ready, F5
`contract_database_verified`, scheduler disabled, 0 claims / running syncs, declaration, configuration and discovery
unchanged): a fresh single-use wrapper → request `e6p2c-r1-retry-7fac884e935b`, run
`3dc9b90d-6927-4d04-a53b-85e094af974c`, HTTP 200 `succeeded` (11:08:35.72–11:08:46.12Z), **52 fetched / 2 published /
50 duplicates / 0 failed** — `product.template` id 3 and its variant `product.product` id 3 (Odoo propagated the
write), both now `dispatched` in `odoo_synced_records`.

**Chain proof.**
- **H1b / F3:** admission passed (no `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE`; source work ran); the running API
  binary carries the F3 header literal; the API log has 0 fence identifiers and 0 `FenceRejected` / 409 / coverage
  markers; the orchestrator dispatches every row with the run's one frozen fence (never re-read).
- **F4:** ingest received exactly two authenticated `POST /v1/events`, both **202**, both "Published to
  orqentra.raw.events.erp"; raw `erp/1` 630 → 632. A non-committing read of exactly those two records (assign mode,
  `enable.auto.commit=false`, header NAMES only; the consumer-group list stayed at 8) shows
  `schema_version, organization_id, request_id, service_name, produced_at, event_id, event_type_fence_generation` on
  both. No 409.
- **F5:** validate logged "Event validated and published" twice; `orqentra.pipeline.validated` +2; the history
  table's last index scan is 11:08:43.317Z — ~40 ms after the second dispatch — i.e. the one generation-bound lookup
  by `(organization_id, connector_id, fence_generation)` (the API and ingest read only `connectors`). No
  `ENVELOPE_HEADER_*`, `CONNECTOR_UNKNOWN_EVENT_TYPE`, `fence_generation_unknown`, undeclared or unusable result, no
  database error.
- **Downstream:** classified +2, resolved +2, normalized +2; validate / classify / resolve / enrich lag 0;
  `orqentra-store-normalized` committed through 423 (lag 0) after "Batch written to ClickHouse" (join window timed out
  to null anomaly fields — the normal path without an anomaly result).
- **DLQ:** `orqentra.dlq.pipeline` 0 / 0 / 226 and `orqentra.dlq.ingest` 0 / 0 / 0 before and after — delta 0.
- **Privacy:** in the smoke window, ingest / validate / API logs contain 0 fence header names or values, 0 declaration
  text, 0 authorization material; no response carried a fence.
- **Integrity:** Flyway 042, no V043; fence owner and validate grants exact; credential `consistent`; declaration
  digest, configuration, discovery (33 / 0) and the history row (1 current, epoch generation, hash `b6e74a7a…`)
  unchanged. Changed only by normal sync: connector sync timestamps, +1 run, model sync state, +2 synced records, +1
  login audit.
- **Fresh `fleet-coverage`** (committed tool built at `242668f`, read only): **exit 0, rows 1, COVERED 1**, every other
  status 0; the 19-component fingerprint identical before and after.
- **Barrier:** `95ce1450…8c6c`, integrity OK, 15 partitions, cluster / pattern / group unchanged, `BARRIER_DRAINED`;
  never recaptured, edited or deleted. `orqentra-ingest:pre-f4` / `:pre-s5` and `orqentra-validate:pre-e3` retained as
  images only; nothing runs from them.

**E6 — REAL-DEVELOPMENT RUNTIME EVENT-TYPE CUTOVER — DONE + VERIFIED (2026-10-03).** Live in real development: V042 and
`orqentra_event_type_fence`; H1b admission and F3 frozen fencing in the API; F4 current-generation enforcement and raw
generation stamping in ingest; F5 generation-bound immutable-history enforcement in validate as `orqentra_validate`
(`contract_database_verified`); the H1c guarded declaration replacement; the H1d fleet gate (exit 0). The barrier is
preserved and drained; the legacy pre-F4 ingest is retired (its return path closed for this cutover); the old validate
is inactive; the scheduler stays disabled. The first smoke was inconclusive because 52 / 52 source records were
already dispatched; exactly one benign source edit and one retry produced the real fenced event proof.

**Standing constraints after E6:** never run `ingest-runtime.ps1 -Action rollback` or any pre-F4 / pre-S5 ingest image;
never recapture or edit the barrier; never reset the validate group's offsets; V042 is forward-only (corrections are
V043+); `validate-runtime.ps1 -Action rollback` restores the permissive pre-E3 validate and is an emergency action only.

## Connector Scheduler Identity — CURRENT-STATE AUDIT + SECURITY DESIGN (DESIGN COMPLETE; IMPLEMENTATION NOT STARTED)

*Design / audit / documentation slice, 2026-10-03, at `03dc57f`. No production code, test, script, SQL, migration,
compose or configuration changed; real development was not contacted. **`ListAllEnabledBySourceSystemAsync` remains
FENCED and `Odoo:PollingEnabled` remains `false`.** V043 is not reserved.*

### 1. Current truth (audited from source)

- **Host:** `OdooSchedulerService : BackgroundService`, registered in `OrqentraApiServiceRegistration`
  (`services.Configure<OdooPollingOptions>(…"Odoo")`, `services.AddHostedService<OdooSchedulerService>()`) — it runs
  INSIDE the `orqentra-api` process. The approved service inventory has no scheduler service, and `orqentra-api` is
  inventoried at 3–20 replicas.
- **Switch / cadence:** `Odoo:PollingEnabled` (default `false` in `OdooPollingOptions`, both appsettings files, and
  forced `false` by `run-api-local.ps1`); `PollingIntervalMinutes` 5; a 15 s startup delay; ticks are sequential
  (`await TickAsync` then `Task.Delay(interval)`), so one process never overlaps its own ticks; connectors within a
  tick run in parallel (`Task.WhenAll`); shutdown cancels through `stoppingToken`; a missed tick is simply the next one
  (no catch-up).
- **Call chain:** timer → `TickAsync` → `IConnectorRepository.ListAllEnabledBySourceSystemAsync("odoo")` **→ throws
  `NotSupportedException` (the fence; `PostgresConnectorRepository`, unconditional — no config, user or environment
  check)** → [unreachable below this point] → per candidate: in-process `ActiveSyncs` guard →
  `ConnectorExecutionContext.ForOrganization(record.OrganizationId, record.ConnectorId, actor null, provenance System)`
  → `IOdooConnectorService.SyncNowAsync(context, Trigger = Scheduled)` → `ConnectorOperationOrchestrator.RunAsync` →
  `ResolveOperationalAsync` (the ONE ownership read, under `app.current_organization_id`, `WHERE c.id = @id AND
  c.organization_id = @org_id`) → NotFound / Blocked / eligible → source-system identity check → `FreezePlanAsync`
  (read-only) → H1b `coverage.AdmitAsync` → `OdooSyncExecutor.ExecuteAsync` → process-wide per-connector
  `SemaphoreSlim` (`Wait(0)`, skip) → Vault → Odoo → per-record claim (`odoo_synced_records`) → F3 fenced dispatch → F4
  → raw Kafka → F5. Everything below enumeration is already the shared, H1b-admitted funnel.
- **Identity today:** the scheduler has NO identity of its own. It would use the API repository, i.e. the
  `orqentra_api` connection string (`ConnectionStrings:Postgres`, a new `NpgsqlConnection` per call, pooled by
  connection string). No HTTP or JWT identity participates (provenance `System`, null actor). There is no trusted
  organization id before enumeration — enumeration is precisely what produces it.
- **Why tenant identity cannot enumerate:** `connectors` has RLS ENABLED + FORCED with the single policy
  `tenant_isolation` (`organization_id = app.current_organization_id`, V016). `orqentra_api` is NOSUPERUSER /
  NOBYPASSRLS and only ever sets ONE organization from a validated JWT, so a fleet query sees one tenant (or none
  without context). Fleet enumeration needs a cross-tenant READ that ordinary request handling must never acquire —
  that is the privilege boundary this frontier owns. (The interface comment on `ListAllEnabledBySourceSystemAsync`
  still says "Requires BYPASSRLS on the database role in production"; that comment is wrong under this design and is
  removed with the method in SI-3.)
- **What the scheduler reads:** only `ConnectorId` and `OrganizationId` of each enumerated record (plus the
  `source_system` / `enabled` filter). Configuration, `credential_ref`, declaration, health and discovery are all read
  later, tenant-scoped, by the gate.
- **Trigger provenance:** `ConnectorSyncTrigger` is closed (`Manual`, `Scheduled`); `Scheduled` is minted only in
  `OdooSchedulerService`; both HTTP sync routes build `Manual` server-side (the generic route takes no body); the
  trigger persists as `trigger = 'scheduled'` on run rows (`odoo_sync_runs`, `connector_sync_runs`).
- **Enabled:** the gate's ownership read does NOT select `enabled`, and no execution layer checks it — only F4 ingest's
  binding refuses a disabled connector (403 per dispatch). A manual sync of a disabled connector is admitted, reads
  Vault and the source, then fails every dispatch.
- **Deletion race:** the gate's NotFound maps to `KeyNotFoundException`; the scheduler logs "disappeared between
  enumeration and execution" (distinct from a blocked skip) — no run row, no cross-tenant leak.
- **Cross-process duplication:** the overlap lock is process-local (`static ConcurrentDictionary<Guid, SemaphoreSlim>`).
  No advisory lock exists for connectors (the only one in the API is organization creation). Across processes,
  `odoo_synced_records` claims (lease + token) stop duplicate dispatch of one record version and the
  `odoo_model_sync_state` version CAS stops stale watermark writes — so duplicate runs are wasteful, not
  data-corrupting. Nothing makes the scheduler a singleton: with 3–20 replicas every replica would tick.
- **Capability truth:** Odoo's descriptor statically declares `ConnectorCapabilities.Polling` although enumeration is
  fenced — **untruthful today**. Business Central declares no `Polling` (`SupportedTransportModes = {polling}` is
  registration metadata only, explicitly not an execution capability) — truthful.

### 2. Recommended architecture

| Aspect | Decision |
|---|---|
| **Host** | Stays in `orqentra-api` (no new service — the inventory has none). The hosted service does nothing unless `Odoo:PollingEnabled = true`. |
| **Service identity** | Dedicated PostgreSQL role **`orqentra_scheduler`** (repository convention `orqentra_<service>`): **LOGIN, NOSUPERUSER, NOBYPASSRLS, NOCREATEDB, NOCREATEROLE, NOREPLICATION, NOINHERIT**, no membership in either direction, owns nothing. |
| **DB authority** | **Option A — dedicated LOGIN role + column grants + ONE role-scoped RLS policy.** `CONNECT` on the database, `USAGE` (not CREATE) on `public`, column `SELECT` on exactly `connectors(id, organization_id, source_system, enabled)`; no other relation, no sequence, no write. A permissive policy `FOR SELECT TO orqentra_scheduler USING (true)` on `connectors` (policies OR together, so it widens ROWS for this role only; the column grant bounds COLUMNS; `tenant_isolation` is untouched and still governs every other role). |
| **Rejected** | **B (SECURITY DEFINER enumeration function):** its only gain is a row filter over ids that are not secret, at the cost of an owner role, a definer surface (search_path, PUBLIC EXECUTE) and a second instance of the open `orqentra_migrator` ownership-transfer debt. **C (BYPASSRLS, or a cross-tenant grant / policy for `orqentra_api`):** rejected outright — it would hand fleet enumeration to every request path. **D (IAM service tokens):** an HTTP identity for API → ingest; it carries no database authority and does not apply. |
| **Enumeration projection** | One parameterized statement: `SELECT organization_id, id FROM connectors WHERE source_system = @source AND enabled = true ORDER BY organization_id, id` (source is a server constant, `'odoo'`). Returns identities only. No configuration, `credential_ref`, declaration, generation, health or discovery data — the column grant makes reading them impossible. |
| **Code shape** | A new `IConnectorSchedulerCandidateSource` with its own connection factory bound to a SEPARATE connection string (`ConnectionStrings:Scheduler` → a separate Npgsql pool). `ListAllEnabledBySourceSystemAsync` is DELETED from `IConnectorRepository` and both implementations, so the API repository cannot enumerate at all — the fence becomes structural (absence), not a throw. |
| **Tenant routing** | Candidate `(organization_id, connector_id)` → both parsed as non-empty GUIDs (anything else is a fault, never skipped silently) → `ConnectorExecutionContext.ForOrganization(org, connector, actor null, System)` → the EXISTING `SyncNowAsync` → the gate's ownership read under `app.current_organization_id = org` with `WHERE id AND organization_id` (re-proves the binding; a mismatch is NotFound) → source-system identity check (ordinal, against the persisted value) → `FreezePlanAsync` → H1b → executor. **The tenant boundary changes exactly once: at the candidate hand-off; from there on the identity is `orqentra_api` + one trusted organization.** |
| **Privileged use ends early** | `orqentra_scheduler` is used ONLY for the enumeration statement and the leader lock. It never reads secrets or configuration, never calls Vault or a source, never evaluates eligibility or coverage, never writes health or run rows, never dispatches. |
| **H1b** | Remains the sole admission authority. No second eligibility path; no Vault or source work before H1b; the scheduler never calls a dispatcher. |
| **Trigger** | `Scheduled` stays minted only by the scheduler; run rows (`trigger = 'scheduled'`, `System` provenance, null actor) are sufficient provenance — **no new audit action**. |
| **Multi-replica** | **Session-level advisory leader lock** on the scheduler's dedicated connection: at each tick `pg_try_advisory_lock(<fixed scheduler namespace>, <fixed key per source system>)`; a replica that does not get it skips the tick (outcome `OVERLAP`); the holder releases it explicitly at tick end, and PostgreSQL releases it on connection loss or crash. No persisted state. The in-process `ActiveSyncs` guard and the executor's semaphore stay. Residual (pre-existing, not scheduler-specific): a manual run on one replica and a scheduled run on another may overlap — correctness is held by the per-record claims and the watermark CAS; the cost is duplicate source reads. |
| **Polling semantics** | `Polling` means "this deployment can actually execute scheduled runs for this adapter". The descriptor flag means "the adapter has a scheduler implementation"; the capabilities response reports Polling only when descriptor ∧ `PollingEnabled` ∧ scheduler identity verified. Business Central stays without Polling (no scheduler; separate decision required). |
| **Readiness** | Independent scope (option C). `PollingEnabled = false`: no scheduler credential required, nothing checked, API readiness unaffected. `PollingEnabled = true`: at startup the scheduler verifies its posture (`session_user = current_user = orqentra_scheduler`, no super / BYPASSRLS, exact column grants, no write, policy present, `connectors` RLS forced) BEFORE its first tick; on failure it refuses to run (fail closed, logged), reports `scheduler: refused` in readiness detail, and Polling is reported false — manual API traffic keeps working. |
| **Credential** | DPAPI CurrentUser store `%USERPROFILE%\.orqentra-pg-scheduler.xml`, provisioned by a new committed tool modelled on `validate-db-credential.ps1` (status / load / provision-role / rotate-password / verify-role; role literal; refuses an existing role; committed grant script as the only privilege source). `run-api-local.ps1` loads it into `ConnectionStrings__Scheduler` ONLY when `Odoo__PollingEnabled = true`; never argv, never `.env`. |
| **Migration** | **NEW PERSISTED DATABASE OBJECT REQUIRED:** the role-scoped `SELECT` policy on `connectors`. Delivered by a future migration (number NOT reserved) using the F2a / V042 **prerequisite-first** pattern: the operator bootstrap creates `orqentra_scheduler` with its exact posture; the migration asserts that posture and refuses on absence or drift, then creates the policy. Column grants live in the committed operator grant script (repository convention: role-scoped privileges are operator-applied, never by Flyway). |

### 3. Decisions recorded

- **D-SI-1 — enabled semantics (requires approval before SI-3; does NOT block SI-1 / SI-2).** Enumeration filters
  `enabled = true`, but a connector disabled between enumeration and admission would still be admitted (the gate
  ignores `enabled`) and would read Vault and the source before F4 refuses each dispatch. Recommended: extend the ONE
  ownership read with `enabled` and refuse a disabled connector at the gate with a new closed reason — for BOTH
  triggers. That changes manual-sync semantics product-wide (today a manual sync of a disabled connector runs), so it
  is a separate approval. Fallback if refused: refuse `Scheduled` only. Until decided, the fence stays closed.
  *(Resolved 2026-10-03: D-SI-1 is APPROVED for BOTH triggers — see "D-SI-1 decision" below. The `Scheduled`-only
  fallback was not needed.)*
- **D-SI-2 — configuration / verification race:** none to add. Enumeration is candidate discovery only; the gate is
  authoritative at execution start, with the existing one-observation semantics (pending mutation, revision equality,
  schema, credential).
- **D-SI-3 — deletion:** keep the current mapping (NotFound → `KeyNotFoundException` → `DISAPPEARED`, warning, no run
  row). Any other exception stays an error, never a skip.

### 4. Failure semantics

| Case | Behavior |
|---|---|
| Scheduler credential missing / posture wrong (`PollingEnabled = true`) | Scheduler refuses to start ticking; readiness detail `scheduler: refused`; Polling reported false; API unaffected. |
| Enumeration database failure | Tick FAILS (`INFRASTRUCTURE_FAILED`, closed kind, no exception text); never "0 connectors", never a successful tick. A partial result is impossible by construction (one statement, fully read or failed). |
| Leader lock not acquired | `OVERLAP` (another replica owns the tick); not an error. |
| Invalid candidate (non-GUID) | Fault (`INFRASTRUCTURE_FAILED`) for that candidate; never routed. |
| Tenant context / gate infrastructure failure | Error for that connector; nothing below runs. |
| Connector deleted | `DISAPPEARED`. |
| Gate / H1b refusal | `SKIPPED_BY_ADMISSION` (log only, no run row — the existing rule). |
| Vault / source failure after admission | `SOURCE_FAILED` with the existing run row and health semantics. |
| Shutdown | Cancellation propagates; the leader lock dies with its connection. |

**Log fields (only):** source system, connector id, organization id (existing operational policy), outcome category
(`ENUMERATED` count, `STARTED`, `SKIPPED_BY_ADMISSION`, `DISAPPEARED`, `OVERLAP`, `SOURCE_FAILED`,
`INFRASTRUCTURE_FAILED`), run id where one exists. Never configuration, `credential_ref`, credentials, declarations,
fence generations, source records or exception text.

### 5. Least-privilege matrix (target)

| Actor | Object | Operation | Tenant scope | Reason |
|---|---|---|---|---|
| `orqentra_api` | tenant tables (unchanged) | existing grants | ONE organization via `app.current_organization_id` | request handling AND every scheduled execution after hand-off |
| `orqentra_api` | fleet `connectors` | — (none; `tenant_isolation` only) | — | must never enumerate |
| `orqentra_scheduler` | `connectors(id, organization_id, source_system, enabled)` | SELECT (column) | ALL organizations (role-scoped policy) | candidate enumeration |
| `orqentra_scheduler` | `pg_try_advisory_lock` / `pg_advisory_unlock` | EXECUTE (PUBLIC default) | n/a | leader lock |
| `orqentra_scheduler` | anything else | — | — | no configuration, `credential_ref`, declaration, history, health, run, claim or write |
| `orqentra_ingest` | unchanged (table SELECT on `connectors`, RLS) | SELECT | one organization per request | binding |
| `orqentra_validate` | unchanged (F5 column grants) | SELECT | one organization per event | contract |
| `orqentra_event_type_fence` | unchanged | — | — | V042 owner |
| `orqentra_dev` (migration / operator) | role bootstrap, grant script, policy migration | DDL / GRANT | n/a | provisioning only |

### 6. Threat model

| Threat | Mitigation |
|---|---|
| Compromised request identity enumerates the fleet | `orqentra_api` gains nothing; the method no longer exists on its repository; the policy is `TO orqentra_scheduler` only. |
| Leaked scheduler credential | Reads only four non-secret columns; no writes; no secrets; DPAPI-stored; rotation via `rotate-password`; revocation = drop the policy / revoke the column grant. |
| SQL injection | One parameterized statement; source is a server constant; no SECURITY DEFINER, so no search_path attack surface. |
| Forged organization | Organization comes only from the privileged enumeration result, never from input; the gate re-proves `(id, organization_id)` under RLS. |
| Cross-tenant connector-id confusion | The gate's `WHERE id AND organization_id` under that tenant's RLS context; mismatch = NotFound. |
| Source-system spoofing | Filter by constant + the orchestrator's ordinal persisted-source check. |
| Duplicate execution across replicas | Advisory leader lock + in-process guards; record claims + watermark CAS for correctness. |
| Disabled-connector race | D-SI-1. |
| Scheduler enabled before posture is ready | Startup posture check fails closed; rollout enables Polling last. |
| Polling claimed but not runnable | Effective capability = descriptor ∧ enabled ∧ verified (tests). |

### 7. Rollout (future; nothing executed)

1. Operator bootstrap of `orqentra_scheduler` (exact posture). 2. The policy migration (asserts the role). 3. The
committed grant script (column grants). 4. `provision-role` / `verify-role` (credential). 5. Deploy the SI-3 build with
`PollingEnabled = false` (scheduler inert; manual sync unchanged). 6. Verify posture, readiness detail and the
capability report (Polling false). 7. Set `PollingEnabled = true` on ONE replica / instance; verify posture check and
leader lock. 8. One controlled scheduled tick on real development (one connector, evidence as in E6). 9. Fleet-coverage
gate.

**Rollback:** `Odoo:PollingEnabled = false` + restart — scheduling stops; manual sync is untouched. Emergency: revoke
the column grant or drop the role-scoped policy (enumeration then returns nothing for the scheduler — it fails closed,
never widens). No data rollback: the scheduler writes nothing of its own.

### 8. Permanent test matrix (for the implementation)

- **Authority (real PostgreSQL, disposable):** `orqentra_api` with and without context cannot see other tenants'
  connectors; `orqentra_scheduler` sees all tenants' four columns; it is denied `configuration`, `credential_ref`,
  `event_type_definitions`, `event_type_fence_generation`, `SELECT *`, the history table, every other table, every
  write, `SET ROLE`; catalog posture exact; the policy is `FOR SELECT TO orqentra_scheduler` and nothing else.
- **Tenancy:** two organizations, several Odoo connectors each plus a Business Central one → exactly the enabled Odoo
  identities, ordered; each execution re-enters the gate under its own organization; zero cross-tenant execution.
- **Execution:** H1b refusal → Vault 0 / source 0 / no run row; `trigger = 'scheduled'` persisted exactly; no HTTP
  path can produce `Scheduled` (guard); disappearance → `DISAPPEARED`; overlap skip; disabled race per D-SI-1.
- **Multi-replica:** two scheduler instances against one database → exactly one ticks; the lock is released after
  the tick and on connection kill.
- **Capability:** Odoo Polling reported only when enabled + verified; Business Central never.
- **Failure:** enumeration error → failed tick, not empty; missing credential → refused, API ready.
- **Security / privacy:** credential and connection-string canaries absent from logs; BYPASSRLS / table-wide grant /
  write grant on either role caught by posture guards.

**Mutation probes (to be run, all must be caught):** fence reopened on `orqentra_api` (method restored or policy
widened to PUBLIC); scheduler gets table-level SELECT; scheduler gets `configuration` / `credential_ref`; scheduler gets
a write; tenant routing bypassed (scheduler executes with its own identity); H1b skipped for `Scheduled`; `Scheduled`
accepted from a request; disabled connectors enumerated contrary to the final rule; leader lock removed; Polling
reported while the scheduler is refused; enumeration failure reported as an empty fleet; Vault reached before H1b.

### 9. Implementation slices (each keeps the fence closed until its prerequisites are verified)

| Slice | Scope | Prerequisites | Forbidden |
|---|---|---|---|
| **SI-1 — scheduler database authority** | operator bootstrap + grant script for `orqentra_scheduler`; the prerequisite-first policy migration (number assigned then); disposable real-PostgreSQL authority / RLS / mutation harness | this design | any runtime code, credential tool, live provisioning |
| **SI-2 — scheduler credential + launcher wiring** | DPAPI credential tool; `run-api-local.ps1` loads `ConnectionStrings__Scheduler` only when Polling is enabled; hermetic + disposable proofs | SI-1 | enabling Polling; live provisioning |
| **SI-3 — scheduler runtime** | delete `ListAllEnabledBySourceSystemAsync`; the candidate source on the scheduler pool; startup posture check; leader lock; tenant hand-off; D-SI-1 implementation; outcome categories; capability truthfulness | SI-1, SI-2, **D-SI-1 approved** | `PollingEnabled = true` by default; any change to manual semantics beyond D-SI-1 |
| **SI-4 — disposable end-to-end** | two tenants, two scheduler replicas, full pipeline, every mutation probe | SI-3 | real development |
| **SI-5 — real-development cutover** | the rollout above | SI-4 + separate authorization | — |

### SI-1 — SCHEDULER DATABASE AUTHORITY (DONE + PUSHED; NOT APPLIED / NOT PROVISIONED LIVE)

*Implementation slice, 2026-10-03, on `15757e0`. Source, disposable PostgreSQL and documentation only — real
development was not contacted. **V043 is created and FROZEN in source but NOT APPLIED to real development;
`orqentra_scheduler` is NOT PROVISIONED live; no scheduler credential exists; `ListAllEnabledBySourceSystemAsync` stays
an unconditional throw; `Odoo:PollingEnabled` stays `false`; D-SI-1 stays OPEN.***

**Audit (pinned before writing).** `connectors` is owned by the migration identity, RLS ENABLED + FORCED, one policy:
V016 `tenant_isolation` — PERMISSIVE, FOR ALL, `TO PUBLIC`, USING and WITH CHECK
`organization_id = NULLIF(current_setting('app.current_organization_id', true), '')::uuid`. Runtime grants:
`orqentra_api` (its committed matrix, table-level on `connectors`), `orqentra_ingest` (table-level SELECT on
`connectors`), `orqentra_validate` (F5 column SELECT); schema `public` CREATE is not granted to runtime roles. Operator
convention: role bootstrap and role-scoped privileges are operator scripts, never Flyway; a migration that depends on a
role asserts it prerequisite-first (V042 / F2a).

**Delivered.**

| File | What it is |
|---|---|
| `infra/docker/postgres/operator/orqentra_scheduler_bootstrap.sql` | Creates `orqentra_scheduler` when absent — **LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT**, no password, no membership, no grant, owns nothing. On an existing role it REFUSES NOLOGIN, SUPERUSER, BYPASSRLS, CREATEDB, CREATEROLE, REPLICATION, any membership either way, any ownership, and any explicit privilege outside the approved surface (CONNECT on this database, USAGE on `public`, SELECT on the four columns); INHERIT is the one normalized drift. A password is tolerated and never read (SI-2 sets it). One transaction; idempotent; ends with the delimited **SCHEDULER ROLE POSTURE CONTRACT**. |
| `migrations/postgresql/V043__scheduler_enumeration_policy.sql` | **SHA-256 `bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d`, FROZEN.** `SET LOCAL lock_timeout = '5s'`; refuses a non-owner identity; embeds the bootstrap's contract byte-for-byte (absent / wrong role → refused before any object); requires RLS ENABLED + FORCED and exactly the V016 `tenant_isolation` policy; creates **`orqentra_scheduler_fleet_select ON public.connectors AS PERMISSIVE FOR SELECT TO orqentra_scheduler USING (true)`**; post-asserts its exact shape, two policies, RLS still forced. No role, grant, table, function, trigger, index or data change; no fence object. |
| `infra/docker/postgres/operator/orqentra_scheduler_grants.sql` | Requires the exact role (posture, no membership, owns nothing) and the exact V043 + V016 policies with RLS forced; then `GRANT CONNECT` (current database), `GRANT USAGE ON SCHEMA public`, `REVOKE CREATE`, `REVOKE ALL` on all tables / sequences / functions in `public`, and **`GRANT SELECT (id, organization_id, source_system, enabled) ON public.connectors`**; post-verifies the exact matrix (no table-level privilege, no other column, no write, no other relation, no sequence). Normalizing and idempotent; one transaction. |
| `scripts/test-scheduler-authority-harness.ps1` | Disposable real-PostgreSQL proof (below). |
| `SchedulerDatabaseAuthorityGuardTests` (+ four re-aimed pins) | Static guards (below). |

**Rollout order (future, SI-5):** bootstrap → Flyway V043 → grant script → (SI-2) credential.

**Disposable proof — `scripts/test-scheduler-authority-harness.ps1`: 200 / 200 checks** (labelled `postgres:16-alpine`,
no published port, per-run passwords, the committed F2a / API / ingest / validate operator scripts applied unmodified,
two organizations with Odoo enabled + disabled and Business Central enabled + disabled):
- **A** no role → Flyway REFUSES V043; still V042; no V043 history row; no policy.
- **B** V043 refuses SUPERUSER, BYPASSRLS, CREATEDB, CREATEROLE, REPLICATION, INHERIT, NOLOGIN, membership (member and
  granted), an owned table and an owned function — nothing created; the real Flyway path refuses a BYPASSRLS role;
  V043 run as `orqentra_api` (non-owner) is refused.
- **C** bootstrap: exact posture, no password, owns nothing, holds nothing; idempotent (same oid); SUPERUSER / BYPASSRLS
  / CREATEDB / CREATEROLE / REPLICATION / NOLOGIN / membership / ownership / unrelated grant drift refused with nothing
  changed; INHERIT normalized; a password tolerated. The grant script refuses before V043. Flyway applies exactly V043
  once; a second migrate applies nothing.
- **D / E** grants → exactly the four SELECT columns, CONNECT, USAGE without CREATE, no sequence; bootstrap + grants
  re-run idempotently; every runtime role's grants and posture byte-identical.
- **F** as the literal `orqentra_scheduler` LOGIN over scram: all 5 rows / 2 organizations / the disabled and Business
  Central rows, with AND without a tenant context; the future SI-3 filter (`odoo` ∧ `enabled`) yields 2; **all 30 other
  connector columns DENIED** one by one (including `configuration`, `credential_ref`, `event_type_definitions`,
  `event_type_fence_generation`); `SELECT *` DENIED; **all 29 other tables DENIED** (history, sync runs, discovery,
  audit, …); INSERT / UPDATE / DELETE / TRUNCATE on `connectors`, writes to `audit_log` and the history, `CREATE TABLE`,
  `SET ROLE orqentra_api` DENIED; nothing written.
- **G** `orqentra_api` sees exactly what it saw before V043 (no context → 0 rows; organization A → only A's three);
  `orqentra_ingest` likewise; the API cannot `SET ROLE orqentra_scheduler`; no membership exists; the validate F5 grant
  script still passes.
- **H** the policy is `r | permissive | {orqentra_scheduler} | true | no WITH CHECK`, excludes PUBLIC and every runtime
  role; two policies; RLS forced; `tenant_isolation` byte-identical to before V043.
- **I** non-vacuity: a PUBLIC policy WOULD let `orqentra_api` read all 5 rows. Policy mutations (PUBLIC, `+orqentra_api`,
  `+orqentra_validate`, removed, FOR ALL, changed USING, an extra policy, `tenant_isolation` removed, NO FORCE, RLS
  disabled) → the grant script refuses each, then passes after restore. Grant drift (table SELECT, extra column,
  `configuration`, `credential_ref`, declaration, generation, INSERT, column UPDATE, DELETE, history SELECT, audit
  SELECT, schema CREATE) → the bootstrap refuses each and the grant script normalizes each back to exact. Role drift
  after V043 (BYPASSRLS, SUPERUSER, INHERIT, membership, ownership) → the grant script refuses each.

**Static guards — `SchedulerDatabaseAuthorityGuardTests` (10):** V043 frozen at its hash and the highest migration;
exactly the one role-scoped policy and no function / SECURITY DEFINER / role / grant / revoke / table / index / trigger /
DML / RLS-disable / BYPASSRLS / fence object; the contract byte-identical to the bootstrap's; the bootstrap's exact
`CREATE ROLE`, its only `ALTER ROLE … NOINHERIT`, no password / grant / definer / policy / ownership; the grant script's
exact static grants and revokes, no secret column, BYPASSRLS, role or policy DDL; no other operator script names the
role; and SI-1 scope — the fence still throws, `OdooSchedulerService.cs` byte-identical, no runtime reference to
`orqentra_scheduler` / advisory locks / a `Scheduler` connection string, no scheduler credential tool or compose key,
`PollingEnabled` false (appsettings, options default, launcher), Odoo / Business Central capabilities unchanged, and the
ownership read still does not select `enabled` (D-SI-1 open). Re-aimed pins: `EventTypeFenceWiringGuardTests`,
`EventTypeFenceRoleBootstrapGuardTests`, `EventTypeFencePersistenceGuardTests`, `V039MigrationFreezeTests` (V043 is the
only successor of V042; no V044).

**Mutation probes — all CAUGHT, every file restored byte-identically.** 24 static probes (V043: PUBLIC policy, BYPASSRLS,
SECURITY DEFINER function, FOR ALL, table grant; bootstrap: BYPASSRLS, password, contract drift, membership; grants:
`configuration`, table-level SELECT, write, history grant, policy check removed; another operator script granting the
role; fence opened; scheduler runtime changed; `Scheduler` connection string; `PollingEnabled` true; advisory lock in
runtime; D-SI-1 implemented; Business Central Polling; a V044; a scheduler credential tool). 2 harness probes: V043 `TO
PUBLIC` → 14 harness failures (V043's own post-condition refuses it); the grant script adding `configuration` → 35
failures (its own post-verification refuses it).

**Harness pinning (V043 now needs its operator prerequisite).** The seven DISPOSABLE harnesses that migrated to "latest"
and assert a V042 world now pin `-target=042` (declaration replacement, fleet coverage, ingest fence, validate contract
RLS second stage, validate fence, validate runtime, fence persistence — including its `validate` calls); two of them
re-aim their repository check to "no V044". The five harnesses that build databases on the shared local cluster
(port 5433: connector-config migration and rehearsal, IAM RLS, ingest RLS, MFA proof) are unchanged and **refuse at V043
until the separately authorized live bootstrap (SI-5)** — the same documented precedent as V042 before E6; creating the
role on that cluster here would be live provisioning.

**Regression (all disposable; real development untouched):** scheduler authority 200; F2a role 71; V042 persistence 214;
H1d fleet coverage 32 (spec 11); F4 ingest fence 21; E1 / F5 validate grants 134; barrier + F4 → F5 23; H1c 23 (spec 18)
with **every real-PostgreSQL Tenancy suite 392 passed / 0 failed** (11 env-gated skips, as at the H1 closeout); E5 compose
runtime 76; **full API aggregate 4242 passed / 0 failed / 451 env-gated skips** (the H1 closeout's 4232 + the 10 new guards). The first aggregate run failed exactly one test — the declaration-fixture gate (`EveryFileThatSeedsAConnector_IsGated…`) correctly flagged the new harness as an unregistered connector seeder (its Business Central rows carried an Odoo type); the harness now seeds catalog-valid per-adapter declarations and is registered in `CatalogBackedFixtures` (5 rows), and both the gate and the harness (200 / 200) pass.

**D-SI-1 remains OPEN** (refusing disabled connectors at the gate is a product-wide decision); it does not block SI-1 or
SI-2 and must be resolved before SI-3. *(Superseded 2026-10-03: SI-2 is DONE — see "SI-2" below.)*

### SI-2 — scheduler credential + launcher (DONE + PUSHED, 2026-10-03; source + disposable only)

Commit `feat: add scheduler database credential tooling`. **Nothing was provisioned, applied or started in real
development:** V043 is NOT APPLIED live, `orqentra_scheduler` does NOT exist live, no scheduler credential exists
(`%USERPROFILE%\.orqentra-pg-scheduler.xml` is absent, asserted by the harness before and after), no API was restarted,
`Odoo:PollingEnabled` stays `false`, `ListAllEnabledBySourceSystemAsync` stays FENCED, and no C# code reads
`ConnectionStrings:Scheduler` (no pool, repository or leader lock — SI-3).

**Audit of the existing pattern.** Three credential tools exist: `api-db-credential.ps1` (raw DPAPI SecureString blob,
`orqentra_api`), `validate-db-credential.ps1` (CLIXML `{Role, Created, Password}`, literal role, store-first, pending
rotation, quiet session, scram proof over the container network address) and `ingest-db-credential.ps1`. The scheduler
tool follows the validate tool exactly; no shared helper changed (`lib/native-stdin.ps1`, `lib/db-target-guard.ps1`,
`lib/local-postgres-credential.ps1` are reused unmodified). File permissions: as for every other store, the boundary is
DPAPI CurrentUser in the user profile; no ACL handling is added.

**`scripts/scheduler-db-credential.ps1`** — actions `status [-IncludeDatabase]`, `load`, `provision-credential`,
`rotate-password`, `verify-role`, `verify-login`; no remove action (none of the other tools has one).
- **Role:** the literal `orqentra_scheduler`, never a parameter. **Never creates the role.**
- **Posture (required exactly by every mutating and verifying action, repaired by none):** one catalog row read with
  `has_*_privilege(role, …)` so the SAME statement runs as the owner and as the scheduler itself — LOGIN; no SUPERUSER /
  CREATEDB / CREATEROLE / REPLICATION / BYPASSRLS / INHERIT; 0 memberships either way; owns nothing (classes, schemas,
  functions, types, databases); CONNECT; USAGE not CREATE on `public`; no table-level privilege; readable columns exactly
  `enabled,id,organization_id,source_system`; no column write; no other relation; no sequence; RLS enabled + forced;
  `orqentra_scheduler_fleet_select` exactly (`r`, permissive, `{orqentra_scheduler}`, `true`, no WITH CHECK);
  `tenant_isolation` exactly (V016 expression, PUBLIC); exactly 2 policies. A V042-only database fails it.
- **provision-credential:** target guard → refuses an existing stored or pending file → refuses an absent role →
  posture → refuses a role that already has a password ("use rotate-password") → 48-character CSPRNG password →
  **stored FIRST** (DPAPI CLIXML, temp file + atomic move; failure → database untouched) → `ALTER ROLE … PASSWORD` on
  psql stdin with `log_statement = 'none'`, `log_min_error_statement = 'panic'` for that session (failure → the stored
  file is REMOVED, the role still has no password, psql output withheld) → posture again → direct-login proof.
- **Failure windows:** (A) store fails → nothing in the database; (B) the password is set but a proof fails → the tool
  FAILS and says so ("did not prove out"); the store and the database agree, the identity is not declared usable;
  (C) rotation promotion fails → the pending file holds the live password, `status` reports it, re-running
  `rotate-password` converges. There is no silent-success path. Temp files hold only the DPAPI form and are removed in
  `finally`.
- **Direct-login proof** (scram over the container network address — loopback is trusted): session = current user =
  `orqentra_scheduler`; the four-column projection readable without tenant context; DENIED: `configuration`,
  `credential_ref`, `event_type_definitions`, `event_type_fence_generation`, `health_status`, `SELECT *`, declaration
  history, `audit_log`, `organizations`, INSERT / UPDATE / DELETE on `connectors`, `CREATE` in `public`, `SET ROLE
  pg_read_all_data` (a built-in that exists on every cluster; a missing role name would prove nothing); a wrong password
  refused.
- **verify-role** (owner posture + proof) and **verify-login** (NO owner credential: posture read as the scheduler +
  proof) never mutate. **status** reports absent / ready / consistent / POSTURE DRIFT / MISMATCH (stored password does not
  authenticate, or none stored) and never mutates. A corrupt file, one written for another role or another profile is
  refused with a closed message; nothing is rewritten or regenerated; its content is never echoed.

**`scripts/run-api-local.ps1` (section 5e).** Effective polling is resolved WITHOUT new configuration semantics, in the
API's own precedence: `-DisableOdooPolling` → false; else an inherited `Odoo__PollingEnabled` (`true` / `false`, any
other value REFUSED); else `appsettings.Development.json` over `appsettings.json` (the launcher runs Development); else
false. In both modes an inherited `ConnectionStrings__Scheduler` / `ORQENTRA_PG_SCHEDULER_PASSWORD` is stripped.
**Polling off:** the tool is never invoked, the store never read, the scheduler database never contacted, no scheduler
connection exists — a missing, corrupt or stale credential cannot stop the API. **Polling on:** the tool's
`verify-login` runs in a child with no owner credential; any failure (tool missing, credential missing / corrupt /
stale / foreign, wrong database, no V043, posture drift, database unreachable) stops the launcher BEFORE the API child
exists, with no fallback identity; on success the password is loaded, the connection string
`Host;Port;Database;Username=orqentra_scheduler;Password` is assembled (never printed), set in the process environment
immediately before `dotnet` starts and removed in `finally`. `ConnectionStrings__Postgres` stays the `orqentra_api`
string. `Odoo__PollingEnabled` is exported to the child as the resolved value. `-ValidateOnly` reports presence and the
username only. New parameters: `-SchedulerCredentialStoreDir`, `-SchedulerPostgresContainer`, and two test seams
(`-SchedulerCredentialTool`, `-DotnetCommand`).

**Disposable proof — `scripts/test-scheduler-credential-harness.ps1`: 98 / 98** (labelled `postgres:16-alpine`, own
network, no published port; main database at V042 → V043; a V042-only and an empty side database; two organizations,
five connectors with catalog-valid declarations; registered in the declaration-fixture gate): refusal on V042, on the
V042-only database, with an unwritable store and with a failed ALTER (no password, no file); exact provisioning with the
role / grant / policy / RLS surface byte-identical; a second provision refused; verify-role / verify-login / status
consistent and non-mutating (verifier hash and file hash unchanged); the harness's own scram login reads 5 rows of 2
organizations and is denied 9 forbidden operations; **drift matrix (18), each refused by verify-login and restored:**
SUPERUSER, BYPASSRLS, CREATEDB, CREATEROLE, REPLICATION, INHERIT, membership, ownership, policy missing / PUBLIC / wrong
role, FORCE RLS off, RLS off, table-level SELECT, extra column, write grant, history grant, schema CREATE; a password
changed behind the store refused by verify-login / verify-role and reported by status, the store unchanged; rotation
converges and the old password is refused; interrupted promotion reported then converged; a failed post-provision proof
fails loudly; corrupt, foreign-role and API-tool cross-use refused; no temp / pending / plaintext left; `orqentra_validate`
provisioned beside it with a different password, file and tool, neither password authenticating the other role;
**launcher (stub Vault, fake `dotnet`):** Polling on + exact credential → the child holds `ConnectionStrings__Scheduler`
for `orqentra_scheduler` (SHA-256 equal to the expected string) beside the unchanged `orqentra_api` connection, no raw
password variable, polling `true`, and the calling session retains neither; refusal BEFORE the child for missing,
corrupt, stale, wrong database, V042 database, broad grant, BYPASSRLS and unreachable database; Polling off with an
unreachable database and a corrupt store → the child starts with no scheduler connection.

**Hermetic launcher tests — `scripts/test-run-api-local.ps1`: 121 / 121** (21a–21s added: polling off by default; the
spy tool never invoked; stray inherited secrets stripped and never printed; `-DisableOdooPolling` beats an inherited
`true`; an invalid value refused; polling on → `verify-login` invoked and a failure refuses the launch; the real tool
against an empty or corrupt store refuses without echoing it; a real Polling-off launch through the fake `dotnet`).

**Guards — `SchedulerDatabaseAuthorityGuardTests`: 12** (SI-1's 10, re-aimed: the scheduler scripts are exactly the
tool and the two harnesses; plus `Launcher_InjectsTheSchedulerConnection_OnlyUnderPolling_WithNoFallbackIdentity` and
`SchedulerCredential_IsNeverPrinted_Committed_OrKeptInConfiguration`). The remaining SI-1 scope guards are unchanged:
fence throws, `OdooSchedulerService.cs` byte-identical, no runtime `orqentra_scheduler` / advisory lock /
`ConnectionStrings:Scheduler`, `PollingEnabled` false, capabilities unchanged, D-SI-1 not implemented, V043 frozen, no
V044.

**Mutation probes — 21, all CAUGHT, every file restored byte-identically:**

| mutation | catching test | result |
|---|---|---|
| scheduler password printed (tool) | `SchedulerCredential_IsNeverPrinted_Committed_OrKeptInConfiguration` | CAUGHT, restored |
| scheduler password printed (launcher) | `Launcher_InjectsTheSchedulerConnection_OnlyUnderPolling_WithNoFallbackIdentity` | CAUGHT, restored |
| connection string printed | `Launcher_InjectsTheSchedulerConnection_OnlyUnderPolling_WithNoFallbackIdentity` | CAUGHT, restored |
| plaintext credential committed (store file in repo) | `SchedulerCredential_IsNeverPrinted_Committed_OrKeptInConfiguration` | CAUGHT, restored |
| plaintext credential committed (password literal) | `SchedulerCredential_IsNeverPrinted_Committed_OrKeptInConfiguration` | CAUGHT, restored |
| credential stored in `.env` | `SchedulerCredential_IsNeverPrinted_Committed_OrKeptInConfiguration` | CAUGHT, restored |
| credential stored in appsettings | `NoSchedulerConnectionString_CredentialTool_OrPollingChange` | CAUGHT, restored |
| credential imported from `.env` (launcher allowlist) | `Launcher_InjectsTheSchedulerConnection_OnlyUnderPolling_WithNoFallbackIdentity` | CAUGHT, restored |
| scheduler connection injected while Polling false | `Launcher_InjectsTheSchedulerConnection_… + test-run-api-local.ps1` | CAUGHT, restored |
| credential decrypted while Polling false | `test-run-api-local.ps1 (spy tool invoked)` | CAUGHT, restored |
| missing credential ignored while Polling true | `test-run-api-local.ps1 (launch not refused)` | CAUGHT, restored |
| fallback to API DB identity | `Launcher_InjectsTheSchedulerConnection_OnlyUnderPolling_WithNoFallbackIdentity` | CAUGHT, restored |
| scheduler credential replaces API credential | `Launcher_InjectsTheSchedulerConnection_OnlyUnderPolling_WithNoFallbackIdentity` | CAUGHT, restored |
| parent environment retains scheduler connection | `Launcher_InjectsTheSchedulerConnection_OnlyUnderPolling_WithNoFallbackIdentity` | CAUGHT, restored |
| V043 modified | `V043_IsFrozen_AndIsTheHighestMigration` | CAUGHT, restored |
| V044 added | `V043_IsFrozen_AndIsTheHighestMigration + V039MigrationFreezeTests` | CAUGHT, restored |
| enumeration fence opened | `TheCrossTenantEnumerationFence_IsStillAnUnconditionalThrow` | CAUGHT, restored |
| leader lock runtime added | `NoRuntimeCode_NamesTheSchedulerIdentity_OrHoldsALeaderLock` | CAUGHT, restored |
| D-SI-1 added | `PollingCapabilityAndDSI1_AreUnchanged` | CAUGHT, restored |
| Polling default enabled | `NoSchedulerConnectionString_CredentialTool_OrPollingChange` | CAUGHT, restored |
| Polling capability changed (Business Central) | `PollingCapabilityAndDSI1_AreUnchanged` | CAUGHT, restored |

**Regression:** scheduler credential harness 98 / 98; launcher `test-run-api-local.ps1` 121 / 121; SI-1 scheduler authority harness 200 / 200; validate credential 101 / 0; API credential 15 / 0; ingest credential 47 / 0; `test-start-local-dev.ps1` 80 / 0; scheduler guards + declaration-fixture gate + Odoo scheduler fence 80 / 0; **full API aggregate 4244 passed / 0 failed / 451 env-gated skips** (SI-1's 4242 + the 2 new guards; includes V043 freeze / shape guards, the scheduler fence, H1b, startup / configuration). The first guard run caught two real issues, both fixed: the tool's INSERT denial probe was read as a connector seeder by the declaration-fixture gate (now spelled with a quoted identifier), and the tool's `SET ROLE orqentra_api` probe proved nothing on a cluster without that role (now `pg_read_all_data`).

**Shared-5433 suites:** unchanged from SI-1 — the five harnesses that build databases on the shared local cluster
(connector-config migration and rehearsal, IAM RLS, ingest RLS, MFA proof) still refuse at V043 until the separately
authorized live bootstrap (SI-5); they were not run, and the behavior they would cover at V043 is covered by the SI-1
authority harness (200) and this harness (98). No SI-2 suite uses that cluster.

**D-SI-1 remains OPEN.** It did not block SI-2. **SI-3 — scheduler runtime wiring is BLOCKED until D-SI-1 is explicitly
approved**, and then requires separate authorization.
*(Superseded 2026-10-03: D-SI-1 is APPROVED — see below. SI-3 is NEXT, not started, and requires separate
authorization.)*

### D-SI-1 decision — disabled connector admission (APPROVED 2026-10-03; decision only, NOT IMPLEMENTED)

*(Update 2026-10-04: IMPLEMENTED by SI-3 exactly as decided below — see "SI-3".)*

Commit `docs: resolve disabled connector admission` (documentation only, on `a93a107`). No runtime, SQL, test,
configuration or migration change; V043 frozen (`bbd64487…266d`) and not applied live; no V044; real development not
contacted; enumeration FENCED; Polling DISABLED.

**Decision.** `connectors.enabled = false` is the authoritative kill-switch for NEW EMITTING connector executions: **a
disabled connector cannot begin a new emitting execution.** It applies generically — Manual and Scheduled, every adapter
on the emitting funnel (Odoo sync, Odoo backfill `rebuild_missing_events` / `force_republish` including dry run,
Business Central sync). It is not "don't schedule": no caller can override it, and no force operation exists or is
added.

**Audit — current truth (at `a93a107`).**

| Aspect | Today |
|---|---|
| Field | `connectors.enabled boolean`; `ConnectorRecord.Enabled`; exposed read-only as `enabled` on connector responses. Set only by `POST /v1/connectors/{id}/enable` / `/disable` (ConnectorManage); `DisableAsync` also sets `health_status = 'disabled'`, `EnableAsync` sets `'healthy'`. `PUT /v1/connectors/{id}` does not touch it. |
| H1b gate | `ConnectorExecutionEligibilityService` reads ONE row (`PostgresConnectorRepository.GetOwnershipRowAsync`, tenant-bound under RLS) and checks pending mutation → provider → configuration → schema → latch / revision → credential reference. **`enabled` is not selected and not checked.** |
| Manual sync | Runs for a disabled connector (Odoo and Business Central). Ingest then refuses every dispatch (F4 binding `connector_disabled` → opaque 403 → dispatcher `ProtocolFailed`). Vault and the source ARE reached first. |
| Scheduler | `OdooSchedulerService` would enumerate `enabled = true` (fenced) and call `SyncNowAsync(Scheduled)`; nothing re-checks `enabled`. A coverage refusal currently falls into its generic `catch (Exception)` as an error. |
| Backfill | `OdooBackfillService`: validate → resolve frozen plan → fail-closed `backfill_started` audit → gate. `reset_sync_state` freezes a NON-emitting plan. Disabled is not checked. |
| Business Central | Same orchestrator, same gate, no `enabled` check; no backfill; no Polling. |
| Run rows | Created only inside executors after admission: Odoo sync takes its lock, checks Vault presence, then `StartRunAsync`; Business Central `BeginRunAsync` before Vault; backfill writes no sync-run row. No run row on any refusal. |
| Health | Refusals touch no health. The health writer already absorbs every observation for a `disabled` connector (no-op). |
| Ingest | `ConnectorBindingRejection.ConnectorDisabled` (`row.enabled !== true`) → 403, checked after tenant binding and before source-system match. |
| Vocabulary | `CONNECTOR_DISABLED` is registered (`contracts/error-codes.md`, 422) and declared in `packages/shared-types`, but **no service produces it**. API execution refusals: H1b coverage → 409 `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE` (typed exception, uniform on every emitting route); state refusals keep per-route shapes (Odoo sync 200 `status: skipped` + `blocked_reason`; Business Central sync `status: failed`; backfill `InvalidOperationException` → 409 `CONFLICT` generic / 400 `BACKFILL_FAILED` legacy). There is no `CONNECTOR_NOT_READY`. |
| UI | `OdooActionRow` "Sync now" is gated only on in-flight actions, not on `enabled`; no enable / disable control is wired in the dashboard. |
| Tests | `ConnectorHealthWriterTests` / `ConnectorHealthWriterRlsTests` record the open finding; `SchedulerDatabaseAuthorityGuardTests.PollingCapabilityAndDSI1_AreUnchanged` pins that the ownership read does not select `enabled`. |

**Placement (SI-3 implements; nothing here is implemented).**
1. `GetOwnershipRowAsync` selects `c.enabled` in its existing single statement; `ConnectorOwnershipRow` carries it; the
   resolution carries it internally (like `Declaration` / `EventTypeFence`) on the eligible branch. **No second read,
   no pre-check, no cache, no scheduler-only read.**
2. In `ConnectorOperationOrchestrator.RunAsync`, inside the existing `plan.Emits` branch and BEFORE coverage:
   `if (!resolution.Enabled) throw new ConnectorDisabledException()`. Order becomes: gate (tenant-bound read → NotFound →
   state refusals) → source identity → read-only plan freeze → **disabled** → coverage → executor (lock, Vault, run row,
   source, dispatch).
3. Why after the freeze and not straight after the read: whether a run EMITS is decided by the frozen plan
   (`reset_sync_state` is `NonEmitting` within the same backfill operation), and the freeze is read-only by contract —
   no Vault, vendor, run row, claim or cursor. Why after the gate's state refusals: the gate is shared with non-emitting
   discovery and must stay unchanged; disabled is, like coverage, an emitting-plan admission fact. The invariant that
   matters — no Vault / source / dispatch / run row / health for a disabled connector — holds either way.
4. `ConnectorDisabledException` derives from `Exception`, NOT `InvalidOperationException` (the legacy backfill route's
   `catch (InvalidOperationException)` → 400 must not swallow it; the filter's generic `CONFLICT` must not either), and
   `GlobalExceptionFilter` maps it beside the coverage exception.

**Wire contract.** Manual HTTP: **409**, code **`CONNECTOR_DISABLED`** (the existing registered code — no second
equivalent code), fixed message *"This connector is disabled. Enable it before running a sync or backfill."*; no
connector state beyond "disabled". Uniform on `POST /v1/connectors/{id}/sync` (Odoo, Business Central), legacy
`POST /v1/connectors/odoo/sync-now`, and both backfill routes. 409 rather than the registry's never-produced 422 because
the request is well-formed and the connector's STATE conflicts with it — exactly the reasoning and status of the H1b
sibling `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE`, which already returns 409 uniformly from these routes; the registry
row is re-aimed in this commit. Scheduled: outcome **`SKIPPED_BY_ADMISSION`**, closed reason **`connector_disabled`**,
log only — never `SOURCE_FAILED` / `INFRASTRUCTURE_FAILED` (SI-3 also maps the coverage exception to
`SKIPPED_BY_ADMISSION` / `coverage_incomplete`, replacing today's generic error branch). Health: unchanged (no status,
no failure counter, no `last_error`). Run row: none on any path. Audit: no new action; backfill's `backfill_started`
request audit stays BEFORE admission as accepted; sync paths audit nothing, as today; one closed log line.

**Refusal precedence (deterministic).** authorization (ConnectorOperate; backfill ConnectorManage) → [backfill: mode
validation, plan resolution, `backfill_started` audit] → missing OR another tenant's connector → **404** (never
reveals "disabled") → existing state refusals in the gate's existing order with their existing shapes:
`recovery_required` → `credential_invalid` (no provider) → `unconfigured` → `schema_unsupported` → `not_verified` →
`credential_invalid` → [plan freeze; a read failure is a 500] → **409 `CONNECTOR_DISABLED`** (emitting plans only) →
409 `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE` → execution. Within the tenant `enabled` is already visible on
`GET /v1/connectors/{id}`, so the order discloses nothing new.

**Non-emitting operations while disabled (unchanged).** Test-connection: YES (desired-for-verification intent,
separate orchestrator; the recovery path before re-enable). Discovery: YES (non-emitting plan; writes only a snapshot).
Backfill `reset_sync_state`: YES (non-emitting; still ConnectorManage, audited and state-gated). Configuration /
`PUT` / declaration replacement / secret recovery: YES. Enable / disable: YES (ConnectorManage; needs no scheduler
credential or fleet authority). Reads / history / logs / health: YES. Delete: unchanged.

**Races.** Disable after enumeration → refused at that candidate's admission (Vault 0, source 0, dispatch 0, run row
0, `SKIPPED_BY_ADMISSION`). Enable after enumeration → that tick does not run it; a later tick may; no catch-up. Disable
during an ALREADY ADMITTED run → **new admissions only**; no mid-run `enabled` polling; its later dispatches are
refused by ingest (403 → `ProtocolFailed`, records not marked permanently failed) and the run finishes under the
existing status policy while the health writer absorbs its observations. Not redesigned here. Manual request while
disabled → 409. Re-enable then manual → ordinary admission.

**Unchanged by this decision.** SI-3 enumeration STILL filters `enabled = true` (fewer candidates; H1b is the race
defense, not a replacement). The advisory leader lock ignores `enabled`. Ingest keeps its own disabled-binding refusal
(F4 is not weakened). Business Central gets the generic rule and still NO scheduled Polling. Tenant binding precedes
every state-specific answer. UI: SI-3 should disable / hide "Sync now" for a disabled connector as a usability
follow-up; the backend stays authoritative and the UI is not a security prerequisite.

**SI-3 test plan.** Manual (Odoo sync, backfill rebuild / force-republish / dry run, Business Central sync; generic and
legacy routes) → 409, Vault / source / dispatch / run row / health spies 0; scheduled race on real PostgreSQL
(enumerate → disable → admit → `SKIPPED_BY_ADMISSION`); tenancy (foreign disabled = 404 = missing); precedence
(disabled + pending / unverified → state refusal; disabled + under-declared → `CONNECTOR_DISABLED`); non-emitting
operations unaffected; re-enable admits; backfill audit written first and nothing after; one ownership read per run (no
`enabled` read after admission); ingest disabled-binding tests unchanged.

**Non-vacuity plan (SI-3 mutation probes).**

| Mutation | Catching future test |
|---|---|
| `enabled` not selected by the ownership read | ownership-statement guard + manual refusal test |
| `enabled` read by a second query | single-read guard (no other execution-path statement selects `enabled`) |
| manual path ignores disabled | manual 409 test (generic + legacy) |
| scheduled path ignores disabled | scheduled-race real-PostgreSQL test |
| Vault reached before the refusal | Vault spy = 0 |
| source reached before the refusal | source-client spy = 0 |
| dispatch reached before the refusal | dispatcher spy = 0 |
| tenant binding reordered after the disabled test | foreign-disabled = 404 test |
| enumeration `enabled` filter removed | scheduler enumeration statement guard + harness |
| ingest disabled check removed | existing ingest `connector-binding` unit + integration tests |
| Business Central omitted | Business Central manual refusal test |
| backfill audit ordering broken | `backfill_started`-before-refusal test |
| active-run `enabled` polling added | one-ownership-read-per-run guard |

**Persistence.** None required: `enabled` already exists and the scheduler's four-column grant already includes it.

### SI-3 — scheduler runtime wiring (DONE + PUSHED, 2026-10-04; source + disposable only; D-SI-1 IMPLEMENTED)

Commit `feat: wire secure connector scheduler runtime`. **Nothing was provisioned, applied, enabled or started in real
development:** V043 is NOT APPLIED live (`bbd64487…266d`, frozen), `orqentra_scheduler` and its credential do NOT exist
live, `Odoo:PollingEnabled = false` in both appsettings, no live scheduler tick, no live connector run, no API restart. No
migration, no V044, no new persistence.

**Audit (before editing).** `OdooSchedulerService` enumerated through `IConnectorRepository.ListAllEnabledBySourceSystemAsync`
(an unconditional `NotSupportedException` on the RLS-bound `orqentra_api` repository) and ran candidates in parallel
(`Task.WhenAll`); the hosted service was registered unconditionally and returned immediately with polling off; readiness
covered Postgres / Vault / ClickHouse; the capabilities response reported the descriptor verbatim (Odoo always listed
`polling`); the one existing advisory lock is the organization-name `pg_advisory_xact_lock` (namespace 1_869_573_998).

**Architecture.**
- **Dedicated identity, outside the request graph.** `Connectors/Scheduling/PostgresSchedulerFleetAuthority` — an
  UNPOOLED `NpgsqlDataSource` (`ApplicationName = orqentra-scheduler`) built from `ConnectionStrings:Scheduler` by
  `OdooSchedulerService` itself, and only after it has seen `Odoo:PollingEnabled = true`. It is NOT registered in DI (a
  structural guard proves no controller, request service or repository constructor can take it, and that the container
  holds neither it nor any `NpgsqlDataSource`). The container holds only `SchedulerRuntimeStatus` — a state and a closed
  reason, no connection. The request repository approach was REJECTED: implementing the old method on
  `PostgresConnectorRepository` would have put a cross-tenant read on the request contract, so the method was DELETED.
- **Identity, fail closed, no fallback.** Refused before connecting unless the configured username is exactly
  `orqentra_scheduler` (`wrong_identity`; `not_configured` when absent). Then, on a real connection: `session_user =
  current_user = orqentra_scheduler`, the SI-1 posture statement (byte-identical to the SI-2 tool's, read as the
  scheduler itself — no owner credential at runtime) must equal `t|f|f|f|f|f|f|0|0|t|t|f|f|enabled,id,organization_id,source_system|0|0|0|t|t|t|2`,
  and the four granted columns are read for real. Startup failure → `Refused` (`posture_mismatch`, `auth_failed`,
  `unreachable`, …), no tick ever runs, Polling is not advertised, readiness reports it; the API itself keeps serving.
- **Leader lock.** `pg_try_advisory_lock(1330795859, 1)` (two-int form; 0x4F525153 "ORQS", key 1 = Odoo; distinct from
  the organization-name namespace and, being two-int, from every one-bigint key). Held on ONE scheduler connection for the
  WHOLE tick: acquire → re-prove the posture on that connection → enumerate → for each candidate, confirm via `pg_locks`
  that THIS session still holds the lock, then run it → `finally`: `pg_advisory_unlock` and physical close (unpooled, so a
  lock can never survive on a pooled connection). Not leader → `NOT_LEADER`, nothing enumerated, nothing logged as a
  failure. A lost leader connection → `INFRASTRUCTURE_FAILED` (`leadership`), no further candidate, no reacquisition.
- **Fleet read.** `SELECT c.organization_id, c.id FROM public.connectors c WHERE c.source_system = @source_system AND
  c.enabled = true ORDER BY c.organization_id, c.id`, the parameter bound ONLY from the constant `odoo`. An empty identity
  fails the whole read. A failed read is `INFRASTRUCTURE_FAILED` (`enumeration`) — never an empty fleet — with no health
  write.
- **Hand-off.** Candidates run SEQUENTIALLY (the executor already serialised per connector; sequential makes "no new
  candidate after the lock is lost or cancellation is requested" exact). Each one: a System context for exactly that
  organization (from the scheduler's own read) and connector, `ConnectorSyncTrigger.Scheduled` (minted only here; no
  controller can produce it), into `IOdooConnectorService.SyncNowAsync` → the generic orchestrator → H1b. The scheduler
  holds no secret store, eligibility service, executor, dispatcher or resolver; the privileged identity is never used for
  H1b, configuration, Vault, run rows, health, dispatch or source access.
- **Outcomes** (closed; ids, outcome and reason only in logs): `STARTED`, `SKIPPED_BY_ADMISSION` (gate state reason,
  `connector_disabled`, `coverage_incomplete`), `DISAPPEARED`, `OVERLAP`, `SOURCE_FAILED` (closed failure kind); tick:
  `NOT_RUNNING`, `NOT_LEADER`, `COMPLETED`, `INFRASTRUCTURE_FAILED`, `CANCELLED`.
- **D-SI-1.** `GetOwnershipRowAsync` selects `c.enabled` in its single statement; `ConnectorOwnershipRow.Enabled` (null =
  disabled, fail closed); the resolution carries it internally; `ConnectorOperationOrchestrator` refuses inside the
  existing `plan.Emits` branch, after the read-only freeze and before coverage — `ConnectorDisabledException` (not an
  `InvalidOperationException` / `ArgumentException`), mapped by `GlobalExceptionFilter` to 409 `CONNECTOR_DISABLED` with the
  fixed message. Precedence exactly as approved; `reset_sync_state`, discovery and test-connection unaffected; no health,
  no run row, no new audit; the backfill request audit still first.
- **Truthful Polling.** `ConnectorCapabilitiesResponse.EffectiveCapabilities(declared, pollingExecutable)` removes
  `Polling` unless `SchedulerRuntimeStatus.IsPollingExecutable(sourceSystem)` (Verified ∧ `odoo`); it never adds it, the
  descriptor is never mutated, `SupportedTransportModes` is unchanged, and Business Central never lists it.
- **Readiness.** `SchedulerReadinessProbe` (`scheduler_database_verified`) is registered ONLY with polling on; it reads
  the status (opens nothing): healthy when verified, else unhealthy with `pending` / the refusal reason.

**Proof.**
- Unit / structural: `OdooSchedulerServiceTests` (fake authority: polling-off no-touch, fail-closed initialization,
  leader / non-leader, lock held through every candidate, leadership loss, posture drift at the tick, enumeration failure,
  cancellation, trusted hand-off, outcome classification); `SchedulerRuntimeStructureTests` (fleet SQL, server-owned
  filter, lock shape, posture statement = SI-2 tool's, DI isolation, scheduler reaches only the funnel, no controller mints
  Scheduled, Business Central has no scheduler, the single `enabled` read and its position); D-SI-1 over the real chain in
  `ExecutionAdmissionCoverageTests` (Manual and Scheduled sync; rebuild / force-republish / dry run; `reset_sync_state`
  allowed; disabled + under-declared = disabled; disabled + unverified / pending = the earlier state refusal; re-enable;
  409 through the filter) and Business Central over its real API host (409, zero run / Vault / vendor / ingest / health,
  foreign 404, re-enable, discovery still allowed); capabilities endpoint (no `polling` by default; listed only while
  verified; never for Business Central).
- Disposable PostgreSQL: `scripts/test-scheduler-runtime-harness.ps1` 28 / 28 (30 / 30 with `-FullTenancy`) — F2a → V042 → scheduler bootstrap → V043 →
  committed API + scheduler grants → the SI-2 tool's `provision-credential` (temporary store), then
  `SchedulerRuntimeRlsTests` 14 / 14: the exact enabled-Odoo fleet of both tenants; `orqentra_api` still sees no fleet;
  identity / wrong identity / wrong password / unreachable / wrong database; posture drift refused at verification and at
  the leader tick (restored to exact); one leader of two authorities; two schedulers ticking concurrently (leader
  enumerates and starts every candidate with the lock visibly held; the other `NOT_LEADER` with zero work; the other leads
  after release); exception and cancellation release the lock; a terminated leader backend stops the tick; through the
  REAL H1b path, disable-after-enumeration → `SKIPPED_BY_ADMISSION` / `connector_disabled` with Vault 0, source 0, dispatch
  0, run row 0 and health unchanged, delete-after-enumeration → `DISAPPEARED`; manual sync of a disabled connector → 409
  (foreign 404, re-enable admits); the production host with polling OFF opens no scheduler session even with the real
  connection string configured, and with polling ON is verified / ready / advertises Polling, or — wrong identity, missing
  string, wrong password — refused, not ready, no Polling, manual traffic served. Every real-PostgreSQL Tenancy suite on
  the same V043 database: 406 passed / 0 failed / 11 env-gated skips.

**Mutation probes — 25, all CAUGHT, every file restored byte-identically:**

| mutation | catching test | result |
|---|---|---|
| scheduler uses API DB pool | SchedulerRuntimeStructureTests (LeaderLock…, OnlyTheSchedulerReadsTheSchedulerConnectionString) | CAUGHT, restored |
| ordinary API gets scheduler pool | SchedulerRuntimeStructureTests.TheContainer_HoldsNoSchedulerAuthority_OnlyItsVerdict | CAUGHT, restored |
| fleet query SELECT * | SchedulerRuntimeStructureTests.FleetQuery_… | CAUGHT, restored |
| enabled filter removed | FleetQuery_… + SchedulerDatabaseAuthorityGuardTests | CAUGHT, restored |
| source filter removed | FleetQuery_… + SchedulerDatabaseAuthorityGuardTests | CAUGHT, restored |
| source filter caller-controlled | FleetQuery_… (server-constant binding) | CAUGHT, restored |
| scheduler returns credential / configuration | FleetQuery_… | CAUGHT, restored |
| tenant hand-off removed | OdooSchedulerServiceTests.EachCandidate_ReEnters… + InstanceSafeContractTests | CAUGHT, restored |
| scheduler calls executor directly | OdooSchedulerServiceTests (hand-off, cancellation, leadership loss) | CAUGHT, restored |
| Scheduled trigger client-forgeable | SchedulerRuntimeStructureTests + BusinessCentralSyncApiTests | CAUGHT, restored |
| enabled omitted from the H1b read | SchedulerRuntimeStructureTests + EventTypeCoverage/Fence wiring guards + SI-1 guard | CAUGHT, restored |
| disabled check removed | ExecutionAdmissionCoverageTests (D-SI-1) + BusinessCentralSyncApiTests | CAUGHT, restored |
| disabled check after Vault | ExecutionAdmissionCoverageTests (Vault / source / run-row spies) + BC API | CAUGHT, restored |
| disabled manual path allowed | ExecutionAdmissionCoverageTests + BC API + orchestrator guards | CAUGHT, restored |
| Business Central disabled allowed | BusinessCentralSyncApiTests + orchestrator guards | CAUGHT, restored |
| reset_sync_state incorrectly blocked | ExecutionAdmissionCoverageTests.ADisabledConnector_ResetSyncState… + BC discovery | CAUGHT, restored |
| leader lock removed | SchedulerRuntimeRlsTests.OfTwoInstances_ExactlyOneLeads… (disposable PostgreSQL) | CAUGHT, restored |
| transaction-level lock substituted | SchedulerRuntimeStructureTests.LeaderLock_IsSessionLevel… | CAUGHT, restored |
| lock connection returned before the tick completes | OdooSchedulerServiceTests (lease refuses use after release; lock state recorded per candidate) | CAUGHT, restored |
| non-leader still enumerates | OdooSchedulerServiceTests.NonLeader_SkipsTheWholeTick_WithoutEnumerating | CAUGHT, restored |
| Polling false opens the scheduler DB | OdooSchedulerServiceTests.PollingOff_NeverBuildsTheAuthority… | CAUGHT, restored |
| Polling capability always advertised | ConnectorCapabilitiesEndpointTests + SchedulerRuntimeStructureTests | CAUGHT, restored |
| Business Central Polling advertised | SchedulerRuntimeStructureTests.BusinessCentral_HasNoScheduler… + SI-1 guard | CAUGHT, restored |
| V043 modified | SchedulerDatabaseAuthorityGuardTests.V043_IsFrozen… | CAUGHT, restored |
| V044 created | V043 freeze + V039MigrationFreezeTests + V042 guard | CAUGHT, restored |

Two probe findings were fixed in the tests before closure: (1) releasing the lease right after enumeration was first MISSED — the unit test asserted inside the fake funnel, where the scheduler's per-candidate isolation swallowed the assertion, and the fake lease kept answering after release; the test now records state and asserts after the tick, and the fake refuses use after release (then CAUGHT). (2) With the lock removed, the disposable concurrency test HUNG (its failing assertion left the leader blocked); it now always releases in `finally` and bounds every wait, and the probe fails cleanly.

**Regression:** full API aggregate **4272 passed / 0 failed / 465 env-gated skips** (the 14 SchedulerRuntimeRlsTests are among the skips there and run in the disposable harness); SI-3 harness 28 / 28 and 30 / 30 with `-FullTenancy` (every real-PostgreSQL Tenancy suite on V043: 406 passed / 0 failed / 11 env-gated skips — one pin re-aimed: `DeclarationReplacementRlsTests` now accepts V042 or V043); SI-2 credential harness 98 / 98; SI-1 authority harness 200 / 200; H1c declaration-replacement harness 22 / 22; H1d fleet-coverage harness 32 / 32; launcher 121 / 121; validate credential 101 / 0; API credential 15 / 0; ingest credential 47 / 0; `test-start-local-dev` 80 / 0; orqentra-ingest `src/auth` (connector binding, including the disabled-binding refusal) 250 passed / 53 skipped.

**Shared-5433 suites:** unchanged — the five harnesses that build databases on the shared local cluster still refuse at
V043 until the live bootstrap (SI-5); not run; their behaviour on a V043 database is covered by the SI-3 harness's full
Tenancy sweep (406 passed / 0 failed / 11 env-gated skips) and the SI-1 / SI-2 harnesses.

**NEXT — REQUIRES SEPARATE EXPLICIT AUTHORIZATION: SI-4 — scheduler disposable end-to-end.** SI-5 (real-development
cutover) remains BLOCKED. Polling stays disabled by default.

### SI-4 — scheduler disposable end-to-end (DONE + PUSHED, 2026-10-04; tests / harness / docs only)

**Scope.** A verification slice. It changed NO production source, SQL, grant script, launcher, credential tool,
appsettings or compose file; it adds `scripts/test-scheduler-e2e-harness.ps1`, the gated suite
`services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/SchedulerEndToEndRehearsalTests.cs` and documentation. No source
remediation was required.

**The disposable environment.** A labelled `postgres:16-alpine` container on its own network, published only on
`127.0.0.1` at an ephemeral port (5432 / 5433 refused by the harness and again by the suite), per-run owner / API secrets
that are never printed, a local stub Vault (seal-status only), no Kafka (the chosen seam — the authenticated ingest
dispatch boundary — needs none), no IAM, no Odoo, no ingest. The database is named `orqentra` deliberately: the committed
launcher verifies the scheduler login with `scheduler-db-credential.ps1 -Action verify-login` and does not forward
`-AllowNonDevDatabase` to it, so its polling path accepts exactly that name. Disposability is carried by the cluster
instead: the harness container and label, the ephemeral port, and a per-run marker (`COMMENT ON DATABASE`) that the suite
checks before it writes any fixture. The fixture owns the whole fleet: the V018 local-development seed connector the
repository baseline creates is removed with every other connector before each scenario.

**The approved order, unshortened.** F2a → Flyway V001..V042 → `orqentra_scheduler_bootstrap.sql` (posture LOGIN
NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT, no membership, owns nothing, no password) →
Flyway V043 (recorded exactly once; nothing beyond it) → `orqentra_api` + `orqentra_api_grants.sql` →
`orqentra_scheduler_grants.sql` (exactly SELECT on `connectors(enabled, id, organization_id, source_system)`; no
table-level privilege, no write, no other relation; policies exactly `orqentra_scheduler_fleet_select` + `tenant_isolation`)
→ SI-2 `provision-credential` into a temporary store (SCRAM verifier on the role), `verify-role`, `verify-login` with no
owner credential, `status -IncludeDatabase` = consistent. The operator's `%USERPROFILE%\.orqentra-pg-scheduler.xml` is
hashed before and after and never touched.

**The launcher is the configuration path.** `scripts/run-api-local.ps1` runs unmodified, twice, with synthetic fixtures
(env file, stub Vault, placeholder public key, synthetic service principal) so it never consults the operator's key,
principal or credential stores. Polling OFF: committed default, `-SchedulerCredentialStoreDir` pointing at a CORRUPT store
— the launcher never reads it and the child receives no scheduler connection. Polling ON: only the established
`Odoo__PollingEnabled=true` override; the launcher runs verify-login, loads the credential and sets
`ConnectionStrings__Scheduler` child-scoped. The "API child" (its `-DotnetCommand` seam) is the rehearsal suite, which
hosts the PRODUCTION composition in-process (`WebApplicationFactory<Program>`, the registered `OdooSchedulerService`
included) configured only from that environment. Faked: Vault (`ISecretStore`), the Odoo source (one deterministic
HTTP-shaped source per tenant, selected by the connector's own configured URL; distinct databases, keys and records), the
IAM token edge (`IIngestServiceTokenProvider`) and the ingest transport (records organization, connector, record, bearer
and fence header). Not faked: scheduler authority, leader election, enumeration, tenant hand-off, H1b, D-SI-1, run
provenance, PostgreSQL. The H1b ownership read is observed through a pass-through recorder over the production
repository, which is also the deterministic race hook.

**Deterministic ticks without a seam change.** The registered instance verifies its identity at startup and waits out its
15-second startup delay; the suite ends that loop with the instance's own `StopAsync` and drives the SAME instance with its
public `InitializeAsync` / `TickAsync`. No timer is waited on, no sleep decides an outcome, no debug endpoint exists.

**What the rehearsal proved** (polling-off 1 / 1, polling-on 12 / 12, no skips):
- Polling off: status Disabled, ready without a scheduler check, no `orqentra_scheduler` session, no leader lock, an explicit
  tick of the registered instance is `NotRunning` with no enumeration, no scheduled run, no Polling capability; manual sync
  runs end to end (`manual` run row, events dispatched).
- Polling on: Verified; `scheduler_database_verified` and every other readiness check healthy (200); Odoo `polling` for A1
  and B1, never for Business Central A3; the injected login is `scram-sha-256:orqentra_scheduler`; the API identity is
  unchanged and still sees no fleet.
- Request graph: no scope resolves any scheduler authority type; the only scheduler-namespace registration is
  `SchedulerRuntimeStatus`; no route names a scheduler or fleet; `IConnectorRepository` has no fleet method; a tenant list
  shows only that tenant.
- Two replicas, one cycle: exactly one leader; the non-leader enumerates nothing and reaches no H1b, Vault, source or
  dispatch; the leader's candidates are exactly `(A, A1)`, `(B, B1)` in order, both STARTED; ownership read → Vault →
  source → dispatch per candidate, sequentially, each under its own organization (no crossover); three authenticated,
  fenced events with distinct tenant data; run rows `A1|scheduled|success`, `B1|scheduled|success` (one per candidate
  across both replicas). At every Vault / source / dispatch contact one scheduler session existed, idle, holding the lock,
  its last statement the leadership check — the same session from A1 through B1; afterwards no lock and no session. A
  later cycle on the other replica leads, re-runs both as `scheduled` and dispatches nothing twice.
- D-SI-1 race: A1 enumerated enabled, disabled through `POST /v1/connectors/{id}/disable` before its ownership read →
  `SKIPPED_BY_ADMISSION` / `connector_disabled`; 0 Vault / source / dispatch / run rows; health unchanged after the
  operator's disable; B1 unaffected; re-enable through the same API → the next tick admits A1.
- A not-verified candidate is refused at the ordinary gate (`not_verified`) with nothing after the ownership read; a
  malicious `ForOrganization(A, B1)` / `(B, A1)` hand-off throws the ordinary not-found with no side effects (manual: 404).
- Delete-after-enumeration → DISAPPEARED, tick continues; source authentication failure → SOURCE_FAILED for that candidate
  only (`failed` scheduled run row), tick Completed; a corrupt identity row → INFRASTRUCTURE_FAILED / enumeration and a
  refused scheduler connection → INFRASTRUCTURE_FAILED / leader_lock, both with zero candidates and zero health change
  (readiness unhealthy:unreachable and no Polling until a later tick re-verifies); terminating the leader's backend
  mid-tick → INFRASTRUCTURE_FAILED / leadership, no further candidate (not even its H1b read), no lock, no session;
  cancellation → Cancelled, no new candidate, the in-flight run terminal, lock released, connection closed, a later tick
  leads, host shutdown leaves nothing behind.
- Unusable identity (wrong identity, wrong password, unreachable, missing V043 policy, wrong grants, wrong policy): Refused
  with the exact closed reason, readiness 503 with only the scheduler check unhealthy, no Polling for Odoo or Business
  Central, manual traffic served, no tick, no lock, no session of any other identity under the scheduler's name.

**Attribution from the database itself.** After the credential was provisioned the harness turns on statement logging in
the disposable cluster (`log_statement = all`, prefix with user and application). Every statement of the scheduler pool
(`application_name = orqentra-scheduler`) ran as `orqentra_scheduler` and was identity, posture, the four-column probe,
the leader lock / check / unlock or the fleet read (or a driver catalog query); none touched run history, configuration,
credentials or declarations. The H1b ownership read and the `odoo_sync_runs` inserts ran as `orqentra_api`.

**Non-vacuity.** `-MutationProbes` applies nine production mutations one at a time, rebuilds, reruns the relevant phase
and restores the bytes (SHA-256 verified): leader lock bypassed; scheduler identity replaced by the API identity; candidate
carries configuration; tenant hand-off removed; Scheduled → Manual; H1b state eligibility bypassed; D-SI-1 removed;
Polling=false still builds the identity; Polling advertised without a verified scheduler. All nine caught; 102 / 102
checks. Secret scan of every output and the database log: no owner / API / scheduler password, DPAPI payload, synthetic
Vault token / IAM secret / ClickHouse password, fixture source key or connection string.

**Regression.** SI-1 authority harness 200 / 200; SI-2 credential harness 98 / 98; launcher suite 121 / 0 (PASS); SI-3 runtime harness 30 / 30 with `-FullTenancy` (SchedulerRuntimeRlsTests 14 / 14; every real-PostgreSQL Tenancy suite — H1b, D-SI-1, Odoo sync / backfill, Business Central, RLS — 406 passed / 0 failed / 24 env-gated skips on a V043 database); full API aggregate 4272 passed / 0 failed / 478 env-gated skips (465 before + the 13 SI-4 rehearsal tests, which run only as the launcher child). The two static inventories (scheduler scripts; connector-seeding fixtures) now list the SI-4 files.

**Live state (unchanged).** Real development is at V042 with V043 NOT APPLIED; `orqentra_scheduler` and its credential are
NOT PROVISIONED live; `Odoo:PollingEnabled = false` in every checked-in file; no live tick, connector execution or API
restart. **SI-5 — scheduler real-development cutover — is NEXT and requires separate explicit authorization.**

## SI-5A — SCHEDULER REAL-DEVELOPMENT CUTOVER PREFLIGHT (READ ONLY — PASSED; NO MUTATION)

*Operational, separately authorized, 2026-10-04, at `e9c0f1a` (documentation-only record). **SI-5 is IN PROGRESS, but
nothing in real development was mutated.** V043 is NOT APPLIED; `orqentra_scheduler` and its credential are NOT LIVE;
Polling is DISABLED. **SI-5B — the cutover execution — requires separate explicit authorization.***

The first SI-5A pass returned BLOCKED — LIVE STATE DRIFT only because the API and IAM were stopped and the durable Vault
was sealed (a host / Docker restart at ~02:07 local ended the manually launched processes; every container restarted at
05:24Z). **SI-5A-R1 (operator decision) accepts API STOPPED, IAM STOPPED and Vault SEALED as the safe pre-cutover state**,
consistent with E6-P1, which passed with the API intentionally down. The last API was the pre-SI-3 F3 build (its log
carries the pre-SI-3 "Set to true and restart" wording; its Release DLL dates from the E6 launch); it is NOT to be
restored — the next API process must be the SI-3-capable build, launched with Polling=false. A minimal read-only
revalidation after the decision found no material drift.

### Accepted live facts (read only; no secret, credential, configuration, payload or fence value recorded)

- **Repository:** `e9c0f1a` = `origin/main` = remote, 0/0, clean; V042 `5eca2401…5225`, V043 `bbd64487…266d` (frozen
  bytes), no V044. `2452516..e9c0f1a` changes no executable file (tests / docs only).
- **Environment identity:** compose project `docker`; `orqentra-postgres` PostgreSQL 16.14, system identifier
  `7649818963451138082`, database `orqentra` (12 MB, host port 5433); Kafka cluster `0HiIGPWVTGef2LFn6Qw9Gg` — identical
  to E6.
- **Database:** Flyway head `042` (checksum `-525464683`, installed by `orqentra_dev`), 0 failed rows, no V043+ row; no
  `orqentra_scheduler` role, no `orqentra_scheduler_fleet_select` policy, no scheduler grant; `connectors` RLS ENABLED +
  FORCED with exactly the V016 `tenant_isolation` policy (USING and WITH CHECK both exactly what V043's precondition
  demands); `orqentra_api` NOSUPERUSER / NOBYPASSRLS, no membership; PUBLIC has no schema CREATE. Migration identity
  `orqentra_dev` = SUPERUSER + BYPASSRLS, owner of `connectors`, installer of V039–V042 — exactly V043's owner/superuser
  guard. Zero client sessions; no `orqentra_scheduler` / `orqentra-scheduler` session; no advisory lock in namespace
  1330795859. `%USERPROFILE%\.orqentra-pg-scheduler.xml` absent.
- **Fleet:** one connector — Odoo `a1b2c3d4…` in organization `…0001` (display name intentionally operator-changed; not
  drift; identity is the UUID), enabled, healthy, configuration revision 1 / 1, fence generation present. Enabled Odoo
  candidates: **1**. `odoo_sync_runs` 64 rows, 0 `scheduled` ever, none `running` (last: the E6 smoke).
- **Fresh `fleet-coverage`** (committed tool built Release from clean `e9c0f1a`, once, operator identity, the tool's
  `REPEATABLE READ READ ONLY` transaction plus a read-only session default): **exit 0, rows 1, COVERED 1**, every other
  status 0 (VALID, 24 declared, 24 producible). Connector fingerprint, run / snapshot / audit / Flyway counts identical
  before and after.
- **Services:** F4 ingest `1e4e5751…` and F5 validate `5b15aa14…` (running as `orqentra_validate`,
  `contract_database_verified` true) — the recorded E6 images; resolve, classify (`947b2aee…`), enrich, store
  (`ff49e842…`) ready; PostgreSQL / Kafka healthy. **API: stopped (accepted). IAM: stopped (accepted). Durable Vault:
  initialized + SEALED (accepted).**

### SI-5B tooling (exact; no secret ever on a command line)

| Step | Command / path |
|---|---|
| Backup (before V043) | `pg_dump -Fc` of `orqentra` inside `orqentra-postgres` as the owner → `%USERPROFILE%\orqentra-backups\orqentra-pre-v043-<UTC>.dump`, SHA-256 recorded, in-container copy removed; restore into a disposable labelled `postgres:16-alpine` (no published port) with `pg_restore --no-owner --no-privileges --exit-on-error`, proving head 042, no V043 artifact and the data fingerprint identical to live (the E6-P2A convention; 65 GB free, dumps ≈ 0.5 MB) |
| Scheduler bootstrap | `infra/docker/postgres/operator/orqentra_scheduler_bootstrap.sql` piped to `psql -U orqentra_dev -d orqentra -v ON_ERROR_STOP=1 -f -` in `orqentra-postgres` (no password; exact posture asserted afterwards) |
| V043 | `docker run --rm -e FLYWAY_PASSWORD --network host -v E:\orqentra\migrations\postgresql:/flyway/sql:ro flyway/flyway:10 -url=jdbc:postgresql://localhost:5433/orqentra -user=orqentra_dev -connectRetries=10` with `validate -ignoreMigrationPatterns=*:pending` (before), `-target=043 migrate` (once), `validate` (after, no ignore flag); `FLYWAY_PASSWORD` from `infra/docker/.env`, in memory, forwarded by name |
| Scheduler grants | `infra/docker/postgres/operator/orqentra_scheduler_grants.sql`, same invocation as the bootstrap, after V043 (it refuses before) |
| Credential | `scripts/scheduler-db-credential.ps1 -Action provision-credential` (defaults: `orqentra-postgres`, `orqentra`, `orqentra_dev`; `PGPASSWORD` for that process only; store `%USERPROFILE%\.orqentra-pg-scheduler.xml`), then `-Action verify-role`, `-Action verify-login` (no owner credential), `-Action status -IncludeDatabase` (= consistent) |
| API (both stages) | `. .\infra\docker\vault\bootstrap-local.ps1 -Action api-token`; `. .\scripts\api-db-credential.ps1 -Action load`; `.\scripts\run-api-local.ps1 -IamBaseUrl http://127.0.0.1:3101` — **never `-SkipBuild`** (the Release DLL on disk is the pre-SI-3 build); Stage 1 adds `-DisableOdooPolling`; Stage 2 exports `Odoo__PollingEnabled=true` in the launcher's shell only (the launcher then runs verify-login and sets `ConnectionStrings__Scheduler` for the child only); checked-in defaults never edited |

### SI-5B order (the invariant: NO Polling=true until V043 + grants + credential + a Polling=false SI-3 API are proven)

1. Verify the stopped pre-cutover state (identity, head 042, no scheduler artifact, API / IAM down, Vault sealed).
2. Safe pre-V043 fingerprint; backup; restore proof.
3. Scheduler bootstrap → assert exact role posture → Flyway pre-validate → `-target=043 migrate` → post-validate →
   scheduler grants → catalog checks (head 043, V043 SHA, no V044, policy exact, RLS enabled + forced, `tenant_isolation`
   intact, role attributes exact, four-column grants exact, no table-level / write grant, API tenant behavior unchanged,
   data fingerprint identical).
4. Credential: provision → verify-role → verify-login → status consistent; wrong password refused; nothing printed.
5. Operator unseals the durable Vault.
6. IAM through the normal human-confirmed path (`start-local-dev.ps1 -SkipDockerStack -SkipFrontend`).
7. API secrets / DB credential loaded; **Stage 1:** build + launch the SI-3 API with `-DisableOdooPolling`; prove
   readiness 200 without a scheduler check, the SI-3 "scheduler identity is not used" log line, no scheduler session or
   lock, an authenticated read, Odoo `polling` capability absent.
8. **Stage 2** (separately controlled): stop; relaunch with `Odoo__PollingEnabled=true`; the launcher reports
   `ENABLED (environment Odoo__PollingEnabled)` and the verified scheduler identity; `scheduler_database_verified`
   healthy; Odoo `polling` present.

**Live proof (Stage 2).** The first tick follows the 15 s startup delay, then every `Odoo:PollingIntervalMinutes` (5).
Evidence: a `pg_stat_activity` session of `orqentra_scheduler` (application `orqentra-scheduler`) and the leader lock
(namespace 1330795859, key 1) sampled during the first tick; log `ENUMERATED count=1` and `candidate STARTED` for
`a1b2c3d4…` / org `…0001`; a new `odoo_sync_runs` row with `trigger='scheduled'` (success or partial; zero new events is
a valid outcome); no `SKIPPED_BY_ADMISSION`, `INFRASTRUCTURE_FAILED` or `OVERLAP`; at most one scheduled row per interval;
no unexpected health rewrite; no session of another identity under the scheduler's name; no secret in any output. No
connector is disabled to retest D-SI-1 (SI-4 proved it); no extra replica is created; no additional manual sync is run.
Business Central has no live connector — its absent Polling is the endpoint contract.

**Rollback / stop boundaries.** Before V043: nothing to undo. After the role, before V043: the role is inert (no
password). After V043: forward-only, never down-migrated; Polling stays false. Credential failure: Polling stays false,
scheduler never starts (recover with `rotate-password`). Polling=false API failure: stop it; database changes stay inert.
Polling=true readiness failure or any scheduler problem: relaunch with `-DisableOdooPolling` — manual traffic continues,
V043 / role / credential remain provisioned but unused (revoke only if the credential is suspected exposed). Scheduled
source failure: an ordinary per-candidate SOURCE_FAILED, not a scheduler identity failure; no automatic repair. F3 / F4 /
F5, V042, the barrier artifact, `orqentra_event_type_fence` and `orqentra_validate` are untouched throughout; no ingest,
validate or Kafka operation is part of SI-5.

**NEXT — REQUIRES SEPARATE EXPLICIT AUTHORIZATION: SI-5B — SCHEDULER REAL-DEVELOPMENT CUTOVER EXECUTION.**

## SI-5B — SCHEDULER REAL-DEVELOPMENT CUTOVER EXECUTION (DONE + VERIFIED) → CONNECTOR SCHEDULER IDENTITY DONE + VERIFIED

*Operational, separately authorized, 2026-10-04, at `29bf31a` (documentation-only record). No executable source changed.*

**Live state now:** V043 APPLIED; `orqentra_scheduler` LIVE with the exact SI-1 posture and grants; its credential LIVE
and verified (`%USERPROFILE%\.orqentra-pg-scheduler.xml`); the current SI-3 API RUNNING with Polling ENABLED through the
launcher's operational override (checked-in default `Odoo:PollingEnabled = false` unchanged); `scheduler_database_verified`
healthy; IAM running; durable Vault unsealed; F3 / F4 / F5, V042, the barrier artifact, `orqentra_event_type_fence` and
`orqentra_validate` untouched.

**Sequence (each gate verified before the next).**

1. **Baseline + pre-state.** `29bf31a` = `origin/main` = remote, 0/0, clean; V042 / V043 frozen bytes, no V044; the only
   change since `2452516` is the SI-4 test harness. Live: system id `7649818963451138082`, head 042, 0 failed rows, no
   scheduler role / policy / grant / credential, 0 sessions / locks, 64 runs (0 scheduled), F4 / F5 / classify / store
   ready, API / IAM stopped, Vault sealed. A 21-component safe fingerprint (digests and counts only — configuration,
   `credential_ref`, declarations and fence values are hashed, never printed) and the raw `erp` / DLQ log-end offsets
   (185 / 632 / 183, lag 0; DLQ 0 / 0 / 226) were recorded.
2. **Backup:** `pg_dump -Fc` inside `orqentra-postgres` as the owner → `%USERPROFILE%\orqentra-backups\
   orqentra-pre-v043-20261004-090600.dump`, **575,377 bytes, SHA-256
   `542b7ddcae8743031c0e379f56d5b2d06cb4a93ba303e5a88b9712ebf731ad38`**, in-container copy removed.
3. **Restore proof:** a labelled disposable `postgres:16-alpine` with no published port, `pg_restore --no-owner
   --no-privileges --exit-on-error` exit 0; head 042, no scheduler artifact; every data component of the fingerprint
   identical to live; container removed.
4. **Bootstrap:** the committed `orqentra_scheduler_bootstrap.sql` (byte-identical to HEAD) as `orqentra_dev` — exit 0.
   Posture: LOGIN, NOSUPERUSER, NOBYPASSRLS, NOCREATEDB, NOCREATEROLE, NOREPLICATION, NOINHERIT, no membership, owns nothing,
   no password, no grant.
5. **Flyway** (OSS 10.22.0, `--network host`, `-user=orqentra_dev`, password forwarded by name from memory): `info` →
   V043 the only pending; `validate -ignoreMigrationPatterns=*:pending` → 44 validated; migrate → **"Successfully applied
   1 migration … now at version v043"** (09:07:47Z, checksum `-2097496559`, installed by `orqentra_dev`); post-`validate`
   (no ignore flag) → 44 validated. History 20 → 21 rows, 0 failed, nothing beyond 043, V042 checksum unchanged.
   *Operator note:* a single-element PowerShell `switch` in the scratch helper split `-target=043 migrate` into a bare
   `-target=043` (usage text only, no database contact) and a `migrate` without the target. With V043 the only pending
   migration and no V044 in the tree the effect was identical — exactly one migration, stopping at 043 — and it was
   verified from the history table. (The E6-P2A note recorded the same PowerShell pitfall.)
6. **Grants:** the committed `orqentra_scheduler_grants.sql` — exit 0. Exactly SELECT on `connectors(enabled, id,
   organization_id, source_system)`; no table-level grant, no write, no other relation (history, discovery, runs, audit
   all denied), no sequence, no schema CREATE; `orqentra_scheduler_fleet_select` = SELECT, permissive, TO
   `orqentra_scheduler` only, `USING (true)`, no WITH CHECK; `tenant_isolation` exact; RLS enabled + forced;
   `orqentra_api` not a member. Fingerprint: only the Flyway row and the scheduler catalog objects changed.
7. **Credential:** `scheduler-db-credential.ps1 -Action provision-credential` — stored DPAPI first, password set, posture
   re-asserted, direct SCRAM login (session = current = `orqentra_scheduler`, four-column read), 14 denials, wrong password
   refused; `verify-role`, `verify-login` (no owner credential) and `status -IncludeDatabase` = consistent. No value printed.
8. **Human gates.** The operator unsealed the durable Vault (no unseal material reached the agent) and started IAM with
   `start-local-dev.ps1 -SkipDockerStack -SkipFrontend`, typing CONFIRM at the Vault IAM-token prompt. That script also
   launched an API from HEAD with Polling off by committed default; it was stopped by name / port so Stage 1 could run with
   the explicit flag.
9. **Stage 1 (Polling false):** `api-token` + `api-db-credential -Action load` + `run-api-local.ps1 -IamBaseUrl
   http://127.0.0.1:3101 -DisableOdooPolling`, built Release from HEAD (never `-SkipBuild`). The launcher printed `Odoo
   polling: disabled (-DisableOdooPolling); the scheduler credential is not used`; the API logged the SI-3 wording `The
   scheduler identity is not used`. Readiness 200 with postgres / vault / clickhouse only; no scheduler session, lock,
   enumeration, tick or run; the API identity still sees 0 connectors without tenant context. An operator-run read-only
   check (password at a hidden prompt, no token printed): org A list → only `a1b2c3d4…`; capabilities `backfill,
   discovery, incremental_sync, sync, test_connection` (**no polling**); foreign connector 404 (read and capabilities);
   anonymous 401.
10. **Stage 2 (Polling true):** the Stage-1 API stopped by name / port (IAM, Vault, pipeline untouched); relaunched with
    `Odoo__PollingEnabled=true` in the launcher's process environment only. The launcher printed `Odoo polling: ENABLED
    (environment Odoo__PollingEnabled)` and `Scheduler database identity: orqentra_scheduler (verified; password supplied
    from its DPAPI store)`; the API logged `Odoo scheduler identity verified (orqentra_scheduler, exact SI-1 posture)` and
    `interval=00:05:00`. Readiness 200 including `scheduler_database_verified=healthy`; capabilities now include
    **`polling`** (and still `sync`); foreign 404; anonymous 401.
11. **First scheduled tick** (observed by a read-only sampler, every ~0.4 s): the startup verification session (pid 11990)
    then the tick's session (pid 12252, `orqentra_scheduler` / `orqentra-scheduler`) holding advisory lock (1330795859, 1)
    from 09:29:54.8Z — before the run began — through 09:30:07.0Z, idle on the leadership-check statement while the API
    identity ran the tenant work; gone at 09:30:07.5Z with the session closed. One lock holder, no session of another
    identity under the scheduler's name. Log: `ENUMERATED count=1`; `candidate STARTED connector_id=a1b2c3d4… org=…0001
    reason=success`. Run `e92f4d64-06d7-4fe3-ba3b-85807cd0ab58`: **trigger `scheduled`, status `success`, 52 fetched / 0
    dispatched / 52 duplicates / 0 failed**, no error — legitimate deduplication (the same 52 records E6 already
    delivered). Raw `erp` and DLQ offsets unchanged; ingest received no `POST /v1/events` and logged no 409 or error; no
    SKIPPED_BY_ADMISSION, INFRASTRUCTURE_FAILED, OVERLAP or CONNECTOR_DISABLED; connector health unchanged.
12. **Post-cutover:** head 043, no V044, V043 SHA exact; role / policy / four-column grants exact; RLS enabled + forced;
    `tenant_isolation` intact; API no fleet view; credential status consistent; fresh `fleet-coverage` (Release build of the
    committed tool) **exit 0, rows 1, COVERED 1**. Fingerprint versus pre-cutover: changed only the Flyway row, the
    scheduler catalog objects, sync timestamps, +1 scheduled run, +14 per-model run rows and normal model sync state (synced
    records unchanged at 114), +1 login audit row and session. Unchanged: connector identity / configuration / enabled /
    declaration / fence / history, organizations (the operator-renamed `…0001` display name is accepted), discovery
    snapshots, runtime mappings, health, other runtime roles and grants. F4 / F5 (`contract_database_verified`) / classify /
    store ready; IAM 200. Secret scan of the API log and every capture: clean.

**Later tick (not waited for, reported transparently):** the next interval's tick ran naturally at 09:35:07Z (≈ 5 min
after the first) — `ENUMERATED count=1`, STARTED, a second `scheduled` / `success` run (52 fetched / 0 dispatched); one run
per interval, no overlap, no session left open.

**Operating the scheduler now.** Polling is an operational setting of the running API, not a checked-in default. Emergency
disable: stop the API and relaunch with `-DisableOdooPolling` — manual sync stays available, V043 stays applied (never
down-migrated), the role and credential stay provisioned but unused (revoke only on suspected credential exposure). A
restart that should keep polling must export `Odoo__PollingEnabled=true` in the launcher's shell again; `start-local-dev`
alone starts the API with Polling off.

**CONNECTOR SCHEDULER IDENTITY — DONE + VERIFIED.** Next existing roadmap entry: the Add Connector frontend workflow —
NOT STARTED (not approved).

## Add Connector frontend workflow — CURRENT-STATE AUDIT + UX / SECURITY DESIGN (DESIGN COMPLETE; IMPLEMENTATION NOT STARTED)

*Audit / design / documentation only, 2026-10-04, at `e234d7e`. No frontend, backend, contract, migration or live change.
Connector Scheduler Identity stays DONE + VERIFIED; V043 is live and frozen; V044 is absent; live Odoo Polling stays
enabled operationally with checked-in defaults false. None of that is part of this frontier.*

### 1. Why Add Connector is disabled (from current source — the historical "reason UNKNOWN" is closed)

`apps/web-dashboard/src/pages/ConnectorsPage.tsx`, toolbar of `ConnectorsPage`:

```tsx
{canManage && (
  <Tooltip content="Connector setup coming soon" relationship="description">
    <Button appearance="primary" icon={<AddRegular />} disabled>Add Connector</Button>
  </Tooltip>
)}
```

- **Disabled expression:** the literal `disabled` attribute — unconditional. **Handler:** none (no `onClick`). **Dialog /
  routing state:** none. **Feature flag:** none.
- **Permission gate:** rendered only when `useConnectorPermissions().canManage` (role `admin`;
  `auth/connectorPermissions.ts`, UX only — the API is the boundary).
- **Cause:** a **deliberately hard-disabled placeholder** (its own comment: "the feature is still unbuilt"), behind a
  permission gate. The empty state says the same ("Connector setup is coming soon"). The user-observed disabled state is
  reproduced from source; nothing is stale or broken.

### 2. Current frontend inventory (what can be reused)

| Piece | Source | Reuse |
|---|---|---|
| Connector page / rows | `pages/ConnectorsPage.tsx` (Fluent v9 `Table`, rows keyed by `connector_id`, name shown as `formatSourceSystem(source_system)` + `v{version}`, short id cell) | entry point; unchanged layout |
| Adapter-component registry (D6) | `connectors/adapterRegistry.ts` (`resolveAdapterComponents(registry, sourceSystem)`, own-property lookup, frozen empty fallback) + `connectors/connectorAdapters.ts` (`{ odoo: { actionRow: OdooActionRow } }`) | same lookup discipline; NOT for registration forms (see §8) |
| Generic configuration | `components/ConnectorConfigurationPanel.tsx` (Fluent `Dialog`; schema-driven from `GET …/configuration/schema`; values + write-only secrets in ONE `PUT …/configuration` with `If-Match`; `type=password`, `autocomplete=new-password`; plaintext dropped on save and on close; never in storage / URL / log / toast) | **the configuration + secret step, unchanged** |
| Execution API | `services/connectorExecutionApi.ts` (connector-id addressed `test-connection`, `discovery`, `sync`, `backfill`) | verification + discovery steps |
| Odoo actions | `components/OdooActionRow.tsx` (Test / Discovery / Sync gated by `canOperate`; Rebuild drawer by `canManage`) | unchanged |
| Data / state | `hooks/useConnectors.ts` (plain `useState` / `useEffect`, `reload`); no query library | add a sibling hook; no new framework |
| Tests | Vitest + Testing Library under `src/__tests__/` | same |

**Two audit findings that shape the design.** (a) The frontend never calls `GET /v1/connectors/{id}/capabilities`;
action availability is decided by which adapter row is registered. (b) **Business Central has no action row**: it gets
only the generic configuration dialog, so a BC connector has no Test Connection / Discovery / Sync control in the UI even
though the connector-id execution routes support it.

### 3. Backend contract (current source)

- **`POST /v1/connectors`** — `ConnectorManage` (admin). Request `RegisterConnectorRequest`: `connector_type`
  (allowed `erp|collaboration|it_infrastructure|industrial`), `source_system` (≥1 char), `auth_method`
  (`oauth2|api_key|basic|mtls|saml`), `credential_ref` (**must be absent** — server-derived), `transport_mode`
  (`polling|webhook|grpc_stream`), `polling_interval_sec` (required for polling), `event_type_definitions` (required),
  `ues_mapping`, `retry_policy`, `rate_limit_policy`, `version` (all required), optional `backfill_supported`,
  `incremental_sync_supported`, `data_retention_policy`, `sync_log_retention_days`. Response 201 `ConnectorResponse`
  (`connector_id`, `organization_id`, the stored fields, `enabled`, timestamps, `health`).
- **Server-owned:** `connector_id` (new GUID), `organization_id` (from the validated token — never the body),
  `credential_ref` (`CredentialReference.Create(environment, org, connector)`), `enabled = true`, timestamps.
- **Server validation (`ConnectorService.RegisterAsync`):** exact, case-sensitive `source_system` with a registered
  adapter; `connector_type` equals the adapter's; `auth_method` / `transport_mode` within the adapter's sets when the
  descriptor declares them; `backfill_supported` / `incremental_sync_supported` may be true only with the capability; no
  reserved (server-owned) `ues_mapping` keys; polling interval present for polling; declarations non-empty, each a
  declarable type of the adapter, and every required type present.
- **No idempotency key** (each POST mints a new GUID); **no `DELETE /v1/connectors/{id}`**.
- **Multiple instances:** allowed — V038 forbids a unique `(organization_id, source_system)` key.
- **Configuration + secrets:** `GET …/configuration/schema` (Read), `GET …/configuration` (Manage, ETag),
  `PUT …/configuration` (Manage, `If-Match` required; 412 / 428 stale, 422 field errors; secrets `retain|set|clear`,
  write-only). The schema exists only for an existing connector.
- **Verification:** `POST …/test-connection` (Operate) certifies the CURRENT configuration revision on success; a failure
  certifies and erases nothing. Discovery / Sync (Operate), Backfill (Manage) are refused until verified.
- **Declarations after creation:** `PUT /v1/connectors/{id}` (Manage; a full rewrite of 14 fields, all returned by
  `GET /v1/connectors/{id}`) replaces the declaration under the H1c guard (409 when it under-covers the current plan, 409
  on a lost-update race). Discovery returns the server-computed next-run coverage with `missing_event_types`.
- **Capabilities:** `GET …/capabilities` — Odoo `test_connection, discovery, sync, incremental_sync, backfill` (+
  `polling` only while the scheduler is verified); Business Central `test_connection, discovery, sync,
  incremental_sync`, never `backfill` or `polling` (its `polling` TRANSPORT is pull metadata, not executable Polling).

### 4. Catalog truth and the backend gap

Implemented adapters are exactly `odoo` and `dynamics365_business_central`. Their descriptors carry everything a
registration needs — `connector_type` (`erp` for both), capabilities, BC `SupportedAuthMethods = {oauth2}` and
`SupportedTransportModes = {polling}`, BC required = declarable = its two families, Odoo's 32-type declarable catalog
with no required minimum — **but no endpoint exposes any of it before a connector exists.** Odoo's descriptor also leaves
auth / transport unconstrained (the server accepts any DTO-allowed value), and the technical fields `retry_policy`,
`rate_limit_policy`, `ues_mapping` and `version` have no server default. A frontend would have to hard-code all of that —
a second, drifting truth engine, and for Odoo it could not even present truthful choices.

**Decision: ADD CONNECTOR FRONTEND REQUIRES A NAMED BACKEND PREREQUISITE — AC-0, the connector registration catalog.**
Smallest contract (read only, no migration, no secret, no tenant data):

`GET /v1/connector-types` (Read or Manage) → for each REGISTERED adapter only:
`source_system`, `display_name`, `connector_type`, `capabilities` (descriptor), `auth_methods` and `transport_modes`
(the exact values a new registration may use — Odoo's descriptor gains its truthful `{api_key}` / `{polling}` sets,
which the one live connector already satisfies), `default_polling_interval_sec`, `declarable_event_types` (identifier,
default category / subcategory / severity), `required_event_types`, `initial_event_type_definitions` (server-derived: BC
= its required set; Odoo = the producible set of the no-snapshot fallback plan, i.e. what the first sync can emit), and a
server-built `registration_defaults` for `retry_policy`, `rate_limit_policy`, `ues_mapping` (empty) and `version`.
`POST /v1/connectors` stays unchanged and authoritative; the catalog only stops the UI offering impossible input. A
separately authorized AC-0 slice designs and tests it (descriptor-driven, contract tests that every catalog entry
registers successfully and that no unregistered adapter ever appears).

### 5. Workflow (the order the backend actually supports)

1. **Entry** — admin (`canManage`) clicks Add Connector → a Fluent `Dialog` (same pattern as configuration).
2. **Choose type** — options come ONLY from `GET /v1/connector-types` (AC-0); unknown or empty → no option, explained.
3. **Review registration** — no free-form technical fields: auth and transport shown from the catalog (a single value is
   shown, not chosen); polling interval defaulted; the event-type declaration pre-selected from
   `initial_event_type_definitions`, adjustable only within `declarable_event_types` (checkboxes, never free text; BC's
   required set locked). **Create** → `POST /v1/connectors` with `organization_id` and `credential_ref` absent.
   *First persistent mutation.* The connector exists, `enabled = true`, unconfigured.
4. **Configure** — the existing `ConnectorConfigurationPanel` content for the new `connector_id` (schema-driven fields
   and write-only secrets in one `PUT …/configuration`). *Second persistent mutation* (values + Vault secrets together).
5. **Verify** — `POST …/test-connection` (Operate). Success → verified; failure → the server-safe message; edit and retry.
6. **Discover (optional, recommended for Odoo)** — `POST …/discovery`. If the next-run coverage reports
   `missing_event_types`, offer "Declare these event types" (catalog members only) through the guarded
   `PUT /v1/connectors/{id}`; never auto-declare silently.
7. **Done** — the connector row (keyed by `connector_id`) with capability-driven actions.

Enablement is automatic at creation and nothing runs before verification: H1b refuses an unconfigured / unverified
connector. With live Polling an enabled, unverified Odoo connector is enumerated and logged `SKIPPED_BY_ADMISSION` until
verified — safe and expected; the wizard says so in one line and does not disable it.

### 6. Partial creation and cancel (no fake rollback — there is no delete contract)

| Situation | Semantics |
|---|---|
| Cancel before Create | close; nothing persisted; nothing to clean |
| Create fails | stay on step 3; server validation messages inline; nothing persisted |
| Create OK, configuration PUT fails | the connector EXISTS (unconfigured): the wizard says so, keeps its `connector_id`, offers Retry; closing leaves a listed connector whose configuration dialog finishes the job |
| Configuration OK, Test fails | configuration and secrets are saved but unverified; retry Test or edit; closing leaves it "needs verification" |
| Browser closes midway | the row is persisted and recoverable from the list (configuration dialog + Test); the UI never claims a rollback |
| Secret write fails inside the PUT | the server applies values + secrets as one guarded operation (pending-mutation fence / recovery for an uncertain Vault write); the UI shows the server state (`secrets_status`, `recovery_required`) and never re-sends the plaintext automatically |

A connector-level "Remove" needs a backend delete contract that does not exist; it is a later, separately designed
backend item, not part of Add Connector.

### 7. Secrets, identity, tenancy, permissions

- **Secrets:** entered only in the configuration step (password inputs, `autocomplete=new-password`), sent once in the
  `PUT` body, dropped from memory on success and on close; never in `localStorage` / `sessionStorage` / URL / query
  string / log / analytics / error text; never re-shown (status only: configured / not configured). Never sent to
  `POST /v1/connectors`. **`credential_ref` is never user-controlled** (the server refuses it); there is no Vault-path
  field. Odoo (`api_key`) and BC (`client_secret`) use this same generic path — BC needs no new secret workflow.
- **Identity:** `connector_id` is the identity, the React key and any cache key; `source_system` is a catalog lookup only
  (never a module path, never `eval`, never a component registration from a server string); the organization comes only
  from the authenticated context — no organization field or selector. There is no connector display-name field today, so
  same-source instances are told apart by the short id (an optional future backend label, not required here).
- **Permissions:** Add Connector, Create, Configure / secrets → `canManage` (admin) and API `ConnectorManage`; Test /
  Discovery → `canOperate` and `ConnectorOperate`; Backfill → `canManage`. Hiding is UX; a 403 is still handled.

### 8. Components and capabilities

- Registration-form needs are uniform across both adapters (catalog-driven), so the wizard is ONE generic component; no
  per-adapter registration component and no D6 registry entry is needed. If one is ever needed it goes in a SEPARATE,
  typed, statically-imported registry with the same own-property lookup and empty fallback — never a dynamic path.
- **Capability-driven actions:** the post-creation surface reads `GET …/capabilities`. A small generic action row
  (Test Connection, Discovery, Sync — shown only when the capability is present and the role allows) closes the BC gap;
  the Odoo row stays as is. Backfill is shown only with `backfill`; Polling is informational and only with `polling`.
  `transport_mode` is never read as a capability.

### 9. Errors, retry, accessibility

- **Errors:** 400 / 422 validation → stay on the step, field and summary messages from the server; 401 → the existing
  session flow; 403 → "not permitted", close; 404 → the connector vanished, close and reload; 409 (configuration
  conflict, declaration coverage / lost-update, `CONNECTOR_DISABLED`) → stay, explain, reload state; 412 / 428 → reload
  configuration (existing panel behaviour); 422 `CONNECTOR_OPERATION_NOT_SUPPORTED` → hide that action; 503
  `SECRET_STORE_UNAVAILABLE` → stay, retry later, plaintext already dropped; network failure → stay; after a failed
  Create of unknown outcome, reload the list before allowing another Create (§ double submit).
- **Double submit:** every mutating button is disabled while its request is in flight; Create is single-flight per
  dialog and is not auto-retried. POST has no idempotency key, so an ambiguous failure (timeout / network) shows "it may
  have been created — check the list" and reloads; a backend idempotency key is a recorded optional dependency, not a
  blocker.
- **Accessibility / responsive:** Fluent v9 `Dialog` (focus trap, Esc, focus returns to Add Connector), a visible step
  title and progress text, labelled inputs with `aria-describedby` errors, `role="alert"` summaries, `Spinner` with text
  while busy, keyboard-only completion; desktop and tablet widths per docs/07, no page redesign.

### 10. Implementation slices (each separately authorized)

| Slice | Scope | Prerequisites | Forbidden |
|---|---|---|---|
| **AC-0** registration catalog (backend) | read-only `GET /v1/connector-types` from descriptors; Odoo truthful auth / transport sets; server registration defaults and initial declaration; contract tests | — | migration, POST change, new adapter, secrets |
| **AF-1** entry + type choice | enable the button for `canManage`; dialog shell; catalog-driven type list; tests + probes | AC-0 | registration, secrets |
| **AF-2** registration + configuration | review step, exact POST, configuration step reusing the panel content, partial-state handling | AF-1 | client rollback, credential_ref, free-text event types |
| **AF-3** verification + discovery + declaration | Test, Discovery, next-run coverage → guarded declaration update | AF-2 | auto-declaration, sync / backfill from the wizard |
| **AF-4** capability-driven generic actions | capabilities-endpoint action row (closes the BC gap); Odoo row unchanged | AF-3 | BC Backfill / Polling |
| **AF-5** accessibility / browser / regression closeout | keyboard, focus, widths, full suite, mutation probes | AF-4 | — |

### AC-0 — connector registration catalog (DONE + PUSHED, 2026-10-04)

*Backend prerequisite of the Add Connector workflow. No frontend, migration, POST / PUT, secret, configuration, scheduler or
live change. Connector Scheduler Identity stays DONE + VERIFIED; V043 live + frozen; V044 absent; live Odoo Polling
operational with checked-in defaults false.*

**The compatibility gate.** Odoo's descriptor leaves `SupportedAuthMethods` / `SupportedTransportModes` unset, and an unset set
ACCEPTS any value (`ConnectorAdapterDescriptor.Accepts`). `ConnectorService.AssertConsistentWithAdapter` reads those sets on BOTH
`RegisterAsync` and `UpdateAsync`, so populating them to advertise `api_key` / `polling` would have tightened registration and
update. They were left untouched. Instead each descriptor gained a catalog-only `RegistrationProfile`
(`Connectors/Framework/ConnectorRegistrationProfile.cs`) that validation never reads (a structure guard pins that
`ConnectorService.cs` does not reference it). `ConnectorRegistrationProfile.AssertConsistentWith(descriptor)` proves every
offered value IS accepted (auth / transport accepted by the descriptor, a polling transport carries a positive default
interval, the initial declaration is declarable and contains every required type) — an inconsistent profile is refused, never
served. A 16-case `POST /v1/connectors` snapshot (`ConnectorRegistrationCompatibilityTests`, valid and invalid Odoo / BC cases
including the deliberately permissive Odoo `oauth2` and `webhook` acceptances, unknown / non-canonical sources and same-source
multiplicity) was captured on the unchanged code and passes identically after AC-0.

**The endpoint.** `GET /v1/connector-types` (`Controllers/ConnectorTypesController.cs`, `ConnectorManage`) →
`ConnectorTypeCatalog` (scoped) over `IConnectorAdapterResolver.RegisteredIdentities` (ordinal) + `TryResolve`, skipping an
adapter without a profile. Each `ConnectorTypeResponse`: `source_system`, `display_name` (presentation only), `connector_type`,
`capabilities` (the TYPE's descriptor capabilities through the existing capability-name mapping — per-connector executability,
including the runtime-gated `polling`, stays on `GET /v1/connectors/{id}/capabilities`), `auth_methods`, `transport_modes`,
`default_polling_interval_sec`, `declarable_event_types` / `initial_event_type_definitions` (the registration wire model
`EventTypeDefinition`, with the server catalog's own defaults), `required_event_types`, and `registration_defaults`
(`retry_policy`, `rate_limit_policy`, `ues_mapping` = `{}`, `version`, and the fixed `backfill_supported` /
`incremental_sync_supported` from capabilities). All lists ordinal. No connector / organization id, credential reference,
Vault path, configuration, secret, health, discovery, sync, fence or scheduler data; no database, Vault, source, Kafka or
scheduler access; nothing varies by tenant.

**Production entries.**

| | Odoo | Microsoft Dynamics 365 Business Central |
|---|---|---|
| `source_system` | `odoo` | `dynamics365_business_central` |
| `connector_type` | `erp` | `erp` |
| auth / transport offered | `api_key` / `polling` (catalog only; POST still accepts any allowed value) | `oauth2` / `polling` (pull transport metadata) |
| capabilities | backfill, discovery, incremental_sync, polling, sync, test_connection | discovery, incremental_sync, sync, test_connection — no backfill, no polling |
| default polling interval | 300 | 300 |
| declarable / required / initial | 32 / 0 / 3 | 2 / 2 / 2 |
| version default | `17.0` | `v2.0` |
| backfill / incremental flags | true / true | false / true |

**Odoo initial declaration — computed, not listed.** A new connector has no discovery snapshot, so its first normal sync
freezes `OdooSyncPlan.FromSnapshot(null)` (the `sale.order` fallback) and H1 admission requires that plan's producible set.
The profile takes exactly `OdooProducibleEventTypes.ForFrozenPlan(that plan).Producible` (startup fails closed if it were
undeterminable): `sale_order_cancelled`, `sale_order_confirmed`, `sale_order_created` — the narrowest declaration the first
execution cannot find under-declared. Discovery may widen the plan; its next-run coverage report names what to add (AF-3).

**Registration defaults.** `ConnectorRegistrationDefaults` is the one source: retry 3 / exponential / `orqentra.dlq.pipeline`,
rate limit 60 per minute / burst 10, empty `ues_mapping`. `retry_policy` and `rate_limit_policy` are stored and echoed but have
no runtime consumer today, so these are valid, conventional, inert values. Every catalog entry registers through the real POST
(round-trip test).

**Tests.** `ConnectorTypeCatalogTests` (auth 401 / 403 ×4 / 200; exact entries and order; Odoo and BC metadata; initial
declaration = first-plan producible set with server defaults; safe shape; round trip; zero repository change and zero Vault /
Odoo / outbound-HTTP calls through tripwires), `ConnectorTypeCatalogStructureTests` (no adapter or event-type literal, no
normalization or dynamic loading in the catalog path; validation never reads the profile; Odoo descriptor acceptance unchanged;
profiles consistent; an inconsistent profile refused), `ProductionCompositionTests.TheRegistrationCatalog_IsExactlyTheProductionAdapters`
(the real `AddOrqentraApiServices` graph), `ConnectorRegistrationCompatibilityTests` (16). The H1 wiring guard's
`ForFrozenPlan` allowlist gained the adapter file (a once-per-process static initializer, never per record). 19 / 19 mutation
probes caught and restored byte-identically. Aggregate 4308 passed / 0 failed / 478 env-gated skips.

**NEXT — REQUIRES SEPARATE EXPLICIT AUTHORIZATION: AF-1 — Add Connector entry + type choice.**

### AF-1 — Add Connector entry + type choice (DONE + PUSHED, 2026-10-04; frontend only)

*No backend production, contract, migration, scheduler or live change. Connector Scheduler Identity stays DONE + VERIFIED;
V043 live + frozen; V044 absent; live Odoo Polling operational with checked-in defaults false.*

- **Entry:** `ConnectorsPage.tsx` renders `<AddConnectorDialog />` only for `canManage` (admin); the hard-disabled
  placeholder, its "Connector setup coming soon" tooltip and the empty state's "coming soon" text are gone (the empty state
  now points an admin at Add Connector and tells other roles connectors appear once an administrator adds them).
  manager / executive / analyst / employee still get NO control.
- **Catalog client:** `services/connectorTypesApi.ts` → `fetchConnectorTypes()` = the shared `apiGet` of
  `/v1/connector-types` (bearer token, single-flight refresh, envelope unwrap, `ApiError(status)`); `types/connectorType.ts`
  mirrors the AC-0 DTOs exactly — pinned by the backend test `ConnectorTypeFrontendContractTests`, which compares the TS
  interface fields with the DTOs' JSON names.
- **Dialog:** `components/AddConnectorDialog.tsx` — Fluent v9 `Dialog` with `DialogTrigger` on the entry button and on
  Close (Fluent's focus trap, Esc, focus return). Title "Add Connector", description "Choose the system you want to
  connect." The catalog is requested when the dialog opens (one request per open; a stale response after close or a newer
  attempt is ignored), then: `Spinner` in a `role="status"` region; an empty catalog → "No connector types are currently
  available."; 403 → the shared not-permitted message, no retry; any other failure → a generic `role="alert"` message with
  Retry (one click = one GET). A `RadioGroup` offers every returned entry in response order, labelled by `display_name`
  with a `connector_type` badge; `source_system` is the option value and list key (a TYPE identity only). The selection
  lives in component state and is cleared on close. There is no create / continue / save action, no input other than the
  radios, and no event-type, capability or configuration control.
- **Unchanged:** the connector table (rows keyed by `connector_id`), configuration dialog, Odoo action row, Business
  Central's generic experience, and every execution action.
- **Tests:** `AddConnectorDialog.test.tsx` (opening, keyboard, no duplicate dialog / request, exact entries and order,
  unknown type, single selection, keyboard selection, close clears, loading / empty / error / retry / 403 / 401, Esc and
  keyboard Close with focus return, late response after close, no text / password / checkbox / combobox / organization
  control, no storage writes, source guard against registration / configuration / dynamic import / storage / adapter
  literals); `connectorTypesApi.test.ts`; page tests (entry enabled for admin, empty-state copy, page-level open, two
  same-source connectors as two rows keyed by `connector_id`); roles tests (admin enabled, four roles absent). 16 / 16
  mutation probes caught. Fluent dialog focus ENTRY is asserted structurally in jsdom (focus trap engaged) and is part of the AF-5 real-browser closeout; focus RETURN is asserted directly. `GlobalSearch.test.tsx` hangs at clean HEAD too (pre-existing, unrelated to AF-1).

**NEXT — REQUIRES SEPARATE EXPLICIT AUTHORIZATION: AF-2 — Add Connector registration + configuration.**

### AF-2 — Add Connector registration + configuration (DONE + PUSHED, 2026-10-04; frontend only)

*No backend production, contract, migration, scheduler or live change: POST /v1/connectors, RegisterConnectorRequest,
registration validation, the AC-0 catalog, the configuration API, Vault contracts and permissions are untouched. Connector
Scheduler Identity stays DONE + VERIFIED; V043 live + frozen; V044 absent; live Odoo Polling operational with checked-in
defaults false.*

- **Flow:** `components/AddConnectorDialog.tsx` — TYPE (AF-1, unchanged guarantees) → **Next** → REVIEW → **Create** →
  CONFIGURE. Before Create nothing persists; Back and Close are free.
- **Review (the selected catalog entry is the only source):** connector type and `display_name` (type description only — no
  instance name is invented); auth / transport: exactly one offered value is shown as "set by the platform", several require a
  labelled radio choice among the offered values, none refuses the entry; polling interval: the catalog's
  `default_polling_interval_sec`, shown read-only and sent only with the `polling` transport (registration metadata, not the
  executable Polling capability); version / backfill / incremental sync shown from `registration_defaults`; retry and rate
  limits sent as the catalog's objects ("Platform defaults"); event types: a fieldset of checkboxes — `initial_event_type_definitions`
  (and every `required_event_types` entry) checked + disabled with a visible "(included by default)" / "(required)" label,
  the other declarable types unchecked and explicitly addable; no free-text, JSON, organization or credential input.
- **Request:** `connectors/connectorRegistration.ts` builds the body field by field from the entry (never a spread of it):
  `connector_type, source_system, auth_method, transport_mode, polling_interval_sec?, event_type_definitions` (the catalog's
  own definition objects), `ues_mapping, retry_policy, rate_limit_policy, version, backfill_supported,
  incremental_sync_supported`. Never `credential_ref`, `organization_id`, `connector_id`, `enabled`, health or timestamps.
  `types/connectorRegistration.ts` is pinned by `ConnectorRegistrationFrontendContractTests` (⊆ the DTO, every `[Required]`
  field present, no `credential_ref`). An inconsistent entry (no auth / transport, a required type it does not describe,
  polling without an interval, an empty declaration) is refused in the review, not repaired.
- **Create:** `services/connectorRegistrationApi.ts` → `registerConnector()` — one `apiFetch` POST, no retry in the module
  (the shared transport's single resend after a 401 is the only resend; a 401 is answered before the handler runs).
  Outcomes: created (201 with a `connector_id`); refused (4xx except 408 — nothing created); UNKNOWN (network failure, 5xx,
  408, or a 201 whose body names no connector). The dialog: a synchronous in-flight guard plus a focusable-disabled Create
  ("Creating…", `role="status"` spinner), Back / Close disabled and Esc ignored while in flight; 422 / 400 → review kept with
  the server's validation messages in a `role="alert"` summary; 403 → the shared not-permitted message, Create blocked; 401
  → "session could not be confirmed"; 409 → fixed conflict copy (no raw server text); UNKNOWN → "We could not confirm whether
  the connector was created …", the list is refreshed, and the dialog offers only Close (no Back / Create) — the user
  inspects the persisted list before any new attempt. Same-source instances are valid, so nothing is inferred from
  `source_system`.
- **Configure:** after 201 the page's `reload` refreshes the list (the connector is visible and recoverable even if
  configuration fails), the Add dialog closes, and — once its surface has unmounted, one task later so the focus manager has
  processed the removed modal — the existing `ConnectorConfigurationPanel` opens for the RETURNED `connector_id` (keyed by
  it). The panel gained optional controlled props (`open`, `onOpenChange`, `hideTrigger`, `intro`); its default
  self-triggered mode and every configuration rule are unchanged: schema-driven fields, ETag / If-Match, one coordinated PUT
  of values + secret actions, write-only Retain / Set / Clear, plaintext dropped on save and on ANY close (now also when a
  controlling caller closes it), recovery / ownership / conflict states as before. A save refreshes the list again.
- **Partial creation:** closing the editor without saving → "The connector was created. You can finish configuration from
  its connector row."; after a save → "… created and its configuration saved. It has not been tested …" (never
  "Verified" / "Connected" unless the backend state says so). A failed save leaves the editor open with the panel's own
  error; no delete, rollback or second POST exists anywhere in the flow. Nothing is written to browser storage, the URL or
  history; after a reload, recovery is the row's ordinary Configure.
- **Not in AF-2:** Test Connection, Discovery, declaration repair (AF-3); capability-driven action rows (AF-4). Existing row
  actions are unchanged.
- **Tests:** `AddConnectorWorkflow.test.tsx` (review, Odoo / Business Central / foreign exact bodies, locked initial /
  required types, explicit optional addition, double click and Enter+click → one POST, 422 / 400 / 403 / 401 / 409, UNKNOWN
  outcome, 201 → editor for the returned id, coordinated save, failure / cancel after create, secret privacy, two same-source
  connectors, remount, source guards); `connectorRegistration.test.ts`; `connectorRegistrationApi.test.ts`;
  `ConnectorConfigurationPanelControlled.test.tsx`; `ConnectorsPageAddFlow.test.tsx`; backend
  `ConnectorRegistrationFrontendContractTests`. 31 / 31 mutation probes caught.

**NEXT — REQUIRES SEPARATE EXPLICIT AUTHORIZATION: AF-3 — Add Connector verification + discovery + declaration.**

### AF-3 — Add Connector verification + discovery + declaration (DONE + PUSHED, 2026-10-04; frontend only)

*No backend production, contract, migration, scheduler or live change: Test Connection, Discovery, the connector update,
declaration / fence semantics, H1 / H1b / H1c, AC-0, registration, configuration and permissions are untouched. Connector
Scheduler Identity stays DONE + VERIFIED; V043 live + frozen; V044 absent; live Odoo Polling operational with checked-in
defaults false.*

- **Contracts used (pinned by `ConnectorVerificationFrontendContractTests`):** `POST /v1/connectors/{id}/test-connection`
  and `POST /v1/connectors/{id}/discovery` (ConnectorOperate; no body; generic `status` succeeded / partially_succeeded /
  failed / skipped); Discovery's H1c `event_type_coverage { status: covered | incomplete | declaration_unusable |
  undeterminable, missing_event_types }` (now typed in `types/connectorExecution.ts`); `GET /v1/connectors/{id}/configuration`
  `configuration_verified` (verified revision == current, nothing pending) as the verification authority; `GET
  /v1/connectors/{id}` `event_type_definitions` as the current declaration; `PUT /v1/connectors/{id}` (ConnectorManage) as a
  PARTIAL update — a supplied `event_type_definitions` replaces the set on the server's guarded path (catalog + required
  validation → 422, current-plan coverage → 409, lost-update guard → 409, audit, fence maintained server-side). No
  concurrency token exists on the route and none was invented.
- **Flow:** CONFIGURE save → the editor closes → `components/ConnectorVerificationDialog.tsx` opens (a sibling dialog, after
  the editor's surface unmounts, one task later; each opening is a fresh instance keyed by an opening counter, so no verified
  flag survives a configuration edit). Edit configuration reopens the existing editor; saving or closing it returns to a
  fresh VERIFY. Finish / Esc ends the flow with a truthful notice ("not verified yet" / "Connection verified." + "Discovery
  completed." / "Discovery was not run." / undeclared-types warning / "Declarations updated."). Never "synced", "polling" or
  "fully operational".
- **VERIFY:** reads the configuration on open; Test Connection (only if the catalog entry lists `test_connection`; disabled
  while the server state is not testable, e.g. recovery) → one request by `connector_id`, no body → list refresh → configuration
  re-read. Verified only when `configuration_verified` is true; `failed` → "Connection test failed." + the server's message;
  succeeded-but-not-verified → a "test again" warning; 403 → not-permitted; 401 → session copy; 409 → state copy; 404 → the flow
  ends ("no longer available", list refreshed); network / 5xx → "result is unknown", state re-read, no retry.
- **DISCOVERY (optional):** shown only when verified and the entry lists `discovery`; one request by `connector_id`; never
  auto-run, never re-run automatically. Result summary + coverage: covered → no change; `declaration_unusable` /
  `undeterminable` → reported, no repair; `incomplete` → the missing list.
- **DECLARATION REPAIR (explicit):** `connectors/connectorDeclarationRepair.ts` resolves each missing identifier by exact identity
  to the entry's `declarable_event_types` object — any unknown identifier fails closed (alert, no Declare, nothing read or
  written). "Declare missing event types" → `services/connectorDeclarationApi.ts`: read the current declaration from the
  server, merge current (every entry preserved, in order) + missing-not-yet-declared, PUT `{ event_type_definitions }` once.
  422 → server messages; 409 → "changed at the same time, run Discovery again"; unknown outcome → no re-send, Declare withdrawn
  until Discovery runs again. Success lists what was added and offers "Run Discovery again" (explicit).
- **Not in AF-3:** Sync, Backfill, Polling, generic / Business Central row actions (AF-4). **Known limitation until AF-4:**
  after leaving the Add flow, Test Connection and Discovery stay reachable only through the existing Odoo row actions.
- **Tests:** `ConnectorVerificationDialog.test.tsx`, `AddConnectorVerificationFlow.test.tsx`,
  `connectorDeclarationRepair.test.ts`, `connectorDeclarationApi.test.ts`, backend `ConnectorVerificationFrontendContractTests`;
  AF-2 workflow tests updated (save → VERIFY). 24 / 24 mutation probes caught.

**NEXT — REQUIRES SEPARATE EXPLICIT AUTHORIZATION: AF-4 — Capability-driven generic connector actions.**

---

## Build Order Step 13 — S13-1 ENTITY SUBJECT CONTRACT (DONE + PUSHED, 2026-10-06)

**Scope:** Odoo connector code inside `orqentra-api` only, plus tests and documentation. Nothing else changed: the
resolver, the API outside the Odoo adapter, the frontend, Business Central, migrations, SQL, operator scripts,
configuration and the runtime. Design authority: `docs/03_BACKEND_RULES.md` → "Build Order Step 13", D-S13-1 / D-S13-2.

**Audited architecture (pinned before editing):**

- **Catalog:** each `OdooAdapterBase` subclass in `Connectors/Odoo/Adapters/OdooModelAdapters.cs` is one source model's
  catalog entry: `ModelName`, `DomainName`, `RequiredFields`, `EmittableEventTypes`. `OdooAdapterRegistry` holds all 19.
- **Envelope:** the static `OdooAdapterBase.BuildBaseEvent` builds the whole ingest envelope as an anonymous object. Its
  `payload` holds adapter-stamped keys (`_source_event_type`, `_source_record_id`, `_source_record_model`, `_category`,
  …) plus `_payload`. `_payload` is a curated object of **named** fields, so a vendor record's keys are never copied into
  the envelope. `_source_record_id` is adapter-owned (the mapper's `id`) and is unchanged by S13-1.
- **Execution paths:** incremental sync (`OdooModelSyncOrchestrator`) and backfill (`OdooBackfillExecutor`) both call
  `adapter.MapRecord(...)` and serialize the result with `JsonSerializerDefaults.Web`. Those options write nulls, so a
  nullable field added to `BuildBaseEvent` would have changed every Odoo event's bytes and idempotency preimage. That is
  why S13-1 adds no field there.
- **Name source:** both eligible mappers already read the Odoo `name` field (`RequiredFields`) for `source_raw` and
  `_payload.name`. `OdooRecordReader.GetStr` maps Odoo's `False` (an empty char field) to the text `"false"`, so it is
  **not** used for the subject name.

**Implemented:**

- `Connectors/Framework/EntitySubjectTypes.cs`: the closed approved vocabulary (D-S13-2): `equipment`, `team`,
  `location`, `system`, `person`, `party`, `product`. Ordinal.
- `Connectors/Odoo/Adapters/OdooEntitySubject.cs`: the per-model descriptor `(EntityType, NameField)`. The constructor
  refuses any type outside the vocabulary. The file also holds the carrier constants `_source_entity_type` /
  `_source_entity_name`, the strict name reader, and **the one stamping step**.
- `IOdooModelSyncAdapter.EntitySubject`: catalog metadata. It defaults to null on the interface and on `OdooAdapterBase`.
  Only `OdooPartnerAdapter` (`res.partner` → `party`, `name`) and `OdooProductTemplateAdapter` (`product.template` →
  `product`, `name`) declare one. `product.product`, the other 16 models and Business Central have none.
- `OdooAdapterBase.MapRecord` is now a template method: the model's own `MapRecordCore` (the 19 former `MapRecord` bodies,
  renamed and otherwise unchanged), then `OdooEntitySubject.Stamp`. No model can bypass or re-implement the stamping, and
  no mapper names an entity type.

**Stamping semantics (frozen by tests):**

| Case | Result |
|---|---|
| Model without a subject | the mapped event is returned **as the same object**, never re-serialized, so it is byte-identical |
| Subject, usable name (a JSON string with a non-whitespace character) | the envelope's `payload` gains `_source_entity_type` (descriptor type) then `_source_entity_name` (the name, **verbatim**, untrimmed and unnormalized), appended after the existing properties. Every existing envelope and payload property keeps its exact bytes and order |
| Subject, name missing / null / Odoo `False` / empty / whitespace / non-string | **neither carrier**; the ordinary event is unchanged byte for byte. There is no fallback to `source_raw`, the record id, the model name or "unknown" |
| A mapper that leaks either reserved key | removed first; then the rule above applies (overwritten, or both absent) |

**Trust:** the type comes only from the descriptor; vendor data, configuration, the event type, `source_system` and
labels cannot set it. The name comes only from the catalog-named record field. The carriers contain no organization,
connector or credential identity; those stay server binding metadata. Event types, declarations, H1 / fence,
`source_system`, capabilities, the AC-0 `GET /v1/connector-types` contract, the sync plans and Polling are all unchanged.

**Pipeline tolerance (no pipeline edit):**

- Ingest's production `ValidationPipe` (`configureIngestApp`: `whitelist: true`) strips only unknown top-level DTO
  properties. `payload` is an `@IsObject()` plain record, so nested keys survive. This was proved against the exact
  production pipe by a temporary probe spec that was run and then deleted (not committed).
- Validate reads only `payload._source_event_type`. Resolve and classify spread the event. Enrich keeps the payload, and
  store serializes it as JSON. Validate and resolve log no payload.
- The existing jest suites pass unchanged: ingest 455/516, validate 693/848, resolve 215/223, classify 333/343,
  enrich 439/449 (passed/total). The rest are infrastructure-gated skips.

**Idempotency impact (recorded):** ingest hashes the serialized payload into `source_idempotency_key`. Eligible
`res.partner` / `product.template` events therefore get a new key **once** after this build is deployed. Re-emitted
unchanged records are then not deduplicated against their pre-S13-1 copies (validate's dedup TTL is 3600 s; ClickHouse
converges on `event_id` only). Ineligible models are byte-identical and unaffected.

**Resolver:** unchanged. It does not read the carriers yet (S13-3 / S13-4). **Not deployed:** S13-1 is committed source
only, and real development is untouched.

**Tests:** `OdooEntitySubjectContractTests` (38 cases; see `docs/09_TESTING_RULES.md` → "S13-1"). API aggregate 4843
total / 4365 passed / 0 failed / 478 infrastructure-gated skips. Mutation probes: **19 / 19 caught**, all restored byte-identically (docs/09).

### S13-9B2B — Step 13 live smoke through the Odoo connector + Polling restore (2026-10-12)

- **Manual sync path used:** the dashboard's Sync → `POST /v1/connectors/{connectorId}/sync` (Operate; body-less; trigger
  `Manual`; same overlap guard, atomic claims and incremental window as scheduled runs). Backfill, watermark reset, claim
  clearing and republish were not used.
- **Runs:** two manual (`fd586417…`: 52 fetched / 1 dispatched / 51 duplicates; `ee8efef1…`: 51 / 1 / 50), each
  dispatching only the operator-edited `res.partner` 9; then two scheduled (`f3c24201…`, `60a3558b…`: 51 / 0 / 51), 0
  failures throughout. Odoo runs 147 → 151.
- **Polling:** restored operationally by relaunching ONLY the API with `Odoo__PollingEnabled=true` in the launcher's own
  process (SI-5B stage-2 method), the scheduler credential verified by `run-api-local.ps1`; `scheduler_database_verified`
  healthy; interval 5 minutes; the scheduler session is `orqentra_scheduler` (NOSUPERUSER, NOBYPASSRLS). Checked-in
  default `PollingEnabled=false` unchanged. Emergency disable = stop the API and relaunch without the override (or with
  `-DisableOdooPolling`).
- **S13-1 carriers live:** the re-emitted `res.partner` carried the entity-subject carriers and resolved to a persistent
  `party` canonical; the second re-emission resolved `exact` to the same canonical. The boundary effect (a new ingest key
  for a re-emitted eligible record) occurred exactly for record 9, as accepted in S13-9A.

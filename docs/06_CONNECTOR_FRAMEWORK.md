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
6. Define source-to-UES field mappings in `ues_mapping`
7. Define entity mapping rules
8. Configure transport mode: `polling`, `webhook`, or `grpc_stream`
9. Publish raw events only to `orqentra.raw.events.*` Kafka topics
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
| `retry_policy` | Yes | Max retries, backoff, DLQ topic |
| `rate_limit_policy` | Yes | Max requests/min, burst ceiling |
| `organization_id` | Yes | Tenant that owns this connector |
| `enabled` | Yes | Boolean — can be disabled without deleting |

---

## Runtime Health Fields (maintained by orqentra-ingest)

| Field | Description |
|-------|-------------|
| `last_successful_sync_at` | Timestamp of last clean sync cycle |
| `last_error` | Last error message and timestamp |
| `health_status` | `healthy` / `degraded` / `failed` / `disabled` |
| `events_ingested_today` | Counter reset at midnight UTC |
| `consecutive_failures` | Triggers `degraded` at 3, `failed` at 10 |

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
  → Map each record to UES via ues_mapping
  → Attach source_idempotency_key
  → POST to orqentra-ingest
```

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

Events of types not in this list are rejected by `orqentra-validate` with `CONNECTOR_UNKNOWN_EVENT_TYPE` and written to the connector sync log.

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
> none may be added. The only uniqueness on `connectors` is `PRIMARY KEY (id)`;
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

### Phase D1 limitations

- **Nothing is persisted.** No database column, no migration, Flyway stays at V034. Persistence is D2.
- **No Vault wiring.** Secret contracts are defined; routing them to `ISecretStore` is D3.
- **No generic configuration API route.** That is D4.
- **Odoo runtime is unchanged** — it still reads and writes `ues_mapping["_odoo_config"]` plus the
  Vault `api_key`, and `POST /v1/connectors/odoo/configure` is untouched. Migration is D5.
- `_odoo_config` remains **temporary legacy compatibility metadata**, protected by D0 and scheduled
  for removal at D5. It is not part of the new model.
- **No lifecycle change.** Enable-without-configuration and `configure` asserting untested health
  remain known defects for a later phase.
- **No frontend.** D6.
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
- **Legacy `/v1/connectors/odoo/*` routes remain** and are unchanged: sole-instance tenants keep
  working; multi-instance tenants get 409 `AMBIGUOUS_CONNECTOR_INSTANCE` and should use the generic
  routes above.

### Phase B limitations — what this still does NOT provide

- **No generic execution.** There is no generic test-connection, sync, discovery, backfill or
  configure route. Those are Phase C. `/v1/connectors/odoo/*` remains the only execution surface and
  is untouched.
- **No generic frontend.** The dashboard's connector screens remain Odoo-specific.
- **No second connector.** `odoo` is still the only registered adapter identity.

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
- **No second connector.** The contract is proven against Odoo alone.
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

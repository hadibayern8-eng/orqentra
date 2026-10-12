# 05 — API Specification

REST API design conventions and endpoint inventory for the Orqentra platform.

Full OpenAPI spec: `/contracts/openapi.yaml` (structural placeholder — complete spec generated from `orqentra-api` at Build Step 25).

Source: Section 13 of `/docs/Orqentra_Master_Documentation.md`.

---

## Protocols

| Protocol | Purpose | Base URL |
|----------|---------|---------|
| REST (HTTPS/JSON) | Synchronous request-response | `https://api.{region}.orqentraiq.io/v1` |
| WebSocket (WSS) | Bidirectional real-time | `wss://realtime.{region}.orqentraiq.io/v1` |
| SSE (HTTPS) | Server-to-client streaming | `https://stream.{region}.orqentraiq.io/v1` |
| Webhook Receiver (HTTPS POST) | Inbound events from source systems | `https://webhooks.{region}.orqentraiq.io/v1` |
| Agent gRPC (mTLS) | High-throughput infrastructure events | `orqentra-agent.{region}.orqentraiq.io:443` |

Regions: `me-south` (Bahrain) · `eu-west` (Frankfurt) · `us-east` (Virginia)

---

## Standard Response Envelope

Every REST response:

```json
{
  "data": {},
  "meta": {
    "request_id":      "req_uuid",
    "timestamp":       "2026-05-13T14:32:00.000Z",
    "api_version":     "1",
    "organization_id": "org_abc123"
  },
  "pagination": {
    "total": 1847, "limit": 50, "cursor": "eyJ...", "has_more": true
  },
  "errors": []
}
```

---

## Design Conventions

| Convention | Rule |
|-----------|------|
| Resource naming | Plural nouns, lowercase, hyphens: `/v1/alert-rules` |
| Pagination | Cursor-based only — stable for time-series data. Never offset-based. |
| Timestamps | ISO 8601 UTC always |
| IDs | UUID v4 lowercase with hyphens |
| Idempotency | All POST requests accept `Idempotency-Key` header |
| Versioning | Path-based `/v1/...` + `X-Orqentra-API-Version: 1` header |
| Error codes | Machine-readable codes from `/contracts/error-codes.md` |

---

## Authentication

| Token | Format | Expiry | Storage | State |
|-------|--------|--------|---------|-------|
| Access Token | JWT RS256 | 15 minutes | Memory only — never localStorage | **IMPLEMENTED.** The human token. |
| Refresh Token | Opaque `selector.secret`, Argon2id verifier (approved target — not yet implemented) | 7 days sliding | HttpOnly Secure cookie | Partially implemented; see the note below. |
| Machine Token | JWT RS256 | 1–730 days | Environment variable / Key Vault | **APPROVED TARGET — NOT IMPLEMENTED.** A long-lived, externally-held credential. Nothing issues or accepts one today. |
| Internal Service Access Token | JWT RS256 | 120–900 seconds (default 300) | Memory only, in the calling service | **AVAILABLE WHEN CONFIGURED — CONFIGURED AND IN USE IN REAL DEVELOPMENT since the Item 12 S5 cutover (2026-09-29).** Capability implemented; issued by `POST /v1/auth/service-token`, which exists only where a service principal is configured. **ACTIVATION PROHIBITED BEFORE VERIFIED API audience/`token_use` ENFORCEMENT** in each environment. Its one runtime caller is `orqentra-api`'s connector dispatcher. |
| Agent Certificate | X.509 mTLS | 1 year | Agent binary (pinned) | Approved target. |

All `/v1/auth/*` endpoints (login, refresh, logout, MFA, SSO initiation, service-token) are served by `orqentra-iam` and routed to it by Kong; `orqentra-api` issues no tokens. Tokens are issued by IAM (RS256); verification keys are distributed as a static PEM today, with JWKS as the approved target for production key distribution (not yet implemented). The refresh-token `selector.secret` / Argon2id-verifier design above is the **approved target and is not yet implemented** — the current schema through V030 stores a single per-session Argon2id hash.

### Audience and principal class

Every token IAM mints names its intended recipients in `aud` and its principal class in `token_use`. They are orthogonal: audience says *which service*, `token_use` says *which kind of caller*.

| | Human access token | Internal service access token |
|---|---|---|
| `aud` | `["orqentra-api", "orqentra-iam"]` | `"orqentra-ingest"` |
| `token_use` | `"user"` | `"service"` |
| `scope` | *(absent — authority is `role` plus each resource server's policies)* | `"events:publish"` |
| `role` / `platform_role` / `amr` | present as applicable | **absent, and must stay absent** |
| Refresh credential | HttpOnly cookie | **none** — the principal re-authenticates |

A human token is addressed to **both** human resource servers because both genuinely serve that session: `orqentra-api` serves the product and `orqentra-iam` serves the user's own account-security surface (logout, MFA status, enroll, confirm, disable). This deliberately does not isolate the API from IAM for human tokens; the isolation it delivers is **human vs service**.

**Audience values always name a service**, never a class of caller — which is why there is no `orqentra-human` audience and why `orqentra-ingest` belongs to the same vocabulary.

### `POST /v1/auth/service-token`

Authenticates the one service principal (`clientId` + `clientSecret`, verified against an Argon2id verifier IAM holds instead of the secret) and mints an organization-scoped ingest token.

- **The caller cannot choose the token's target.** Audience and scope are code constants; the request body has no `audience` or `scope` field, and IAM's `forbidNonWhitelisted` validation **rejects** a body that carries one rather than ignoring it.
- **Registered only when configured.** With no service principal in the environment the route is never mapped and answers an ordinary 404. A partial configuration stops the service from starting.
- **OBSERVED STATE — ACTIVE IN REAL DEVELOPMENT since the Item 12 S5 cutover (2026-09-29).** One principal is configured, with the fixed non-secret client id `orqentra-api-connector-dispatch`: IAM receives the client id and Argon2id verifier only, `orqentra-api` the client id and raw secret only. Neither half is in the repository; the local launchers load them from operator-held stores outside it. This is a statement about what has actually been checked, not about every deployment that may exist.
  > **SUPERSEDED (Item 12 S5 cutover, 2026-09-29):** the pre-cutover observation was "NOT ACTIVE IN THE CURRENT VERIFIED ENVIRONMENT … the local verified environment runs with the route unmapped."
- **DEPLOYMENT REQUIREMENT — the configuration MUST REMAIN UNCONFIGURED IN EVERY DEPLOYED ENVIRONMENT until `orqentra-api` audience/`token_use` enforcement has been deployed and verified there.** The enforcement now exists in the repository — `orqentra-api` validates `aud = orqentra-api` and `token_use = user` at authentication, rejecting a service token with 401 — but **code in Git is not a deployed environment**, and this gate is satisfied per environment by verified deployment, never by a merge. **Real development satisfied it by ordering** at the 2026-09-29 cutover: the route became reachable only when IAM was restarted, together with an API restarted from a tree containing the enforcement (`f34bad0`); the cutover gate refused to continue until both had restarted. Every other environment remains bound by the gate. See `docs/08_SECURITY_RULES.md` → "Service-principal activation gate". This gate is independent of the human-token promotion soak.
- **Root authority is platform-wide and explicitly accepted**: this principal may mint for any organization, because `orqentra-api` executes connectors for every tenant. The leaf token is still bounded to one organization.
- **Reachable statuses are 200, 400, 401, 429, 503 — there is no 403.** Platform-wide authority is structural, so no per-organization authorization branch exists to fail.
- **Consumers (Item 12, S5a — active in real development since the 2026-09-29 cutover).** `orqentra-api`'s generic connector dispatcher acquires this token (cached per organization) and sends it to `orqentra-ingest`, which verifies it on `POST /v1/events` — see below.

### `orqentra-ingest` `POST /v1/events` — internal, authenticated (Item 12, S5a)

An INTERNAL route: its only caller is `orqentra-api`'s generic connector dispatcher. It is not part of the public API above and is not published in `contracts/openapi.yaml`. The request body is unchanged (`organization_id`, `connector_id`, `event_time`, `source_category`, `source_system`, `source_raw`, `payload`, optional `department`, `location`, `correlation_id`).

**Request id.** An optional `X-Request-Id` header carries the connector operation's request id (sent by the dispatcher; omitted for non-HTTP execution). A canonical value (`^[A-Za-z0-9._:-]{1,128}$`) becomes the Kafka `request_id` verbatim; an absent, empty, duplicated or otherwise invalid one is replaced by a minted UUID. It is never a reason for a 4xx and never influences authentication or binding. It is not echoed in the response.

**Authentication.** `Authorization: Bearer <IAM service token>` — exactly that scheme, one space, one token. The token must be an IAM service token for `orqentra-ingest` (see `docs/08_SECURITY_RULES.md` → "The ingest service-token verifier"). The token's `org` is the ONLY tenant authority; the body's `organization_id` must EQUAL it and is then discarded. `GET /health` and `GET /health/ready` stay unauthenticated.

| Status | Body | When |
|---|---|---|
| **202** | `{ event_id, source_idempotency_key }` (unchanged) | authenticated, bound, and published to Kafka |
| **401** | `{"statusCode":401,"message":"Unauthorized"}` + `WWW-Authenticate: Bearer` | any authentication failure — missing header, wrong scheme, empty or malformed token, wrong algorithm or key, wrong issuer, expired, not yet valid, wrong audience, a human token, wrong scope, malformed token organization. **One body for every reason.** Checked before the body is validated. |
| **400** | the existing validation body | the DTO fails its existing rules |
| **400** | `{"statusCode":400,"message":"Bad Request"}` | a malformed `connector_id` (not canonical lowercase UUID text) |
| **403** | `{"statusCode":403,"message":"Forbidden"}` | body organization ≠ token organization; connector not found — **a connector of another organization answers identically**; connector disabled; `source_system` ≠ the persisted one |
| **503** | `{"statusCode":503,"message":"Service Unavailable"}` | the binding read could not be completed (PostgreSQL unavailable or failing) |
| **500** | `{"statusCode":500,"message":"Internal Server Error"}` | an internal invariant (no verified principal reached the handler); a Kafka publish failure after a successful binding keeps the pre-existing 500 |

No response echoes a token, claim, organization, connector id, source system or database text. The API dispatcher reads only the status: exactly **202** is `Accepted + Acknowledged`; every other status keeps its existing conservative classification.

---

## Endpoint Inventory

| Group | Count | Key Endpoints |
|-------|-------|--------------|
| Auth | 14 | `POST /v1/auth/login`, `POST /v1/auth/refresh`, `POST /v1/auth/logout`, MFA endpoints, SSO initiation |
| Events | 13 | `GET /v1/events`, `GET /v1/events/{id}`, `GET /v1/events/{id}/causal-chain`, `GET /v1/events/{id}/similar`, `PATCH /v1/events/{id}/resolve`, `GET /v1/events/stream` (SSE) |
| Dashboard & Health | 11 | `GET /v1/dashboard/health`, `GET /v1/dashboard/kpis`, `GET /v1/dashboard/forecasts`, `WSS /v1/realtime` |
| AI & Intelligence | 15 | `POST /v1/ai/rca` (202 async), `GET /v1/ai/forecasts`, `POST /v1/ai/query` (SSE streaming), `GET /v1/ai/knowledge` |
| Connectors & Agents | 15 | `POST /v1/connectors`, `GET /v1/connectors`, `GET /v1/connectors/{id}/capabilities`, `POST /v1/connectors/{id}/test-connection`, `POST /v1/connectors/{id}/discovery` (execute), `GET /v1/connectors/{id}/discovery` (read latest persisted snapshot), `GET /v1/connectors/{id}/odoo/discovery-detail`, `POST /v1/connectors/{id}/sync`, `POST /v1/connectors/{id}/backfill`, `GET /v1/connectors/{id}/logs`, `GET /v1/connectors/{id}/sync-history`, `POST /v1/agents` |
| Organizations & Users | 18 | `POST /v1/users/invite`, `PATCH /v1/users/{id}/role`, `GET /v1/organizations/me`, `PATCH /v1/organizations/me/settings`, `POST /v1/organizations/me/plan/upgrade` |
| Alerts & Notifications | 18 | `POST /v1/alert-rules`, `GET /v1/alert-rules`, `POST /v1/alert-rules/{id}/test`, escalation chain management, delivery log |
| Entities | 8 | `GET /v1/entities`, `GET /v1/entities/{id}`, `GET /v1/entities/proposals`, `POST /v1/entities/proposals/{id}/approve`, `POST /v1/entities/proposals/{id}/reject` — **all five IMPLEMENTED (S13-6, 2026-10-08)** over EntityRead / EntityManage with `ent_<uuid>` ids; exact contract in "Step 13 — Entity registry API contract" below. No PATCH, create, delete, manual alias, manual merge or graph route |
| **Total REST** | **112** | + 2 super-admin = 114 total |

**Routing & ownership.** The **Auth** group is served by `orqentra-iam`. Non-auth groups are served by their documented resource owner, currently primarily `orqentra-api`. Identity-affecting writes — invitation acceptance, account lifecycle (activation/deactivation), and role/membership changes — are **owned by `orqentra-iam`**, and direct API mutation of IAM-owned tables (`users`, `organization_memberships`, session tables) is prohibited. The resource API may expose **read-only** identity views (e.g., list users/memberships). The eventual public route arrangement for user-management mutations — a direct IAM route versus an API façade — remains an explicit design decision to be finalized before those endpoints are implemented; neither design is selected yet.

---

## Connector Execution Outcomes

`POST /v1/connectors/{connectorId}/test-connection` returns **HTTP 200** with the standard envelope
and a `status` from the shared execution vocabulary. **`status` describes CONNECTIVITY. It never
asserts that a configuration is verified** — the configuration endpoint is the authority for that.

| `status` | Meaning |
|---|---|
| `succeeded` | The source answered and authenticated. Also returned when a connector runs on a source-managed fallback that can never be certified, and for a source's local-development mock — so a client must not infer verification from it. |
| `partially_succeeded` | The source answered, but the tested configuration could not be certified: it changed while the test ran, a credential change is in progress, or the connector was gone when the result was recorded. `warnings[]` carries the safe reason. **Newly reachable on this route.** |
| `failed` | The source did not answer, or connector state prevented the test. |

`warnings[]` is operator-facing text supplied by the server; clients must render it rather than
re-deriving meaning from `message`. Vault being unreachable remains **503 `SECRET_STORE_UNAVAILABLE`**
as before. No error code is defined for a discarded verification — it is not a request error.

---

## Connector Registration Validation

`POST /v1/connectors` and `PUT /v1/connectors/{id}` answer **422 `VALIDATION_ERROR`** in the standard
envelope when a connector's descriptive metadata disagrees with the adapter registered for its
`source_system`. Nothing is persisted by a refused request.

| Field | Rule |
|---|---|
| `source_system` | Must be an exact registered adapter identity — ordinal, never trimmed, case-folded or aliased. Registered today: `odoo`, `dynamics365_business_central`. |
| `connector_type` | Must equal the adapter's own type. Registration only — it is not updatable. |
| `auth_method` | Must be a value the adapter declares, when it declares any. Business Central declares `oauth2`. |
| `transport_mode` | Must be a value the adapter declares, when it declares any. Business Central declares `polling` (its data is pulled; this does not mean a scheduler exists). |
| `backfill_supported`, `incremental_sync_supported` | `true` only when the adapter implements that capability today. `false` or omitted is always accepted. |
| `event_type_definitions` | Must still contain at least one entry with a non-empty `event_type`. Two further descriptor-driven rules apply, independently. (1) DECLARABLE CATALOG: when the adapter publishes one, every declared `event_type` must be a member of it — a SUBSET is fine, an identifier outside it is refused (422, naming the count and the permitted values, never the submitted one). Only `event_type` is checked; the entry's `default_*` metadata stays caller-configurable. (2) REQUIRED MINIMUM: when the adapter declares one, every required type must be declared. Odoo publishes a 32-type catalog and NO required minimum, so an Odoo registration may declare any subset of its catalog. Business Central's catalog is exactly its two required types, `sales_order_upserted` and `inventory_ledger_entry_upserted`, so it must declare both and there is no third type it may declare. Matching is ordinal — `Sales_Order_Upserted` is a different identifier; nothing is trimmed or case-folded. |

On `PUT`, only the fields the request supplies are judged, and `auth_method` / `transport_mode` must
also belong to the shared contract vocabulary — an unknown value is 422, never a server error.
Messages name the field and the accepted values, never the submitted value. An update that omits
`event_type_definitions` leaves the stored declarations untouched; one that supplies them REPLACES the
set, so the replacement must declare only catalog members and still carry every required type —
nothing is merged in or repaired on the caller's behalf.

`GET /v1/connectors/{id}/capabilities` reports only LIVE capabilities. A Business Central connector
reports exactly `["discovery", "incremental_sync", "sync", "test_connection"]`:
`POST /v1/connectors/{id}/test-connection`, `POST /v1/connectors/{id}/discovery` and
`POST /v1/connectors/{id}/sync` are supported, `GET /v1/connectors/{id}/discovery` reads its latest
persisted snapshot and `GET /v1/connectors/{id}/sync-history` reads its persisted runs. `backfill` still
answers **422 `CONNECTOR_OPERATION_NOT_SUPPORTED`** for it, and the Polling CAPABILITY stays false
because no scheduler runs this connector.

**Business Central sync semantics** (no wire-shape change — the generic sync and sync-history contracts
are unchanged):

| Aspect | Behaviour |
|---|---|
| Trigger | `POST .../sync` takes NO body. The trigger is server-minted `manual`; no caller can claim `scheduled`, choose a tenant or select a mode. |
| Admission | Operational eligibility, exactly as discovery: an unverified epoch, a pending secret mutation, a schema mismatch, a missing configuration or an unusable credential reference returns `status: failed` before any credential read, Microsoft call or ingest dispatch. Another tenant's connector is 404. |
| Streams | Only the configuration's enabled streams run. A disabled stream makes no request, takes no claim, emits no event, moves no checkpoint and contributes no counter. |
| Window | One captured operation clock: a first sync reads `initial_lookback_days` back, a later one resumes inclusively from the checkpoint minus a 10-minute reconciliation overlap, and both are bounded above by the captured cutoff. |
| Statuses | `succeeded` (all enabled streams complete, no failed records), `partially_succeeded` (a permanent record rejection, a stream-scoped source or ingest failure with other progress, or the operation budget), `failed` (a global failure, or every enabled stream failing with no progress), `skipped` (safe concurrency only — never a source or ingest failure). |
| Counters | `records_fetched`, `events_published`, `duplicates_skipped`, `failed_records`. An already-dispatched version is a duplicate; a permanently rejected one is a FAILED record, in every run that observes it. |
| Zero rows | A clean empty sync is `succeeded` and advances `last_successful_sync_at`, but moves NO checkpoint: a wall clock cannot attest to source completeness. |
| `GET .../sync-history` | The persisted runs, newest first, with `mode: "real"` projected; no runs is 200 with an empty page; another tenant is 404 before the provider is reached. |

**What a sync does not promise.** Business Central publishes no bounded read-consistency guarantee for
these APIs, so a record version that only becomes visible after it falls outside the reconciliation
overlap can be missed. The connector guarantees it never skips a row its own scans returned; it does not
claim exactly-once observation of the source.

**Business Central discovery semantics** (no wire-shape change — both discovery routes keep their
existing contracts):

| Aspect | Behaviour |
|---|---|
| Admission | Operational eligibility: an unverified configuration epoch, a pending secret mutation, a schema mismatch, a missing configuration or an unusable credential reference returns `status: failed` with the gate's reason and no entities, before any credential read or Microsoft call. Another tenant's connector is 404. |
| Entities | Exactly `salesOrders` (group `sales`) and `itemLedgerEntries` (group `inventory`), regardless of the configuration's sync toggles. |
| Accessible | HTTP 200 with a valid collection (including an empty one): `available` and `accessible` true, `recommended_for_sync` true, `field_count` 1 (the probe's `$select=id` was accepted). |
| Refused | HTTP 401/403: `available` true, `accessible` false, `field_count` 0, `access_error` set on `GET`. |
| Absent | HTTP 404: `available` and `accessible` false, `field_count` 0, `access_error` set on `GET`. |
| Status | `succeeded` whenever both entities produced one of the three facts above — even when neither is accessible. Each inaccessible entity is also named in top-level `warnings[]`, because the `POST` entity shape carries no `access_error`. Any transient, protocol or response-contract failure (including of the company check) is `failed` and persists nothing. |
| `source_version` | Always `null`. |
| `GET` | `status: success`, `error: null`, the latest successful snapshot regardless of later configuration changes; **404 `NOT_FOUND`** until a discovery has succeeded. |

Vault unreachable remains **503 `SECRET_STORE_UNAVAILABLE`**; a database failure while recording a
successful discovery is **500 `INTERNAL_ERROR`**.

`PUT /v1/connectors/{id}/configuration` refuses a change to a field the connector's configuration
schema declares **immutable** with **422 `CONFIGURATION_VALIDATION_ERROR`** naming that field, before
any configuration epoch is spent. For Business Central these are `entra_tenant_id`,
`environment_name` and `company_id`; a different value means a different connector.

---

## Connector Backfill Semantics

`POST /v1/connectors/{connectorId}/backfill` requires **ConnectorManage**, not ConnectorOperate: it
can republish unbounded volume and clear durable dedup state. Modes are unchanged — `rebuild_missing`,
`force_republish` (which also requires `confirm_force_republish: true`) and `reset_sync_state`. The
legacy `POST /v1/connectors/odoo/backfill` route keeps its own spelling of the first mode,
`rebuild_missing_events`; each route rejects the other's spelling as an unknown mode.

**Every mode requires an operationally eligible connector, and that now includes
`reset_sync_state`.** An eligible connector is one with a verified current configuration epoch, a
supported schema version, a usable credential reference and no credential change in flight — or a
source-managed legacy configuration that still owns execution.

> **Behaviour change.** `reset_sync_state` used to clear a connector's dedup and per-model sync state
> WITHOUT checking operational eligibility, so a connector awaiting credential recovery, holding an
> unverified configuration, or storing an unsupported schema version could still have that durable
> state deleted. For a same-tenant connector that is not operationally eligible, the generic route now
> answers **409 `CONFLICT`** and performs **no durable reset**.

| Situation | Generic `POST /v1/connectors/{connectorId}/backfill` | Legacy `POST /v1/connectors/odoo/backfill` |
|---|---|---|
| Eligible connector | 200 with the backfill result | 200 with the backfill result |
| Same-tenant connector not operationally eligible — any mode | **409 `CONFLICT`**; nothing is fetched, published or reset | **400 `BACKFILL_FAILED`**; nothing is fetched, published or reset |
| Unknown or another tenant's connector, or a connector deleted before execution | 404 `NOT_FOUND` | 404 `NOT_FOUND` |
| Unknown mode, or `force_republish` without confirmation | 400 `BAD_REQUEST` | 400 `INVALID_MODE` |
| The backfill audit record cannot be written | 500 `INTERNAL_ERROR`; nothing executes | 500 `INTERNAL_ERROR`; nothing executes |

**The two routes deliberately differ for a refused connector.** The legacy route maps the refusal to
400 `BACKFILL_FAILED` itself, a pre-existing compatibility behaviour that is retained rather than
silently aligned; clients of the generic route receive 409 `CONFLICT`.

**The requested action is audited before eligibility.** When validation and planning succeed, the
`backfill_started` audit record is written BEFORE the connector's operational eligibility is checked.
A refused request is therefore still recorded, and so is a request whose connector was deleted before
execution (which then answers 404). The record documents the privileged action requested, not proof
that it executed.

No route, request or response shape changed, and no error code was added.

**Event-type coverage refusal (Runtime Event-Type H1b).** `POST /v1/connectors/{id}/sync`, the legacy
`POST /v1/connectors/odoo/sync-now`, and both backfill routes (except `reset_sync_state`, which emits nothing) refuse a
run whose connector's stored `event_type_definitions` do not cover every event type the run's FROZEN plan can emit:
**409 `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE`**, before any credential read, source call, run row or dispatch. The
message names the closed reason (`missing_types`, `declaration_unusable`, `coverage_undeterminable`) and the missing
catalog event-type identifiers, ordinal-sorted — never model names, configuration, URLs, credentials or the stored
declaration. Both backfill routes answer 409 (the legacy route's 400 `BACKFILL_FAILED` mapping covers state refusals
only). A refused backfill's `backfill_started` request audit is still written, before eligibility. Distinct from
`CONNECTOR_UNKNOWN_EVENT_TYPE`, which is validate's per-event pipeline refusal. Registered in `contracts/error-codes.md`.

**Disabled connector refusal (D-SI-1 — APPROVED 2026-10-03; IMPLEMENTED by SI-3, 2026-10-04).** A connector whose
`enabled` is `false` cannot begin a new EMITTING execution. `POST /v1/connectors/{id}/sync` (Odoo and Business Central),
the legacy `POST /v1/connectors/odoo/sync-now`, and both backfill routes in `rebuild_missing_events` / `force_republish`
mode (dry run included) will answer **409 `CONNECTOR_DISABLED`** with the fixed message *"This connector is disabled.
Enable it before running a sync or backfill."* — before any credential read, source call, run row, claim or dispatch,
with no health change. Both backfill routes answer 409 (never the legacy 400 `BACKFILL_FAILED`), and a refused
backfill's `backfill_started` request audit is still written first. Precedence on these routes: authorization → 404 for
a missing or another tenant's connector (never "disabled") → the existing state refusals with their existing shapes
(`recovery_required`, `credential_invalid`, `unconfigured`, `schema_unsupported`, `not_verified`) → **409
`CONNECTOR_DISABLED`** → 409 `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE`. NOT affected while disabled:
`POST .../test-connection`, `POST .../discovery`, backfill `reset_sync_state` (emits nothing), `PUT /v1/connectors/{id}`
and configuration routes, `POST .../enable` / `POST .../disable`, secret recovery and every read / history route. Until
SI-3 shipped (2026-10-04), a manual sync of a disabled connector ran and ingest refused each of its dispatches; it is
now refused at admission as above.

**Truthful Polling + scheduler readiness (Connector Scheduler Identity SI-3, 2026-10-04).** `GET
/v1/connectors/{id}/capabilities` lists `polling` only when the adapter declares it (Odoo) AND `Odoo:PollingEnabled` is
true AND the scheduler's dedicated `orqentra_scheduler` identity is verified in this process; with the committed default
(polling off) Odoo reports `["backfill", "discovery", "incremental_sync", "sync", "test_connection"]`. Business Central
never lists it. `GET /health/ready` gains the check `scheduler_database_verified` ONLY when polling is enabled: healthy
when verified; otherwise unhealthy with a closed reason (`pending`, `not_configured`, `wrong_identity`, `auth_failed`,
`unreachable`, `posture_mismatch`) — never a connection string or credential. No route, request field, header or query can
select the scheduler identity, a tenant for scheduling, or the `scheduled` trigger.

**Live (SI-5B, 2026-10-04):** real development runs the API with Polling enabled operationally, so `GET /v1/connectors/{id}/capabilities` for the live Odoo connector lists `polling` (alongside `sync`, `backfill`, `discovery`, `incremental_sync`, `test_connection`) and `/health/ready` includes `scheduler_database_verified` (healthy). Before Polling was enabled the same endpoint listed no `polling`. Business Central never lists `polling`.

**Declaration replacement guard (Runtime Event-Type H1c — committed source; DEPLOYED to real development by E6, 2026-10-03).** `PUT /v1/connectors/{id}`
without `event_type_definitions` is unchanged (no coverage check, no fence effect, no declaration audit). With it, in
order: the existing 422 validation (shape, catalog, required types) — still 422; then coverage against the connector's
CURRENT NORMAL plan (Odoo: the latest discovery snapshot's recommended and accessible models, or the `sale.order`
fallback; Business Central: the streams the stored configuration enables) — a candidate that does not cover it is
**409 `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE`** with the closed reason and the missing identifiers, ordinal-sorted,
and NOTHING is written (no field, generation, history, audit or health change); then one transaction that writes the
declaration and the other supplied fields, lets V042 keep (widening, same set) or advance (narrowing, mixed) the fence
generation, and audits `connector.event_type_definitions.updated`. An exact no-op changes nothing and is not audited.
A writer whose observed declaration/generation was changed first by another request gets the existing **409 `CONFLICT`**
and writes nothing; health writes never cause it. The update never waits for, queries or blocks on a running sync: a
run admitted under the old generation is refused by ingest at its next dispatch. The response is the connector as
before; no generation, hash or history is ever exposed.

**Discovery coverage report (H1c).** `POST /v1/connectors/{id}/discovery` responses gain `event_type_coverage`
(`null` when the discovery was refused or failed): `{"status": "covered" | "incomplete" | "declaration_unusable" |
"undeterminable", "missing_event_types": [...]}` — whether the stored declaration covers the plan the NEXT normal sync
would run. Purely observational: discovery never changes the declaration, the fence, `enabled` or health because of it,
and an `incomplete` report does not fail the discovery. The legacy `POST /v1/connectors/odoo/discovery/run` route is
unchanged and carries no report.

**Event-type fence (Runtime Event-Type H1c-F1 design; V042 persistence H1c-F2; API propagation H1c-F3, ingest enforcement H1c-F4 and validate generation-bound enforcement H1c-F5 DONE in committed source; ALL LIVE in real development since E6, 2026-10-03).** No public route or response changes for F5: validate is a Kafka consumer, and an event refused for an unknown generation surfaces only as the existing pipeline DLQ code `CONNECTOR_UNKNOWN_EVENT_TYPE` (detail `connector_contract`). orqentra-ingest's internal `POST /v1/events` now REQUIRES exactly one `X-Orqentra-Event-Type-Fence` and answers every fence defect (missing, repeated, malformed, stale, future) with one fixed `409 {"statusCode":409,"message":"Conflict","error":"event_type_fence_rejected"}` — only after authentication (401) and binding (403/400/503) succeed, and before any Kafka publish; 409 is reserved for this on that endpoint. No public route, request or response changed: a caller cannot supply, select or see a fence — an inbound `X-Orqentra-Event-Type-Fence` header or fence-like body field is ignored (proved by test). Internally, every API → ingest `POST /v1/events` now carries exactly one `X-Orqentra-Event-Type-Fence: <base-10 generation>` from the run's admission, and the API treats ingest 409 as the fence refusal (`FenceRejected`, definitely not sent: the run stops with `event_type_fence_superseded`). V042 changes no route and no response: the generation is database-maintained, and a PUT that would set it is impossible (no API field maps to it). The API → ingest raw-event request would
carry `X-Orqentra-Event-Type-Fence: <generation>` from the run's admission; ingest would answer 409 (fixed body, no raw
publish) to a stale, unknown, missing or malformed fence, and the API would end that run with a closed "event-type fence
superseded" failure. No public route changes.

**Paged backfill (Item 11, O1b).** Backfill no longer reads a fixed 500 records per model: it pages the whole requested
range from the source, `from` inclusive at its second and `to` inclusive at its whole displayed second. A model that
reaches its page or time ceiling reports `partial_success` with a warning, one that exceeds the single-second cohort
ceiling reports `failed` with a reason, and a model that could not be read — including an Odoo connector using the
unverified `json2` API mode — keeps the operation from reporting `success`. The response shape is unchanged. Details:
`docs/06_CONNECTOR_FRAMEWORK.md`, "Item 11, O1b".

---

## Retired Source-Wide Odoo Reads

The Odoo reads that addressed a connector by SOURCE SYSTEM — resolving "the organization's sole Odoo
connector" rather than a connector the caller names — are retired. Every live use has an exact
connector-id replacement.

| Route | Status | Use instead |
|---|---|---|
| `GET /v1/connectors/odoo/sync-history` | **410 `ENDPOINT_RETIRED`** | `GET /v1/connectors/{connectorId}/sync-history` |
| `GET /v1/connectors/odoo/discovery` | **410 `ENDPOINT_RETIRED`** | `GET /v1/connectors/{connectorId}/discovery`, and for Odoo-specific detail `GET /v1/connectors/{connectorId}/odoo/discovery-detail` |
| `GET /v1/connectors/odoo` | **Removed** — router 404 | `GET /v1/connectors/{connectorId}` (identical connector response) |
| `GET /v1/connectors/odoo/sync-plan` | **Removed** — router 404 | No direct replacement; the dashboard consumes the generic discovery entities |
| `GET /v1/connectors/odoo/config` | 410 `ODOO_LEGACY_CONFIGURATION_RETIRED` (unchanged since its D5-B retirement) | `GET /v1/connectors/{connectorId}/configuration` |

**Authentication still applies to every one of them.**

| Caller | Retired (410) route | Removed route |
|---|---|---|
| Anonymous | 401 | 401 (the fallback authorization policy covers unmatched requests) |
| Authenticated, no organization role | 403 | 404 |
| Token without a usable organization claim | 401 `UNAUTHORIZED` | 404 |
| Valid organization member | **410 `ENDPOINT_RETIRED`** | 404 |

**A 410 here is constant and inert.** It performs no connector lookup and no database, Vault or
network access, and it answers identically whether the organization owns zero, one or several Odoo
connectors — so it discloses nothing about connector existence, count or source. It uses the
standard envelope (`data: null`, `meta.request_id`) and its message names the replacement with a
literal `{connectorId}` placeholder, never a real id. A removed route's 404 is the router's own
response, not a documented envelope.

The four source-wide execution routes — `POST /v1/connectors/odoo/test-connection`, `sync-now`,
`discovery/run` and `backfill` — are **not** affected by this retirement.

---

## Role Permission Matrix

| Endpoint Group | Admin | Executive | Manager | Analyst | Employee |
|---------------|:-----:|:---------:|:-------:|:-------:|:--------:|
| GET /v1/events (all depts) | ✓ | ✓ | Own dept | ✓ | ✗ |
| POST /v1/ai/rca | ✓ | ✓ | ✓ | ✓ | ✗ |
| POST /v1/ai/query (console) | ✓ | ✓ | ✗ | ✗ | ✗ |
| GET /v1/dashboard/kpis | ✓ | ✓ | ✗ | ✗ | ✗ |
| POST /v1/connectors | ✓ | ✗ | ✗ | ✗ | ✗ |
| POST /v1/alert-rules | ✓ | ✗ | ✓ | ✗ | ✗ |
| GET /v1/audit-log | ✓ | ✓ | ✗ | ✗ | ✗ |
| GET /v1/entities, /v1/entities/{id}, /v1/entities/proposals *(EntityRead; S13-6, implemented)* | ✓ | ✗ | ✗ | ✓ | ✗ |
| POST /v1/entities/proposals/{id}/approve \| reject *(EntityManage; S13-6, implemented)* | ✓ | ✗ | ✗ | ✗ | ✗ |

---

## Rate Limits by Tier

| Endpoint Group | Starter | Growth | Enterprise |
|---------------|---------|--------|-----------|
| General API (GET) | 100/min | 500/min | 2,000/min |
| Write operations | 20/min | 100/min | 500/min |
| AI endpoints | 5/min | 20/min | 100/min |
| Dashboard/health | 60/min | 300/min | Unlimited |
| WebSocket connections | 2 | 10 | 50 |

---

## WebSocket — Server to Client Messages

```json
{ "type": "event.new",          "payload": { /* OrqentraEvent */ }}
{ "type": "health.updated",     "payload": { /* OrgHealth */ }}
{ "type": "anomaly.detected",   "payload": { "entity_name": "Machine 3", "anomaly_score": 0.76 }}
{ "type": "correlation.formed", "payload": { "root_cause": "WAN1 failure", "confidence": 0.94 }}
{ "type": "forecast.updated",   "payload": { "probability": 0.74, "timeframe_days": 12 }}
```

---

## Gateway Flow

```
Client Request
    │
    ▼
API Gateway (Kong)
    ├── TLS 1.3 termination
    ├── JWT RS256 validation (15-min tokens)
    ├── OPA authorization (role + org + resource)
    ├── Rate limit check (per org, per endpoint, per tier)
    ├── Request ID injection
    ├── Audit log write (Kafka audit.log topic)
    └── Route to target microservice
```

`/v1/auth/*` routes to `orqentra-iam`. Non-auth requests route through Kong to their documented resource owner, currently primarily `orqentra-api`; future dedicated resource services may own their own routes. Kong + OPA are the primary edge control, but each backend service re-validates the JWT and enforces tenant + resource authorization independently as defense in depth.

### Add Connector design — contract clarifications (2026-10-04; no contract change)

- `POST /v1/connectors` (`ConnectorManage`): `credential_ref` MUST be absent (server-derived from environment,
  organization and the new connector id); `organization_id` comes from the token, never the body; the connector is
  created `enabled = true`; there is no idempotency key and no `DELETE /v1/connectors/{id}`; multiple connectors of one
  source system per organization are allowed.
- Configuration and secrets are written together by `PUT /v1/connectors/{id}/configuration` (`If-Match` required;
  secrets write-only `retain | set | clear`); `GET …/configuration/schema` exists only for an existing connector.
- `POST /v1/connectors/{id}/test-connection` is the verification step (certifies the current configuration revision).
- **Gap (design decision):** no endpoint exposes adapter registration metadata before a connector exists. The approved
  prerequisite is **AC-0 — `GET /v1/connector-types`** (read only; registered adapters only; descriptor-derived
  `connector_type`, capabilities, auth / transport sets, default polling interval, declarable / required / initial event
  types with defaults, server registration defaults). NOT IMPLEMENTED; separately authorized.

### `GET /v1/connector-types` — connector registration catalog (AC-0, implemented 2026-10-04)

- **Authorization:** `ConnectorManage` (admin). Anonymous 401; manager / executive / analyst / employee 403.
- **Response:** the standard envelope; `data` = a list ordered ordinally by `source_system`, one entry per REGISTERED adapter:
  `source_system`, `display_name`, `connector_type`, `capabilities` (type capabilities), `auth_methods`, `transport_modes`,
  `default_polling_interval_sec`, `declarable_event_types[]`, `required_event_types[]`, `initial_event_type_definitions[]`
  (each event type in the `POST /v1/connectors` `event_type_definitions` shape), `registration_defaults` {`retry_policy`,
  `rate_limit_policy`, `ues_mapping`, `version`, `backfill_supported`, `incremental_sync_supported`}.
- **Never contains** connector or organization ids, `credential_ref`, Vault paths, configuration, secrets, health, discovery,
  sync, fence or scheduler data. Read only; no database, Vault or source access; no caching contract.
- **Not authoritative:** `POST /v1/connectors` is unchanged and remains the sole judge of a registration (it still accepts,
  e.g., an Odoo registration with `oauth2`, which the catalog does not offer). Per-connector executable capabilities remain
  `GET /v1/connectors/{id}/capabilities`.

---

## Step 13 — Entity registry API contract (design 2026-10-05; IMPLEMENTED S13-6 2026-10-08)

**Current reality (S13-6, 2026-10-08): IMPLEMENTED IN SOURCE, DISPOSABLE-PROVEN, NOT DEPLOYED.** *(Frontend consumer, S13-7 2026-10-09: the web dashboard's `src/services/entitiesApi.ts` consumes exactly these five routes — GET lists with `type` / `status` / `q` / `limit=50` / verbatim `cursor`, GET detail, bodiless approve / reject POSTs — and relies on `total: null` (it never shows a total), the 409 `ENTITY_MERGE_CONFLICT` re-read and the single 404. The contract is unchanged.)* *(S13-8, 2026-10-10: these five routes were exercised end to end on disposable infrastructure by the real browser and direct probes — EntityRead / EntityManage, the identical unknown / foreign 404 body, tenant-free cursors, the 400 for a decision body, the real 409 after a resolver supersede. No contract change.)*
`Controllers/EntitiesController.cs` (class-level `EntityRead`; approve / reject additionally `EntityManage`) serves exactly
the five routes below through `Entities/PostgresEntityRegistryRepository.cs` as `orqentra_api` under RLS, with explicit DTOs
(`Entities/Dto/EntityResponses.cs`), the opaque cursor (`Entities/EntityRegistryCursor.cs`) and the in-transaction audit
writer (`Entities/EntityMergeAuditWriter.cs`). The former 501 stubs and the `{id:guid}` defect are gone. The master's
`PATCH /v1/entities/{id}` still has no route. *(Superseded: "Every route returns 501 `NOT_IMPLEMENTED`. There are no DTOs,
service or repository.")* The exact as-built contract is "S13-6 — the contract as implemented" at the end of this section.
**Contract defect:** `{id:guid}` on the entity route cannot match the real `TEXT` id (`ent_<uuid>`). The design replaces it
with a pattern constraint `^ent_[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$`. A non-matching id
(including any historical `ent_proposed_*`) gets a 404, identical to an unknown id. Literal `proposals` cannot collide
with that pattern. Proposal ids stay UUIDs.

Retained route names: all five. **`PATCH /v1/entities/{id}` is LATER** (not needed for registry / proposal management;
canonical type is immutable in v1). No other route is added; aliases are embedded in entity detail.

| Route | Policy | Request | Response `data` | Mutation | Concurrency |
|---|---|---|---|---|---|
| `GET /v1/entities` | EntityRead | query `type?` (vocabulary), `status?` (`active` default \| `merged`), `q?` (1–100 chars, normalized by the existing parity-pinned `Organizations/CompanyName.cs` normalizer and matched as a substring of `name_key` through the trigram index; never compared to raw names), `limit?` 1–100 (default 50), `cursor?` (opaque) | `items[]: {id, name, type, status, alias_count, source_systems[], created_at}`, `next_cursor` | none | — |
| `GET /v1/entities/{entity_id}` | EntityRead | path id (pattern) | `{id, name, type, status, merged_into_id?, merged_at?, created_at, aliases[] (≤200, of the entity and everything merged into it): {connector_id, source_system, source_model, source_id, link_method, confidence_score, created_at}, alias_count, aliases_truncated, pending_proposal_count}` | none | — |
| `GET /v1/entities/proposals` | EntityRead | `status?` (`pending` default \| `approved` \| `rejected` \| `superseded`), `limit?`, `cursor?` | `items[]: {id, status, origin (`canonical_birth` \| `evidence_change`), confidence_score, evidence_type, created_at, reviewed_at?, reviewed_by?, superseded_at?, superseded_reason? (`evidence_changed` \| `entity_merged`), stale, source: EntitySummary, target: EntitySummary}`. `EntitySummary = {id, name, type, status, alias_count, source_systems[]}` | none | — |
| `POST /v1/entities/proposals/{proposal_id}/approve` | EntityManage | no body (a body is 400) | `{proposal_id, status:'approved', survivor_entity_id, retired_entity_id}` | the merge transaction (`docs/03` D-S13-8) + audit, in one PostgreSQL transaction | `FOR UPDATE` on the proposal; non-pending or retired / type-mismatched entity → **409 `ENTITY_MERGE_CONFLICT`** |
| `POST /v1/entities/proposals/{proposal_id}/reject` | EntityManage | no body | `{proposal_id, status:'rejected'}` | status + audit, one transaction | non-pending → **409 `ENTITY_MERGE_CONFLICT`** |

Rules:

- **Tenant identity comes only from the validated JWT** (`TenantOrganizationResolver`). Every query runs as `orqentra_api`
  under `set_config('app.current_organization_id', …, true)`, and RLS is the boundary: there is no organization parameter
  anywhere.
- **Authorization runs before lookup** (the connector-policy precedent). A caller without the role gets 403 for every id; a
  caller with it gets **404 for a cross-tenant id, byte-identical to an unknown id** (`ENTITY_NOT_FOUND` /
  `ENTITY_PROPOSAL_NOT_FOUND`). Existing error codes only (`contracts/error-codes.md`): `ENTITY_NOT_FOUND`,
  `ENTITY_PROPOSAL_NOT_FOUND`, `ENTITY_MERGE_CONFLICT`, `VALIDATION_INVALID_FORMAT` / `VALIDATION_INVALID_ENUM` /
  `VALIDATION_OUT_OF_RANGE`, and the existing invalid-cursor `VALIDATION_ERROR`. No new error vocabulary.
- **Pagination** is cursor-based, ordered by `(created_at DESC, id DESC)`; the cursor is opaque and validated (the
  `ConnectorHistoryCursorCodec` precedent).
- **Concurrency:** a proposal decision is a single compare-and-set on `status = 'pending'` under a row lock. The second of
  two concurrent admins, or a double-submit, gets 409; there is no 412 / If-Match, because a proposal has no editable
  revision. The `Idempotency-Key` header is not required in v1. The 409 is the honest answer, and the client re-reads.
- **Safe errors:** no SQL text, no entity name or source id in any error message.
- **Side effects:** only approve / reject mutate; GETs never touch Redis or Kafka. No route creates an entity: creation is
  the resolver's alone.

**Proposal semantics visible through the API (closeout 2026-10-05, `docs/03` D-S13-16).**

- A pair can have several historical rows, at most one `pending` and at most one per effective evidence version.
- A rejected pair can reappear as a new pending row (`origin = 'evidence_change'`) only after its matching evidence
  materially changes and the new match is again in the proposal band. Redelivery and message identity never reopen it.
- *(Corrected 2026-10-06, `docs/03` D-S13-17.)* Status meanings:
  - **`pending`** is the current, actionable recommendation.
  - **`approved`** is a historical completed merge.
  - **`rejected`** is a historical operator rejection.
  - **`superseded`** is a historical recommendation that is no longer current. `superseded_reason = 'evidence_changed'`
    means the triggering source's matching evidence changed (any replacement is a new pending row);
    `'entity_merged'` means another approved merge retired one of its entities.
- `reviewed_by` / `reviewed_at` appear only on approved / rejected rows, never on superseded ones.
- Approve / reject act only on `pending`. Any terminal proposal returns 409 `ENTITY_MERGE_CONFLICT`, as does losing a
  concurrent race (including a resolver supersede that wins first).
- The triggering alias (`subject_alias_id`) is not exposed in v1.
- Terminal rows are immutable. `evidence_fingerprint` and the alias evidence digest are **not** exposed by any route.

**Policies (RBAC).** These are two new surface policy NAMES over the unchanged V028 role vocabulary, following the
`ConnectorAuthorization` pattern (an explicit role set, no rank arithmetic, `platform_role` never a tenant bypass):

| Policy | Roles | Source |
|---|---|---|
| `EntityRead` | `admin`, `analyst` | `docs/07_UI_UX_SPEC.md` navigation: Entities → "Analyst, Admin". Widening it to executive / manager is a product decision, not assumed |
| `EntityManage` | `admin` | the merge decision is an organization-admin act. `OrganizationAdmin` is not reused, because its own documentation scopes it to exactly two surfaces |

An analyst can read everything, including proposals, but can mutate nothing.

**Audit (same transaction as the mutation, so it fails closed by construction):** `audit_log` rows with `resource_type =
'entity_merge_proposal'`, `resource_id = <proposal id>`, `actor_user_id` from the JWT, and `action` either
`entity.merge_proposal.approved` (with `changes = {survivor_entity_id, retired_entity_id, aliases_moved, superseded_count,
confidence_score}`) or `entity.merge_proposal.rejected` (with `changes = {source_entity_id, target_entity_id,
confidence_score}`). Ids and counts only: **no names, no source ids, no payload.**

### S13-6 — the contract as implemented (2026-10-08)

**Routes and authorization.** `EntityRead` = `admin`, `analyst`; `EntityManage` = `admin` (the shared
`OrganizationRoleRequirement`: exact ordinal role match, no rank arithmetic, `platform_role` never a bypass, a missing role
claim fails closed). Authorization runs before any lookup: unauthenticated is the existing 401; a caller outside the role
set gets 403 for every id, real, invented or malformed. The tenant is the token's `org` claim only; the reviewer is the
token's `sub` claim only (orqentra-iam mints it as `users.id`); a `sub` that is not a canonical lowercase UUID is 401 on a
decision, never a fake or system reviewer. `GET /v1/entities/proposals` is a literal segment and is never an entity id.

**Identifiers.** Entity ids must match `ent_` + a lowercase UUID; anything else (including `ent_proposed_*`, upper case,
braces, the bare UUID) is answered with the SAME 404 as an unknown id, without a database lookup. Proposal ids must be the
canonical lowercase hyphenated UUID; anything else is the same 404 as an unknown proposal, without a lookup.

**Query parameters** (read raw; each at most once; unknown parameters such as `organization_id` are ignored):

| Parameter | List | Rule | Error |
|---|---|---|---|
| `type` | entities | exactly one of `equipment`, `team`, `location`, `system`, `person`, `party`, `product` | 400 `VALIDATION_INVALID_ENUM` |
| `status` | entities | `active` (default) or `merged` | 400 `VALIDATION_INVALID_ENUM` |
| `status` | proposals | `pending` (default), `approved`, `rejected` or `superseded` | 400 `VALIDATION_INVALID_ENUM` |
| `q` | entities | 1 to 100 characters as sent; company-name normalized (`Organizations/CompanyName.cs`); must normalize to at least one character; matched as a literal substring of `name_key` (`LIKE` with `%`, `_` and the escape character escaped) | 400 `VALIDATION_OUT_OF_RANGE` (length); 400 `VALIDATION_INVALID_FORMAT` (blank) |
| `limit` | both | integer 1 to 100, default 50; refused, never clamped | 400 `VALIDATION_INVALID_FORMAT` (not an unsigned integer); 400 `VALIDATION_OUT_OF_RANGE` |
| `cursor` | both | the opaque value from the previous page of the SAME list | 422 `VALIDATION_ERROR` (the existing invalid-cursor contract; fixed message) |
| any of these, repeated | both | — | 400 `VALIDATION_INVALID_FORMAT` |

**Cursor.** Keyset over `(created_at DESC, id DESC)` (entity ids compared under `COLLATE "C"`); a page reads `limit + 1`
rows. The wire value is URL-safe unpadded Base64 over `{v: 1, k: "entity" or "proposal", c: created_at (ISO 8601
round-trip), i: id}`. It carries no organization; unknown members, the other list's kind, another version or a malformed
id are refused (422). A cursor built from another tenant's row still selects only the caller's tenant (RLS plus predicate).

**Responses** (the standard envelope; lists also fill `pagination` = `{total: null, limit, cursor: next_cursor, has_more}`):

| Route | `data` |
|---|---|
| `GET /v1/entities` | `{items: [{id, name, type, status, alias_count, source_systems[], created_at}], next_cursor}` |
| `GET /v1/entities/{id}` | `{id, name, type, status, merged_into_id, merged_at, created_at, aliases: [{connector_id, source_system, source_model, source_id, link_method, confidence_score, created_at}], alias_count, aliases_truncated, pending_proposal_count}`. `merged_into_id` / `merged_at` are null for an active entity; a merged entity is returned as history, never redirected; aliases are those of the entity and of everything merged into it (one hop), ordered by `created_at, id`, at most 200 |
| `GET /v1/entities/proposals` | `{items: [{id, status, origin, confidence_score, evidence_type, created_at, reviewed_at, reviewed_by, superseded_at, superseded_reason, stale, source, target}], next_cursor}`, `source` / `target` = `{id, name, type, status, alias_count, source_systems[]}`; `stale` = pending and its pair can no longer merge (an entity retired since, or a type mismatch) |
| `POST .../approve` | 200 `{proposal_id, status: "approved", survivor_entity_id, retired_entity_id}` |
| `POST .../reject` | 200 `{proposal_id, status: "rejected"}` |

Never present in any response: `evidence_fingerprint` and `subject_evidence_digest` (neither is even granted to
`orqentra_api`), `subject_alias_id`, `founding_canonical_id`, alias row ids, raw payloads, SQL text, role or connection detail.

**Errors.** 400 as above, plus 400 `VALIDATION_INVALID_FORMAT` (`field: "body"`) for any request body on approve / reject:
a decision takes no input (no survivor, reviewer, organization or anything else). 401 / 403 as above. 404
`ENTITY_NOT_FOUND` ("Entity not found.") and 404 `ENTITY_PROPOSAL_NOT_FOUND` ("Entity merge proposal not found."): fixed and
byte-identical, apart from the per-request `meta.request_id` / `meta.timestamp`, for unknown, foreign and impossible ids.
409 `ENTITY_MERGE_CONFLICT`: the proposal is not pending (approved, rejected or superseded, including a lost race and a
resolver supersede that won first), or on approve its pair can no longer merge (retired or type-mismatched), or a deadlock
/ serialization failure lost a race; nothing changed. 5xx: any database, RLS, query or audit failure is the existing 500
`INTERNAL_ERROR` with the fixed generic message (never an empty list, a 404 or PostgreSQL text), after a full rollback.

**Approve, exactly** (one READ COMMITTED transaction as `orqentra_api`): tenant context (`set_config(..., true)`); read the
proposal's `subject_alias_id` without a lock (none: 404); lock that alias `FOR UPDATE`; lock the proposal `FOR UPDATE` (not
pending: 409); lock both canonicals `FOR UPDATE` in `COLLATE "C"` id order (not both active and of one type: 409); move the
retired SOURCE's aliases to the surviving TARGET (`canonical_id` only); lock the other pending proposals touching the
source, in id order; take ONE decision timestamp (`clock_timestamp()`, after every lock, so no row the transaction can see
was created after it); re-point canonicals merged into the source to the target (their `merged_at` unchanged, so every
retired id stays one hop from an active one); retire the source (`merged`, `merged_into_id` = target, `merged_at`); approve
the proposal (`reviewed_by` = token `sub`, `reviewed_at`); supersede the locked siblings (`superseded`,
`superseded_reason = 'entity_merged'`, `superseded_at`, never review metadata); write the audit row; commit. The target
always survives. **Reject:** tenant context; lock the proposal (none: 404; not pending: 409); `rejected`, `reviewed_by`,
`reviewed_at`; audit; commit. Neither touches Redis, Kafka, stored events or the graph. *(Recorded deviation from the design
order: the approve audit row is written last inside the transaction rather than first, so that it can carry
`aliases_moved` and `superseded_count`; it is the same transaction, so atomicity is identical. Both audit `changes` also
carry the `request_id`, as the organization audit does.)*

**Live activation status (S13-9B2A, 2026-10-12):** the HEAD API (ProductVersion `1.0.0+80cfd294…`) carrying the five frozen
S13-6 `/v1/entities` routes is LIVE in real development on :5000 as `orqentra_api` (NOSUPERUSER, NOBYPASSRLS) over V044,
with Polling OFF. Anonymous requests answer 401 (default-deny). The registry is empty; no authenticated entity request,
approve or reject has been made against real development yet — that is S13-9B2B. Record: `docs/03_BACKEND_RULES.md` →
"S13-9B2A".

**Live verification (S13-9B2B, 2026-10-12):** against the live registry (one canonical), the existing admin read the list
and detail through the S13-7 UI (`GET /v1/entities` 200) and the existing analyst read the same; a body-less analyst
`POST /v1/entities/proposals/{valid uuid}/approve` returned **403** (authorization before existence). No approve / reject
was performed live. The API now runs with Polling enabled operationally (scheduler readiness `scheduler_database_verified`).

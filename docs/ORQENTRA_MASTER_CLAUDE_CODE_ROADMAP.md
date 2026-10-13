# Orqentra — Master Claude Code Execution Roadmap

**Purpose:** Keep ChatGPT + Claude Code aligned across conversations and prevent loss of implementation context.

**Project:** Orqentra\
**Repository:** `E:\orqentra`\
**Branch:** `main`\
**Current functional implementation baseline:** *(Superseded by the event-type workstream: the latest functional commit is `ce3d51a` (H1d), followed by the tests-only `e069f88` and documentation commits; RUNTIME EVENT-TYPE H1 is DONE + VERIFIED — see ledger item 42.)* Previously: the E5 commit `feat: add validate runtime credential tooling` (on
`7818f4d`, the E4 commit `refactor: retire classify event type contract placeholder`, on `1b8b774`, the E3 closeout
docs, on `f699bfd`, the E3 commit `feat: enforce event type contracts in validate`, on `4030b56` E2, on `a437d03` E1),
preceded by
`0523356 fix: repair event type declaration seed state`
(repair tool + V041, pushed), on `5cd03bf` (documentation-only reconciliation) on `ec07849` (declaration
preflight). Later documentation-only commits do not move it; the 2026-09-30 live repair and V041 application
were runtime operations with no commit.\
**Working methodology:** Audit → Plan → Review → Implement small phase → Test → Review → Commit → Push → Update continuity state

---

## Status legend

| Label | Meaning |
|---|---|
| `DONE` | Delivered, tested and pushed. A commit SHA is the proof. |
| `IN PROGRESS` | Started; at least one sub-phase delivered, more remain. |
| `NEXT` | The immediate frontier. Nothing else should be started ahead of it. |
| `LATER` | Sequenced after the current frontier; not yet designed. |
| `DEFERRED` | Deliberately postponed with a recorded reason, not merely unstarted. |
| `BLOCKED` | Cannot proceed until a named prerequisite or decision lands. |

**Phase status reflects the latest explicitly approved project evidence. Commit SHAs identify the
verified implementation checkpoint supporting that status.** Neither an unrelated later SHA nor a
stale textual status silently overrides an explicitly approved phase decision.

---

## CURRENT ROADMAP POSITION

**Current functional implementation baseline: the E5 commit** (`feat: add validate runtime credential tooling`,
parent `7818f4d203b883e4d255d561bf9b03490aeb6be5` — the E4 commit — on `1b8b77497a114ac14614e7d6c0bb07e000045d9b`, the
E3 verification closeout docs, on `f699bfd789293752501fea494cd4eba6b4f0ad18`, the E3 commit, on `4030b56` E2, on
`a437d03` E1; a commit cannot name its own SHA — read it from `git log`). Earlier functional baseline:
`052335620a0f88ac0912c8acb03d6921d4b640fd` (`fix: repair event type declaration seed state`). Documentation baseline before the post-repair preflight result:
`22ee9edbcd9b6de20ffcc615b4e5f66963faef58` (`docs: record event type repair and v041 rollout`); later
documentation-only commits do not move the functional baseline.

> **ITEM 12 (AUTHENTICATED INGEST) IS DONE + CLOSED.** S1a → S6 are all pushed and real development was
> cut over to authenticated ingest on 2026-09-29 (runtime-only, no commit). **Platform Pipeline
> Hardening** has delivered ten corrections through `948d2bf`, and the **event-type workstream** has
> delivered the declarable catalog (`fbfdfd8`), fixture alignment (`cecb0e2`), the read-only
> declaration preflight tool (`ec07849`), and — after an authorized real-data fleet run found one
> `LEGACY_EMPTY` row — the declaration repair tool and V041 (`0523356`), then the live declaration repair
> and V041's real-development application, and the post-repair fleet preflight — **PASS** (all runtime-only,
> 2026-09-30).
>
> **Frontier:**
> - **DONE:** documentation reconciliation (`5cd03bf`); the authorized real-data fleet preflight (exit `1`,
>   one `LEGACY_EMPTY` row — the V018-seeded live Odoo connector); the read-only repair design audit; the
>   repair implementation (`tools/OrqentraEventTypeDeclarationRepair` + data-only
>   `V041__event_type_declaration_seed_repair.sql`, tested, pushed).
> - **DONE (runtime-only, 2026-09-30, separately authorized):** the live repair dry run; the live
>   declaration repair (the live Odoo connector is now `VALID`, 24 types); V041's real-development
>   application (V040 -> V041, already-repaired no-op path). **Real development's migration head is V041.**
> - **DONE / PASS (runtime-only, read-only, 2026-09-30, separately authorized):** the post-repair real-data
>   `fleet` run of `tools/OrqentraEventTypeDeclarationPreflight` — exit `0`, rows `1`, `VALID=1`, every
>   other status `0`. **The runtime event-type data gate is SATISFIED.**
> - **DONE (documentation-only, `6663ca5`):** the runtime event-type enforcement **design / implementation
>   plan**. **D1–D4 are APPROVED**: enforce once in validate; DLQ plus closed logs are the record, with no
>   sync-log write; the `orqentra_validate` role. D4 is amended so that E6 needs H1.
> - **DONE + PUSHED (NON-ACTIVATING):** **E1 — VALIDATE CONTRACT-READ DATABASE AUTHORITY**: the operator grant
>   script, its guard tests and the disposable-cluster harness. **The real-development `orqentra_validate` role
>   is NOT PROVISIONED.** V041 head; V042 absent.
> - **DONE + PUSHED (NOT MOUNTED):** **E2 — VALIDATE CONTRACT LOOKUP + PURE DECISION CORE**:
>   `PgConnectorContractLookup`, the strict declaration parser, the `payload._source_event_type` carrier reader and
>   the pure decision core in `services/orqentra-validate/src/contract/`, proved by unit tests, a real-PostgreSQL
>   harness as the direct `orqentra_validate` login (disposable cluster) and mutation probes. **The E2 components are
>   NOT MOUNTED:** the active validate runtime still uses the permissive placeholder, with no pool and no database
>   configuration; a permanent import-graph guard fails if they are wired early.
> - **DONE + PUSHED + VERIFIED (MOUNTED IN SOURCE, NOT DEPLOYED):** **E3 — MOUNT EVENT-TYPE ENFORCEMENT IN
>   VALIDATE** (`f699bfd`; verification closeout PASS — clean full API aggregate 4298 / 3879 / 0 failed / 419
>   infrastructure-gated skips): the
>   committed validate source now requires its contract database (mandatory `POSTGRES_*` with the literal
>   `orqentra_validate`, pool, startup posture check against the E1 contract — fail closed), the permissive
>   placeholder is deleted, and every non-duplicate event passes the E2 lookup → carrier → decision; refusals go to
>   the canonical DLQ as `CONNECTOR_UNKNOWN_EVENT_TYPE` and database failures throw. Proved end to end by
>   `scripts/test-validate-enforcement-harness.ps1` on disposable PostgreSQL, Kafka and Redis.
> - **DONE + PUSHED:** **E4 — RETIRE CLASSIFY DECLARATION PLACEHOLDER / SYNONYM**: classify's permissive contract
>   placeholder, its "declared" check (and its event-type log) and the `CONNECTOR_UNDECLARED_EVENT_TYPE` synonym are
>   gone. **Validate is the sole declaration authority in committed source.** Classify still reads the canonical
>   carrier, only for rule selection.
> - **DONE + PUSHED (TOOLING ONLY):** **E5 — VALIDATE CREDENTIAL + RUNTIME TOOLING**:
>   `scripts/validate-db-credential.ps1` (status / load / provision-role / rotate-password / verify-role; DPAPI store
>   outside the repo; the committed E1 grant script is the only privilege authority), the non-auto-merged overlay
>   `infra/docker/docker-compose.validate-db.yml` (literal `orqentra_validate`, fail-closed password) and
>   `scripts/validate-runtime.ps1` (validate / render / snapshot / activate / rollback / status). Proven only in a
>   disposable compose project (`scripts/test-validate-runtime-harness.ps1`) plus hermetic tool tests.
> - **NOT ACTIVE IN REAL DEVELOPMENT:** E3/E4 are NOT DEPLOYED — real development still runs the pre-E3 validate and
>   pre-E4 classify images; `orqentra_validate` is NOT PROVISIONED there (no role, grant or credential); the E5
>   tooling has NOT been run against it; real-development compose state is unchanged. V041 head; V042 absent.
> - **DONE (documentation-only):** the **Runtime Event-Type H1 — Discovery / Declaration Coverage Guard** design (docs/06, last section): coverage
>   (`ProducibleEventTypes(frozen plan) ⊆ Declared`) becomes a precondition of every emitting run, checked before
>   Vault / vendor work; widen-first expansion; audited, locked declaration replacement; per-adapter
>   `EmittableEventTypes` + a fleet coverage preflight against adapter-code drift. **V042 not required.**
>   Implementation **NOT STARTED**.
> - **DONE + PUSHED (NOT WIRED):** **H1a — COVERAGE AUTHORITY + PRODUCIBLE-SET CALCULATION**: the pure coverage
>   authority, Odoo `EmittableEventTypes` + frozen-plan calculation, Business Central enabled-stream calculation;
>   code-evolution invariants ACTIVE in tests; no runtime path consults it (permanent guard). D-H1-1…D-H1-5 APPROVED
>   (D-H1-3 amended).
> - **DONE + PUSHED (ACTIVE IN COMMITTED SOURCE, NOT DEPLOYED):** **H1b — EXECUTION ADMISSION GUARD**: every emitting
>   run is coverage-checked before source work (409 `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE`, configuration fault).
>   The declaration-replacement / in-flight narrowing race is still OPEN.
> - **BLOCKED → REDESIGNED:** H1c needs a cross-process fence. **Option B APPROVED** and designed (H1c-F1, docs-only):
>   a V042 fencing generation + per-generation declaration history, verified by ingest, with generation-bound validate.
>   V042 NOT CREATED.
> - **DONE + PUSHED (OPERATOR TOOLING ONLY):** **H1c-F2a — EVENT-TYPE FENCE OWNER BOOTSTRAP**: the NOLOGIN owner
>   `orqentra_event_type_fence` bootstrap + posture contract (prerequisite-first, ordering (b)). The role is NOT
>   created in real development; V042 NOT CREATED.
> - **DONE + PUSHED (FROZEN IN SOURCE, NOT APPLIED):** **H1c-F2 — V042 FENCE PERSISTENCE**: the fencing generation +
>   per-generation declaration history, trigger-maintained for every writer, owned by the fence owner. V042 NOT
>   applied to real development; nothing consumes it yet.
> - **DONE + PUSHED (COMMITTED SOURCE, NOT DEPLOYED):** **H1c-F3 — API FENCE PROPAGATION**: every emitting run
>   freezes the V042 generation from its ownership read and sends `X-Orqentra-Event-Type-Fence`; ingest 409 →
>   `FenceRejected` aborts the run. **Never activate F3 alone** — ingest does not enforce the fence yet.
> - **DONE + PUSHED (COMMITTED SOURCE, NOT DEPLOYED):** **H1c-F4 — INGEST FENCE ENFORCEMENT**: ingest verifies the
>   API fence after authentication and binding (one fixed 409, zero publishes) and stamps accepted raw events with the
>   verified `event_type_fence_generation`. **Never activate F4 without F5** — validate is still generation-unaware.
> - **DONE + PUSHED (COMMITTED SOURCE, NOT DEPLOYED):** **H1c-F5 — VALIDATE GENERATION-BOUND CONTRACT ENFORCEMENT**:
>   validate requires the raw `event_type_fence_generation` and judges each event against the IMMUTABLE declaration
>   history of exactly that generation (never the current declaration); the validate role is at its exact F5 posture;
>   F5 activation is refused until the pre-F4 raw-Kafka offset barrier is proven drained (no live barrier captured).
> - **DONE + PUSHED (COMMITTED SOURCE, NOT DEPLOYED):** **H1c — DECLARATION REPLACEMENT GUARD + AUDIT + DISCOVERY
>   COVERAGE REPORT**: a PUT that supplies `event_type_definitions` is coverage-checked against the connector's CURRENT
>   NORMAL plan (409 `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE`, nothing written), then written, fenced by V042 and
>   audited in ONE transaction with a declaration+generation CAS (stale writer → 409 `CONFLICT`); discovery reports
>   `event_type_coverage` observationally. No run coordination; V042 unchanged; no V043; no grant change.
> - **DONE + PUSHED (COMMITTED SOURCE ONLY):** **H1d — FLEET COVERAGE PREFLIGHT**: `fleet-coverage` mode of
>   `tools/OrqentraEventTypeDeclarationPreflight` — one REPEATABLE READ READ ONLY scan, fleet identity only, the
>   production plan sources and the H1a authority; exit 0 only if every connector is COVERED. **The real-development
>   scan has NOT been run.**
> - **DONE / PASSED (2026-10-02, read only):** **REAL-DATA H1d fleet coverage scan** — exit 0, `rows_examined=1`,
>   `COVERED=1`; source `ce3d51ab`; nothing changed.
> - **BLOCKED (first attempt, nothing committed):** **H1 FINAL CLOSEOUT** — two test-determinism failures (a
>   cold-broker race in the barrier spec; wall-clock tests under aggregate load); no product defect.
> - **DONE + PUSHED (tests / fixtures / docs only):** **H1 TEST-DETERMINISM REMEDIATION** — coordinator-readiness
>   warmup in the barrier spec; derived non-parallel `WallClockTiming` collection; production unchanged.
> - **DONE + VERIFIED:** **RUNTIME EVENT-TYPE H1** — final closeout rerun at `e069f88` with zero assertion failures
>   (two clean full API aggregates, 3/3 barrier cold starts, 5/5 timing stress). Source / disposable only: real development is still at V041; V042 is NOT APPLIED; `orqentra_event_type_fence` is NOT CREATED live; F3 (API fence propagation), F4 (ingest enforcement) and F5 (validate generation-bound enforcement) are NOT DEPLOYED; the F5 validate grants and the validate credential are NOT PROVISIONED; no live raw-Kafka barrier has been captured; no service was restarted by the closeout.
> - **E6 — IN PROGRESS (no real-development mutation yet).** **E6-P1 READ-ONLY CUTOVER PREFLIGHT — PASSED**
>   (2026-10-03, at `e55c5bb`): environment identity proven; live head V041; fence owner / `orqentra_validate` absent;
>   fresh `fleet-coverage` exit 0 (`COVERED=1`); API not running; the only raw producer is the pre-F4 `orqentra-ingest`
>   container; Kafka (15 raw partitions, group `orqentra-validate`, lag 0) matches the barrier tool; migration identity
>   matches the F2 ownership model; every P2 command exists; disposable order rehearsal 63/63. Still: V042 NOT APPLIED,
>   fence owner and F5 validate posture NOT PROVISIONED, F3/F4/F5 NOT DEPLOYED, no barrier captured. Execution order,
>   stop / rollback boundaries and the forbidden actions: docs/06, "E6-P1".
> - **DONE (first live-mutating E6 step, 2026-10-03):** **E6-P2A — QUIESCE + BACKUP + V042 + INERT VALIDATE
>   POSTURE.** Legacy ingest STOPPED (container kept; `orqentra-ingest:pre-f4` retained); `orqentra-validate:pre-e3`
>   snapshot; pre-V042 `pg_dump -Fc` (552,949 bytes, SHA-256 `7ff3f198…3f26e`) restore-proven; fence owner
>   PROVISIONED (exact posture); **V042 APPLIED** (`-target=042`, head 042, validate clean); catalog, RLS, functions and
>   epoch backfill exact; application data fingerprint identical; `orqentra_validate` role / F5 grants / credential
>   PROVISIONED BUT INERT. API DOWN; old validate RUNNING; F3/F4/F5 NOT DEPLOYED; barrier NOT CAPTURED; no smoke.
> - **DONE (barrier crossed, 2026-10-03):** **E6-P2B — LIVE RAW-KAFKA BARRIER + F4 INGEST + F3 API + OLD-VALIDATE
>   DRAIN.** Barrier captured 09:00:23Z (15 partitions; file SHA-256 `95ce1450…8c6c`) and `BARRIER_DRAINED
>   partitions=15 vacuous=12`; F4 ingest live (`1e4e5751…`, ready 09:01:46Z) → IAM (09:08:45Z) → F3 API (09:13:12Z);
>   old pre-F5 validate unchanged and draining; no connector activity. Legacy pre-F4 ingest STOPPED and FORBIDDEN; F5
>   NOT ACTIVE; smoke NOT RUN.
> - **BLOCKED → fixed forward (2026-10-03):** **E6-P2C** — F5 activated (`5b15aa14…`, `contract_database_verified`,
>   barrier enforced); the one smoke succeeded but published 0 events (52 / 52 already dispatched).
> - **DONE + VERIFIED:** **E6-P2C-R1** — one benign operator edit (Odoo `product.template` 3, Internal Notes) + one
>   retry: 2 fenced events (header present) accepted by F4 (202), validated by F5 against generation history, delivered
>   to ClickHouse; DLQ / 409 delta 0; fresh `fleet-coverage` exit 0 (COVERED 1); barrier unchanged + drained.
> - **DONE + VERIFIED:** **E6 — REAL-DEVELOPMENT RUNTIME EVENT-TYPE CUTOVER.** V042, the fence owner, F3, F4 and F5
>   are LIVE in real development; legacy pre-F4 ingest retired; old validate inactive; scheduler disabled.
> - **DESIGN COMPLETE (2026-10-03, documentation only):** **Connector Scheduler Identity — audit + security design.**
>   Dedicated `orqentra_scheduler` LOGIN role (NOBYPASSRLS, NOINHERIT) with column SELECT on
>   `connectors(id, organization_id, source_system, enabled)` and ONE role-scoped `FOR SELECT` RLS policy; a separate
>   scheduler pool; identities only, then hand-off to the existing tenant-scoped gate + H1b; advisory leader lock for
>   3–20 API replicas; Polling reported only when enabled + verified. SECURITY DEFINER and BYPASSRLS rejected. A new
>   persisted object (the policy) is required — migration number NOT reserved. Open decision D-SI-1 (disabled
>   connectors at the gate). **IMPLEMENTATION NOT STARTED; `ListAllEnabledBySourceSystemAsync` FENCED;
>   `Odoo:PollingEnabled = false`.** Record: docs/06, "Connector Scheduler Identity".
> - **DONE + PUSHED (2026-10-03, source + disposable only):** **SI-1 — scheduler database authority.** Operator
>   bootstrap `orqentra_scheduler_bootstrap.sql` (LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION
>   NOINHERIT, no password / membership / ownership); **V043** `orqentra_scheduler_fleet_select` (PERMISSIVE FOR SELECT TO
>   `orqentra_scheduler` USING true; SHA-256 `bbd64487…266d`, FROZEN, prerequisite-first); grant script (exactly
>   `connectors(id, organization_id, source_system, enabled)`); disposable harness 200 / 200; 10 guards; 24 + 2 mutation
>   probes caught; full API aggregate 4242 / 0 failed. **V043 NOT APPLIED live; `orqentra_scheduler` NOT PROVISIONED
>   live; no scheduler credential; enumeration FENCED; Polling DISABLED; D-SI-1 OPEN (required before SI-3).**
> - **DONE + PUSHED (2026-10-03, source + disposable only):** **SI-2 — scheduler credential + launcher — DONE + PUSHED** (2026-10-03, source + disposable only; commit `feat: add scheduler database credential tooling`). `scripts/scheduler-db-credential.ps1` (literal role `orqentra_scheduler`; actions status / load / provision-credential / rotate-password / verify-role / verify-login; 48-character CSPRNG password stored FIRST as a DPAPI CLIXML at `%USERPROFILE%\.orqentra-pg-scheduler.xml`, then `ALTER ROLE … PASSWORD` on stdin with statement logging off; refuses an absent role, any SI-1 posture drift and a database without V043; only the password changes; scram direct-login proof with denials) and the Polling-aware `scripts/run-api-local.ps1` (Polling off: the scheduler credential is never read, decrypted or contacted and `ConnectionStrings__Scheduler` is never set; Polling on: `verify-login` must pass in a child with no owner credential, else the API is NOT started and no other identity is substituted; the connection is set for the API child only and removed afterwards; `ConnectionStrings__Postgres` stays `orqentra_api`). Disposable
>   harness 98 / 98; launcher tests 121 / 121; guards 12; 21 mutation probes caught; full API aggregate 4244 / 0 failed.
>   **V043 NOT APPLIED live; `orqentra_scheduler` and its credential NOT PROVISIONED live; enumeration FENCED; Polling
>   DISABLED; no scheduler pool / leader lock; D-SI-1 OPEN.**
> - **APPROVED (2026-10-03, decision only):** **D-SI-1 — disabled connector admission — APPROVED** (2026-10-03; decision / documentation only, commit `docs: resolve disabled connector admission`; NOTHING IMPLEMENTED). `connectors.enabled = false` is the authoritative kill-switch for NEW emitting executions: a disabled connector cannot begin a new emitting execution — Manual or Scheduled, Odoo sync, Odoo backfill (rebuild / force-republish, dry run included) and Business Central sync alike. SI-3 will carry `enabled` on the ONE H1b ownership read (`GetOwnershipRowAsync`, no second read) and refuse in the operational orchestrator after the read-only plan freeze, when the plan emits, BEFORE coverage, Vault, run row, source and dispatch: HTTP **409 `CONNECTOR_DISABLED`** (the existing registered code, status re-aimed from 422; no producer exists today), scheduler outcome `SKIPPED_BY_ADMISSION` / `connector_disabled`; no health change, no run row, no new audit action (backfill's `backfill_started` request audit stays first). Non-emitting operations stay available while disabled (test-connection, discovery, `reset_sync_state`, configuration, enable / disable, reads). Already-admitted runs are not cancelled; enumeration keeps `enabled = true`; ingest keeps its own disabled-binding refusal. Record: docs/06, "D-SI-1 decision".
> - **DONE + PUSHED (2026-10-04, source + disposable only):** **SI-3 — scheduler runtime wiring — DONE + PUSHED** (2026-10-04, source + disposable only; commit `feat: wire secure connector scheduler runtime`; D-SI-1 IMPLEMENTED as part of it). The API now contains the dedicated `orqentra_scheduler` data source (unpooled, NOT in the DI container — built by `OdooSchedulerService` from `ConnectionStrings:Scheduler` only when `Odoo:PollingEnabled = true`), its exact identity + SI-1 posture verification (at startup and at every leader tick), a session-level leader lock (`pg_try_advisory_lock(1330795859, 1)` held on ONE connection for the whole tick, released in `finally`), the fleet read (`organization_id, id` of `source_system = 'odoo' AND enabled = true`, ordered), sequential tenant re-entry into the shared `SyncNowAsync(Scheduled)` → H1b funnel, the D-SI-1 kill-switch (`c.enabled` in the ONE ownership read; emitting plans of a disabled connector refused after the read-only freeze, before coverage / Vault / run row / source / dispatch, 409 `CONNECTOR_DISABLED`, scheduler `SKIPPED_BY_ADMISSION` / `connector_disabled`), the `scheduler_database_verified` readiness check (polling on only), and truthful Polling (Odoo lists `polling` only when declared ∧ enabled ∧ verified; Business Central never). `ListAllEnabledBySourceSystemAsync` was DELETED from the request repository (not re-enabled). Disposable harness `scripts/test-scheduler-runtime-harness.ps1` 28 / 28 (30 / 30 with `-FullTenancy`) (SchedulerRuntimeRlsTests 14 / 14 on a V042 → bootstrap → V043 → grants → SI-2-provisioned database; every real-PostgreSQL Tenancy suite 406 passed / 0 failed / 11 env-gated skips on the same V043 database); full API aggregate 4272 passed / 0 failed / 465 env-gated skips; 25 mutation probes caught. **Polling DISABLED by default (`Odoo:PollingEnabled = false` in both appsettings); V043 frozen and NOT APPLIED live; `orqentra_scheduler` and its credential NOT PROVISIONED live; no live scheduler tick.** The runtime is ready for explicit DISPOSABLE Polling enablement only.
>   Record: docs/06, "SI-3".
> - **DONE + PUSHED (2026-10-04, tests / harness / docs only):** **SI-4 — scheduler disposable end-to-end — DONE + PUSHED** (2026-10-04, tests / harness / docs only; commit `test: rehearse scheduler identity end to end`; NO production source, SQL, grant, launcher, credential-tool, appsettings or compose change). `scripts/test-scheduler-e2e-harness.ps1` rehearsed the whole chain together from a clean disposable cluster (own labelled container, loopback-only ephemeral port, 5432 / 5433 refused, per-run marker on the database): F2a → Flyway V001..V042 → the committed SI-1 bootstrap (exact NOINHERIT posture, no password, owns nothing) → Flyway V043 exactly once (no V044) → the committed API and scheduler grant scripts (exactly SELECT `connectors(id, organization_id, source_system, enabled)`, no table-level, no write, no other relation) → the SI-2 tool (provision-credential into a TEMPORARY DPAPI store, SCRAM verifier, verify-role, verify-login with no owner credential, status consistent; the operator's profile store untouched) → the UNMODIFIED launcher `scripts/run-api-local.ps1`, twice: polling OFF (committed default, a corrupt scheduler store never read) and polling ON (only the established `Odoo__PollingEnabled` override; the launcher verified and injected `ConnectionStrings__Scheduler` child-scoped). The launcher's API child (its `-DotnetCommand` seam) is the rehearsal suite `Tenancy/SchedulerEndToEndRehearsalTests`: the PRODUCTION host (`WebApplicationFactory<Program>`, registered `OdooSchedulerService` included) configured only by the launcher's environment, with only Vault, the Odoo source (one HTTP-shaped source per tenant), the IAM token edge and the ingest transport faked; deterministic ticks drive the registered instance itself (its loop stopped by its own `StopAsync`, then its public `InitializeAsync` / `TickAsync`). Proven: polling off touches no scheduler authority (no session, lock, enumeration, tick or scheduled run) while manual sync works; polling on is verified, `scheduler_database_verified` healthy, ready, Odoo `polling` advertised and Business Central never; two replicas → exactly one leader, the non-leader does nothing, one physical scheduler connection holds the session lock (idle, last statement = the leadership check) through every candidate and releases it, then the other replica leads; the fleet is exactly enabled Odoo A1 + B1 as identity pairs; each candidate re-enters H1b under its own organization (ownership read → Vault → source → authenticated, fenced dispatch, in that order; distinct tenant data; no crossover); persisted run provenance `scheduled`, no Manual, no duplicate execution or dispatch; disable-after-enumeration → `SKIPPED_BY_ADMISSION` / `connector_disabled` with 0 run rows / Vault / source / dispatch / health change, re-enable admits again; a state-ineligible candidate is refused by the ordinary gate; a malicious cross-tenant hand-off is the privacy-preserving not-found; disappearance, source failure, enumeration failure (never an empty fleet), lost leader connection (no further candidate, no reacquire) and cancellation follow SI-3; unusable identities (wrong identity / password / unreachable / missing V043 policy / wrong grants / wrong policy) are refused, not ready, advertise no Polling and never fall back. The disposable cluster's statement log proves every statement of the scheduler pool ran as `orqentra_scheduler` and was identity / posture / lock / fleet only, while H1b reads and run rows were `orqentra_api`'s. Harness 102 / 102 with `-MutationProbes` (9 production mutations each caught and restored byte-identically; 82 / 82 without); secret scan clean. Regression: SI-1 authority harness 200 / 200; SI-2 credential harness 98 / 98; launcher suite 121 / 0 (PASS); SI-3 runtime harness 30 / 30 with `-FullTenancy` (SchedulerRuntimeRlsTests 14 / 14; every real-PostgreSQL Tenancy suite — H1b, D-SI-1, Odoo sync / backfill, Business Central, RLS — 406 passed / 0 failed / 24 env-gated skips on a V043 database); full API aggregate 4272 passed / 0 failed / 478 env-gated skips (465 before + the 13 SI-4 rehearsal tests, which run only as the launcher child). The two static inventories (scheduler scripts; connector-seeding fixtures) now list the SI-4 files. **Real development untouched: still V042 with V043 NOT APPLIED; `orqentra_scheduler` and its credential NOT PROVISIONED live; Polling DISABLED; no live tick, no live connector execution, no API restart.**
>   Record: docs/06, "SI-4".
> - **PASSED (2026-10-04, read only + docs):** **SI-5A — scheduler real-development cutover preflight — PASSED** (2026-10-04, read only + documentation; commit `docs: verify scheduler cutover readiness`; SI-5 IN PROGRESS). Live identity = the E6 environment (compose project `docker`, `orqentra-postgres` PostgreSQL 16.14, system identifier `7649818963451138082`, database `orqentra`, Kafka cluster `0HiIGPWVTGef2LFn6Qw9Gg`); Flyway head 042, 0 failed rows, no V043 row; no `orqentra_scheduler` role, policy, grant or credential; RLS enabled + forced on `connectors` with only `tenant_isolation` (every V043 precondition true); no scheduler session or advisory lock; F4 ingest (`1e4e5751…`), F5 validate (`5b15aa14…`, `contract_database_verified` true), classify and store ready. Fresh read-only `fleet-coverage` (Release build of the committed tool at `e9c0f1a`): exit 0, 1 row, 1 COVERED; 1 enabled Odoo candidate; data fingerprint identical before and after. **API STOPPED, IAM STOPPED and the durable Vault SEALED** (a host restart ended the manually launched API / IAM) are ACCEPTED as the safe pre-cutover state (SI-5A-R1, operator decision): the next API process must be the SI-3-capable build with Polling=false — the obsolete pre-SI-3 API is NOT restored. Bootstrap / V043 / grants / credential tooling, the pre-V043 backup + restore proof, the two-stage Polling=false → Polling=true rollout, the Polling override / disable mechanism, the live proof plan and the rollback boundaries are ready; no source remediation. **No live mutation: V043 NOT APPLIED; `orqentra_scheduler` and its credential NOT LIVE; Polling DISABLED.**
>   Record: docs/06, "SI-5A".
> - **DONE + VERIFIED (2026-10-04, operational):** **SI-5B — scheduler real-development cutover — DONE + VERIFIED** (2026-10-04, operational; documentation commit `docs: close scheduler identity cutover`; no executable change). Pre-cutover state re-verified exact (system id `7649818963451138082`, V042, no scheduler artifact, API / IAM stopped, Vault sealed). Backup `orqentra-pre-v043-20261004-090600.dump` (575,377 bytes, SHA-256 `542b7ddc…f731ad38`) restored into a disposable container: `pg_restore` exit 0, head 042, every data component identical. Committed `orqentra_scheduler_bootstrap.sql` → exact posture (LOGIN, NOINHERIT, every other attribute false, no membership, owns nothing, no password) → Flyway pre-validate (44, V043 the only pending) → V043 applied once (09:07:47Z, checksum `-2097496559`, by `orqentra_dev`) → post-validate (44, no ignore flag) → committed `orqentra_scheduler_grants.sql` (exactly SELECT `connectors(enabled, id, organization_id, source_system)`; no table-level, write, other relation, sequence or schema CREATE; policy `orqentra_scheduler_fleet_select` exact; `tenant_isolation` intact; RLS enabled + forced). Application data unchanged by the database cutover. SI-2 `provision-credential` (DPAPI `%USERPROFILE%\.orqentra-pg-scheduler.xml`; direct SCRAM login; 14 denials; wrong password refused), `verify-role`, `verify-login`, `status` = consistent. The operator unsealed Vault and started IAM through the human-confirmed path. **Stage 1:** the SI-3 API built from HEAD (no `-SkipBuild`) with `-DisableOdooPolling` — readiness 200 without a scheduler check, no scheduler session / lock / tick / run, Odoo `polling` absent, authenticated read OK, foreign 404, anonymous 401. **Stage 2:** relaunched with `Odoo__PollingEnabled=true` in the launcher's process only — credential verified and injected child-only; `scheduler_database_verified` healthy; Odoo `polling` present. **First tick (09:29:54Z):** one `orqentra_scheduler` / `orqentra-scheduler` session held the session advisory lock (1330795859, 1) from before the run began until it finished, idle on the leadership check while the API identity did the tenant work, then released and closed; `ENUMERATED count=1`; candidate `a1b2c3d4…` / org `…0001` STARTED; run `e92f4d64…` `trigger=scheduled`, `success`, 52 fetched / 0 dispatched / 52 duplicates / 0 failed (legitimate dedup); no raw-topic, DLQ or ingest change; no SKIPPED / INFRASTRUCTURE_FAILED / OVERLAP; health unchanged. Post: head 043, no V044, role / policy / grants exact, API still no fleet view, credential consistent, fresh `fleet-coverage` exit 0 (1 row, 1 COVERED); connector identity / configuration / enabled / declaration / history / discovery / organizations unchanged; F4 / F5 (`contract_database_verified`) / classify / store ready; secret scan clean. **Polling is LIVE (operational override); the checked-in default stays false; emergency disable = stop the API and relaunch with `-DisableOdooPolling`.**
>   Record: docs/06, "SI-5B". **CONNECTOR SCHEDULER IDENTITY — DONE + VERIFIED** (2026-10-04).
> - **DESIGN COMPLETE (2026-10-04, docs only):** **Add Connector frontend workflow — AUDIT + UX / SECURITY DESIGN COMPLETE; IMPLEMENTATION NOT STARTED** (2026-10-04, documentation only; commit `docs: design add connector workflow`). The control is a deliberately hard-disabled placeholder (`ConnectorsPage.tsx`: literal `disabled`, no handler, "coming soon" tooltip, rendered only for `canManage`) — the historical "reason UNKNOWN" is closed. The approved workflow is catalog → registration (`POST /v1/connectors`, server-owned `credential_ref` / organization / id, auto-enabled) → the existing schema-driven configuration + write-only secrets `PUT …/configuration` → Test Connection (verification) → optional Discovery with a guarded declaration update from the server's `missing_event_types`; partial creation is recoverable persisted state (no delete contract exists, so no fake rollback). **Backend gap: ADD CONNECTOR FRONTEND REQUIRES A NAMED BACKEND PREREQUISITE — AC-0, a read-only connector registration catalog (`GET /v1/connector-types`)**: no endpoint exposes adapter descriptors, declarable / required / initial event types or registration defaults before a connector exists. Also recorded: the frontend never reads the capabilities endpoint and Business Central has no action row (AF-4). Slices: AC-0 → AF-1 … AF-5, each separately authorized. Record: docs/06, "Add Connector frontend workflow".
> - **DONE + PUSHED (2026-10-04):** **AC-0 — connector registration catalog — DONE + PUSHED** (2026-10-04; commit `feat: add connector registration catalog`). `GET /v1/connector-types` (`ConnectorManage`) returns, in ordinal `source_system` order, exactly the registered adapters (`dynamics365_business_central`, `odoo`) with display name, `connector_type`, type capabilities, offered auth / transport, default polling interval, declarable / required / initial event types (the registration wire model) and server registration defaults. Derived from the production adapter registry and each descriptor's new catalog-only `RegistrationProfile` — registration validation never reads it, so `POST /v1/connectors` (and `PUT`) accept exactly what they accepted before (16-case compatibility snapshot captured first, identical after; Odoo `oauth2` / `webhook` still accepted). Odoo offers `api_key` / `polling` and starts with the producible set of its no-snapshot fallback plan (computed, 3 `sale_order_*` types); Business Central offers `oauth2` / `polling` transport with no Backfill and no Polling capability and its exact required set. No database, Vault, source, scheduler or tenant data; no migration. 36 new tests; 19 / 19 mutation probes caught; aggregate 4308 / 0 / 478 env-gated skips. Record: docs/06, "AC-0".
> - **DONE + PUSHED (2026-10-04):** **AF-1 — Add Connector entry + type choice — DONE + PUSHED** (2026-10-04; commit `feat: add connector type selection`; frontend only). The admin-only (`canManage`) Add Connector button is enabled and opens a Fluent v9 dialog that reads `GET /v1/connector-types` on open and offers exactly the server's entries, in the server's order, as a single-choice radio list labelled by `display_name` (a type unknown to the frontend renders like any other). Loading / empty / generic-error-with-Retry / 403 states; selection kept only in memory and dropped on close; Esc and Close return focus. No connector is created, no configuration or secret is collected, no create / continue action exists, no execution action or action row changed. Non-manage roles still get no control. The stale "coming soon" placeholder is gone. Tests: dialog, page, roles, service and a backend frontend-contract test (the TS types equal the AC-0 DTOs); 16 / 16 mutation probes caught. Pre-existing and unrelated: `GlobalSearch.test.tsx` hangs (also at clean HEAD), so the full frontend run is reported per file. Record: docs/06, "AF-1".
> - **DONE + PUSHED (2026-10-04):** **AF-2 — Add Connector registration + configuration — DONE + PUSHED** (2026-10-04; commit `feat: add connector registration workflow`; frontend only, backend contracts unchanged). The admin Add Connector dialog now runs TYPE → REVIEW → CREATE → CONFIGURE. The review shows the selected `GET /v1/connector-types` entry; one offered auth method / transport is shown as platform-set, several require a choice among the offered values only; the polling interval is the catalog default (no editable field); the initial / required event types are checked and locked, other declarable types may be added explicitly. The `POST /v1/connectors` body is built field by field from that entry alone — no credential_ref, organization, id, enabled or health, no frontend defaults. Create is the first persistent mutation: one activation = one POST (synchronous guard + focusable-disabled button), never retried; 4xx keeps the review with safe copy (422/400 server validation messages); no answer / 5xx / 408 / unreadable 201 is reported as UNKNOWN, the list is refreshed and no further Create is offered. After 201 the list is refreshed through the page loader and the existing generic configuration editor opens — as a sibling dialog, after the Add dialog unmounts — for the RETURNED `connector_id` (schema-driven fields, ETag / If-Match, one coordinated PUT, write-only Retain / Set / Clear, recovery states unchanged). Closing it, or a failed save, leaves the connector persisted and recoverable from its row; there is no rollback, delete or second POST, and nothing is stored in the browser. Not claimed verified: Test Connection, Discovery and declaration repair are NOT in the Add flow (AF-3). Tests: workflow, builder, client, controlled panel, page add-flow and a backend contract pin (TS request ⊆ RegisterConnectorRequest, every [Required] field, no credential_ref); 31 / 31 mutation probes caught. `GlobalSearch.test.tsx` still hangs (pre-existing, unexecuted). Record: docs/06, "AF-2".
> - **DONE + PUSHED (2026-10-04):** **AF-3 — Add Connector verification + discovery + declaration — DONE + PUSHED** (2026-10-04; commit `feat: add connector verification workflow`; frontend only, backend contracts unchanged). A successful configuration save in the Add flow now closes the editor and opens a separate "Verify connector" dialog for the returned `connector_id`. Test Connection is an explicit button (offered only when the catalog entry lists `test_connection`): one activation = one `POST /v1/connectors/{id}/test-connection` with no body, fenced while pending, never retried; afterwards the configuration is re-read and the server's `configuration_verified` alone decides "Connection verified." (a 200 or a `succeeded` status alone never does). Failure keeps the connector and configuration, with explicit Retry Test Connection and Edit configuration (the existing editor; saving there returns to a fresh, unverified VERIFY). Discovery is offered only after verification and only for `discovery`-capable types, never auto-run; its H1c `event_type_coverage` is shown. Missing event types are listed and declared ONLY on an explicit "Declare missing event types": each resolves by exact identity to the catalog's own `declarable_event_types` object (an unknown type fails closed with no repair), the current declaration is re-read from `GET /v1/connectors/{id}` and the partial `PUT /v1/connectors/{id}` sends only `event_type_definitions` = current (preserved) ∪ the missing definitions; no fence field, no retry, an unknown outcome withdraws Declare until Discovery runs again, and Discovery is never re-run automatically. No Sync, Backfill or Polling control. Tests: verification dialog, Add-flow integration (stale-verification, multi-instance, 404), merge helper, declaration client, backend contract pin; 24 / 24 mutation probes caught. Known limitation until AF-4: outside the Add flow, Test / Discovery remain available only through the existing Odoo row actions (no generic / Business Central row actions). Record: docs/06, "AF-3".
> - **DONE + PUSHED (2026-10-05):** **AF-4 — Capability-driven generic connector actions — DONE + PUSHED** (2026-10-05; commit `feat: add capability-driven connector actions`; frontend only, backend production unchanged). A connector whose `source_system` has no registered adapter action component now gets `GenericConnectorActionRow` through `resolveActionRow(CONNECTOR_ADAPTERS, source_system, GenericConnectorActionRow)` (a compile-time fallback, never registered under a key; Odoo keeps `OdooActionRow` unchanged). The generic row reads `GET /v1/connectors/{connector_id}/capabilities` (ConnectorRead) once per mount and only for a ConnectorOperate role (admin / executive / manager); analyst / employee render nothing and request nothing. Each control needs BOTH that permission and the exact identifier in the per-connector response: `test_connection` -> Test Connection, `discovery` -> Run Discovery, `sync` -> Sync Now (`POST .../sync`, no body, server-recorded Manual); `incremental_sync` is the hint under the one Sync button, never a second button. Backfill, Polling, webhook and grpc_streaming never become row controls (Odoo's specialised Rebuild Events drawer is the only backfill UI). Nothing is inferred from source_system, connector_type, transport_mode or registration flags; loading and any load failure (403 / 404 / 409 / 5xx / malformed / another connector's id) offer no operation, with explicit Retry only for transient failures; a 404 reloads the list. One activation = one connector-id request with no body, fenced per row while pending, never retried; Discovery reports H1c coverage (missing event types listed) and never declares. The page list is not reloaded automatically after an operation (its reload unmounts every row and would erase the result); a successful sync reports its completion through `onLatestSync`. Business Central therefore gains Test Connection / Run Discovery / Sync Now and no Backfill or scheduled Polling, purely from its capability response. Tests: generic row (capability matrix, BC, failure, roles, operations, multi-instance, a11y, privacy, source guards), page + roles + registry + client, backend contract pin; 17 / 17 mutation probes caught.
> - **DONE + PUSHED (2026-10-05):** **AF-5-H1 — Real-browser harness prerequisite — DONE + PUSHED** (2026-10-05; commit `test: add frontend browser harness`; test infrastructure only, no product, backend or migration change). AF-5 had blocked at its tooling gate (no real-browser runner existed). Playwright (`@playwright/test` 1.63.0, web-dashboard devDependency only; lockfile adds exactly `@playwright/test`, `playwright`, `playwright-core`) is adopted for isolated frontend real-browser tests; Chromium (Playwright build 1243) is provisioned machine-locally under `%LOCALAPPDATA%\ms-playwright` and never committed. `apps/web-dashboard/playwright.config.ts` runs `browser/**/*.pw.ts` (suffix keeps them out of Vitest) against its own Vite server on `127.0.0.1:5199` (never the operator's 5174) with `VITE_ORQENTRA_API_URL` / `VITE_ORQENTRA_IAM_URL` pointed at the unresolvable `api.orqentra.test` / `iam.orqentra.test`; projects `chromium-desktop` 1440x900 and `chromium-tablet` 1024x768; traces OFF (they would record request bodies), screenshots only on failure into the git-ignored `browser/.artifacts/`. `browser/harness.ts` routes every request: frontend origin continued, mock origins fulfilled only by registered mocks (calls recorded in memory with body text), everything else aborted and recorded, and the fixture fails any test that produced an unexpected request or foreign WebSocket. The session is a mocked IAM refresh returning an unsigned synthetic JWT — no password, token or production auth bypass. `pnpm --filter @orqentra/web-dashboard test:browser` runs it. The smoke (5 tests x 2 viewports, 10 / 10) proves Add Connector opens one Fluent dialog in real Chromium with the mocked catalog, focus enters the modal and returns to Add Connector, keyboard Tab / Enter / Space / Esc works, request bodies, storage and console are inspectable, and an escape attempt is blocked; 6 / 6 harness mutation probes caught. It does NOT close any AF-5 obligation.
> - **DONE + PUSHED (2026-10-05):** **AF-5 — Add Connector accessibility + browser + regression closeout — DONE + PUSHED** (2026-10-05; commit `fix: keep connector workflow focus and row actions reachable`; frontend + browser tests + docs; backend, migrations and runtime unchanged). Run on the AF-5-H1 Playwright / Chromium harness (build 1243) at 1440x900 and 1024x768 against a stateful synthetic ConnectorWorld (registration, configuration revision / ETag / write-only secret, Test, Discovery coverage, declaration read / replace, per-connector capabilities, Sync) with the fail-closed network guard. Proven in real Chromium: the AF-1 entry (keyboard, one dialog, accessible title / description, announced loading, server order, settled focus return after Esc and Close); one representative KEYBOARD-ONLY Add flow type → review → Create (one POST under double activation, catalog-derived body) → configuration (Tab / Shift+Tab stay inside, field errors associated, write-only secret) → Verify (no automatic Test) → Test (one body-less POST, verified only after the authoritative re-read) → Discovery (not automatic, missing types listed, nothing declared) → explicit declaration (re-read, current ∪ missing catalog object, one PUT, no fence field, Discovery not re-run) → Finish (truthful notice; connector stays); a failed Test; partial recovery after a closed configuration (no DELETE, no second POST, row Configure recovers); catalog failure; Business Central generic row (Configure / Test / Run Discovery / Sync Now; no Incremental button, Backfill or Polling) with fenced, announced, body-less, unretried operations; a 403 operation; Odoo's specialised row (generic row and capability route unused); two same-source instances isolated; capability failure fails closed with explicit Retry. A rAF modal probe proved for every test: never two dialogs at once, never focus outside the active modal or on BODY for > 250 ms. The per-test synthetic secret appeared ONLY in the one configuration PUT — never in other requests, URL, storage, console, page errors or the DOM after save; traces off. Observed origins: the isolated frontend (HTTP + Vite HMR socket) and the two mock origins only; unexpected requests 0. THREE NARROW FRONTEND FIXES the browser exposed: (1) Verify's pending actions used `disabled`, dropping focus out of the modal (Tabster restored it to Add Connector behind it) — now `disabledFocusable`, and focus moves to Finish when Declare is removed; (2) at 1024 px the connector table's fixed columns collapsed the Connector column to 0 px so row controls lay under neighbouring cells — the table now has a 1000 px minimum inside a horizontally scrolling region (desktop unchanged); (3) the AF-4 generic row's capability alert did not wrap, leaving its Retry under the next cell — its MessageBars are now `layout="multiline"`. No new semantics. Browser 32 / 32 (x3 stable); Vitest 49 files / 821; browser mutation probes 20 / 20 caught. **ADD CONNECTOR FRONTEND WORKFLOW — DONE + VERIFIED.**
> - *(Superseded 2026-10-05: "NEXT: NO NAMED FRONTIER" — the operator selected Option A.)*
> - **CURRENT NAMED FRONTIER: BUILD ORDER STEP 13 — entity registry, alias matching, merge proposals and dependency graph bootstrapping — IN PROGRESS** (design checkpoint).
> - **DONE + PUSHED (2026-10-05, docs only):** **Step 13 entity registry — AUDIT + DESIGN** (commit `docs: design entity registry and resolution`): `docs/03_BACKEND_RULES.md` → "Build Order Step 13" (D-S13-1 … D-S13-15, slices S13-1 … S13-9, S13-G). The design records the STEP 13 DESIGN BLOCKER — ENTITY INPUT CONTRACT GAP and resolves it through prerequisite slice S13-1. Exact identity is corrected to `(organization_id, connector_id, source_model, source_id)`. Thresholds: auto-link `> 0.92` (cross-source only), proposal `0.75–0.92` inclusive, new `< 0.75`. Historical `ent_proposed_*` events: FORWARD ONLY. FUTURE V044 REQUIRED (not created). Pending operator decisions: D-S13-2 (entity type vocabulary) and D-S13-12 (pg_trgm).
> - **APPROVED (operator, 2026-10-05):** **D-S13-2**: entity vocabulary `equipment, team, location, system, person` + **`party`, `product`**; S13-1 mapping `res.partner` → `party`, `product.template` → `product` only (no Business Central mapping). **D-S13-12**: **pg_trgm** for the future V044, candidate retrieval / bounding only (`LIMIT 50`); **Jaro-Winkler stays the final scorer**; thresholds unchanged.
> - **DONE + PUSHED (2026-10-05, docs only):** **Step 13 design correction + operator decision closeout** (commit `docs: close entity registry design decisions`). D-S13-16 freezes evidence-versioned proposals: an unkeyed SHA-256 `evidence_fingerprint` (`v<policy>:<hex>`) over a length-prefixed, tenant- and unordered-pair-bound tuple of type, normalized names and `MATCHING_POLICY_VERSION`; a per-alias `subject_evidence_digest` trigger; two evaluation points (canonical birth + evidence-change re-evaluation, proposal band only, never a re-link); V044 U1 (pair + fingerprint, all statuses) and U2 (one pending per pair) plus a terminal-row guard trigger. Same-evidence rejection is suppressed; materially changed evidence reopens exactly once. The earlier "only at birth" and "never re-proposed" statements are superseded.
> - **DONE + PUSHED (2026-10-06, docs only):** **Step 13 pending-proposal staleness + attribution correction** (commit `docs: fix entity proposal staleness design`; D-S13-17). Stale pending rows are superseded (`evidence_changed`) and never left approvable. Attribution is through `subject_alias_id`. U3 allows one pending row per alias. Supersede metadata is separate from review metadata. A DB transition guard separates the resolver (supersede only) from the API (approve / reject / `entity_merged`).
> - **DONE + PUSHED (2026-10-06):** **S13-1 — entity subject contract** (commit `feat: add Odoo entity subject carriers`). Odoo stamps adapter-owned, catalog-driven `_source_entity_type` / `_source_entity_name` only for `res.partner` → `party` and `product.template` → `product`. Ineligible models are byte-identical, the resolver is unchanged and not consuming the carriers, and nothing is deployed.
> - **DONE + PUSHED (2026-10-06):** **S13-2 — database authority** (commit `feat: add entity registry database authority`). V044 in source, frozen `e85b76e6…167c`, **NOT applied live**; pg_trgm proved on disposable PostgreSQL only; `orqentra_resolve` bootstrap and grants plus the V044-conditional API entity grants are source tooling only (not provisioned, no credential); FORCE RLS retained. Harness 195 / 195 with 26 / 26 mutations caught.
> - *(Superseded 2026-10-07: "NEXT: S13-3 — resolver core, NOT MOUNTED. NOT STARTED".)*
> - **DONE + PUSHED (2026-10-07):** **S13-3 — resolver core, NOT MOUNTED** (commit `feat: add unmounted entity resolver core`). The persistent registry core lives in `services/orqentra-resolve/src/entity-registry/`: subject reader, exact identity `(organization_id, connector_id, source_model, source_id)`, shared-vector name key, Jaro-Winkler (code points, p 0.1, prefix 4), bounded pg_trgm retrieval (`LIMIT 50`), the frozen classifier (`> 0.92` / `0.75–0.92` / `< 0.75`), D-S13-16 digests, PostgreSQL-authoritative birth / auto-link / proposal / evidence-change transactions (D-S13-17.7 order), single-retry 23505 concurrency and a positive-only cache contract. **NOT MOUNTED** (permanent guard); live resolver behaviour unchanged; V044 frozen, NOT applied live; no resolver credential. Disposable harness 128 / 128 checks with 36 / 36 mutations caught.
> - *(Superseded 2026-10-07: "NEXT: S13-4 — resolver mount. NOT STARTED".)*
> - **DONE + PUSHED (2026-10-07):** **S13-4 — resolver mount** (commit `feat: mount persistent entity resolver`). The S13-3 core is **MOUNTED IN SOURCE** behind `ENTITY_REGISTRY_PERSISTENT_ENABLED`, **checked-in activation FALSE** (disabled = the exact legacy resolver, no database, no new required variable). Enabled: startup verifies the `orqentra_resolve` posture and the frozen V044 contract (fail closed); events with a valid approved subject resolve through PostgreSQL; the cache is a PostgreSQL-confirmed hint (**survivor-safe**: a merged canonical can never be emitted from a TTL); eligible infrastructure failures throw and redeliver, never degrade to `ent_proposed_*`; all other events keep the legacy path; the resolved-event wire contract is unchanged (no classify / enrich change). **Live deployment NOT performed; V044 frozen / NOT applied live; no live resolver credential.** Disposable Kafka + Redis + PostgreSQL harness 74 / 74 checks, mounted E2E 34 / 34, mutations 21 / 21 caught (4 E2E-required mutations additionally failed the mounted E2E on its own).
> - *(Superseded 2026-10-07: "NEXT: S13-5 — credential + runtime tooling. NOT STARTED".)*
> - **DONE + PUSHED (2026-10-07):** **S13-5 — credential + runtime tooling** (commit `feat: add resolver credential runtime tooling`). CurrentUser-DPAPI `orqentra_resolve` password tooling (`scripts/resolve-db-credential.ps1`) and the explicit persistent-resolver runtime tool + resolver-only overlay (`scripts/resolve-runtime.ps1`, `infra/docker/docker-compose.resolve-db.yml`): IMPLEMENTED IN SOURCE, DISPOSABLE-PROVEN, **NOT PROVISIONED / NOT ACTIVATED LIVE**. Credential presence never activates; tracked activation stays disabled; V044 frozen, NOT applied live; real development unchanged (V043). Harness 89 / 89 suite checks (run 2); the matrix run 214 / 214 checks, mutations 28 / 28 caught (21 by the static guard, 7 by the disposable suite with recorded evidence). S13-3 corrected evidence retained: 127 / 127, 36 / 36.
> - **DONE + VERIFIED (2026-10-08):** **S13-5 verification closeout** (commit `test: harden resolver grant verification proof`). **Grant-verification non-vacuity: DIRECTLY PROVED.** One unauthorized resolver privilege outside the committed matrix (`UPDATE (status)` on `entity_canonical`, invisible to every other check) with a valid credential and scram: verify-role, rotate-password and the activation preflight each exit non-zero with exactly `[refusal: GRANT_DRIFT]`; no resolver started, store and database password unchanged, drift not repaired; clean grants → both pass again. With ONLY the matrix comparison removed, the same fixture passes verify-role (known exit 0, no class) and the targeted assertion catches it **directly**. The tool now tags every verification refusal with a closed, secret-free class (`ROLE_ABSENT`, `ROLE_DRIFT`, `GRANT_DRIFT`, `V044_CONTRACT`, `PASSWORD_STATE`); the harness accepts a refusal only as a KNOWN non-zero exit AND that token (verification prose also appears in success output). Full matrix re-run: **240 / 240 checks; 28 / 28 mutations caught** (21 static guard, 7 disposable suite — grant, posture and V044 gate removals each caught DIRECTLY by their own gate assertion); unknown child exits 0; controls green before and after; every file restored byte-identically. Static guard 57 / 57; bounded-process 8 / 8. The implementation record's "caught indirectly" grant-mutation evidence is **SUPERSEDED / NOT AUTHORITATIVE**. S13-3 corrected evidence retained: 127 / 127, 36 / 36. `docs/08_SECURITY_RULES.md` control-character hygiene done. V044 frozen / NOT applied live; real development unchanged (V043).
> - *(Superseded 2026-10-08: "NEXT: S13-6 — entity / proposal API. NOT STARTED".)*
> - **DONE + PUSHED (2026-10-08):** **S13-6 — entity / proposal API** (commit `feat: add entity proposal api`). The five frozen `/v1/entities` routes are IMPLEMENTED IN SOURCE, DISPOSABLE-PROVEN, **NOT DEPLOYED LIVE**: `EntityRead` / `EntityManage` over the unchanged V028 roles, tenant from the token + FORCE RLS as the literal `orqentra_api`, privacy-safe 404s, minimized DTOs, the row-locked pending-only target-survives merge transaction (alias move, one-hop re-pointing, sibling `entity_merged` supersession, in-transaction audit), immutable terminal history. Harness suites 119 / 119; mutations 36 / 36 caught directly; Tenancy regression on V044 green; API aggregate 4449 / 0 failed. V044 frozen, NOT applied live; real development unchanged (V043).
> - *(Superseded 2026-10-09: "NEXT: S13-7 — merge review UI. NOT STARTED".)*
> - **DONE + PUSHED (2026-10-09):** **S13-7 — merge review UI** (commit `feat: add entity merge review ui`). The web dashboard implements the approved EntityRead entity list / detail / alias experience and the merge-proposal review surface against the UNCHANGED S13-6 backend: admins get explicit, direction-safe (target survives), pending-only Approve / Reject with confirmation, 409 refresh and accessible focus; analysts get the same read surface without mutation controls; terminal history is read-only; internal fingerprints / digests / attribution are absent from the browser contract. Entities frontend + Merge Review UI IMPLEMENTED IN SOURCE, NOT deployed; S13-7 Vitest 93 / 93, Playwright 46 / 46 (mocked fail-closed network), mutation 32 / 32 caught directly (harness 73 / 73; controls green before and after); Vitest aggregate 914 / 914, Playwright 78 / 78. No dependency-graph UI. V044 frozen, NOT applied live; real development unchanged (V043).
> - *(Superseded 2026-10-10: "NEXT: S13-8 — disposable E2E. NOT STARTED".)*
> - **DONE + VERIFIED + PUSHED (2026-10-10):** **S13-8 — disposable E2E** (commit `test: prove entity registry disposable e2e`). The complete Step 13 entity-registry path is proved across isolated disposable infrastructure: S13-1 Odoo carriers (parity-pinned to the real mapper) feed the REAL persistent resolver through real Kafka; the restricted `orqentra_resolve` on the frozen V044 produces the canonical / alias / proposal state; the restricted `orqentra_api` serves the tenant-safe EntityRead / EntityManage surface; the real browser reads, reviews, approves and rejects through it; approval is proved through to target-survives resolver replay, stale-cache survivor correction, audit, tenant isolation and at-least-once redelivery. CONTROL 29 / 29, mutation 28 / 28 counted mutants (25 in run A + 3 repaired in run B; 1 equivalent excluded) caught directly; no production source changed. **Cross-service entity path: DISPOSABLE-PROVEN.** V044 frozen, NOT applied live; real development unchanged (V043).
> - *(Superseded 2026-10-11: "NEXT: S13-9 — real-development cutover. NOT STARTED".)*
> - **PRE-CUTOVER READINESS GO (2026-10-11, read only + docs):** **S13-9A — real-development cutover preflight** (commit `docs: record entity cutover preflight`). Real development verified ready: head V043, entity tables empty, pg_trgm already present (docker init), restricted roles exact, `orqentra_resolve` absent, image supply restored, durable Vault unsealed by the operator by hand, backup / restore rehearsed (amended procedure), S13-1 boundary effect accepted. The forward-only S13-9B order (resolver first; API with Polling off; frontend; controlled smoke; Polling) is frozen in `docs/03_BACKEND_RULES.md` → "S13-9A". Nothing migrated, provisioned, deployed, restarted or toggled.
> - *(Superseded 2026-10-11: "NEXT: S13-9B — real-development cutover execution. NOT AUTHORIZED".)*
> - **DONE + VERIFIED (2026-10-11, operational):** **S13-9B1 — database + resolver cutover** (commit `docs: record entity database resolver cutover`). Fresh restore-proven backup → frozen **V044 APPLIED LIVE** exactly once (checksum `865528881`; pg_trgm pre-existed) → `orqentra_resolve` bootstrap + exact grants → the S13-2 API entity grants (API DOWN) → live CurrentUser-DPAPI resolver credential, SCRAM / posture verified → `resolve-runtime.ps1 -Action activate`: **persistent resolver ACTIVE + HEALTHY** (`entity_registry_database_healthy`), lag 0, entity tables 0 / 0 / 0. API, IAM, frontend and Polling remain OFF; no vendor contact; no smoke. Record: `docs/03_BACKEND_RULES.md` → "S13-9B1".
> - *(Superseded 2026-10-12: "NEXT: S13-9B2 — API + frontend + live smoke + Polling. NOT AUTHORIZED".)*
> - **DONE + VERIFIED (2026-10-12, operational):** **S13-9B2A — API + IAM + frontend activation** (commit `docs: record entity application activation`). After the overnight sleep stopped the stack, an operator-approved `docker start` restart (persistent resolver configuration preserved) and a manual Vault unseal; then the operator-run `start-local-dev.ps1 -SkipDockerStack -SkipFrontend` (CONFIRM) brought **IAM** and the **HEAD API** up, and the **S13-7 frontend** was started on :5174. All healthy and stable over 5 minutes; **Polling OFF**; **entity registry EMPTY**; **no vendor contact**. Record: `docs/03_BACKEND_RULES.md` → "S13-9B2A".
> - *(Superseded 2026-10-12: "NEXT: S13-9B2B — controlled Odoo smoke + Polling restore. NOT AUTHORIZED".)*
> - **DONE + VERIFIED (2026-10-12, operational):** **S13-9B2B — controlled Odoo smoke + Polling restore** (commit `docs: close entity registry live cutover`). An operator edit of existing `res.partner` 9 and one manual Sync produced the persistent `party` canonical `ent_818a2d02-3a12-470a-9e8f-1417d80d03cc`; a second edit + Sync resolved `exact` to the same canonical (1 canonical / 1 alias / 0 proposals). Admin read, analyst read-only with direct approve 403, manager without Entities — no bypass. Polling restored by the SI-5B API-only relaunch; `scheduler_database_verified` healthy; two scheduled ticks clean. Record: `docs/03_BACKEND_RULES.md` → "S13-9B2B".
> - **S13-9 — REAL-DEVELOPMENT ENTITY REGISTRY CUTOVER: DONE + VERIFIED (2026-10-12).** Step 13 entity-registry delivery is LIVE and verified (V044 live + frozen; restricted persistent resolver, Entity API, IAM and Entities UI live; Polling live with checked-in default false). **S13-G: STILL BLOCKED ON STEP 12 GRAPH ENGINE** — separate roadmap resolution required before any graph work.
> - **DONE + PUSHED (2026-10-12, read only + docs):** **S12-G0 — Step 12 graph-engine gap audit + design** (commit `docs: design graph engine foundation`). Exact gap documented (no engine; AGE not available in the official `postgres:16-alpine`; both dev orgs `enterprise` → `neo4j`; resolver routing hardcodes `age`; enrich returns `[]`; no graph topics, per-org routing record or dependency contract). Design frozen in `docs/03_BACKEND_RULES.md` → "S12-G0"; operator decisions D-G1…D-G5 open. **NEXT (proposed, NOT authorized): S12-G1** after D-G1 / D-G2. S13-G stays BLOCKED; Step 14 not started.
> - **DONE + PUSHED (2026-10-12, source + disposable proof):** **S12-G1 — AGE engine foundation** (commit `feat: add age graph engine foundation`). D-G1 Option A (local development) and D-G2 Option A APPROVED; AWS topology DEFERRED. Pinned PostgreSQL 16 + AGE 1.6.0 image source, engine-agnostic graph port, AGE adapter and per-org namespace primitive (`packages/shared-graph`), proven on a disposable cluster (V001 → V044 intact, two-org isolation, RLS + org-stamp CHECK on AGE storage, non-superuser runtime, bounds, typed failures; mutation matrix fully direct). **Live graph engine NOT cut over.** Record: `docs/03_BACKEND_RULES.md` → "S12-G1". **NEXT (proposed, NOT authorized): S12-G2** — runtime identities, grants, credential tooling, health / readiness. S13-G stays BLOCKED; Step 14 not started.
> - **DONE (2026-10-13, measurement + design):** **S12-G5M — local capacity measurement** (commit `docs: measure enterprise graph local capacity`). Measured full stack: host available ≥ 4.33 GB, containers ~1.9 GB, host processes ~0.5 GB, WSL retaining ~2.1 GB after stop. Two dedicated Neo4j fit only with tuning (projected ~3.6 GB reserve) → **Option B REQUIRES LOCAL RESOURCE TUNING. NEXT: S12-G5T (not authorized).** Record: `docs/03_BACKEND_RULES.md` → "S12-G5M".
> - **BLOCKED (2026-10-13, read-only preflight):** **S12-G5A — Enterprise Neo4j live-cutover preflight** (commit `docs: plan enterprise graph live cutover`). D-G3 Option B APPROVED (Enterprise dev orgs keep dedicated local Neo4j; no retiering). 2 serving Enterprise orgs → 2 dedicated instances; projected host headroom ~2.4 GB < 3 GB → **capacity NOT proven**; S12-G5P tooling and a persistent licence approval also required. Nothing cut over; V045 not live. Record: `docs/03_BACKEND_RULES.md` → "S12-G5A". **NEXT: capacity decisions + S12-G5P (not authorized).**
> - **DONE + PUSHED (2026-10-13, source + disposable proof):** **S12-G4 — Neo4j adapter + isolated disposable proof** (commit `feat: add neo4j graph adapter foundation`). Official digest-pinned Neo4j 5.26.31 Enterprise (Evaluation Agreement, operator-approved), driver 6.2.0, TLS-only, dedicated-instance tenant binding, exact reader / writer / provisioner RBAC, server-side timeouts, engine selection through the S12-G3 route; V045 unchanged (credential ref = root). Live Neo4j / AGE NOT cut over; D-G3 unresolved; S13-G BLOCKED; Step 14 NOT started. Record: `docs/03_BACKEND_RULES.md` → "S12-G4". **NEXT: D-G3 + S12-G5 live-cutover planning (not authorized).**
> - **DONE + PUSHED (2026-10-13, source + disposable proof):** **S12-G3 — per-organization graph routing authority** (commit `feat: add per-org graph routing authority`). D-G4 Option A implemented: V045 `organization_graph_routing` FROZEN SOURCE-ONLY (real development stays V044); resolver hardcoded `age` removed, fail-closed route read; engine selection with no fallback. Live graph routing NOT cut over; D-G3 unresolved; Neo4j NOT started; S13-G BLOCKED; Step 14 NOT started. Record: `docs/03_BACKEND_RULES.md` → "S12-G3". **NEXT (proposed, NOT authorized): S12-G4 — Neo4j adapter + disposable proof.**
> - **DONE + PUSHED (2026-10-12, source + disposable proof):** **S12-G2 — AGE runtime security + health foundation** (commit `feat: harden age graph runtime security`). Reader technically read-only (wrapper-only access; no AGE / table / schema rights); writer least-privilege typed upserts; no variable-length traversal — server-enforced per-hop timeouts with no lingering backend; exact grant verification; separate writer / reader DPAPI credential tooling (no real credential); fail-closed readiness. Live AGE NOT cut over. Record: `docs/03_BACKEND_RULES.md` → "S12-G2". **NEXT (proposed, NOT authorized): S12-G3** — per-org graph routing authority, after D-G4. S13-G stays BLOCKED; Neo4j not started; Step 14 not started.
> - **BLOCKED:** Step 13 dependency-graph implementation, on the Step 12 graph engine (no AGE / Neo4j; `orqentra-graph` is README-only).
> - **UNTOUCHED by Step 13 so far:** E6 / F3 / F4 / F5 / the event-type barrier, V042, V043, Scheduler Identity, Polling, Add Connector, the connectors and Vault. *(Superseded clause: "Real development is unchanged." Since S13-9B1, real development carries V044, `orqentra_resolve` + its credential and the active persistent resolver.)* *(Superseded clause: "Polling" — S13-9B2B relaunched the API with the operational Polling override; Scheduler Identity itself is unchanged.)*
> - *(Superseded wording, kept for history: "NOT STARTED: Connector Scheduler Identity; the Add Connector frontend workflow (not approved)". Both are DONE + VERIFIED.)*
>
> See **CURRENT LEDGER — Item 12 closeout, Platform Pipeline Hardening and the event-type workstream** at
> the end of this file.

*(This block replaced a CURRENT-position block that named `1b74188` as HEAD and "S2 is the next slice".
That was accurate at the S1a/S1b checkpoints of 2026-09-28; it is corrected rather than preserved because
it is current-navigation text. The S1a/S1b records at the end of this file are kept as dated history.)*

**Current real-development migration head: V041** — `V041__event_type_declaration_seed_repair.sql`, data-only,
**APPLIED 2026-09-30** (Flyway checksum `2139402412`, installed rank 19), SHA-256
`b28eac281beea31689aa7a8caa21b36f68e50d643cbf1296398ab91608883f38`; now applied history and never edited.
**V040** (`b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`, checksum `1477635714`) remains
**FROZEN** applied history beneath it. Any future SQL correction is V042 or higher, never an edit.

**Production connector adapters: 2** — `odoo`, and `dynamics365_business_central` (Microsoft Dynamics 365
Business Central, delivered as the framework proof). The rest of `connectors/` is README placeholders.
Dynamics 365 **Finance**, **Supply Chain Management** and **Sales / Dataverse**, **SAP** and **Oracle ERP
Cloud** are **NOT IMPLEMENTED**. No third production adapter exists.
- **Odoo:** TestConnection, Discovery, Sync, IncrementalSync, Backfill. Scheduled execution remains blocked
  by Connector Scheduler Identity (cross-tenant enumeration is fenced).
- **Business Central:** TestConnection, Discovery, Sync, IncrementalSync. Backfill and scheduled Polling
  are NOT implemented; it uses the generic frontend connector experience.

```
Items 1–9                                   DONE
Item 10  Generalize connector framework     DONE   7e5f2a5
           Phases A → D4                    DONE
           D5  connector generalization +
               real Odoo generic cutover    DONE   da1e184 (+ D5-C runtime cutover)
           D6  adapter-component registry +
               legacy snapshot finalization  DONE   770eee3
           Phase C+                          RESOLVED (Phase C+2 approved dispositions — section 15)
             C+1  generic read/history +
                  source-wide read cutover   DONE   193c987
                       C+1-B backend contracts    DONE   d90d5c9
                  C+1-C1 sync-history         DONE   f9fb460
                  C+1-C2 discovery             DONE   068b8b7
                  C+1-D frontend cutover       DONE   ba06d83
                  C+1-E legacy-read guard      DONE   cdd62b6
                  C+1 read retirement          DONE   193c987
                  C+1                          DONE   193c987
             C+2  disposition + closeout   DONE   7e5f2a5
  Generic execution-eligibility      DONE
    foundation                       DONE   c83d4f9
    verification CAS                 DONE
      slice A orchestration          DONE   8db998b
      slice B live cutover           DONE   2fc1433
    operational consumers            DONE
      operational foundation         DONE   e1eadb2
      discovery cutover              DONE   ce6e9b5
      health persistence fix         DONE   289e56f
      sync / scheduler cutover       DONE   2bcd96d
      backfill cutover               DONE   f7627f0
      old operational resolver       RETIRED f7627f0
  Second connector                   DELIVERED - Microsoft Dynamics 365 Business Central (framework proof)
    S0 decision / vendor / DB freeze APPROVED
    S1 identity + registration        DONE   af3a20c
    S2 OAuth + Test Connection        DONE   5ba7ad6
    S3 V038 generic persistence     DONE   1e77dd6   (V038 applied to real dev + FROZEN)
    S4 Discovery                      DONE   5f4f948   (TestConnection + Discovery)
    S5 design freeze                  APPROVED  (inclusive cursor, NULL tie, 5-min lease, no V039)
    S5 registration prerequisite      DONE   b8f0e34   (required event families declared)
    S5 Sync                           DONE   b5c459e   (Sync + IncrementalSync, manual only)
Item 11  Harden Odoo as reference connector DONE + CLOSED   b1df733
           O1  Odoo extraction correctness  DONE — PUSHED (a98c980 + d09c962, origin/main = d09c962)
             O1a state ownership foundation DONE — a98c980, PUSHED
             O1b paged extraction + H1      DONE — d09c962, PUSHED
           O2  outbound security/privacy    DONE — PUSHED
             O2a outbound destination guard DONE — a9b9580, PUSHED
             O2b bounded transport ops      DONE — 6aea5be + 624fd08 + 7a07912, PUSHED
             O2c error-surface privacy      DONE — 7434af4, PUSHED
           O3  ingest dispatcher convergence DONE — PUSHED
             O3a dispatcher contract harden  DONE — 30a1aad, PUSHED
             O3b Backfill converges          DONE — f8f8abc, PUSHED
             O3c Sync converges              DONE — 0c45838, PUSHED
           O4  legacy ingest retirement      DONE — 5ab8373, PUSHED
           O5  odoo rls policy normalisation DONE — 899a927, PUSHED
           RequiredEventTypes closure        DONE — 1ab8c88, PUSHED
           O6  final verification + docs      DONE — b1df733, PUSHED
         ITEM 11 COMPLETE                     DONE + CLOSED
Item 12  Expand rest of Orqentra platform — closed as the
         authenticated ingest security workstream   DONE + CLOSED   9fa1b80
           S1a IAM service-token issuance     DONE — 1b74188, PUSHED
               (human aud + token_use; IAM validates its own; conditional service-token route)
           S1b API audience + token_use       DONE — f34bad0, PUSHED
               (exact ordinal audience; exactly-one token_use=user; log-safe audience failure)
           S2  orqentra_ingest DB role/grants DONE — b1d402c, PUSHED
           S3a ingest service-token verifier  DONE — 7b1e60c, PUSHED
           S3b ingest connector binding       DONE — dd93bd0, PUSHED
           S4  API service-token provider     DONE — f941b3a, PUSHED (API -> IAM runtime edge)
           S5a enforce authenticated ingest   DONE — 74f2030, PUSHED
           S5b cutover tooling                DONE — a92e7f7, PUSHED
           S5  real-development cutover       DONE — runtime-only, 2026-09-29 (no commit)
           post-cutover hardening             DONE — 93f9b8b, PUSHED
           S6  docs/closeout                  DONE — 9fa1b80, PUSHED
Platform Pipeline Hardening (descriptive owner — not a numbered phase)
           validate delivery integrity        DONE — debfa97, PUSHED
           store delivery integrity           DONE — 8b58775, PUSHED
           classify canonical event-type carrier DONE — 9af2b42, PUSHED
           five-header producer alignment     DONE — b885824, PUSHED
           request-id hygiene                 DONE — 166cb55, PUSHED
           validate envelope verification     DONE — 3a7dff4, PUSHED
           canonical pipeline DLQ (validate)  DONE — 017b542, PUSHED
           resolve envelope verification+DLQ  DONE — 185295b, PUSHED
           classify envelope verification+DLQ DONE — 3ec26eb, PUSHED
           enrich envelope verification+DLQ   DONE — 948d2bf, PUSHED
Event-type workstream
           declarable adapter catalogs        DONE — fbfdfd8, PUSHED
           fixture declaration alignment      DONE — cecb0e2, PUSHED
           read-only declaration preflight    DONE — ec07849, PUSHED
           documentation reconciliation       DONE — 5cd03bf, PUSHED (documentation-only)
           real-data fleet preflight          DONE — authorized run 2026-09-30: exit 1, one row LEGACY_EMPTY
                                                     (the V018-seeded live Odoo connector declaring '[]')
           repair design audit                DONE — read-only (live: 24 types from current discovery;
                                                     untouched seed: 3 sale.order types; tool + V041)
           repair implementation              DONE — 0523356, PUSHED (functional baseline): repair tool + V041
           live repair dry run                DONE — 2026-09-30, read-only: every fence matched, ELIGIBLE
           live declaration repair            DONE — 2026-09-30, runtime-only (no commit): one row, 24 types,
                                                     VALID, audited (connector.event_type_definitions.repaired)
           V041 real-development application  DONE — 2026-09-30, runtime-only (no commit): V040 -> V041,
                                                     Flyway checksum 2139402412; already-repaired no-op path
           post-repair fleet preflight        DONE — 2026-09-30, read-only, runtime-only (no commit): PASS,
                                                     exit 0, rows=1, VALID=1, every other status 0
           runtime event-type data gate       SATISFIED — by that PASS (does not authorize implementation)
           enforcement design / impl. plan    DONE — documentation-only (6663ca5): enforce ONCE at validate;
                                                     D1–D4 APPROVED (D4 amended: E6 needs H1)
           E1 validate contract-read DB auth. DONE + PUSHED — orqentra_validate grant script (4-column SELECT),
                                                     guard tests, disposable-cluster harness; NON-ACTIVATING
           real-dev orqentra_validate role    NOT PROVISIONED — no role, grant or credential there
           E2 lookup + pure decision core     DONE + PUSHED (4030b56) — the components E3 mounts
           E3 mount enforcement in validate   DONE + PUSHED + VERIFIED (f699bfd) — MOUNTED IN SOURCE: mandatory DB
                                                     config, pool, startup posture check, placeholder removed;
                                                     NOT DEPLOYED; closeout gate PASS (full API 4298/3879/0/419)
           real-dev runtime enforcement       NOT ACTIVE — real-dev validate still runs the pre-E3 image; no role
           E4 retire classify placeholder     DONE + PUSHED — classify has no declaration lookup / membership check /
                                                     synonym; validate is the sole declaration authority in source
           E5 validate credential + tooling   DONE + PUSHED — credential tool, non-auto-merged overlay, runtime
                                                     tool; proven ONLY in a disposable compose project
           real-dev orqentra_validate / E3-E4 NOT PROVISIONED / NOT DEPLOYED — E5 tooling never run against it
           E5 commit                          b3a5eb0 — DONE + PUSHED
           Runtime Event-Type H1 design       DONE — documentation-only (coverage guard; V042 NOT required)
           H1a coverage authority             DONE + PUSHED — pure; code-evolution invariants ACTIVE in tests; NOT WIRED
           H1b execution admission guard      DONE + PUSHED — every emitting run coverage-checked before source work
           H1c declaration guard + audit      BLOCKED — needs the event-type fence (Option B approved; in-flight race OPEN)
           H1c-F1 fencing redesign            DONE — documentation-only (V042 generation + history, ingest-verified, validate generation-bound)
           H1c-F2 V042 fence persistence      first BLOCKED (no NOLOGIN trigger owner) → prerequisite-first (b) APPROVED
           H1c-F2a fence owner bootstrap      DONE + PUSHED — operator tooling only; role NOT created in real development
           H1c-F2 V042 fence persistence      DONE + PUSHED — V042 CREATED + FROZEN IN SOURCE; NOT applied to real development
           H1c-F3 API fence propagation       DONE + PUSHED — committed source only, NOT DEPLOYED (never activate alone)
           H1c-F4 ingest fence enforcement    DONE + PUSHED — committed source only, NOT DEPLOYED (never activate without F5)
           H1c-F5 validate generation-bound   DONE + PUSHED — committed source only, NOT DEPLOYED (activation gated on the drained pre-F4 raw barrier)
           H1c declaration replacement        DONE + PUSHED — committed source only, NOT DEPLOYED (coverage + lock + CAS + audit + discovery report)
           H1d fleet coverage preflight       DONE + PUSHED — committed source (`ce3d51ab`)
           H1d real-data fleet scan           PASSED — 2026-10-02, read only, exit 0, rows_examined=1, COVERED=1
           H1e closeout                       DONE + VERIFIED — rerun at e069f88, zero assertion failures (first attempt BLOCKED, remediated)
           RUNTIME EVENT-TYPE H1              DONE + VERIFIED (source / disposable; NOT DEPLOYED)
           E6 real-development cutover        DONE + VERIFIED — 2026-10-03 (F3/F4/F5 live; fleet gate exit 0)
             E6-P1 read-only preflight        PASSED — 2026-10-03, at e55c5bb (documentation-only record)
             E6-P2A quiesce + backup + V042   DONE — 2026-10-03, runtime-only (V042 live; validate role inert)
             E6-P2B barrier + F4 + F3 + drain DONE — 2026-10-03, runtime-only (BARRIER_DRAINED; F4/F3 live)
             E6-P2C F5 activation + smoke     F5 LIVE; smoke INCONCLUSIVE (0 events: 52/52 already dispatched)
             E6-P2C-R1 source edit + retry    DONE — 1 Odoo edit + 1 retry: 2 fenced events end to end
Remaining platform scope: connector suites (ERP / collaboration / IT / industrial) and the
downstream platform services — NOT STARTED. The S6 closeout opened no next numbered phase.
Connector Scheduler Identity (separate security frontier)   DONE + VERIFIED — 2026-10-04 (live; Polling enabled operationally)
  SI-1 scheduler database authority                        DONE — V043 APPLIED LIVE 2026-10-04
  SI-2 scheduler credential + launcher                     DONE — credential PROVISIONED + VERIFIED LIVE 2026-10-04
  D-SI-1 disabled connector admission                      DONE — implemented in SI-3, live with SI-5B
  SI-3 scheduler runtime wiring                            DONE + PUSHED — 2026-10-04 (source + disposable; Polling default off)
  SI-4 scheduler disposable end-to-end                     DONE + PUSHED — 2026-10-04 (tests / harness / docs only)
  SI-5 real-development cutover                            DONE + VERIFIED — 2026-10-04
    SI-5A read-only preflight                              PASSED — 2026-10-04 (API/IAM stopped + Vault sealed accepted)
    SI-5B cutover execution                                DONE + VERIFIED — 2026-10-04 (first scheduled run success)
  (live state: V043; orqentra_scheduler + credential LIVE, exact; scheduler_database_verified healthy; Polling ENABLED operationally, checked-in default false)
Add Connector frontend workflow                             DONE + VERIFIED — 2026-10-05 (AC-0, AF-1 … AF-5)
  AC-0 connector registration catalog (backend prerequisite) DONE + PUSHED — 2026-10-04 (GET /v1/connector-types; POST unchanged)
  AF-1 entry + type choice                                 DONE + PUSHED — 2026-10-04 (frontend; creates nothing)
  AF-2 registration + configuration                        DONE + PUSHED — 2026-10-04 (frontend; creates + configures; no Test / Discovery)
  AF-3 verification + discovery + declaration              DONE + PUSHED — 2026-10-04 (explicit Test / Discovery / additive declare; no Sync)
  AF-4 capability-driven generic connector actions         DONE + PUSHED — 2026-10-05 (generic row from per-connector capabilities; BC Test / Discovery / Sync, no Backfill / Polling)
  AF-5-H1 real-browser harness (Playwright / Chromium)     DONE + PUSHED — 2026-10-05 (test infrastructure only; smoke 10 / 10)
  AF-5 browser / accessibility closeout                    DONE + PUSHED — 2026-10-05 (real Chromium; 3 narrow focus / layout fixes)
Build Order Step 13 — entity registry / alias / proposals   IN PROGRESS — 2026-10-05 (operator selection Option A)
  Step 13 entity registry audit + design                   DONE + PUSHED — 2026-10-05 (docs only; D-S13-1 … D-S13-15)
  D-S13-2 entity vocabulary (+ party, product)             APPROVED — 2026-10-05 (res.partner → party, product.template → product)
  D-S13-12 pg_trgm candidate bounding                      APPROVED — 2026-10-05 (future V044; candidate retrieval only)
  Step 13 design correction / decision closeout            DONE + PUSHED — 2026-10-05 (docs only; D-S13-16 evidence-versioned proposals)
  Pending-proposal staleness / attribution correction       DONE + PUSHED — 2026-10-06 (docs only; D-S13-17)
  S13-1 entity subject contract                            DONE + PUSHED — 2026-10-06 (Odoo res.partner → party, product.template → product; resolver not consuming)
  S13-2 database authority                                 DONE + PUSHED — 2026-10-06 (V044 in source, frozen e85b76e6…167c, NOT applied live; resolver role tooling not provisioned)
  S13-3 resolver core, NOT MOUNTED                         DONE + PUSHED — 2026-10-07 (src/entity-registry; unmounted; live behaviour unchanged)
  S13-4 resolver mount                                     DONE + PUSHED — 2026-10-07 (mounted in source; activation checked in FALSE; not deployed)
  S13-5 credential + runtime tooling                       DONE + VERIFIED — 2026-10-08 (pushed 2026-10-07; grant-gate non-vacuity directly proved; not provisioned or activated live)
  S13-6 entity / proposal API                              DONE + PUSHED — 2026-10-08 (implemented in source; disposable-proven; NOT deployed)
  S13-7 merge-review UI                                    DONE + PUSHED — 2026-10-09 (frontend implemented in source; mocked-browser-proven; NOT deployed)
  S13-8 disposable E2E                                     DONE + VERIFIED + PUSHED — 2026-10-10 (cross-service entity path DISPOSABLE-PROVEN; nothing live)
  S13-9A cutover preflight (read only)                     PRE-CUTOVER READINESS GO — 2026-10-11 (nothing migrated, provisioned, deployed or restarted)
  S13-9B1 database + resolver cutover                      DONE + VERIFIED — 2026-10-11 (V044 LIVE; orqentra_resolve + credential LIVE; persistent resolver ACTIVE)
  S13-9B2A API + IAM + frontend activation                 DONE + VERIFIED — 2026-10-12 (HEAD IAM / API / S13-7 frontend LIVE; Polling OFF; registry EMPTY)
  S13-9B2B controlled Odoo smoke + Polling restore         DONE + VERIFIED — 2026-10-12 (res.partner 9 → ent_818a2d02…03cc, replay exact; Polling RESTORED)
  S13-9 real-development cutover                           DONE + VERIFIED — 2026-10-12 (entity registry, resolver, Entity API, Entities UI LIVE)
  S12-G0 graph-engine gap audit + design                   DONE + PUSHED — 2026-10-12 (read only + docs; no engine; decisions D-G1…D-G7 open; next slice NOT authorized)
  S12-G1 AGE engine foundation (source + disposable proof)  DONE + PUSHED — 2026-10-12 (D-G1 A / D-G2 A approved; AGE 1.6.0 image + graph port + AGE adapter + namespace primitive; live NOT cut over)
  S12-G2 AGE runtime security + health (source + proof)     DONE + PUSHED — 2026-10-12 (reader technically read-only; wrappers; server-bounded hops; exact grants; DPAPI tooling; readiness; live NOT cut over)
  S12-G3 per-org graph routing authority (source + proof)  DONE + PUSHED — 2026-10-13 (D-G4 A implemented; V045 SOURCE-ONLY; resolver hardcoded age removed; fail-closed engine selection; live NOT cut over)
  S12-G4 Neo4j adapter + isolated disposable proof         DONE + PUSHED — 2026-10-13 (Neo4j 5.26.31 Enterprise eval, digest-pinned; driver 6.2.0; TLS; dedicated-instance binding; exact RBAC; live NOT cut over)
  S12-G5A Enterprise Neo4j live-cutover preflight          BLOCKED — 2026-10-13 (capacity NOT proven: 2 dedicated instances required, ~2.4 GB projected headroom < 3 GB; S12-G5P tooling + persistent licence approval also required; nothing cut over)
  S12-G5M local capacity measurement + tuning plan         DONE — 2026-10-13 (measured: stack ~1.9 GB containers + ~0.5 GB host, host available 4.33 GB; WSL retains ~2.1 GB; Option B VIABLE_WITH_TUNING — requires S12-G5T)
  S13-G dependency-graph bootstrapping                     BLOCKED — Step 12 graph engine (AGE / Neo4j) absent
  (V044 LIVE + FROZEN (S13-9B1, checksum 865528881); V045 FROZEN SOURCE-ONLY (S12-G3), ABSENT LIVE; pg_trgm pre-existed from database bootstrap; persistent resolver, Entity API, IAM and Entities UI LIVE; Polling LIVE / enabled operationally, checked-in default false; registry LIVE: 1 canonical / 1 alias / 0 proposals)

Developer tooling (outside Item 11):
  local dev launcher ingest url        DONE — c1b31f5, PUSHED
```

Also delivered outside the connector D-series:

- `7ba0891` security: harden local credential and Vault tooling (post-D5)
- `c6c05af` feat: add secure company-name tenant login (PRE-D6)

**Migration state (2026-10-06): the highest COMMITTED and PUSHED migration is V044** (`V044__entity_registry_authority.sql`, S13-2, SHA-256 `e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c`, FROZEN, **NOT APPLIED** to real development, whose applied head remains **V043**). The next migration number is V045, NOT RESERVED.

**Migration state (2026-10-04): the highest COMMITTED, PUSHED and APPLIED migration is V043** (`V043__scheduler_enumeration_policy.sql`, applied to real development 2026-10-04 09:07:47Z by `orqentra_dev`, Flyway checksum `-2097496559`, SHA-256 `bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d`); V042 (2026-10-03, checksum `-525464683`) and everything beneath it remain FROZEN FOREVER. **The next migration number is V044 — NOT RESERVED.** *(Superseded wording below: "V041 is the highest" — true until 2026-10-03.)*

**Migration state: the highest COMMITTED, PUSHED and APPLIED migration is V041**
(`V041__event_type_declaration_seed_repair.sql`, data-only) — committed in `0523356`, applied to real
development 2026-09-30, Flyway checksum `2139402412`, SHA-256
`b28eac281beea31689aa7a8caa21b36f68e50d643cbf1296398ab91608883f38`. V040 (Item 11 O5; applied 2026-09-24,
checksum `1477635714`, SHA-256 `b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`), V039 and
V038 remain **FROZEN FOREVER** as applied history beneath it. **The next migration number is V042 — NOT
RESERVED.** *(Superseded wording: "V040 is the highest … no V041 exists" — true until 2026-09-30.)*

*(This replaced a line describing the O1a checkpoint of 2026-09-14, when V039 was the head and V040 did not
exist. It was accurate then; it is corrected rather than preserved because it is a CURRENT-state navigation
line, not a dated historical record.)*

**THERE IS NO D7 AND WE ARE NOT INVENTING ONE.** The connector D-series ends at D6. The remaining
documented work for Item 10 is **Phase C+**, which is a SET of workstreams (section 15), not a
numbered successor phase. Item 10 cannot be declared complete until Phase C+ is resolved.

**Checkpoint state**

- **IAM MFA Stage B (backend), Stage C (frontend), and post-Stage-C stabilization are all COMPLETE**
  at `f134d08` (pushed; `origin/main` matched at last verification).
- **Real development is at Flyway V037** (V034 cutover in Stage D; V035 in Phase D2; V036 in Phase D3B; V037 applied during
  Connector Framework Phase D3C-B). The `orqentra_iam` grant matrix is applied and live-proven
  (positive + negative Vault and RLS checks).
- **V035, V036 AND V037 ARE FROZEN FOREVER:**
  - V035 `8ce817ff8f0d15891ad70d3d881d1b8add54b0777cb9645bc80272baba1c7f5d`
  - V036 `1b41cf30039abb7df814e91402471009d39576669e07e3232d99579c0094e94c`
  - V037 `55bd147a4b4906a6bad276f4c1f76bd370a755a52f39dabe0ad15b9b7a27c521`

  **Never edit V033, V034, V035, V036 or V037.** Any future schema correction is **V038 or higher**.
  Committed tests enforce all three freeze hashes.
- **Local Development Startup Hardening is COMPLETE, committed and pushed at `e3dc777`**:
  one-command `scripts/start-local-dev.ps1` replaces the three-separate-window manual procedure,
  with proven service secret isolation, a narrow rotation-safe API Vault token action, and a real
  end-to-end lifecycle proof (stop→start→stop→start with new PIDs, health 200, browser login,
  Connectors page, real data) against the real local stack.
- **CONNECTOR FRAMEWORK PHASES A → D4 ARE COMPLETE AND PUSHED.** The generalization frontier is
  no longer a decision point — it is most of the way built. Phase A `6747337` (generic execution
  contracts), B `c6c0d12` (canonical identity + capability surface), C1 `fcf64d1`, C2 `d1c16f2`
  (generic instance-addressed execution API), D0 `e3e045a`, D1 `2010f01` (configuration
  contracts), D2 `29ad7ef` (persistence + CAS, V035), D3B `77c2dcc` (secret-mutation
  coordination + Vault batch routing, V036), D3C-B `d37eb32` (Vault CAS fencing + recovery,
  V037), D3C-C `8ec0c3c` (operator recovery surface), D3D-B `25c868a` + D3D-C `a49b24b`
  (connector surface tenant RBAC, backend then UX).
- **CONNECTOR FRAMEWORK PHASE D4 = COMPLETE** — D4-A (architecture / HTTP contract), D4-A2
  (mixed-write coherence / desired-configuration model) and D4-B (`da3958d`, implementation,
  security, Vault acceptance, RLS, live non-cutover proof). **GENERIC CONNECTOR CONFIGURATION
  API is delivered. No migration was required — real development stays at V037 and there is no
  V038.** Detail lives in `docs/ORQENTRA_CONTINUITY_HANDOFF.md` (current phase state, section 4
  RLS runtime login posture, section 9, and decision N in section 13).
- **CONNECTOR FRAMEWORK PHASE D5 = COMPLETE** — `da1e184 feat: generalize connector configuration
  and execution`, plus **D5-C**, the real Odoo generic cutover, which was a database/runtime
  operation and therefore has **no separate source commit**. The real connector was adopted then
  activated and is now `GENERIC_ACTIVE` at `configuration_revision = 1`,
  `verified_configuration_revision = 1`, `pending_secret_mutation_id = NULL`. No migration.
- **POST-D5 SECURITY HARDENING = COMPLETE** — `7ba0891 security: harden local credential and Vault
  tooling`: rehearsal secret hygiene, and non-root Vault metadata operator tooling.
- **PRE-D6 TENANT LOGIN = COMPLETE** — `c6c05af feat: add secure company-name tenant login`. An
  approved intermediate security/UX milestone; it is **not** part of the connector D-series.
  Public login now takes a COMPANY NAME instead of an organization UUID, while an active
  `organization_memberships` row and the JWT `org` claim remain the tenant authority. Ambiguous or
  unknown names return the same generic 401 as a wrong password. No migration.
- **CONNECTOR FRAMEWORK PHASE D6 = COMPLETE** — `770eee3 feat: add connector adapter UI registry`.
  The generic schema-driven connector frontend already existed (it shipped in D5-B); D6 added the
  **static typed frontend adapter-component registry**, moved Odoo-specific operational UI behind
  the adapter boundary, and kept a real generic fallback for unregistered adapters. D6 also closed
  the D5-C rollback window: the retained `_odoo_config` snapshot was removed from the eligible
  `GENERIC_ACTIVE` real connector by a gated operator tool. The seven-state ownership architecture
  remains. No migration; V038 absent.
- **HISTORICAL (superseded by D5-C):** the real Odoo connector was deliberately NOT cut over at
  D4. A source-wide fence returned `409 CONFIGURATION_LEGACY_MANAGED` on the generic PUT for
  `source_system == "odoo"`, and `_odoo_config` was the live configuration store. **That is no
  longer true.** The fence was removed as a D5 cutover act, generic configuration owns execution,
  and `_odoo_config` has been removed from the real connector.
- **ITEM 10, PHASE C+1 — GENERIC CONNECTOR READ/HISTORY ARCHITECTURE AND SOURCE-WIDE READ
  CUTOVER.** Architecture design COMPLETE/ACCEPTED. **Subphase C+1-B is DONE** (`d90d5c9`).
  **Subphase C+1-C1 (backend generic connector-ID sync-history) is DONE** (`f9fb460`,
  `feat: add generic connector sync history`, pushed, `HEAD == origin/main`) — proven against
  real PostgreSQL as the actual restricted `orqentra_api` runtime role (direct login,
  non-superuser/non-BYPASSRLS confirmed; 4/4 new tests plus the full 123-test real-RLS
  baseline all passed). The existing legacy `GET /v1/connectors/odoo/sync-history` route is
  unchanged. **C+1-C2 (backend generic connector-ID discovery read) is DONE (`068b8b7`,
  `feat: add generic connector discovery reads`, pushed, `HEAD == origin/main`).** Its
  mandatory real-PostgreSQL/RLS proof against `odoo_discovery_snapshots` ran GREEN (direct
  login as `orqentra_api`, non-superuser/non-BYPASSRLS confirmed; 3/3 new tests plus the full
  126-test real-RLS baseline all passed); full API suite 1898 passed / 0 failed / 38 skipped.
  `OdooDiscoveryProjection` is now the single source of Odoo->generic discovery-entity
  semantics for both the live-execution adapter and the persisted read; the pre-existing
  `POST /v1/connectors/{id}/discovery` wire contract is unchanged and pinned; a corrupt
  persisted status fails as 500 `INTERNAL_ERROR` without disclosing it. No migration; V037
  remains head; V038 absent. The existing legacy `GET /v1/connectors/odoo/discovery` and
  `GET /v1/connectors/odoo/sync-plan` routes are unchanged and still live.
  **C+1-D (frontend cutover) is DONE (`ba06d83`, `feat: cut over connector frontend reads`, pushed, `HEAD == origin/main`)** —
  zero production frontend callers remain for the two source-wide reads, every read is
  addressed by the exact connector id, and the multi-instance defect (effect keyed on the
  organization rather than the connector) is fixed. **C+1-E (structural legacy-read guard) is
  DONE (`cdd62b6`), completing PHASE C+1 under its frozen scope. RETIREMENT OF THE THREE LEGACY GET ROUTES HAS NOT OCCURRED - GET /v1/connectors/odoo/sync-history, /discovery and /sync-plan all remain LIVE and unchanged, as do the four source-wide operational POSTs, getOdooSyncPlan and the legacy Odoo DTOs. Retirement is a separate, separately approved compatibility decision with no named phase yet. RECOMMENDATION ONLY, NOT IMPLEMENTED: 410 tombstone for sync-history and discovery, physical deletion for sync-plan.**
  See the CURRENT ROADMAP
  POSITION block above and section 15. Each Phase C+ subphase still requires its own
  Audit → Design → Review before the NEXT one begins.

---

# 1. Source of Truth

Claude Code and ChatGPT must treat the following as the primary project documentation:

1. `docs/Orqentra_Master_Documentation.md`
2. `docs/00_IMPLEMENTATION_RULES_FOR_CLAUDE.md`
3. `docs/01_REPO_STRUCTURE.md`
4. `docs/02_BUILD_ORDER.md`
5. `docs/03_BACKEND_RULES.md`
6. `docs/04_DATABASE_SCHEMA.md`
7. `docs/05_API_SPEC.md`
8. `docs/06_CONNECTOR_FRAMEWORK.md`
9. `docs/07_UI_UX_SPEC.md`
10. `docs/08_SECURITY_RULES.md`
11. `docs/09_TESTING_RULES.md`
12. `docs/ORQENTRA_CONTINUITY_HANDOFF.md` when current

When documents conflict:
- Master Documentation + explicitly approved later decisions take priority.
- Never silently change architecture.
- Never invent tables, services, Kafka topics, security rules, or connector behavior without approval.

---

# 2. Working Rules for Claude Code

For every major implementation stream:

```text
Read source-of-truth docs
        ↓
Audit current repository
        ↓
Evidence-based report
        ↓
Design / implementation plan
        ↓
ChatGPT review
        ↓
Small implementation phase
        ↓
Focused tests
        ↓
Full regression tests
        ↓
ChatGPT review
        ↓
Commit
        ↓
Push
        ↓
Update continuity state
```

## Non-negotiable rules

- Do not implement large multi-stream changes in one task.
- Do not edit already-applied Flyway migrations.
- Do not change architecture silently.
- Do not commit or push unless explicitly instructed.
- Never expose passwords, tokens, API keys, connection strings, Vault tokens, encryption keys, or plaintext credentials.
- Never weaken tests merely to make them pass.
- Every tenant-facing backend path must enforce tenant isolation.
- PostgreSQL RLS must be tested using a non-superuser, non-BYPASSRLS role.
- Connector credentials belong in Vault.
- Connectors publish only through the approved event pipeline.
- Odoo is already implemented and connected to a real Odoo instance; do not rebuild it from scratch.

---

# 3. Current Verified Project State

Orqentra already has significant implementation beyond the original sequential build order.

## Working today

- Real Odoo connector
- Real Odoo sync
- Discovery
- Historical backfill
- Events generated from real Odoo
- Kafka ingestion
- Validation service
- Entity resolution service
- Classification service
- Enrichment service
- Store service
- ClickHouse event storage
- Organization-scoped API behavior
- Fluent-style dashboard
- IAM service implementation exists
- PostgreSQL RLS policies exist
- Real disposable RLS harness verified
- Vault application abstraction implemented

## Important unfinished security state

- **IAM MFA Stage B complete (`a29310e`)** — backend multi-factor authentication is shipped and
  adversarially proven. Delivered: RFC 6238 TOTP; recovery codes; Vault Transit seed protection;
  Redis-backed login challenges and rate limits; MFA enrollment and self-service disable; a
  two-leg login where the password leg of an MFA account creates NOTHING (no session row, no
  refresh token, no access token, no cookie); truthful `amr` preserved across refresh; a current
  MFA status endpoint reading the ACTIVE factor row; all under forced RLS as the restricted
  `orqentra_iam` role.

  **Important defect found and fixed.** TypeORM's PostgreSQL driver returns `[rows, rowCount]`
  for an `UPDATE`, so an apparent-success check of the form
  `Array.isArray(result) && result.length > 0` after `UPDATE ... RETURNING` is ALWAYS TRUE. Both
  the TOTP replay counter and recovery-code single-use were guarded that way and were therefore
  enforced only in appearance. It passed typechecking and every mocked test; only two concurrent
  logins against real PostgreSQL exposed it. **`returningRows(...)` is now mandatory for
  conditional `UPDATE ... RETURNING` interpretation in IAM**, and any such statement also needs
  real-database coverage.

  **Accepted by design:** recovery codes are verified in PostgreSQL against an Argon2id verifier
  and do NOT call Vault, so they remain usable while Vault is sealed. This is an independent
  recovery path, not a degraded bypass — Redis and PostgreSQL authority are still required. Do
  not add a Vault dependency to recovery-code verification.

  **Stage B final gates:** IAM 301/301 · PostgreSQL integration 10/10 · adversarial proofs 53 ·
  runtime boot 12 · RLS 75/75 · Vault policy 22/22 · TypeScript clean · `git diff --check` clean ·
  secret scan clean.

  **Stage B debt (recorded, not fixed):** IAM ESLint configuration absent; alternate boot paths do
  not inherit `main.ts` global configuration (`HttpExceptionFilter`, `ValidationPipe`, `v1`
  prefix); benign `uuid-ossp` restricted-role startup log; conditional `UPDATE ... RETURNING`
  requires `returningRows` plus real-database coverage.
- **IAM Batch D complete**: the least-privilege `orqentra_iam` database role is LIVE and IAM runs
  as it, so its RLS posture is proven by its runtime identity rather than only by a disposable
  test.
- IAM Batch C1 **complete**: the web dashboard authenticates against real IAM. Access token is
  memory-only, refresh credential is an HttpOnly cookie, bootstrap refresh restores the session
  on reload, one central client with single-flight refresh, real server-side logout, and no
  organization_id tenant authority in any frontend request. Proven in the browser against a
  protected API instance (signature validation on, real issuer, orqentra_api role).
- IAM Batch C2 **complete**: the backend legacy compatibility layer is DELETED, not disabled.
  LegacyAnonymousTenantAccess and the TenantResourceAccess policy are gone (replaced by standard
  `[Authorize]` + fallback policy), no controller binds an `organization_id` parameter, and
  `Auth:BypassSignatureValidation` is read nowhere — setting it is inert in every environment.
  The API now refuses to start without `Jwt:PublicKey` and `Jwt:Issuer`.
- IAM Batch B **complete**: refresh session families, append-only refresh history, atomic
  rotation, replay detection with family revocation, idle+absolute expiry, and HttpOnly-cookie
  refresh transport (V032). Frontend auth, MFA, invitations, JWKS and the orqentra_iam DB role
  remain deferred.
- IAM Batch A **complete**: organization_memberships is the authority for tenant membership and
  role; the JWT contract now carries iss and jti; the real IAM -> API RS256 path is wired and
  proven live with signature and issuer validation. Refresh re-checks activation and membership.
  Frontend auth, MFA, invitations, refresh-token families/replay detection, JWKS and the
  orqentra_iam DB role all remain deferred.
- Security Batch 0 **complete** and now superseded by C2: tenant endpoints require authentication
  (401 before any tenant DB work) in every environment, with no bypass of any kind. The JWT `org`
  claim is the only source of tenant identity.
- Normal API runtime **has completed** the least-privilege `orqentra_api` role cutover. The local API runs as a non-superuser, non-BYPASSRLS role with real Row-Level Security enforced. Grants are applied out-of-band from `infra/docker/postgres/operator/orqentra_api_grants.sql`.
- **Vault runtime cutover is COMPLETE.** `ISecretStore` resolves only to `VaultSecretStore`
  (`builder.Services.AddScoped<ISecretStore, VaultSecretStore>()` is the sole registration in
  `Program.cs`); no `PostgresSecretStore` type exists in the codebase. Legacy `connector_secrets`
  was dropped by V031 (`454a4f1`, `aae6c42`) and `to_regclass('public.connector_secrets')` is
  `NULL` on `orqentra`. The real connector credential no longer originates from Postgres.
- **IAM ↔ API JWT integration is COMPLETE** (`d26b84c`), confirmed live this session: the API
  validates real RS256 signatures against IAM's public key with no bypass
  (`Auth:BypassSignatureValidation` is not read anywhere in `Program.cs`).
- **The temporary `?organization_id=` query fallback is REMOVED** (`040ddab`); no controller
  binds an `organization_id` parameter, confirmed by direct source search this session.
- **HISTORICAL — pre-Phase-A connector-framework state.** At this point in the roadmap the
  connector framework was still Odoo-specific: there was no generic connector abstraction layer
  at all. All Odoo orchestration (`OdooConnectorService`, `OdooBackfillService`,
  `OdooSchedulerService`, `OdooDiscoveryService`, the Postgres-backed sync/discovery repositories)
  lived directly under `services/orqentra-api/src/OrqentraApi/Connectors/Odoo/`, not behind an
  interface a second connector could implement.
  **This was superseded by Connector Framework Phases A → D6.** The current truth is: a generic
  connector adapter abstraction exists (`IConnectorAdapter` / `IConnectorAdapterResolver`), a
  generic configuration provider abstraction exists, generic instance-addressed execution exists,
  and a frontend adapter-component registry exists. Remaining work is Phase C+ — see section 15.

---

# 4. Completed Security Milestones

## 4.1 RLS hardening

Completed:

- Scheduler cross-tenant repository fence
- Audit-log tenant context hard-fail
- Real PostgreSQL RLS harness
- `orqentra_api` verified non-superuser and non-BYPASSRLS
- Tenant isolation tests
- Pooled-connection tenant-context isolation
- Audit-log least privilege

Verified real harness result:

```text
RLS Harness
Passed: 6
Failed: 0
Skipped: 0
```

Earlier security commit:

```text
5e2e91a security: harden API RLS guardrails
```

## 4.2 Vault Phase A — COMPLETE

Committed:

```text
1589bab security: add Vault credential foundation
```

Implemented:

- `CredentialReference`
- canonical reference validation
- environment segmentation
- `ISecretStore` credential-reference contract
- `VaultSecretStore`
- `IVaultClient`
- VaultSharp adapter
- environment-token provider
- sink-file token provider
- local Vault bootstrap infrastructure
- AES fallback removed
- legacy Odoo reference compatibility for PostgreSQL-only transitional runtime
- Vault rejects legacy references
- tracked `.env.example`
- real disposable Vault tests
- real RLS regression tests

Verified:

```text
Vault Harness: 3 passed, 0 failed, 0 skipped
RLS Harness:   6 passed, 0 failed, 0 skipped
Full Suite:  510 passed, 0 failed, 0 skipped
```

Canonical connector credential reference:

```text
vault:secret/orqentra/{environment}/organizations/{organization_id}/connectors/{connector_id}
```

## 4.3 Vault Phase B1 — MIGRATION TOOLING COMPLETE AND COMMITTED

Committed at `691c656 security: complete Vault credential migration`. The "not committed yet"
status below is historical — retained for context, not current state.

A standalone migration utility was built under:

```text
tools/OrqentraConnectorSecretMigration/
```

It supports:

- read-only preflight
- guarded `migrate --yes`
- legacy AES decrypt in memory
- Vault write
- Vault read-back
- in-memory verification
- conflict detection
- idempotent retry
- canonical `credential_ref` update after verification only
- separate migration Vault identity
- no secret logging

Verified test results:

```text
Migration tests: 16 passed, 0 failed, 0 skipped
Vault harness:     3 passed, 0 failed, 0 skipped
RLS harness:       6 passed, 0 failed, 0 skipped
Full suite:      526 passed, 0 failed, 0 skipped
```

Real local read-only preflight:

```text
total_legacy_rows            : 1
affected_organizations       : 1
affected_connectors          : 1
structurally_migratable_rows : 1

secret                       : api_key
connector_exists             : true
credential_ref               : legacy
migratable                   : true
```

**HISTORICAL:** at this B1 preflight checkpoint the real Odoo credential had not yet been
migrated. That migration was subsequently completed (Vault Phase B2, see section 4.4 below),
and the current runtime is Vault-only — no `PostgresSecretStore` type exists in the codebase.

---

# 5. CURRENT TASK — Next Roadmap Frontier

**Connector Framework Phases D4, D5 and D6 are all COMPLETE and pushed.** D4 delivered the generic
configuration API (`da3958d`); D5 generalized configuration and execution (`da1e184`) and cut the
real Odoo connector over to generic ownership (D5-C, a runtime operation with no source commit);
D6 added the adapter-component registry and finalized the legacy snapshot (`770eee3`).

> **SUPERSEDED / HISTORICAL (reconciled through functional baseline `ec07849`):** Item 10 is DONE (`7e5f2a5`), Item 11 is DONE + CLOSED (`b1df733`) and Item 12 is DONE + CLOSED (`9fa1b80`). See **CURRENT ROADMAP POSITION** at the top and **CURRENT LEDGER** at the end of this file.

**The current frontier is ITEM 10, PHASE C+** — the last documented work before Item 10 may be
declared complete. Phase C+ is a SET of workstreams (section 15), not a numbered successor phase.
**There is no D7.** Each subphase requires its own Audit → Design → Review before implementation,
exactly as D5 and D6 did.

**PHASE C+1 — generic connector read/history architecture and source-wide read cutover — has
completed its AUDIT + ARCHITECTURE DESIGN, and the design is ACCEPTED.** Subphase **C+1-B is
DONE (`d90d5c9`).** **C+1-C1 (backend generic connector-ID sync-history) is DONE**
(`f9fb460`) — new route, Odoo history provider, keyset repository query, 38 passing
focused/HTTP/authorization/real-RLS tests (zero skipped), real-PostgreSQL/RLS proof green.
**C+1-C2 (backend generic connector-ID discovery read) is DONE (`068b8b7`)** — two new
routes (generic discovery GET, Odoo discovery-detail GET), 68 passing
focused/HTTP/authorization/real-RLS tests (zero skipped), real-PostgreSQL/RLS proof green,
and a contract-boundary review before commit that unified the Odoo->generic discovery mapping
into ONE pure shared projection helper, corrected the unknown-persisted-status path from a
leaky 409 CONFLICT to a 500 INTERNAL_ERROR that discloses nothing, and pinned the pre-existing
POST discovery wire contract as unchanged.
**C+1-D (frontend cutover) is DONE (`ba06d83`); C+1-E (structural legacy-read guard) is DONE
(`cdd62b6`), completing C+1 under its frozen scope. NOT
STARTED.** See section 15 for the frozen
architecture, scope and exclusions, and `docs/06_CONNECTOR_FRAMEWORK.md`'s "Phase C+1" section
for the exact C+1-C1/C+1-C2 implementation facts.

**HISTORICAL — the D5-A brief, now discharged.** D5-A was required to settle, before any code:
`_odoo_config` → generic adoption, `credential_ref` ownership, the execution eligibility gate,
test-connection verification semantics, legacy `configure` retirement and its audit gap, cutover
concurrency, rollback posture, whether a migration was needed at all, preservation of the live
Odoo instance, the frontend Configure migration, and when the D4 Odoo fence could be removed.
All of these were settled and delivered across D5-A/B/C. The original brief is section 9 of
`docs/ORQENTRA_CONTINUITY_HANDOFF.md`.

**Binding on D5, preserve verbatim:** generic configuration may be consumed operationally ONLY
when `verified_configuration_revision == configuration_revision` AND `pending_secret_mutation_id
IS NULL`. `ConnectorGenericExecutionGuardTests` is temporary D4 scaffolding holding that
boundary structurally; D5 must REPLACE it with runtime eligibility proof, never delete it and
begin consuming configuration.

MFA Stage B (backend), Stage C (frontend), and post-Stage-C stabilization are all complete — see
section 4a. The real-development V034 cutover and Local Development Startup Hardening are also
complete — see section 4a.

(The former section 5, "Durable Local Development Vault", is complete — see the Vault phases in
section 4 and the persistent Vault now running as `orqentra-vault-persistent`. The former MFA
Stage C content that lived in this section is complete and retained in section 4a instead of
here, since this section now tracks whatever is CURRENT rather than a finished stage.)

---

# 4a. Post-`a29310e` Completed Work (MFA Stage C, Stabilization, V034 Cutover, Startup Hardening)

Recorded here because it postdates every phase this document otherwise describes, and section 3
is a snapshot that should not be re-edited piecemeal for each new stream.

## MFA Stage C — Frontend — COMPLETE (`f7f3347`)

Settings → Security showing live status from `GET /v1/auth/mfa/status`; QR + manual Base32
enrollment with 6-digit confirmation; one-time recovery-code display with explicit
acknowledgement; the two-leg login (`mfaRequired` → `challengeToken` → `POST /v1/auth/mfa/verify`);
disable via password + second factor. No backend behaviour changed, per the original stop
boundary.

## Post-Stage-C stabilization — COMPLETE (`f134d08`)

- **Audit-write outage found and fixed.** `AuditService` used to go through the ORM's `save()`,
  which emitted `INSERT … RETURNING "id","created_at"` — a clause requiring `SELECT`, which the
  least-privilege `orqentra_iam` role deliberately does not hold. Every audit write had been
  failing silently. Replaced with a raw `INSERT` carrying no `RETURNING`, and successful
  security-sensitive operations now write their audit record inside the caller's own transaction
  (fail-closed: an unrecordable success is not treated as a success).
- Recovery-code login corroborated end-to-end against real PostgreSQL: single-use consumption,
  rejection on reuse, and a subsequent TOTP login.
- Frontend auth-routing defect fixed: authentication is now enforced as a route
  (`RequireAuth`/`LoginRoute`), so the browser URL reflects reality on sign-out and on
  unauthenticated access to a protected path, with a validated internal-only `returnTo` (no open
  redirect).
- `docs/09_TESTING_RULES.md` gained a permanent rule: privilege-sensitive PostgreSQL behaviour
  (`RETURNING`, `ON CONFLICT`, driver affected-row shape, RLS, `SECURITY DEFINER`, triggers,
  column grants) must be proven against real PostgreSQL under the actual least-privilege runtime
  role — mocks cannot model a privilege boundary.
- Final gates at commit: IAM 356/356 (18 suites), frontend 385/385 (27 files), RLS 75/75,
  frontend typecheck 13 (pre-existing baseline, none introduced), `git diff --check` clean,
  secret scan clean, migrations unchanged.

## Real-development V034 cutover — COMPLETE (Stage D, uncommitted — a database operation, not a code change)

Executed in two phases with a full pre-cutover backup, restore-proof rehearsal on a disposable
copy, and live positive/negative Vault and RLS proofs — not merely "the migration ran":

- At completion of this Stage D cutover, `orqentra` had advanced to **Flyway V034**.
  Subsequent approved phases advanced the current development database to **V037**; V038 is
  absent. `user_mfa_factors` and `user_mfa_recovery_codes` exist,
  RLS is enabled **and forced**, `user_sessions.mfa_method` exists.
- **V034 issues no grants** — the runtime privilege matrix is a separate, deliberately-out-of-band
  operator script, `infra/docker/postgres/operator/orqentra_iam_grants.sql`, applied and
  live-verified as a mandatory cutover step (not folded into the migration).
- Real-development password-only login proven live: session created with `mfa_method = NULL`,
  and the audit-write fix proven for the first time against real development (the audit row and
  the session share one transaction timestamp to the microsecond).
- Pre-cutover backup retained at `E:\orqentra-backups\` with SHA-256 verified before and after.
- No administrator MFA reset/recovery procedure exists — a real gap, now more material since real
  development can hold live factors.

## Local Development Startup Hardening — COMPLETE (committed and pushed at `e3dc777`)

Replaces the three-separate-window manual procedure (`run-iam-local.ps1` / `run-api-local.ps1` /
`pnpm dev`, each requiring hand-decrypted credentials and a manually-exported `VAULT_ADDR`) with
one command:

```powershell
cd E:\orqentra
.\scripts\start-local-dev.ps1
```

- **Service secret isolation is proven at the OS process level**, not merely asserted: IAM and
  API each receive only their own credentials (own DB password, own Vault token, IAM's JWT
  private key vs. API's public-only key), verified via real child processes reporting their own
  environment, with 42 automated checks covering both positive isolation and negative
  cross-contamination.
- **A new narrow Vault action, `-Action api-token`**, issues only the API's connector-secret
  runtime token — never the migration token — with accessor-tracked rotation (the token it
  replaces is revoked on next issuance), safe to run unattended on every restart. This is
  distinct from `-Action policies`, which remains available for manual/migration use but is
  never called by the startup script (it mints a migration token on every call, unsuitable for
  a daily-use path). Live-proven against the real local Vault: 27 allow/deny/rotation checks,
  including that the reissued token is genuinely new and the superseded token is genuinely dead.
- The one remaining human action is the Vault IAM runtime token confirmation
  (`bootstrap-local.ps1 -Action mfa-transit -OperatorApproved`, a real `Type CONFIRM to proceed`
  prompt) — deliberately not automated or cached, per the existing `Assert-OperatorPresence`
  design.
- Proven against the real local stack: browser login succeeded, the Connectors page loaded real
  data (organizations/me, events, connectors list, and the Postgres-backed Odoo sync-history and
  discovery endpoints all returned 200).
- **Orphan-process defect — FIXED, committed at `e3dc777`.** `Stop-Process` does not cascade to a
  wrapper's grandchild on Windows (no parent-child termination cascade), so a stopped/restarted
  service's orphaned prior instance could keep answering its port and be mistaken for a healthy
  new launch. `scripts/lib/process-manager.ps1` is now port-authoritative: it hard-refuses to
  launch into a port held by an unrecognised process and resolves the real service PID by asking
  who is actually listening, never assuming the wrapper is the service. `stop-local-dev.ps1` never
  reports success while its canonical port still answers. 56 regression checks including the exact
  orphan reproduction, live-proven against the real stack with a full stop→start→stop→start cycle
  producing genuinely new PIDs (IAM 19476→17016, API 6060→21788, frontend 22708→24416).
- **Log-redaction defect — FIXED, committed at `e3dc777`.** IAM's HTTP request logger was writing
  the full `Set-Cookie` response header — including the live refresh token — verbatim into
  `logs/local-dev/iam.out.log`. Fixed with a custom `res` serializer plus a `redact.paths` entry
  for `res.headers["set-cookie"]` as a second line of defense; regression-tested non-vacuously
  (reverted and confirmed the test reproduces the exact original leak). The specific exposed
  session from this incident was confirmed dead via live database check (idle-timeout elapsed)
  before the contaminated log was deleted.
- **Frontend test-harness debt — recorded, NOT fixed.** `apps/web-dashboard`'s `pnpm test`:
  385/385 tests pass, 0 failures, reproduced under both the `forks` and `threads` pools — but the
  Vitest process does not terminate after completion and keeps consuming real CPU. Report this as
  "385/385 tests pass, runner-exit defect remains," never as "frontend test suite fully green."
  Likely a leaked `setInterval`/timer in one of the polling components (`PlatformHealthPage`,
  `ConnectorsPage`, `OdooConfigurePanel`, `RecoveryCodesPanel`, `AuthenticatorSetup`).
  `pnpm typecheck` sits at a 13-error baseline (unrelated, untouched); `pnpm exec vite build`
  passes cleanly; `pnpm build` fails at the same tsc gate before reaching vite.
- **Other debt recorded during this phase, not fixed:** no self-service "sign out
  everywhere"/revoke-all-session-families feature (each login is an independent session family;
  logout only revokes the one in use); API/IAM DPAPI credential format convergence (the two
  services' local credential stores don't share one format yet); administrator MFA reset/recovery
  still undesigned; no non-secret MFA challenge correlation ID for support/debugging; Redis DB
  index configuration (proof harness uses logical database 15 against the real index 0, worth an
  explicit documented convention). IAM's Vault runtime token being uncached across runs remains an
  intentional design decision, not a defect to "fix."

---

# 6. Immediate Execution Sequence

```text
1. Durable local Vault                                    DONE
        ↓
2. Vault Phase B2 — migrate real Odoo credential           DONE
        ↓
3. Verify real Odoo still works with PostgreSQL runtime    DONE
        ↓
4. Vault Phase C — switch runtime to VaultSecretStore      DONE
        ↓
5. Full real Odoo end-to-end verification                  DONE
        ↓
6. Vault Phase D — remove connector_secrets + AES legacy    DONE
        ↓
7. orqentra_api least-privilege database-role cutover      DONE
        ↓
8. IAM ↔ API real JWT integration                          DONE
        ↓
9. Remove temporary organization fallback                  DONE
        ↓
10. Generalize connector framework                          DONE  7e5f2a5
     Phase A — generic execution contracts                   DONE  6747337
     Phase B — canonical identity + capability surface       DONE  c6c0d12
     Phase C1 — instance-safe execution plumbing            DONE  fcf64d1
     Phase C2 — generic instance-addressed execution API    DONE  d1c16f2
     Phase D0 — protect legacy _odoo_config integrity       DONE  e3e045a
     Phase D1 — configuration contracts / schema model      DONE  2010f01
     Phase D2 — configuration persistence + revisions        DONE  29ad7ef
     Phase D3B — secret-mutation coordination + Vault batch  DONE  77c2dcc
     Phase D3C-B — Vault CAS fencing + safe recovery        DONE  d37eb32
     Phase D3C-C — authorized recovery surface + R2 lock    DONE  8ec0c3c
     Phase D3D-B — connector surface tenant RBAC           DONE  25c868a
     Phase D3D-C — permission-aware connector UX           DONE  a49b24b
     Phase D3D   — RBAC hardening (A+B+C)                  COMPLETE
     Phase D4    — generic configuration API                DONE  da3958d
     Phase D5    — generalize configuration + execution     DONE  da1e184
     Phase D5-C  — real Odoo generic cutover (runtime)      DONE  no source commit
     Phase D6    — adapter registry + snapshot finalization DONE  770eee3
     Phase C+    — see section 15                    RESOLVED (C+2)
       C+1 generic read/history + source-wide       DONE  193c987
           read cutover
         C+1-B backend contracts + resolvers         DONE  d90d5c9
         C+1-C1 (Odoo history provider)              DONE  f9fb460
         C+1-C2 (Odoo discovery provider, real-RLS)   DONE  068b8b7
         C+1-D (frontend cutover)                     DONE  ba06d83
         C+1-E (structural legacy-read guard)         DONE  cdd62b6
       Second connector — Business Central S1–S5     DONE  b5c459e
       C+2 disposition + closeout                    DONE  7e5f2a5
        ↓
11. Harden Odoo as reference connector                       DONE + CLOSED  b1df733
        ↓
12. Expand rest of Orqentra platform                         DONE + CLOSED  9fa1b80
    (closed as the authenticated ingest security workstream; see CURRENT ROADMAP POSITION)
```

**There is no D7.** The connector D-series ends at D6; what remains of Item 10 is Phase C+.

Delivered alongside, outside the connector D-series:
`7ba0891` post-D5 credential/Vault tooling hardening · `c6c05af` PRE-D6 company-name tenant login.

Items 1–9 are verified against repository evidence (commit chain `1589bab`..`040ddab`, plus live
proofs), not merely asserted — see the roadmap-reconciliation report for the exact evidence per
item. **Item 10 implementation is well advanced:** phases A → D6 are delivered and pushed, and the
real Odoo connector has been cut over to generic ownership and live-proven. What remains of Item 10
is Phase C+.

---

# 7. Phase B2 — Real Odoo Credential Migration

Only after durable Vault is proven.

Process:

```text
connector_secrets
        ↓
decrypt once in memory
        ↓
write to Vault
        ↓
read back
        ↓
verify in memory
        ↓
update connectors.credential_ref
```

Rules:

- do not delete `connector_secrets`
- do not switch runtime DI
- do not expose secret value
- do not overwrite conflicting existing Vault value
- credential reference updates only after successful verification
- rerun must be idempotent

After migration:
- run real Odoo test connection
- run discovery
- run sync
- verify Kafka events
- verify pipeline
- verify ClickHouse

Runtime remains:

```text
ISecretStore → PostgresSecretStore
```

until Phase C.

---

# 8. Vault Phase C — Runtime Cutover

Change:

```text
Before:
ISecretStore → PostgresSecretStore

After:
ISecretStore → VaultSecretStore
```

Then verify:

- Odoo configure
- test connection
- sync-now
- discovery
- backfill
- scheduler
- Kafka raw events
- normalization
- ClickHouse writes
- tenant isolation
- no runtime query against `connector_secrets`

No PostgreSQL credential fallback is permitted.

---

# 9. Vault Phase D — Legacy Secret Retirement

After an approved verification period:

- erase legacy secret rows
- create a new Flyway migration to drop `connector_secrets`
- remove `PostgresSecretStore`
- remove AES legacy encrypt/decrypt code
- remove migration utility
- remove temporary legacy credential reference compatibility
- keep only `connectors.credential_ref`

Never modify old Flyway migration `V021`.

---

# 10. Real PostgreSQL Runtime Role Cutover

**STATUS: COMPLETE.**

Verified live: API PostgreSQL sessions run as `orqentra_api` (`rolsuper=false`, `rolbypassrls=false`, `CREATEDB=false`, `CREATEROLE=false`, no memberships, no table ownership, no `CREATE` on `public`). Every verification item below passed, including organization isolation, connector isolation, users, memberships, invitations, Odoo sync/discovery/backfill, audit, pool reuse, and fail-closed no-context behaviour. `connector_secrets` no longer exists, so the "no `connector_secrets` access" requirement is satisfied by absence.

Deferred hardening (NOT blockers - the three Odoo policies were proven fail-closed): a future forward migration after V031 to normalize `odoo_discovery_snapshots`, `odoo_model_sync_state` and `odoo_sync_run_models` to the `NULLIF(current_setting(...), '')::uuid` form and add `FORCE ROW LEVEL SECURITY`.

Original scope, for reference:

After Vault is complete.

## Goal

Switch normal API runtime from privileged development DB identity to:

```text
orqentra_api
```

Requirements:

- `SUPERUSER = false`
- `BYPASSRLS = false`
- least privilege grants
- no `connector_secrets` access
- no IAM/session table writes
- RLS enforced in real runtime

Verification:

- organization isolation
- connector isolation
- events
- users
- memberships
- invitations
- Odoo sync
- discovery
- backfill
- audit
- pool reuse
- fail-closed no-context behavior

---

# 11. IAM and Authentication Completion

Do not rebuild IAM; audit and complete the existing implementation.

## Ownership rule

`orqentra-iam` owns:

- authentication
- password hashing
- MFA
- JWT issuance
- refresh lifecycle
- sessions
- user activation/deactivation
- invitations
- organization-membership writes

`orqentra-api` owns:

- protected resource endpoints
- IAM JWT validation
- resource authorization
- PostgreSQL organization context
- resource access

## Work

```text
 1. Audit current IAM implementation                              DONE
 2. Make organization_memberships the membership/role source      DONE  Batch A   d26b84c
 3. Keep users.platform_role for platform-level roles             DONE
 4. Plan retirement of transitional users.organization_id/role    PENDING (deliberate)
 5. Finalize JWT claims                                           DONE  (sub, org, role,
                                                                        platform_role?, amr?,
                                                                        iss, jti)
 6. Wire IAM JWT -> API                                           DONE  Batch A   d26b84c
 7. Wire authenticated frontend                                   DONE  Batch C1  b14085f
 8. Remove ?organization_id= fallback                             DONE  Batch C2  040ddab
 9. Complete refresh-token family/replay design                   DONE  Batch B   a7c82b7
10. IAM least-privilege database role                             DONE  Batch D   46a612e
11. Complete MFA — backend                                        DONE  Stage B   a29310e
12. Complete MFA — frontend                                       DONE  Stage C   f7f3347
13. MFA/auth post-stabilization (audit fix, routing fix)          DONE  f134d08
14. Real-development V034 cutover                                 DONE  Stage D (uncommitted;
                                                                        a DB operation, not code)
15. Local development startup hardening                           DONE  e3dc777
16. Connector Framework Phase A (generic execution contracts)     DONE  6747337
17. Connector Framework Phase B (canonical connector identity     DONE  c6c0d12
    + generic capability surface)
17b. Connector Framework Phase C1 (instance-safe execution        DONE  fcf64d1
     plumbing; connectorId mandatory on core methods)
17c. Connector Framework Phase C2 (generic instance-addressed     DONE  d1c16f2
     execution API)
17d. Connector Framework Phase D0 (protect legacy                 DONE  e3e045a
     _odoo_config integrity inside ues_mapping)
17e. Connector Framework Phase D1 (configuration contracts /      DONE  2010f01
     schema model)
17f. Connector Framework Phase D2 (configuration persistence      DONE  29ad7ef
17g. Connector Framework Phase D3B (secret-mutation             DONE  77c2dcc
     coordination + Vault batch routing; V036 live and FROZEN)
17k. Connector Framework Phase D3D-C (permission-aware         DONE  a49b24b
     connector UX; frontend only; no migration)
17j. Connector Framework Phase D3D-B (connector surface        DONE  25c868a
     tenant RBAC; 27/27 named policies; no migration)
17i. Connector Framework Phase D3C-C (authorized operator      DONE  8ec0c3c
     recovery surface + R2 row-lock closure; no migration)
17h. Connector Framework Phase D3C-B (Vault CAS fencing +      DONE  d37eb32
     safe pending-mutation recovery; V037 live and FROZEN)
18. JWKS publication                                              LATER
19. Invitations, password reset, log out all devices              LATER
20. Mandatory-MFA policy                                          LATER (not designed)
21. Administrator MFA reset / lost-both-factors recovery          LATER (not designed;
                                                                        a real gap today)
```

**MFA scope as shipped (v1):** TOTP plus recovery codes. Explicitly NOT in scope and not built:
Microsoft Graph integration, SMS or email one-time passwords, SSO/SCIM, password reset, mandatory
MFA policy, and administrator MFA reset.

---

# 12. Gateway and Authorization Edge

Target:

```text
Browser / Mobile
        ↓
Kong
        ↓
OPA
        ↓
IAM / API
        ↓
PostgreSQL RLS
```

Kong:
- TLS
- JWT validation
- rate limiting
- request ID
- audit
- tenant quotas

OPA:
- RBAC / ABAC
- organization policies
- fail closed

Backend services still independently validate auth and tenant isolation.

---

# 13. Public API Contract Completion

Audit and complete:

- `/v1`
- standard response envelope
- standard error codes
- cursor pagination
- idempotency keys
- OpenAPI
- request IDs
- validation
- authentication
- authorization
- rate-limit metadata
- organization context

Do not rewrite working API endpoints unnecessarily.

---

# 14. Universal Event Schema v1

Finalize and lock:

```text
/contracts/universal-event-schema.json
```

Core fields include:

- identity
- organization
- timing
- source
- connector
- classification
- entities
- payload
- business impact
- relationships
- AI metadata
- resolution

Freeze:

- schema versioning
- Kafka headers
- compatibility rules
- connector extension rules
- payload extension behavior

---

# 15. Generalize Connector Framework

**STATUS: DONE (`7e5f2a5`) — Phase C+ RESOLVED by the approved Phase C+2 dispositions (below), recorded in tracked `docs/06_CONNECTOR_FRAMEWORK.md`. The status paragraph that follows is historical.**

**STATUS: IN PROGRESS. Phases A → D6 are COMPLETE and pushed (head `770eee3`).** The generic
execution contracts, canonical connector identity, instance-addressed execution API, configuration
contracts, configuration persistence with CAS epoch semantics, secret-mutation coordination with
Vault CAS fencing and operator recovery, connector-surface tenant RBAC, the generic connector
configuration API, the real Odoo generic cutover, and the frontend adapter-component registry all
exist. **What remains of this section is PHASE C+**, then the connector suites in sections 17–20.

## Phase C+ — the remaining Item 10 work

Phase C+ keeps its original roadmap intent: **second connector, generic routes/frontend, `odoo_*`
migration where genuinely necessary, scheduler identity, and the data-driven mapping engine where
already assigned.** It is **not** being redefined here. What follows is current evidence from the
post-D6 audit, recorded so each subphase starts from fact rather than from memory.

**Determined by audit at `770eee3` — evidence, not new scope:**

- Source-wide Odoo history/discovery reads **remain**. `GET /v1/connectors/odoo/sync-history` and
  `GET /v1/connectors/odoo/discovery` still have live frontend callers.
- Generic connector-id history/discovery reads are **not yet present**.
- `GET /v1/connectors/odoo/sync-plan` is **dead** — zero production callers, traced.
- Every source-wide route resolves the organization's SOLE instance and **fails closed** with
  `AMBIGUOUS_CONNECTOR_INSTANCE`. They are safe compatibility, not a multi-instance defect.
- Scheduler enumeration remains **deliberately fenced**: `ListAllEnabledBySourceSystemAsync` throws
  unconditionally, pending a dedicated scheduler identity. Do not re-enable it to make tests pass.
- Existing `odoo_*` storage is **already connector-instance isolated** — all five tables carry
  `organization_id` and `connector_id`, and the dedup idempotency key includes `connector_id`.
  **Do NOT rename these tables merely for aesthetics**; only schema work that D-phase semantics
  actually require is justified.
- The generic runtime does **not** yet consume the data-driven UES mapping.
- `retry_policy`, `rate_limit_policy` and `event_type_definitions` are stored (and in the last case
  minimally validated) but **not consumed**. Their consumption is **UNASSIGNED** — do not fold it
  into a subphase unless source-of-truth explicitly assigns it.
- The framework is **structurally ready** for another adapter — `IConnectorAdapter` /
  `IConnectorAdapterResolver` and `IConnectorConfigurationProvider` /
  `IConnectorConfigurationProviderResolver` dispatch by `source_system`, and the generic execution
  controller contains no Odoo branch. **But** generic history/discovery architecture and a generic
  execution-eligibility resolver (only `IOdooExecutionConfigurationResolver` exists) are blockers
  to a *clean* second connector.

### Supported dependency edges

Only these orderings are supported by the documents plus current code. They are recorded as
edges, not as a single mandated chain:

1. **Generic connector-scoped read/history architecture → source-wide route retirement.**
   Supported by caller tracing: `sync-history` and `discovery` have live frontend callers, so a
   replacement must exist and the frontend must switch before those two can be tombstoned.
   (`sync-plan` and the four source-wide POST routes have no frontend callers and are not gated
   by this edge.)
2. **Generic read/history architecture + a generic execution-eligibility resolver → second
   connector.** Supported by the blocker analysis above.

**Not derivable from current documents:** where **scheduler identity** and the **data-driven
mapping engine** sit relative to the above. Both are independent, neither has a stated
prerequisite, and neither should be assumed to come last.

Therefore Phase C+ is a **set of workstreams with two known edges**, not a fully ordered sequence.
**Each subphase requires its own Audit → Design → Review before implementation.**

### PHASE C+1 — GENERIC CONNECTOR READ/HISTORY ARCHITECTURE AND SOURCE-WIDE READ CUTOVER

**Status: architecture COMPLETE/ACCEPTED. Subphase C+1-B is DONE** — `d90d5c9`, `feat: add
generic connector read contracts`, pushed, `HEAD == origin/main`. **Subphase C+1-C1 (backend
generic connector-ID sync-history) is DONE** — `f9fb460`, `feat: add generic connector
sync history`, pushed, `HEAD == origin/main`. Its mandatory real-PostgreSQL/RLS proof ran
GREEN against the disposable `orqentra_rls_test` database (direct login as `orqentra_api`,
non-superuser/non-BYPASSRLS confirmed; 4/4 new tests plus the full 123-test real-RLS baseline
passed). Full detail and test-run evidence in `docs/06_CONNECTOR_FRAMEWORK.md`'s
"Phase C+1" section.
**C+1-C2 (backend generic connector-ID discovery read) is DONE — commit `068b8b7`,
`feat: add generic connector discovery reads`, pushed, `HEAD == origin/main`, 0 ahead / 0
behind.** Its mandatory real-PostgreSQL/RLS proof against
`odoo_discovery_snapshots` ran GREEN (direct login as `orqentra_api`,
non-superuser/non-BYPASSRLS confirmed; 3/3 new tests plus the full 126-test real-RLS baseline
passed). Full detail and test-run evidence in `docs/06_CONNECTOR_FRAMEWORK.md`'s "Phase C+1"
section. **C+1-E (structural legacy-read guard) is DONE (`cdd62b6`), and PHASE C+1 IS
COMPLETE under its frozen scope. It retired nothing and changed no production code; it froze
the 0/0/0 caller reality and guards the generic reads against sole-instance fallback. RETIREMENT OF THE THREE LEGACY GET ROUTES HAS NOT OCCURRED - GET /v1/connectors/odoo/sync-history, /discovery and /sync-plan all remain LIVE and unchanged, as do the four source-wide operational POSTs, getOdooSyncPlan and the legacy Odoo DTOs. Retirement is a separate, separately approved compatibility decision with no named phase yet. RECOMMENDATION ONLY, NOT IMPLEMENTED: 410 tombstone for sync-history and discovery, physical deletion for sync-plan.
ITEM 10 REMAINS IN PROGRESS.**

**C+1 SOURCE-WIDE READ RETIREMENT: DONE `193c98722b4646de1e9e57955c362052e8ce7cd1` ("feat: retire source-wide odoo reads", 44 files changed, 1324 insertions / 565 deletions), COMMITTED AND PUSHED; HEAD == origin/main == `193c98722b4646de1e9e57955c362052e8ce7cd1`, 0 ahead / 0 behind, parent `f7627f0` (NOT amended). C+1 IS DONE.** Status chain: Operational Foundation DONE e1eadb2; Discovery DONE ce6e9b5; Health Persistence DONE 289e56f; Sync / Scheduler DONE 2bcd96d; Backfill DONE f7627f0; Generic Execution-Eligibility DONE; C+1 DONE 193c987. Exact-id reads/history are live and the frontend cutover is done. GET /v1/connectors/odoo/sync-history and GET /v1/connectors/odoo/discovery are authenticated 410 ENDPOINT_RETIRED tombstones (ConnectorRead first, then the org-claim parse, then 410; no connector lookup, no sole-instance resolution, no service/repository/Vault/network, no audit row; constant for zero, one or many Odoo connectors). GET /v1/connectors/odoo and GET /v1/connectors/odoo/sync-plan are DELETED (router 404 authenticated, fallback-policy 401 anonymous). GET config stays the unchanged D5-B tombstone. Dead APIs removed: IOdooConnectorService.GetSyncHistoryAsync and TryResolveSoleConnectorIdAsync (inlined into RequireSoleConnectorIdAsync, now the single legacy resolver, used only by the four execution POSTs), IOdooDiscoveryService.GetLatestSnapshotAsync/GetSyncPlanAsync (OdooDiscoveryService now holds only the orchestrator), IOdooSyncHistoryRepository.GetRecentRunsAsync (+Postgres, +in-memory; tests re-pointed to GetHistoryPageAsync). Frontend: getOdooSyncPlan and five legacy-only types removed, no fallback. contracts/error-codes.md: ENDPOINT_RETIRED added, ODOO_LEGACY_CONFIGURATION_RETIRED registered (drift closed). Test-infra finding, FIXED IN THE SAME COMMIT: ApiWebApplicationFactory.CreateHost swaps services AFTER WithWebHostBuilder/ConfigureTestServices, so such replacements were silently discarded. An init-only, per-instance TestOverrides hook now runs last (test assembly only; production DI unaffected), pinned by ApiWebApplicationFactoryOverrideTests (7 tests) - a load-bearing test-infrastructure invariant. Every shared-factory override was inventoried: only two replaced a factory-swapped service, both ISecretStore - ConnectorExecutionEndpointTests.RejectedRequests_ExecuteNothing_AndReadNoCredential and ConnectorCapabilitiesEndpointTests.CapabilitiesRequest_NeverTouchesTheSecretStore - and both were PROVEN VACUOUS by probe and REPAIRED (TestOverrides + resolved-instance assertion; the execution test also records every call and throws an unmapped exception, because its old InvalidOperationException mapped to the very 409 it expected). With the strict store really installed both still pass: no production defect. Evidence: retirement suite 18/0/0; ApiWebApplicationFactoryOverrideTests 7/0/0; ConnectorExecutionEndpointTests 29/0/0; ConnectorCapabilitiesEndpointTests 12/0/0; focused 662/0/1 (RLS-env-only skip); full API with RLS active 2351 total, 2313 passed / 0 failed / 38 skipped (pre-existing real-Vault suites only; 207 Tenancy real-RLS tests pass inside it; zero RLS skips); frontend tsc at the 9-error baseline, vitest 37 files / 612 tests passed; nine non-vacuity probes (six C+1, three harness) all compiled, all failed their guards, all reverted byte-identical. No migration, no RLS/grant/infra change, OpenAPI unchanged (routes never listed). Backfill DONE f7627f0. Generic Execution-Eligibility DONE. C+1 DONE `193c987`. Next recommended workstream: the second connector - STARTED AFTER THIS ENTRY (see the Business Central paragraph below, which supersedes this sentence). Second connector: IN PROGRESS. Item 10 IN PROGRESS. V037 highest, V038 ABSENT.

**SECOND CONNECTOR = MICROSOFT DYNAMICS 365 BUSINESS CENTRAL. S0 APPROVED. S1 (identity + generic registration consistency + configuration provider/builder + adapter registration): DONE `af3a20c` (committed and pushed; see the commit record at the end of this entry).** source_system `dynamics365_business_central`; namespace OrqentraApi.Connectors.Dynamics365BusinessCentral; schema v1 (tenant/environment/company immutable, client_id mutable, two stream toggles, lookback 1-365, client_secret secret, no URL field); adapter Capabilities None with SupportedAuthMethods {oauth2} / SupportedTransportModes {polling}. Generic: optional descriptor registration sets (null = unchecked, Odoo unchanged); descriptor-driven registration consistency plus update-path contract vocabulary in ConnectorService; Immutable flag now enforced on configuration UPDATE. Eligibility closure registered, zero consumers. Odoo legacy resolution/adoption/activation isolated. No network, no V038, no migration/grant/RLS/infra/frontend change. Evidence: focused 172/0/0; S1 real-RLS 2/0/0; Tenancy 209/0/0; full API with RLS active 2526 total, 2488 passed / 0 failed / 38 skipped (four real-Vault suites); eleven non-vacuity probes byte-identical. Next slice: S2 - OAuth/client security + Test Connection - NOT STARTED. Item 10 IN PROGRESS. V037 highest, V038 ABSENT. **PRE-COMMIT VERIFICATION PASS: PASSED, and the slice was then committed and pushed.** Complete source-of-truth re-read done against the working tree. Business Central's three identity fields are the only immutable fields in any production provider (Odoo has none), so enforcement is a backward-compatible bug fix. Immutability is judged on EFFECTIVE values in UPDATE mode only, add/remove included, secrets never compared, typed equality; a refusal spends no epoch, writes nothing, creates no pending marker, moves no verified revision and precedes the audit. Omitting a REQUIRED immutable field is refused as required, not as immutable. `client_id` rotation bumps the epoch and leaves the connector NotVerified until a test certifies the new epoch. One vocabulary: ConnectorService's constants are structurally pinned to `RegisterConnectorRequest` `[AllowedValues]`; V007's CHECK matches transport_mode; auth_method has no DB CHECK. Update judges supplied fields only. Four tests added, no production change. Evidence: focused BC 176/0/0; registration 197/0/0; configuration 439/0/18; isolation 98/0/0; S1 real-RLS 2/0/0; Tenancy 209/0/0; full API with RLS 2530 total, 2492 passed / 0 failed / 38 skipped; fifteen probes all reverted byte-identical. Docs fixed: 06's stale "not started" line and three superseded "No second connector" claims, the adapter-health clarification, and 01_REPO_STRUCTURE's directory-name-is-not-an-identity rule. NOT fixed (needs approval): master doc line 1849's universal `test_connection` invariant and the family-level Dynamics naming/transport at 1735-1740.
 **S1 COMMITTED AND PUSHED: DONE `af3a20c70042c4f960cf9b64bf157c2dd10815a8` ("feat: add business central connector foundation", 29 files, 3520 insertions / 30 deletions), parent `193c987` (NOT amended); HEAD == origin/main == `af3a20c`, 0 ahead / 0 behind.** C+1 DONE 193c987; BC S0 APPROVED; BC S1 DONE af3a20c; Second connector IN PROGRESS; S2 NEXT / NOT STARTED; Item 10 IN PROGRESS; V037 highest, V038 ABSENT. docs/06 now reads "Business Central S1 - COMPLETE" - the CONNECTOR is not done, Item 10 is not done, no vendor/live enablement claimed. Deferred by decision: master-doc Test-Connection invariant satisfied by S2 (invariant unchanged); Dynamics Graph/Dataverse family wording is S7 debt. RESERVED FOR S3/S5: connector_synced_records claim semantics - permanent failure for an exact idempotency key is TERMINAL, transient failure is reclaimable, a stale claimed/in-flight row is reclaimable after its lease, a new source version means a new idempotency key. **BUSINESS CENTRAL S2 (OAuth / client security + Test Connection): IMPLEMENTED + TESTED, PENDING REVIEW/COMMIT (uncommitted; HEAD == origin/main == `af3a20c`).** Adds exactly ONE capability, TestConnection. New source types: BusinessCentralEndpointPolicy (the only builder of a Microsoft URL; origins login.microsoftonline.com and api.businesscentral.dynamics.com are code constants), BusinessCentralTokenClient, BusinessCentralApiClient, BusinessCentralOutboundGuardHandler (+ token and API policies), BusinessCentralConnectionTester, BusinessCentralSourceContracts. BINDING DECISIONS AS BUILT: BC prefix /v2.0/{environment}/api/v2.0/ with NO tenant segment (Microsoft documents it optional, its S2S sample omits it, two Learn pages disagree on segment order); entra_tenant_id still mandatory for the token path; ZERO retries (no handler, no backoff, no sleep - 429/502/503/504/408 and timeouts all become sanitized failed results; retry_policy and rate_limit_policy stay unconsumed); a BC-LOCAL outcome projection (Odoo untouched, no generic extraction - duplication recorded as low-priority debt); company probe = the DOCUMENTED companies collection with $filter=id eq <guid> and $top=1, success only when exactly one row's id equals the configured company (the filter is not trusted), no salesOrders, no itemLedgerEntries, no $select. ONE Vault read (GetSecretAsync only - null = configuration fault, VaultSecretStoreException = infrastructure failure; Odoo's Has-then-Get pair deliberately not inherited). NO TOKEN CACHE anywhere - two test connections make two token requests, asserted; expires_in unused, so no clock and no TimeProvider. CLIENT SECURITY: destination policy enforced per REQUEST (scheme, host, port, userinfo, IP literal, method, path) with the expectation carried on HttpRequestOptions so a request declaring none is refused; AllowAutoRedirect=false on both primary handlers, any 3xx a sanitized failure and Location never dereferenced; NO proxy override (deployment proxy untouched; the schema has no url/host/proxy field so tenant configuration cannot influence the destination); platform TLS and certificate defaults, no custom validator, no pinning; bounded vendor bodies 64 KiB / 128 KiB with exact-limit accepted and limit+1 refused; classification from the machine-readable error field and HTTP status ONLY - error_description, error_codes, trace and correlation ids never parsed, surfaced or logged. HEALTH: missing secret -> RecordConfigurationFaultAsync (failed at once, streak untouched); Vault outage, pending marker, unconfigured, cross-tenant and cancellation -> NO health write; Entra or BC refusal, throttle, 5xx, timeout, unresolved company -> RecordSourceUnreachableAsync; token + probe success -> RecordSourceReachableAsync; RecordSuccessfulSyncAsync never called and last_successful_sync_at never moves. HEALTH/CAS ORDER UNCHANGED and structurally enforced: the tester writes health, the generic orchestrator then runs the exact-epoch CAS; a stale-but-genuine source success still records reachability and certifies nothing. No new error code, no BC DTO or route; Idempotency-Key stays descriptive and unconsumed. GENERIC PRODUCTION FILES: ZERO modified. EVIDENCE: focused BC 300/0/0; token client 34/0/0; API client + outbound guard 58/0/0; tester + orchestration 25/0/0; generic Test Connection regression 116/0/0; registration + configuration 475 passed / 18 real-Vault skips; factory-override harness 7/0/0; S2 real-RLS 4/0/0 as orqentra_api (success certifies the tested epoch only; cross-tenant reads no credential and sends no request; a mid-probe move to epoch 2 leaves verified_configuration_revision NULL while health records the real reachability; pending marker blocks before Vault and Microsoft); Tenancy real-RLS 213/0/0 with zero RLS skips; FULL api with RLS active 2662 total, 2624 passed / 0 failed / 38 skipped (same four real-Vault suites; S1 baseline 2530/2492/0/38, so +132 tests and no new skip), with all 307 BC and all 213 Tenancy tests passing inside it; THIRTEEN non-vacuity probes P16-P28 all compiled, all failed their intended guards, all reverted SHA-256 byte-identical. A MISSING GUARD WAS FOUND BY PROBE AND CLOSED: P22 initially PASSED - nothing stopped an admission/verification file learning health vocabulary - so NoAdmissionOrVerificationFile_ReadsHealth now covers the eligibility service, the verification candidate, the orchestrator and the approved facts. DOCS: 06 gained the S2 section and evidence; 08 gained a durable 'Connector outbound integrations' rule explicitly NOT claiming Odoo's configurable-host SSRF debt is solved; 03 clarified that 'never hardcode URLs' governs INTERNAL service discovery, not a security-pinned external vendor origin. NOT DONE: no V038 (V037 still head), no migration/grant/RLS/infra change, no frontend, no Discovery, no Sync. Next slice: S3 - V038 / generic persistence - NOT STARTED. Business Central CONNECTOR not done; Item 10 IN PROGRESS. Not implemented in S1. **S2 PRE-COMMIT VERIFICATION PASS (targeted): ONE REAL DEFECT FOUND AND CORRECTED; VERDICT READY TO COMMIT (still uncommitted; HEAD == origin/main == `af3a20c`).** Q1 - both clients stream with ResponseHeadersRead, so HttpClient.Timeout covered the HEADERS only and MaxResponseContentBufferSize never saw a byte: a prompt-headers-then-stalled-body response was unbounded. Corrected inside Business Central with ZERO generic framework changes - injected BusinessCentralHttpDeadlines (10s token / 15s API) registered as a singleton, one CancellationTokenSource linked to the CALLER's token and cancelled after the client's deadline, passed to SendAsync AND to every body read; Timeout.InfiniteTimeSpan on both named clients so exactly one timer classifies a stall; MaxResponseContentBufferSize removed. Caller cancellation still outranks the deadline (`when (!ct.IsCancellationRequested)`), propagates, and writes no health. The size authority is the Content-Length precheck plus the limit+1 streaming read; 64 KiB / 128 KiB unchanged, and a chunked body with no Content-Length is refused at cap+1 and accepted at exactly cap. Q2 - the outgoing probe is pinned: exactly one $filter (`id eq <canonical GUID>`, unquoted Edm.Guid), exactly one $top (`1`), no duplicate, no extra parameter, and the raw AbsoluteUri asserted so framework encoding is proven; company result validation unchanged (0, 2 and non-matching rows all fail). The outbound guard reads AbsolutePath, proven unaffected by query in three added cases. Evidence with RLS active: focused BC 318/0/0, deadline+query 13/0/0, S2 real-RLS 4/0/0, Tenancy 213/0/0 zero RLS skips, FULL api 2680 total / 2642 passed / 0 failed / 38 skipped (prior S2 baseline 2662/2624/0/38, so +18 tests and no new skip). Probes P29, P29b and P30 all compiled, failed their intended protection and reverted SHA-256 byte-identical, the stall probes ending through a five-second safety window rather than hanging. docs/06 still reads S2 IMPLEMENTED + TESTED, PENDING REVIEW/COMMIT. No staging, no commit, no push, no V038, no frontend, no S3. **S2 COMMITTED AND PUSHED: DONE `5ba7ad6906100e75e39d59a5a59d116c1adcf5bb` ("feat: add business central test connection", 25 files changed, 4202 insertions / 53 deletions), parent `af3a20c70042c4f960cf9b64bf157c2dd10815a8` (NOT amended); HEAD == origin/main == `5ba7ad6`, 0 ahead / 0 behind.** Status chain now: C+1 DONE 193c987; BC S0 APPROVED; BC S1 DONE af3a20c; BC S2 DONE 5ba7ad6; Second connector IN PROGRESS; S3 NEXT / NOT STARTED (it OPENS WITH A DATABASE DESIGN REVIEW / FREEZE against the repository BEFORE V038 is written - connector_sync_runs, connector_sync_checkpoints, connector_synced_records, connector_discovery_snapshots, composite organization/connector foreign keys, FORCE RLS, operator grants, checkpoint tie-breaker persistence and claim/crash invariants are migration- and security-sensitive); Item 10 IN PROGRESS; V037 highest, V038 ABSENT. COMMITTED CONTENT: TestConnection is the ONLY capability; raw OAuth 2.0 client credentials (no MSAL, no broker); Microsoft destinations are CODE CONSTANTS (login.microsoftonline.com, api.businesscentral.dynamics.com) and the schema has no url/host/endpoint field, so an operator-supplied destination is unexpressible rather than validated; Business Central API prefix /v2.0/{environment}/api/v2.0/ with NO TENANT SEGMENT (the tenant stays mandatory for the token path only); scope https://api.businesscentral.dynamics.com/.default; ONE ISecretStore.GetSecretAsync (no Has-then-Get pair); NO TOKEN CACHE of any kind, so two test connections mean two secret reads, two token requests and two probes; ZERO retries, no backoff, no sleep - 408/429/502/503/504 and timeouts are all sanitized source-test failures and retry_policy/rate_limit_policy stay unconsumed; per-request outbound guard (scheme, host, default port, userinfo, IP literal, method, exact token path / validated API prefix) with the expectation carried on HttpRequestOptions so a request declaring none is REFUSED; redirects disabled on both primary handlers and no 3xx ever followed; response limits 64 KiB token / 128 KiB API enforced by BusinessCentralResponseReader (Content-Length precheck PLUS explicit limit+1 streamed read) - MaxResponseContentBufferSize is NOT the authority and is deliberately unset; THE RESPONSEHEADERSREAD FULL-BODY DEADLINE CORRECTION shipped in this commit - each client links a CancellationTokenSource to the CALLER's token and CancelAfter(10s token / 15s API), and that token covers SendAsync, the headers AND every byte of the body, with HttpClient.Timeout INFINITE BY DESIGN on both named clients so exactly ONE timer classifies a stall and caller cancellation still outranks the connector timeout; company probe = the documented companies COLLECTION filtered $filter=id eq <canonical GUID> (unquoted Edm.Guid) with $top=1, success only when exactly one returned row's id equals the configured company; health-before-CAS ownership is structural - the TESTER writes health, the GENERIC ORCHESTRATOR runs the exact-epoch compare-and-set, so a STALE-BUT-GENUINE SOURCE SUCCESS RECORDS REACHABILITY AND CERTIFIES NOTHING (partially_succeeded, verified_configuration_revision untouched, no CAS retry against the new epoch); RecordSuccessfulSyncAsync is never called and last_successful_sync_at never moves. EVIDENCE CARRIED INTO THE COMMIT: token client 34/0/0, API client 28/0/0, outbound guard 33/0/0, deadline+query 13/0/0, connection tester 13/0/0, structure 23/0/0, focused BC 318/0/0, S2 real-RLS 4/0/0 as the restricted orqentra_api login, Tenancy real-RLS 213/0/0 with ZERO RLS skips, and FULL api with RLS active 2680 total / 2642 passed / 0 failed / 38 skipped (the same four pre-existing env-gated real-Vault suites - NO NEW REAL-VAULT SUITE WAS ADDED), with all 325 Business Central tests passing inside it; non-vacuity probes P16-P28 plus P29, P29b and P30 all compiled, all failed their intended protection, all reverted SHA-256 byte-identical. GENERIC FRAMEWORK PRODUCTION CHANGE: NONE - the only non-Business-Central file in the commit is the composition root, whose diff is a single Business Central-only insertion hunk; Odoo's Test Connection is untouched and the Business Central outcome projection stays LOCAL (generic extraction remains optional duplication debt for a third connector). docs/06 now reads "Business Central S2 - COMPLETE"; docs/08's connector outbound rule and docs/03's external-vendor-origin clarification are retained; no S7 cleanup of the Dynamics family / Graph / Dataverse wording was performed. NOT DONE: no V038, no migration/grant/RLS/infra change, no Discovery, no Sync, no Backfill, no generic persistence, no scheduler, no webhook, no mapping engine, no frontend change. The Business Central CONNECTOR is NOT done and Item 10 is NOT done; no vendor or live production enablement is claimed. **BUSINESS CENTRAL S3 (generic connector persistence): IMPLEMENTED + TESTED, PENDING DATABASE REVIEW / REAL-DEV APPLY / COMMIT (uncommitted; HEAD == origin/main == `5ba7ad6`; real development STILL V037).** V038 (pending SHA-256 `c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565`) adds connector_sync_runs, connector_sync_checkpoints, connector_dispatch_claims, connector_discovery_snapshots and a redundant unique index connectors(organization_id, id) used only as a composite FK target (FK checks bypass RLS; no uniqueness may ever contain source_system). RLS enabled + forced, fail-closed policies, composite/transitive tenant-safe FKs, NO ACTION everywhere. Claim acquisition is one always-one-row upsert returning a closed four-way outcome (Acquired / AlreadyDispatched / PermanentlyFailed / InFlight), terminal state classified before token equality; permanent failure terminal per key; caller-supplied lease against database now(). Checkpoint CAS with no placeholder rows. Persistence records are separate from wire DTOs (S4/S5 providers project mode/status/error). Operator grants: no DELETE/TRUNCATE/REFERENCES. Rehearsal found and fixed the column/index/verdict assumptions in both tracked migration harness scripts; the FK target is a standalone CREATE UNIQUE INDEX. PRE-REAL-DEV CORRECTION: re-entrancy REMOVED - V038 is a normal versioned Flyway migration (applies once from V037, zero IF NOT EXISTS, zero DROP, fails loudly on pre-existing owned objects; Flyway history/checksum prevent re-execution); hand replay deleted from the rehearsal harness and replaced by second-Flyway-migrate no-op + byte-identical history + validate; exact unique-index catalog shape pinned; probes P21-P23 detected. V038 guarded by a fail-closed statement allowlist. Evidence: fresh + existing-history rehearsals pass (real dev untouched); V038 suites 14 + 26 + 15 + 17; migration guards 55; catalog 16; Tenancy 287/0/0 zero RLS skips; FULL api 2809 / 2771 / 0 / 38 (+129 vs S2, no new skip); P1-P20 retained, P21-P23 detected. Docs 04/06/08 + migrations README updated. REAL-DEV APPLY DONE 2026-09-13: V038 applied through Flyway only (123 ms, checksum 485440298, SHA-256 c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565) and FROZEN; new backup orqentra-pre-v038-20260913-142302.dump retained; second migrate no-op; validate green; operator grants applied; direct orqentra_api login proves restricted posture, exact grants, fail-closed reads; live V038 catalog identical to the tested disposable databases; all 24 pre-existing table digests, Odoo structure and every pre-existing privilege unchanged; new tables 0 rows; API smoke /health/ready 200 as orqentra_api; post-apply Tenancy 287/0/0 and FULL api 2809 / 2771 / 0 / 38. Real dev at V038; V039+ for any correction. NEXT: S3 FINAL COMMIT/PUSH REVIEW; S4 NOT STARTED. **S3 COMMITTED AND PUSHED: DONE `1e77dd666679812ab0e3ff892f61ade7b5ed8bd8` ("feat: add generic connector persistence", 23 files, 5319 insertions / 39 deletions, parent 5ba7ad6, NOT amended, fast-forward push, HEAD == origin/main, 0/0).** S1 DONE af3a20c; S2 DONE 5ba7ad6; S3 DONE 1e77dd6; V038 APPLIED + FROZEN (SHA-256 c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565); real development V038; full suite 2809 / 2771 / 0 / 38; Tenancy 287/0/0; claim concurrency 15/0/0; checkpoint/run 17/0/0. Pre-commit cleanup: freeze-test pin renamed FrozenSha256 (value unchanged) and stale V001->V037 script labels fixed; V038 bytes verified identical in the staged, committed and remote blobs. Second connector IN PROGRESS. Item 10 IN PROGRESS. NEXT: S4 - BUSINESS CENTRAL DISCOVERY - NOT STARTED. **BC S4 DISCOVERY - IMPLEMENTED + TESTED, PENDING REVIEW / COMMIT (2026-09-13). UNCOMMITTED: nothing staged, no commit, no push; HEAD == origin/main == 1e77dd6.** Scope as built: POST discovery runs through the generic operational path (tenant lookup -> capability gate -> IConnectorOperationOrchestrator -> ResolveOperationalAsync: fence, provider, configured, schema, verified latch with revision equality, no pending secret mutation, credential ref, builder); start-time admission only. New: BusinessCentralDiscoveryExecutor (ISecretStore, token client, API client, IConnectorDiscoverySnapshotRepository, logger - NO health writer, NO connector/config repository); BusinessCentralApiClient.ProbeEntityCollectionAsync + EndpointPolicy.EntityCollectionProbePath (closed enum salesOrders / itemLedgerEntries, $top=1&$select=id only); BusinessCentralDiscoveryReadProvider (snapshot repository only; projects status=success, error=null, latest row for exact org+connector); adapter Capabilities = TestConnection | Discovery, DiscoverCoreAsync delegates to the orchestrator; executor + read provider registered scoped. Binding decisions as built: A one Vault read, one token, company probe (S2 ProbeCompanyAsync, baseline only - never claimed to prove a 401/403 cause), salesOrders probe, itemLedgerEntries probe = 3 GETs; B discovery writes NO health; C field_count 1 for a 200 valid collection incl. empty, 0 for 401/403/404, never from rows; D broad fixed access-denied text with no permission-set cause; E 200 available+accessible, 401/403 available not accessible, 404 neither; F recommended_for_sync = accessible, toggles ignored; G source_version null. Transient/protocol/response-contract failures (incl. company) are global: failed, no later probe, no snapshot. Succeeded whenever both entities yield a fact; top-level warning per inaccessible entity. Append success only, at the captured admitted revision; cancellation persists nothing; DB failure propagates (500 INTERNAL_ERROR); Vault outage 503. GET 404 until a success. Docs: docs/05 stale "empty capabilities / 422" paragraph replaced with capabilities [discovery, test_connection] + BC discovery semantics table; docs/06 new section "Business Central S4 - Discovery - IMPLEMENTED + TESTED, PENDING REVIEW / COMMIT" and the S3 "Next" line pointed at it; docs/04, 08, 09 unchanged. EVIDENCE (after P1-P22 and a clean --no-incremental rebuild, 0 errors): entity probe 73/0/0; executor 59/0/0; read provider 7/0/0; orchestration 15/0/0; API 10/0/0; real-PostgreSQL discovery RLS 9/0/0; Business Central all 500/0/0; Tenancy real-RLS 296/0/0 zero RLS skips (claim 15, checkpoint+run 17, persistence 26, catalog 16 unchanged); Odoo namespace 477/0/0 and Odoo discovery 64/0/0 identical to S3; composition 14/0/0; guard + V038 freeze 55/0/0; FULL api with RLS active 2989 / 2951 / 0 / 38 (same four real-Vault gates; +180 tests vs S3, no new skip). NON-VACUITY P1-P22 ALL DETECTED, each restored SHA-256 byte-identical, all 240 production .cs files hash-identical afterwards: P1 desired-for-verification admission; P2 pending fence removed; P3 revision equality dropped; P4 token per entity; P5 business-field $select; P6 empty 200 inaccessible; P7 entity refusal global; P8 5xx as access denied; P9 append before global failure; P10 fixed org instead of JWT; P11 GET store read before tenant check; P12 revision + 1; P13 health unreachable on store failure; P14 last_successful_sync_at advanced; P15 repository on adapter; P16 persistence field projected; P17 Polling advertised; P18 raw row logged; P19 company probe removed; P20 field_count 0; P21 permission-set-cause message; P22 company failure ignored. FINAL VALIDATION: git diff --check clean (ProductionCompositionTests.cs working copy normalized CRLF -> LF, git content diff identical); V038 SHA-256 unchanged c84e025f...db565; no V039 file; real development read-only: head V038, checksum 485440298, 0 V039 rows, 0 discovery snapshot rows; literal credential-value scan 0 over 28 repo files and 79 S4 scratch outputs; secret pattern scan 0; Microsoft hosts only in BusinessCentralEndpointPolicy; entity probe query $top=1&$select=id only; no raw payload logging; probe-artifact scan 0; no apps/ change; 0 staged. Deviations: pre-existing stale comments in ConnectorTestConnectionOutcome.cs and OdooRuntimeConfigurationBuilder.cs left untouched; RLS suite overrides the Odoo test-connection orchestrator (harness only); DB failure simulated at the snapshot-store boundary. NOT DONE: no commit, no push, no V039, V038 unmodified, no S5 Sync, no frontend. Second connector IN PROGRESS. Item 10 IN PROGRESS. The Business Central CONNECTOR is NOT done. NEXT: S4 REVIEW / COMMIT - do NOT start S5. **S4 COMMITTED AND PUSHED: DONE `5f4f948b696e5067a367dcc4f1f23d6a9dffe2d0` ("feat: add business central discovery", 26 files changed, 3804 insertions / 98 deletions: 17 modified + 9 added), parent `1e77dd666679812ab0e3ff892f61ade7b5ed8bd8` (S3 NOT amended); fast-forward push 1e77dd6..5f4f948 (no force); after fetch HEAD == origin/main == `5f4f948`, 0 ahead / 0 behind.** Status chain now: BC S0 APPROVED; BC S1 DONE af3a20c; BC S2 DONE 5ba7ad6; BC S3 DONE 1e77dd6; BC S4 DONE 5f4f948; Business Central capabilities TestConnection + Discovery (Sync, IncrementalSync, Backfill, Polling capability, Webhook, GrpcStreaming absent; transport_mode polling); Second connector IN PROGRESS; Item 10 IN PROGRESS; NEXT: S5 - Business Central Sync - NOT STARTED. V038 APPLIED + FROZEN (SHA-256 c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565, Flyway checksum 485440298, blob c99b6b85 identical in working tree, 1e77dd6 and origin/main); real development V038; no V039. FINALIZATION: docs/06 S4 heading and status -> COMPLETE, S3 "Next" line -> S4 COMPLETE, S4 status ends "Next: S5 - Business Central Sync - NOT STARTED"; docs/05 S4 correction retained; docs/04, 08, 09 unchanged. No code changed during finalization, so no test rerun (no test reads the docs). Stale pre-S4 local API (pid 4240, Release OrqentraApi.dll started 14:33 by this session's V038 smoke start-api.ps1) STOPPED; port 5000 free; not restarted. ACCEPTED EVIDENCE: FULL api 2989 / 2951 / 0 / 38 (real-Vault gates only); Tenancy 296/0/0 zero RLS skips; Business Central 500/0/0; S4 RLS 9/0/0; entity probe 73/0/0; executor 59/0/0; read provider 7/0/0; orchestration 15/0/0; API 10/0/0; claim 15/0/0; checkpoint/run 17/0/0; Odoo discovery 64/0/0; composition 14/0/0; migration/freeze 55/0/0; P1-P22 all detected and restored byte-identically (incl. P19 company baseline, P20 field_count, P21 access message, P22 company-failure short-circuit). COMMIT VERIFICATION: exact 26-path literal staging (no add . / -A / -u); continuity staged 0; unstaged tracked 0; cached --check clean; remote commit path set identical to the staged set; remote tree 0 continuity docs, 0 V039, 0 apps/ and 0 migrations/ paths in the commit, 0 S5-named paths; remote adapter Capabilities = TestConnection | Discovery. Pre-commit scans: literal credential values 0, secret patterns 0, Microsoft hosts only in BusinessCentralEndpointPolicy, entity query $top=1&$select=id only, no raw payload logging, 0 probe artifacts. REAL DEVELOPMENT (read-only): head V038, 1 successful V038 row, 0 V039 rows, connector_discovery_snapshots 0 rows. NOT DONE: no S5 Sync, no V039, no frontend. The Business Central CONNECTOR is NOT done; Item 10 is NOT done.


**ODOO BACKFILL CUTOVER: DONE `f7627f0c2a83c6a8abddcf86eebbfd4d3c577c32` ("feat: route odoo backfill through generic execution", 31 files changed, 3394 insertions / 840 deletions), COMMITTED AND PUSHED; HEAD == origin/main == `f7627f0c2a83c6a8abddcf86eebbfd4d3c577c32`, 0 ahead / 0 behind, parent `2bcd96d` (NOT amended).** Finalization review recorded one previously unreported change - the legacy route now passes `HttpContext.RequestAborted` into backfill (before: no token), matching the generic route and the migrated legacy sync/discovery routes - and widened the array guard to accept either operand order (`Text | Array`). Backfill is the third and last ordinary operational consumer of the
generic orchestrator; `OdooBackfillExecutor` is the third production executor.
`IOdooExecutionConfigurationResolver.ResolveOperationalAsync` is RETIRED (removed from the interface
and implementation); `ResolveDesiredAsync` and `ResolveCandidateForActivationAsync` remain for legacy
test-connection and legacy activation. **`reset_sync_state` is now gated** — an ineligible same-tenant
connector gets 409 `CONFLICT` on the generic route (400 `BACKFILL_FAILED` on the legacy route, a
retained compatibility divergence) and no durable reset. The `backfill_started` audit is written
fail-closed BEFORE eligibility, after validation and ONE frozen target-model plan; D-1 is approved (a
connector deleted after its request was audited answers 404 and the audit row stays). Generic backfill
reads 3 → 2. A PRE-EXISTING PRODUCTION DEFECT was found by the real-PG gate and fixed:
`PostgresOdooSyncHistoryRepository.ClearSyncStateForModelsAsync` bound a bare `NpgsqlDbType.Array`, so
a real reset had never succeeded on PostgreSQL; now `Array | Text` (parameter type only, no SQL, schema,
grant or RLS change). Evidence: `BackfillCutoverLiveRlsTests` 22/0/0 as `orqentra_api`
(non-superuser, non-BYPASSRLS); Tenancy real-RLS 207/0/0; full `orqentra-api` with RLS active
2290 passed / 0 failed / 38 skipped (the pre-existing real-Vault suites only); seven non-vacuity
probes, all compiled, all reverts byte-identical. `docs/05_API_SPEC.md` gained "Connector Backfill
Semantics"; `docs/03` and `docs/06` updated. No migration, no V038, no contract/frontend change.
**GENERIC EXECUTION-ELIGIBILITY ABSTRACTION: DONE.** Health Persistence Correction DONE `289e56f`.
Sync / Scheduler DONE `2bcd96d`. Second connector FRAMEWORK-READY / DEFERRED BY SEQUENCING. Item 10
IN PROGRESS. V037 highest, V038 ABSENT. Deferred debt unchanged and NOT fixed: completion audit, audit
`ip_address`, reset's non-transactional double DELETE and unreported second count, `Enabled` in
eligibility, the dead mock-sync path, sync cancellation `running` rows, scheduler enumeration,
revision columns (V038+), legacy route retirement.

**GENERIC TEST-CONNECTION VERIFICATION CAS - SLICE A (orchestration foundation) is DONE (`8db998b`, `feat: add generic test connection verification orchestration`, pushed, `HEAD == origin/main`, 0 ahead / 0 behind; full SHA `8db998b50b95a229051e5e98b1e70f0eb2062b88`). THE OVERALL CAS WORKSTREAM REMAINS IN PROGRESS - SLICE B (live Odoo test-connection cutover) is the NEXT REQUIRED slice and is NOT STARTED, so a SECOND CONNECTOR REMAINS BLOCKED.** ZERO public behaviour change: no HTTP response, status vocabulary or error code moved - ConnectorOperationOutcome, ConnectorTestConnectionResponse, docs/05_API_SPEC.md and contracts/error-codes.md are untouched, partially_succeeded mapping is Slice B's, and the live route still enters through OdooConnectorService.TestConnectionAsync, so NOTHING REACHABLE FROM AN HTTP REQUEST CAN MOVE THE VERIFICATION LATCH - legacy activation remains the only path that does in production behaviour. WHY AN ORCHESTRATOR: 'every connector author should call TryMarkConfigurationVerifiedAsync after a successful test' is a CONVENTION - connector #2 forgets, its configuration never becomes verified, it is permanently blocked for discovery/sync/backfill, and nothing in the build fails. ConnectorTestConnectionOrchestrator<TConfiguration> (Scoped) owns the decision and composes IConnectorExecutionEligibilityService<TConfiguration>, IConnectorConnectionTester<TConfiguration> and IConnectorConfigurationRepository; the tester is CONSTRUCTOR-COMPOSED, never a method argument, so a consumer holds nothing it could call directly. THE ORDER IS THE SAFETY PROPERTY: resolve desired (ONE ownership row) -> capture ConnectorVerificationCandidate BEFORE any network call -> run the source test -> compare-and-set the CAPTURED epoch exactly once. The forbidden alternative - test, then read the connector, then certify what is current - certifies a configuration nobody tested. The candidate is INTERNAL with a private constructor and ONE internal factory, so no source service can mint 'this epoch was tested'; it exists only when the resolution is eligible, CanVerify is true, a schema version is present and the context carries an exact connector id. THE CORRECTED RACE UNDERSTANDING - THERE ARE TWO PENDING-MUTATION TIMINGS AND THEY RESOLVE IN DIFFERENT PLACES: a marker present BEFORE the eligibility read is caught by the GATE (tester 0, CAS 0); a marker that appears AFTER that read, during the network call, CANNOT be caught by the gate - the read already happened, and looking again would only move the race while reintroducing the two-row-version hazard the eligibility foundation removed. THE POST-TEST COMPARE-AND-SET IS THE FENCE: the tester runs, succeeds, and the CAS refuses. Every rejection (VerificationStale, SecretMutationInProgress, NotFound) DISCARDS the result - no retry, no read-latest-and-retry, no second CAS on any path, asserted structurally over the source. THE TESTER OWNS THE NETWORK AND ONLY THE NETWORK: IConnectorConnectionTester<TConfiguration>.Succeeded == true has exactly ONE meaning - the real connection and authentication test succeeded against the live instance. There is deliberately NO ProvesLiveConnectivity flag and no mock success on this contract, because a non-network success reaching the orchestrator would certify an epoch nobody proved. OdooConnectionTester is an EXTRACTION, not a second implementation: the live OdooConnectorService.RunTestAsync now DELEGATES to it, so ordinary test-connection and first legacy activation still prove the same thing through one copy - secret presence, Vault retrieval, auto-detect/explicit mode, runtime-hint patching, health and every message unchanged. ODOO'S UNCONFIGURED LOCAL-DEV MOCK SUCCESS IS DELIBERATELY PRESERVED AND DELIBERATELY OUTSIDE THE TESTER: UnconfiguredGeneric still returns mock success with mock_mode true and wire status succeeded on the live path because that branch sits ABOVE the delegation in RunTestAsync, while the generic layer stays correct and unpolluted - it blocks Unconfigured, invokes no tester, mints no candidate and calls no CAS - so a FUTURE CONNECTOR DOES NOT INHERIT ODOO'S COMPATIBILITY AFFORDANCE. Translating that blocked-unconfigured outcome back into today's mock response is Slice B's job. HEALTH IS NOT VERIFICATION: health is written by the source tester where source semantics are known and is INDEPENDENT of the CAS outcome; eligibility reads no health and no verification outcome changes health; OdooConnectorHealth is one shared copy. A NARROWING THAT CAME FREE AND MATTERS: OdooConnectorService previously held IConnectorConfigurationRepository for ONE legitimate purpose (patching runtime hints), which also handed the live service TryMarkConfigurationVerifiedAsync; it now takes the one-method IOdooRuntimeHintStore instead, so NO ODOO EXECUTION SERVICE CAN REACH THE VERIFICATION CAS AT ALL, and two pre-existing guards were updated to assert the stronger property. EVIDENCE - races all DETERMINISTIC via TaskCompletionSource with NO sleeps: marker before the read -> tester 0 / CAS 0; marker during the test -> tester RAN, CAS called exactly once and refused, latch untouched; revision changed during the test -> VerificationStale with the CAS called using the CAPTURED epoch 7 and never 8; secret mutation STARTED AND COMPLETED during the test -> the new epoch is not certified by the old secret; no concurrent change -> the exact tested epoch verified; failed test -> CAS 0 and the older verified revision NOT erased; both legacy states -> tester ran, CAS 0, latch still null; two tests of one revision -> idempotent. STRUCTURAL: the CAS caller inventory is now {contract, implementation, ConnectorTestConnectionOrchestrator, OdooLegacyAdoptionService} and the LIVE-CONSUMER gap is pinned SEPARATELY (no production file resolves the orchestrator); no tester may name the configuration repository, the CAS, GetOwnershipRowAsync or the candidate; the orchestrator performs NO read after the tester; the candidate is internal with one internal factory. Each new guard verified NON-VACUOUS by injecting the defect, observing the precise expected failure, then reverting to byte-identical source confirmed by SHA-256. TESTS: 16 orchestrator + 22 structural pass; 303 focused Odoo/execution/composition/guard tests pass; full API suite 1825 passed / 0 failed / 180 skipped / 2005 total, measured against the SAME suite at c83d4f9 in the SAME session (1979 total, IDENTICAL 180 skips), so the delta is exactly +26 - the new tests and nothing else. The 180 skips are the infra-gated real-PostgreSQL/Vault harnesses, not running in this session. The single failure in the base measurement was again the WORKTREE ARTIFACT, not a defect at c83d4f9: OdooDiscoveryProjectionTests locates the repository root via Directory.Exists on a .git DIRECTORY, and in a linked git worktree .git is a FILE. NO MIGRATION, NO SQL CHANGE, NO REPOSITORY-QUERY CHANGE: the existing TryMarkConfigurationVerifiedAsync primitive is reused byte-for-byte and already has real-PostgreSQL race and RLS proof under the restricted runtime role, so REAL-RLS IS NOT REQUIRED for this slice. V037 head; V038 absent. SLICE B - LIVE ODOO TEST-CONNECTION CUTOVER is IMPLEMENTED + TESTED in the working tree, NOT committed. THE VERIFICATION BLOCKER IS CLOSED: ordinary POST /v1/connectors/{connectorId}/test-connection now runs through the generic orchestrator and a successful real test certifies the EXACT epoch it tested, so GenericInitialUnverified and GenericUnverifiedUpdate finally have a production path to become verified and an activated connector whose configuration is edited or whose secret is rotated is no longer a permanent dead end. AUDIT IS OWNED BY THE GENERIC ORCHESTRATOR, NOT THE SOURCE ADAPTER - a design defect caught in review: putting the pair in OdooConnectorAdapter would have made mandatory auditing a CONVENTION every future connector author must remember, the exact failure this programme rejected for eligibility and again for verification. IConnectorTestConnectionAudit is a CONSTRUCTOR dependency of ConnectorTestConnectionOrchestrator<TConfiguration> and TestAsync is its only entry point, so connector #2 gets the policy whether or not its author knows it exists. The events are connector_test_connection_requested (FAIL-CLOSED before eligibility/Vault/network/CAS) and connector_test_connection_completed (BEST-EFFORT in a finally, every terminal path) - named for the action the USER REQUESTED, because a verification-named requested event would be FALSE for recovery-blocked, unconfigured and both source-managed fallback states. CANCELLATION STRENGTHENED DELIBERATELY: the requested audit honours the request token because nothing has happened yet, but the completion attempt uses a token INDEPENDENT of the request - passing the request token would suppress the record in exactly the case that matters most, a client disconnecting during the external call after a credential was spent and possibly after an epoch was certified. PROVENANCE travels on ConnectorExecutionContext.Provenance (request id + socket peer), populated ONLY in the controller; IHttpContextAccessor exists nowhere in the service and HttpContext stops at the controller boundary. It is INERT - a structural test proves neither RequestId nor IpAddress appears in eligibility, the candidate, approved facts, any builder or any tester. IP is Connection.RemoteIpAddress with NO X-Forwarded-For trust; behind an unconfigured gateway this records the gateway, documented as a limitation rather than fixed by trusting a caller-supplied header. WIRE: Verified and SucceededWithoutVerification -> succeeded; the three verification-rejected outcomes -> partially_succeeded with a safe warning; SourceTestFailed and every other blocked reason -> failed; Odoo Unconfigured -> the existing local-dev mock success, reconstructed ONLY in Odoo's mapper so no generic mock concept exists. succeeded NEVER means verified - it is also returned for legacy-owned connectors and the mock. Vault unreachable remains 503 SECRET_STORE_UNAVAILABLE; NO new error code. FRONTEND SHIPPED ATOMICALLY because the previous UI branched succeeded-versus-everything-else and would have rendered partially_succeeded as a red "Connection failed" on a healthy connector: it now has a connection-warning state, renders res.warnings for test-connection (previously discarded entirely, including the mock notice) and refetches after succeeded/partially_succeeded so the configuration endpoint - not a status string - reports verification. OLD PATH RETAINED, NOT REMOVED: IOdooConnectorService.TestConnectionAsync is still called by the LIVE legacy sole-instance route POST /v1/connectors/odoo/test-connection, whose retirement is frozen out of scope, and RunTestAsync is still used by legacy activation; both converge on the one shared OdooConnectionTester. KNOWN ASYMMETRY RECORDED: the legacy sole-instance route does not verify. TESTS: 27 orchestrator (races, audit ordering, fail-closed abort, cancellation independence), 38 structural guards, 7 wire-mapping, 89 frontend connectors-page; full API suite 1861 passed / 0 failed / 186 skipped. REAL-POSTGRESQL PROOF: SEE THE GATE RESULT BELOW - it has since RUN and PASSED. EXISTING SECURITY DEBT RECORDED, NOT FIXED: four orqentra-api audit writers omit ip_address contrary to docs/08; orqentra-iam already complies; the new writer complies from birth. NO MIGRATION, NO SQL, NO RLS/grant change; V037 head; V038 absent. SLICE B - LIVE ODOO TEST-CONNECTION CUTOVER IS DONE (`2fc1433`, `feat: verify connector configuration on test connection`, pushed, `HEAD == origin/main`, 0 ahead / 0 behind after fetch; full SHA `2fc14334d3b435c8b456525b0d110d58e31ad984`; 31 files, 2752 insertions / 86 deletions). GENERIC TEST-CONNECTION VERIFICATION CAS IS THEREFORE DONE as a workstream: slice A (`8db998b`) built the non-live orchestration and slice B cut the live route over. THE VERIFICATION BLOCKER IS CLOSED - GenericInitialUnverified and GenericUnverifiedUpdate now have a production path to become verified, and an edited or secret-rotated connector is no longer a permanent dead end. SECOND CONNECTOR IS NOW FRAMEWORK-READY BUT DEFERRED BY SEQUENCING, not blocked: eligibility, verification and the mandatory audit pair are all framework-enforced and a new connector receives them by construction. It is deferred because Odoo is still the reference consumer and its operational paths have not been cut over. THE NEXT SEQUENCED WORK IS THE ODOO DISCOVERY / SYNC / BACKFILL OPERATIONAL-CONSUMER CUTOVER, AUDIT/DESIGN FIRST. GENERIC OPERATIONAL EXECUTION FOUNDATION IS DONE (`e1eadb2`, `feat: add generic operational execution foundation`, pushed, `HEAD == origin/main`, 0 ahead / 0 behind after fetch; full SHA `e1eadb256f18a399a4a723dd5507151ab88426b8`; 12 files, 2176 insertions, 0 deletions). IT IS THE NON-LIVE ADMISSION BOUNDARY AND HAS ZERO LIVE CONSUMERS BY DESIGN: Odoo discovery, sync and backfill still resolve their own eligibility through IOdooExecutionConfigurationResolver.ResolveOperationalAsync, and the scheduler still reaches sync through that same shared method. Production names IConnectorOperationOrchestrator only in the framework file and the composition root, no production executor exists or is registered, and both facts are structurally guarded. WHAT LANDED: IConnectorOperationExecutor<TConfiguration, TRequest, TResult> (source side, receives ONLY a trusted ConnectorExecutionContext, an already-approved TConfiguration, TRequest and a CancellationToken), ConnectorOperationalRun<TResult> (outcome only - no ownership state, no ownership row, no approved facts, and deliberately NO configuration revision, because no current invariant needs one and 0 on a blocked run would read as a real epoch), and ONE open generic ConnectorOperationOrchestrator<TConfiguration, TRequest, TResult> registered once as AddScoped(typeof(IConnectorOperationOrchestrator<,,>), typeof(ConnectorOperationOrchestrator<,,>)). The orchestrator CONSTRUCTOR-OWNS both the eligibility gate and the executor; the executor is never a RunAsync argument, because anything holding an executor could invoke it with a configuration it built itself. THE DOCUMENTED ALTERNATIVE WAS DELIBERATELY REJECTED: injecting IConnectorExecutionEligibilityService<T> into each Odoo service would replace one caller convention with another. TResult is the SOURCE's own result type on purpose - a generic outcome cannot represent OdooSyncResult's models/skipped_models/skipped_fields/sync_mode/blocked_reason, which the still-live legacy sole-instance routes return verbatim - so a source-shaped TResult is what will let the adapter, the legacy routes AND the scheduler share ONE gate with byte-identical wire responses. ConnectorRecord DOES NOT CROSS the generic boundary (it carries ues_mapping and the frozen legacy snapshot) and cannot be smuggled through a request or a run envelope; the later Sync cutover must introduce a NARROW source-owned health port, deliberately NOT pre-designed. Executor consumption is structurally restricted to the orchestrator, with OdooDiscoveryService, OdooConnectorService, OdooBackfillService, OdooSchedulerService, OdooConnectorAdapter and ConnectorExecutionController each named and forbidden individually. OD-2 IS RESOLVED: FALLBACK PERMITTED IMPLIES A LEGACY SNAPSHOT EXISTS - unreachable by construction, with NO production behaviour change. IsLegacyExecutionPermitted has HasLegacySnapshot as a CONJUNCT, HasLegacySnapshot IS 'LegacySnapshot is not null', and LegacySnapshot is declared required init. Pinned permanently at BOTH levels: the whole ownership column cross product (every permitting row has a snapshot, no snapshot-less row ever permits, and EXACTLY TWO ownership states permit - LegacyManaged and LegacyAdoptionCandidate, so no eighth state was introduced), and the same cross product resolved through BOTH eligibility engines with no disagreement on runnability or on the stable public reason. START-TIME ADMISSION IS NOW A WRITTEN RULE in docs/03, which also states the CURRENT MIGRATION STATE explicitly so the present-tense rules are not read as a claim that every path already uses the orchestrator. TESTS: 122 focused (28 orchestrator behaviour, 24 structural, 5 composition, 3 ownership invariant, 13 equivalence), 160 including the neighbouring foundation guards, and the FULL orqentra-api suite 1935 passed / 0 failed / 196 skipped - the 196 being the pre-existing environment-gated real-PostgreSQL and real-Vault harnesses, with NONE of the new tests environment-gated. Every guard proven NON-VACUOUS by injection and revert with SHA-256 byte identity confirmed on each reverted file. REAL-RLS WAS NOT REQUIRED for this slice because no live consumer changed, no SQL changed, no query changed and OD-2 needed no persistence change; each live cutover carries its own mandatory real-PG gate. RECORDED BUT NOT IMPLEMENTED: reset_sync_state will become operational-eligibility gated during the BACKFILL CUTOVER, changing an ineligible connector from 200 to 409 CONFLICT - APPROVED, NOT IMPLEMENTED, and docs/05 stays unedited until then; discovery snapshots and sync runs record no configuration_revision and adding either needs V038 or later, with NO compensating post-operation CAS; the scheduler is untouched (PollingEnabled false by default, source-wide enumeration still fenced by NotSupportedException, Vault pre-check before SyncNowAsync left in place as known debt); and connector 'enabled' is confirmed NOT part of ordinary operational eligibility, which would need a separate product/security decision. NO migration, NO SQL, NO grant/RLS change, NO public contract change, NO frontend change. V037 head, V038 absent. DISCOVERY CUTOVER IS THE NEXT REQUIRED SLICE and has NOT been started. GENERIC OPERATIONAL EXECUTION FOUNDATION: SEE THE COMMITTED RESULT BELOW - it has since been committed and pushed. It is the NON-LIVE admission boundary the discovery/sync/backfill cutovers will move onto: IConnectorOperationExecutor<TConfiguration, TRequest, TResult> (source side, receives an ALREADY-APPROVED typed runtime configuration), ConnectorOperationalRun<TResult> (outcome only - no ownership state, no ownership row, no approved facts, and deliberately NO configuration revision because no current invariant needs one and 0 on a blocked run would read as a real epoch), and ONE open generic ConnectorOperationOrchestrator<TConfiguration, TRequest, TResult> registered once as AddScoped(typeof(IConnectorOperationOrchestrator<,,>), ...). The orchestrator CONSTRUCTOR-OWNS both the eligibility gate and the executor - the executor is never a RunAsync argument, because anything holding an executor could invoke it with a configuration it built itself. TResult is the SOURCE's own result type on purpose: a generic outcome cannot represent OdooSyncResult's models/skipped_models/skipped_fields/sync_mode/blocked_reason, which the still-live legacy sole-instance routes return verbatim, so a source-shaped TResult is what will let the adapter, the legacy routes AND the scheduler share ONE gate with byte-identical wire responses. THE DOCUMENTED ALTERNATIVE WAS DELIBERATELY REJECTED: injecting IConnectorExecutionEligibilityService<T> into each Odoo service would replace one caller convention with another - a service that HOLDS the gate can decline to call it. ConnectorRecord DOES NOT CROSS the generic boundary (it carries ues_mapping and the frozen legacy snapshot) and a structural test forbids it in the executor contract, the orchestrator and the run type; the later Sync cutover must use a NARROW source-owned health port instead, and that mechanism is deliberately NOT pre-designed. ZERO LIVE CONSUMERS: discovery, sync, backfill and the scheduler all still gate through IOdooExecutionConfigurationResolver.ResolveOperationalAsync; production names IConnectorOperationOrchestrator only in the framework file and the composition root, no production executor exists or is registered, and both facts are structurally guarded. OD-2 IS RESOLVED: UNREACHABLE BY CONSTRUCTION, NO PRODUCTION BEHAVIOUR CHANGE. IsLegacyExecutionPermitted has HasLegacySnapshot as a CONJUNCT and HasLegacySnapshot IS 'LegacySnapshot is not null', with LegacySnapshot declared required init - so fallback-permitted cannot coexist with a null snapshot, and the audit's DELTA-F cannot occur. Pinned permanently at BOTH levels the decision required: at ownership level the whole revision x verified x marker x snapshot cross product is swept (every permitting row has a snapshot, no snapshot-less row ever permits, and EXACTLY TWO ownership states permit - LegacyManaged and LegacyAdoptionCandidate, so no eighth state was introduced), and at eligibility level the same cross product is resolved through BOTH engines and compared with no disagreement on runnability or on the stable public reason. TESTS: 122 focused (28 orchestrator behaviour, 24 structural, 5 composition, 3 ownership invariant, 13 equivalence) and the FULL orqentra-api suite 1935 passed / 0 failed / 196 skipped - the 196 are the pre-existing real-PG and real-Vault harnesses on their own env vars, and NONE of the new tests is environment-gated. NON-VACUITY PROVEN by injection/revert with SHA-256 byte-identity confirmed on every reverted file: a source service holding an executor fails the named-consumer and inventory guards; a premature orchestrator consumer fails the no-live-consumer and old-resolver guards; disabling the blocked branch fails 10 orchestrator tests; OrdinalIgnoreCase fails the exact-identity theory; removing the OD-2 conjunct fails all four invariant tests AND makes the two engines disagree. The open generic gets real composition coverage from a dedicated suite that supplies a TEST-LOCAL executor to close the form, because ProductionCompositionTests skips generic type definitions and ValidateOnBuild cannot check an unclosed generic. START-TIME ADMISSION IS THE MODEL AND IS NOW A WRITTEN RULE in docs/03: a post-operation revision fence is required ONLY where an operation writes a durable claim that an epoch is proven (ordinary test-connection verification), and operational runs write observations, not claims - the one claim-like write on those paths, the runtime detection hint, already fences itself. RECORDED BUT NOT ACTED ON: reset_sync_state gating is APPROVED and NOT IMPLEMENTED (it will change an ineligible connector from 200 to 409 CONFLICT at the Backfill cutover; docs/05 stays unedited until then); discovery snapshots and sync runs record no configuration_revision and adding either needs V038 or later, with NO compensating post-operation CAS; the scheduler is untouched (PollingEnabled false by default, source-wide enumeration still fenced by NotSupportedException, and its Vault pre-check before SyncNowAsync is known debt left in place); and connector 'enabled' is confirmed NOT checked by ordinary execution eligibility (CONNECTOR_DISABLED is unused in orqentra-api) - changing that needs a separate product/security decision. NO migration, NO SQL, NO grant/RLS change, NO public contract change, NO frontend change; REAL-RLS IS NOT REQUIRED for this slice because no live consumer was switched and no query changed, and each live cutover carries its own mandatory real-PG gate. V037 head, V038 absent. NEXT REQUIRED SLICE: DISCOVERY CUTOVER. ODOO DISCOVERY CUTOVER: SEE THE COMMITTED RESULT BELOW - it has since been committed and pushed. Discovery is the FIRST LIVE OPERATIONAL CONSUMER of the generic orchestrator and OdooDiscoveryExecutor is the FIRST PRODUCTION IConnectorOperationExecutor<,,>. Both entry points - the generic connector-id route through OdooConnectorAdapter and the legacy sole-instance route POST /v1/connectors/odoo/discovery/run - now funnel through the same thin OdooDiscoveryService facade into IConnectorOperationOrchestrator<OdooRuntimeConfiguration, OdooDiscoveryRequest, OdooDiscoverySnapshot>. BEHAVIOUR-PRESERVING ON THE WIRE: no status, message, HTTP code, route, DTO, migration or frontend change; docs/05 and contracts/ have ZERO diff. READS WENT 3 -> 2 ON THE GENERIC ROUTE. The removed read was OdooConnectorInstance.RequireAsync -> IConnectorRepository.FindAsync, and it supplied nothing that survived scrutiny: the connector id was an ECHO (FindAsync filters WHERE c.id = @id), AssertIsOdoo is superseded twice over by ordinal source-identity checks against the SAME eligibility row version (builder inside the gate, executor inside the orchestrator), its null branch was DEAD CODE because RequireAsync throws, and it supplied no health (discovery writes none), no response field and no configuration. Its only live behaviour was the 404, which is preserved WITHOUT a read. D-3 WAS PROVEN BEFORE THE READ WAS REMOVED: ConnectorAdapterResolver is a Dictionary<string,IConnectorAdapter> built with StringComparer.Ordinal and rejecting duplicates, so a non-Odoo persisted source_system can never reach OdooConnectorAdapter.DiscoverCoreAsync (it gets its own adapter or 409 UNSUPPORTED_CONNECTOR_SOURCE); and the legacy route's FindAllAsync filters SourceSystem == "odoo" ordinally before choosing a sole instance. THE NOTFOUND/404 MAPPING WAS THE ONE REAL HAZARD AND IS BINDING: mapping every refused run onto a failed snapshot would have turned a deletion race AND every cross-tenant id into HTTP 200 with a failure body, silently replacing a security-relevant 404. The facade distinguishes THREE outcomes - NotFound rethrows KeyNotFoundException (404, unchanged), ordinary Blocked returns the existing failed snapshot (200, unchanged), Ran returns the result - and no reread recovers the 404 because the run already reports it. Note ConnectorOperationalRun.NotFound carries a NULL Reason, so the facade mints the message itself. EXECUTOR BOUNDARY: four dependencies only (ISecretStore, IOdooApiClientFactory, IOdooDiscoveryRepository, ILogger<>). The IConfiguration the old service carried was DROPPED as dead (the compiler said so via CS9113). NO ConnectorRecord crosses the boundary, enforced by a structural sweep extended to the executor. The executor cannot tell a generic document from a legacy fallback - discovery reads no OdooConfigurationScope. OdooDiscoveryRequest is a source-specific zero-field readonly record struct; no framework-wide unit type was invented from a single use case. SOURCE EXECUTION WAS EXTRACTED BY EXACT LINE RANGE, NOT REWRITTEN, because a code move is exactly when exception boundaries drift. Each preserved semantic is pinned by a regression test: per-model try/catch stays INSIDE the loop (one failure does not abort the run, the failed model is recorded, later models still run, overall status stays success, snapshot still persists); the context-info catch stays around that ONE call with no logging added and configured-timezone precedence intact; snapshot persistence failure remains LogWarning-only and non-fatal; missing Vault secret is admitted then fails with the existing message while a structurally invalid credential reference is refused BY the gate and never asks the credential store; Vault unreachable still propagates to 503 SECRET_STORE_UNAVAILABLE. KNOWN PRE-EXISTING BEHAVIOUR PRESERVED DELIBERATELY: the context-info catch-all also swallows cancellation - out of scope here, recorded not silently changed. OdooDiscoverySnapshotFactory.Failed is the ONE failed-snapshot shape, internal, used by both sides of the boundary; tests build their own placeholder rather than asking for it to be widened. START-TIME ADMISSION UNCHANGED: odoo_discovery_snapshots still has NO configuration_revision, a configuration change after admission does not abort the run, the snapshot may still persist, and there is NO post-run CAS, NO ownership reread and NO mutation polling. The revision column remains named deferred work needing V038 or later. STRUCTURAL LEDGER ADVANCED DELIBERATELY, NEVER LOOSENED: ThereIsStillNoProductionOperationExecutor was REPLACED by an exact-set TheOnlyProductionOperationExecutor_IsDiscovery; the executor purity sweeps are unchanged and now GENUINELY NON-VACUOUS; NoProductionConsumer_ResolvesTheOperationalOrchestratorYet was REPLACED by an exact-set OnlyMigratedConsumers_ResolveTheOperationalOrchestrator; the blanket old-resolver assertion was SPLIT into Discovery_IsMigratedToTheOperationalOrchestrator (positive) and SyncAndBackfill_StillGateThroughTheOldResolver; new guards pin the old resolver's exact remaining caller set, the scheduler holding no operational execution dependency, and the executor's exact four dependencies; InstanceSafeContractTests now exempts context-taking methods from the parameter-shape rule and covers them with a STRONGER behavioural proof that an id-less context is refused. OLD RESOLVER: production ResolveOperationalAsync callers are now EXACTLY {OdooConnectorService (sync), OdooBackfillService (backfill)} - discovery is 0. It is NOT retired, and ResolveDesiredAsync / ResolveCandidateForActivationAsync are untouched. AUDIT / HEALTH / HISTORY remain ZERO for discovery; none was added merely because a generic orchestrator now runs the operation. TESTS: 21 focused cutover tests, 155 in the Tenancy real-RLS suite, FULL orqentra-api suite 2135 passed / 0 failed / 38 skipped (the 38 are the pre-existing real-Vault harness on its own env var). REAL-POSTGRESQL GATE GREEN: 13 passed / 0 failed / 0 SKIPPED against the disposable orqentra_rls_test database as the actual restricted orqentra_api role, proved from the database's own answer (session_user = current_user = orqentra_api, rolsuper=f, rolbypassrls=f) - GenericActive runs and persists exactly one snapshot; GenericInitialUnverified, GenericUnverifiedUpdate, RecoveryRequired, SchemaUnsupported and an unusable credential reference each return 200 failed with Vault 0 / network 0 / snapshot 0; LegacyManaged and LegacyAdoptionCandidate run via the generic gate against the fallback URL; a sibling connector is untouched; a cross-tenant id is 404 with no snapshot for either tenant; a deletion race is 404, not a failed snapshot. Snapshot assertions read back AS THE RUNTIME ROLE, which holds SELECT on that table. Only the Vault and Odoo-network seams are faked, and a positive composition test asserts the host resolves the production orchestrator, executor, eligibility service, PostgresConnectorRepository, OdooDiscoveryService and PostgresOdooDiscoveryRepository. THE REAL DATABASE CAUGHT A FIXTURE DEFECT MOCKS COULD NOT: a RecoveryRequired row seeded with verified == revision violates V036's connectors_pending_secret_mutation_not_verified; the FIXTURE was corrected to a row the schema permits and no production code or constraint changed. Executor purity proven NON-VACUOUS by injecting a forbidden IConnectorConfigurationRepository as an OPTIONAL parameter so the probe compiled (a non-compiling probe would have run against a stale assembly), observing the two expected guards fail, then reverting to a SHA-256-identical file. NO migration, NO SQL, NO grant/RLS change, NO public contract change, NO frontend change. V037 head, V038 absent.  PRE-COMMIT PROVENANCE CORRECTION APPLIED: the legacy sole-instance Discovery route (POST /v1/connectors/odoo/discovery/run) now builds a COMPLETE trusted context - validated tenant, exact resolved sole instance, subject claim, and THE REQUEST'S OWN PROVENANCE (middleware request id + normalised socket peer). An earlier draft left it at ConnectorRequestProvenance.System on the grounds that Discovery records no audit; that established the wrong meaning - an authenticated HTTP request describing itself as internal system execution - and would have been copied into Sync and Backfill before any audit consumer made it visible. System remains correct for ACTUAL non-HTTP callers. Both HTTP entry points now share ONE helper, HttpContext.GetConnectorRequestProvenance() in Common/ConnectorRequestProvenanceExtensions.cs, so a single request cannot look different depending on which route it arrived through; ConnectorExecutionController's private BuildProvenance was removed in favour of it. HttpContext still stops at the controller boundary, there is NO IHttpContextAccessor anywhere in orqentra-api (proven by a comment-stripped sweep), and X-Forwarded-For / Forwarded / X-Real-IP remain untrusted. Provenance stays DESCRIPTIVE ONLY and the existing inertness guard is unchanged and green. 9 new focused tests - 6 on the helper (middleware id not TraceIdentifier, IPv4-mapped-IPv6 normalisation, plain IPv4, genuine IPv6, null peer preserved, forwarded headers ignored) and 3 on the legacy route (full context preserved, no longer System, null IP preserved) - PROVEN NON-VACUOUS by reverting the controller to System and observing exactly the 3 legacy-route tests fail, then restoring a SHA-256-identical file. Full API 1970 passed / 0 failed / 205 skipped (the +9 skips are the RLS-gated DiscoveryCutoverLiveRlsTests methods when the harness env is absent; the +9 passes are these tests). NO SQL, RLS, eligibility, snapshot-persistence, tenant-lookup or source-execution surface changed, so the accepted Discovery real-RLS evidence (13/0/0) stands and was NOT rerun. The durable rule is now written in docs/03: HTTP-originated execution contexts carry the request's own provenance; System provenance is for actual non-HTTP execution; one shared extraction; provenance never crosses below the controller and is never an authorization input. CONNECTOR HEALTH PERSISTENCE CORRECTION: COMPLETE, committed and pushed as 289e56f37c0f003e66e14b778770895903299fca. HEALTH AUTHORITY IS NOW FIELD-LEVEL AND EXPLICIT: orqentra-api connector EXECUTION owns health_status healthy/degraded/failed, last_error, last_error_occurred_at, consecutive_failures and last_successful_sync_at; the CONTROL PLANE owns health_status = disabled; ClickHouse is authoritative at READ time for events_ingested_today (the V017 column is vestigial - nothing increments or reads it); orqentra-ingest owns NO persisted connectors health column. The old rule assigning runtime health to orqentra-ingest was invalid and is corrected in four tracked docs: it was never implemented and could not be (no pg/ORM dependency, a log-only placeholder naming a last_seen_at column that exists in no migration), and ingest is the wrong vantage point - it sees events ARRIVING, so it never observes an auth refusal and a clean zero-event sync is indistinguishable from total credential failure from where it stands. NEW NARROW PORT: IConnectorHealthWriter at Connectors/ (source-neutral, NOT under Odoo), four deliberately distinct observations - RecordSourceReachableAsync, RecordSourceUnreachableAsync, RecordConfigurationFaultAsync, RecordSuccessfulSyncAsync - returning Task<bool> applied, with NO ConnectorRecord in either direction. Implemented as a THIRD contract on PostgresConnectorRepository (one instance, one connection, one RLS context per request) with four column-scoped UPDATEs naming only {health_status, last_error, last_error_occurred_at, consecutive_failures, last_successful_sync_at}, predicate (id, organization_id) AND health_status <> 'disabled', no revision clause, no source_system clause, no RETURNING - affected rows are the whole answer. H-1 IMPLEMENTED: consecutive_failures is incremented INSIDE PostgreSQL and the threshold is evaluated in the SAME statement (1-2 healthy, 3-9 degraded, 10+ failed, already-failed stays failed); thresholds live once in ConnectorHealthThresholds and are bound as SQL parameters. CONFIGURATION FAULT (valid credential_ref, expected Vault secret absent) is failed IMMEDIATELY and does NOT feed the connectivity streak, preserving today's operator-visible truth while keeping the counter meaning reachability; a Vault OUTAGE still throws and touches no health column. CUT OVER: OdooConnectionTester (which LOST its IConnectorRepository entirely - RunAsync now takes a Guid connectorId, and the OdooConnectorInstance.RequireAsync read is GONE because the orchestrator already resolves not-found and compares persisted source_system ordinally) and the CURRENT pre-generic Sync path (credential missing -> configuration fault; client/auth resolution failure -> source unreachable; after successful authentication -> source reachable; TotalFailed == 0 -> successful sync). OdooConnectorHealth.ApplyAsync is DELETED with zero remaining references. SYNC ORCHESTRATION IS OTHERWISE UNCHANGED: no OdooSyncExecutor, Sync is NOT on the generic operational orchestrator, ResolveOperationalAsync remains, the scheduler is untouched (B-3 not implemented), and NO read on the Sync path changed. READ COUNTS, STATED PRECISELY because an earlier report conflated two different paths: the COMPLETE generic HTTP route POST /v1/connectors/{id}/sync performs 3 - READ 1 ConnectorExecutionController.ResolveAsync -> GetByIdAsync at the tenant/adapter boundary, READ 2 OdooConnectorService's exact ConnectorRecord FindAsync, READ 3 IOdooExecutionConfigurationResolver.ResolveOperationalAsync -> GetOwnershipRowAsync; the SHARED SyncNowAsync service path ALONE performs 2 (one ConnectorRecord read plus one ownership row read); the LEGACY sole-instance route performs 3 relevant connector accesses (ListByOrgAsync for sole-instance resolution, the ConnectorRecord read, the ownership row read). THE TARGET AFTER THE SYNC CUTOVER IS 2 on the generic route - the controller-boundary read plus the generic eligibility ownership read - and this slice deliberately did NOT perform that reduction. The redundant operational ConnectorRecord read still exists and belongs to the next slice. No tracked doc, comment or test ever claimed the complete generic HTTP Sync path was already at 2; only the implementation report was wrong, so no production or test change was made for it. One imprecise count claim introduced in this slice WAS corrected before commit: OdooConnectionTester's doc comment said the connector row was "accounted for TWICE" when the upstream guarantee is one ownership read plus one ordinal source-identity check, not two reads. A BEHAVIOUR CORRECTION worth noting: last_successful_sync_at previously advanced only when TotalDispatched > 0, so a clean sync with no upstream changes looked stale; it now advances on any clean cycle and never depends on event volume. EVIDENCE: full orqentra-api 2194 passed / 0 failed / 38 skipped with the RLS environment ACTIVE (the 38 are 29 Secrets + 9 Migration on the pre-existing real-Vault env var; ZERO RLS skips); new ConnectorHealthWriterRlsTests 13 passed / 0 failed / 0 SKIPPED against the disposable orqentra_rls_test database as the actual restricted role, proved from the database's own answer (session_user = current_user = orqentra_api, rolsuper = false, rolbypassrls = false); TestConnectionVerificationLiveRlsTests 10/0/0 rerun because Test Connection changed internally; Tenancy real-RLS 168/0/0; ingest jest 54/54 with tsc clean. NON-VACUITY, every probe COMPILED and every revert SHA-256 byte-identical: injecting ues_mapping into the reachability statement failed exactly the 3 hint/Manage-survival tests (S-1/S-3 real); removing accumulation failed 4 including TwoConcurrentFailures_BothCount; moving the degraded boundary to 4 failed 3; dropping the disabled guard failed exactly the disabled test; reviving an in-memory health mutation + whole-row UpdateAsync in Sync failed exactly the two new structural guards; re-smuggling IConnectorRepository into the tester failed exactly the two tester-purity guards. ONE PROBE WAS VACUOUS AND IS REPORTED AS SUCH: deleting AND organization_id = @org_id failed NOTHING, because RLS refuses the cross-tenant row first - so that test proves RLS, and the defence-in-depth predicate is proven separately and structurally. The cross-tenant test now asserts the row's INVISIBILITY under the other tenant's context (with a positive control) so the load-bearing layer is visible rather than inferred. NO MIGRATION, NO GRANT, NO RLS POLICY CHANGE - V037 remains head, V038 ABSENT; the pre-existing table-level SELECT/INSERT/UPDATE on connectors is sufficient. NO route, response shape, error code or enum change; the frontend already renders degraded (types/ui.ts, StatusBadge, ConnectorsPage) so apps/ and packages/ are untouched and the frontend was not run. docs/05_API_SPEC.md and contracts/openapi.yaml make NO contradictory connector-health claim and were deliberately NOT changed. V017's inline comment still claims ingest owns last_error; applied migrations are never edited, so it is corrected in docs/04 instead. STILL DEFERRED, RECORDED HERE: operational eligibility does not consult ConnectorRecord.Enabled (unchanged by this slice - the disabled no-op is only about health STATUS ownership); scheduler admission on Enabled; reset_sync_state gating; configuration_revision on odoo_discovery_snapshots/odoo_sync_runs (needs V038+); the dead RunMockSyncAsync path (syncMode is the literal "real", so the mock branch is unreachable - it was cut over to the writer anyway so no whole-row health write survives, and its whole-row remnant was removed). ODOO SYNC + SCHEDULER CUTOVER: DONE 2bcd96dc6e0015e949d86ec0d2193804a8e7c13c ("feat: route odoo sync through generic execution", 31 files changed, 2866 insertions / 524 deletions), COMMITTED AND PUSHED; HEAD == origin/main == 2bcd96dc6e0015e949d86ec0d2193804a8e7c13c, 0 ahead / 0 behind, parent 289e56f (NOT amended). B-3 is DONE. OdooSyncExecutor is the SECOND production IConnectorOperationExecutor<OdooRuntimeConfiguration, ConnectorSyncRequest, OdooSyncResult> and the first that WRITES (sync history, runtime hint, dedup state, health). Its nine dependencies are ISecretStore, IOdooApiClientFactory, IOdooSyncHistoryRepository, OdooModelSyncOrchestrator, IEventRepository, IOdooRuntimeHintStore, IConnectorHealthWriter, IConfiguration, ILogger - NO IConnectorRepository, NO IConnectorConfigurationRepository, NO eligibility service, NO builder, NO IOdooExecutionConfigurationResolver, and NO IHttpClientFactory (OdooModelSyncOrchestrator owns ingest dispatch). READ REDUCTION 3 -> 2 ON THE COMPLETE GENERIC HTTP SYNC PATH: controller GetByIdAsync plus the generic eligibility GetOwnershipRowAsync; the service's exact ConnectorRecord FindAsync is GONE. It could only go now because its two purposes both disappeared - the whole-row health write it fed was replaced at 289e56f, and source identity now comes from ONE ownership row checked twice (builder inside eligibility, executor inside the orchestrator), both ordinal. Legacy sole-instance route is now 2 relevant accesses; scheduled execution below enumeration is enumerated identity plus the gate's read. TYPED TRIGGER: the string trigger = "manual" parameter is GONE from IOdooConnectorService.SyncNowAsync, which now takes (ConnectorExecutionContext, ConnectorSyncRequest, CancellationToken). Manual is minted by both HTTP routes, Scheduled only by the poller, and the persisted history label is derived by an exhaustive switch inside the executor at the persistence boundary. TRUSTED CONTEXT PRESERVED ON ALL THREE ENTRY POINTS - the generic adapter passes the controller's EXACT instance (proven by reference identity), the legacy route builds a complete one through the shared HttpContext.GetConnectorRequestProvenance() helper, and the scheduler builds a truthful System context with a null actor. OVERLAP LOCK MOVED TO THE EXECUTOR AND IS NOW TAKEN BEFORE VAULT: static ConcurrentDictionary<Guid, SemaphoreSlim> on a SCOPED executor, so one guard spans every request and every tick while no scoped dependency is captured. A losing sync now spends Vault 0, history 0, health 0, network 0, ingest 0 - previously the secret presence check ran BEFORE the lock, so a losing tick had already spent a Vault round trip. B-3 IMPLEMENTED: the scheduler's pre-eligibility CredentialReferenceResolver + HasSecretAsync check and the "no key and mock polling off means skip" policy are REMOVED; it now resolves identity and calls the shared funnel only, and a connector that disappears between enumeration and execution is logged as DISAPPEARED rather than as an ordinary eligibility block. SCHEDULER ENUMERATION REMAINS FENCED - ListAllEnabledBySourceSystemAsync still throws NotSupportedException, PollingEnabled still off, no grant/role/policy/BYPASSRLS change. OLD RESOLVER CALLER INVENTORY IS NOW EXACTLY { OdooBackfillService } for ResolveOperationalAsync, matched BY CALL TOKEN because OdooConnectorService legitimately keeps the resolver for legacy Test Connection's ResolveDesiredAsync; ResolveCandidateForActivationAsync remains OdooLegacyAdoptionService's and nothing is retired. EVIDENCE: SyncCutoverLiveRlsTests 17/0/0 SKIPPED 0 against the disposable orqentra_rls_test DB as the actual restricted role (session_user = current_user = orqentra_api, rolsuper = false, rolbypassrls = false); OdooSyncCutoverTests 17/0/0 with TWO deterministic overlap proofs; focused 376/0/0 stable over five runs; Tenancy real-RLS 185/0/0; full API with RLS ACTIVE 2232 passed / 0 failed / 38 skipped (twice), the 38 being the pre-existing real-Vault suites on their own env var with ZERO RLS skips. NON-VACUITY: eight probes, all compiled, all reverts SHA-256 byte-identical. TWO PROBES FAILED HONESTLY AND ARE RECORDED - one did not compile (optional parameter inserted mid-list; run INVALID, redone with it last) and one PASSED because it computed an unused local instead of passing a string (replaced by corrupting the real label mapping). A THIRD passing probe exposed a GENUINE GAP: nothing forbade an executor from taking IConnectorRepository, which is now guarded (plus a new ConnectorRecord-shape guard over every executor boundary) and re-probed as failing. A REAL DEFECT SURFACED IN A TEST DOUBLE AND WAS FIXED THERE: LegacyBackedConfigurationRepository mutated a plain Dictionary from concurrent readers; eligibility has always run before the lock so concurrent syncs always read ownership concurrently, and the Vault round trip this slice removed had been accidentally serialising them enough to hide it. It is now a ConcurrentDictionary - no production change, no test weakened. DEAD MOCK PATH: RunMockSyncAsync stays in OdooConnectorService, unreachable and deliberately NEITHER migrated into the executor NOR deleted; it is the only remaining reason the service injects IHttpClientFactory. STILL DEFERRED: cancellation may leave a running history row; reset_sync_state gating; configuration_revision on odoo_sync_runs / odoo_discovery_snapshots (needs V038+); Enabled-in-eligibility; scheduler enumeration identity. NO migration, NO SQL/RLS/grant/infra change, NO route/response/error-code/OpenAPI/frontend change - docs/05 and contracts/ have zero diff and apps/ and packages/ are untouched, so the frontend was not run. V037 highest, V038 ABSENT. NEXT REQUIRED SLICE: BACKFILL CUTOVER - NOT STARTED. It is the LAST operational caller of ResolveOperationalAsync and is the slice responsible for retiring it. STATUS LEDGER: Generic Test-Connection Verification CAS DONE 2fc1433. Operational Execution Foundation DONE e1eadb2. Discovery DONE ce6e9b5. Connector Health Persistence Correction DONE 289e56f. Sync / Scheduler DONE 2bcd96dc6e0015e949d86ec0d2193804a8e7c13c. Backfill NEXT / NOT STARTED. Generic Execution-Eligibility Abstraction IN PROGRESS - deliberately NOT done, because it does not become DONE until backfill is migrated and the old operational resolver can be retired. Second connector FRAMEWORK-READY / DEFERRED BY SEQUENCING. Item 10 IN PROGRESS. V037 highest, V038 ABSENT.  CONNECTOR HEALTH PERSISTENCE CORRECTION: DONE 289e56f37c0f003e66e14b778770895903299fca ("fix: make connector health persistence atomic", 22 files changed, 2502 insertions / 178 deletions), COMMITTED AND PUSHED; HEAD == origin/main == 289e56f37c0f003e66e14b778770895903299fca, 0 ahead / 0 behind, parent ce6e9b5 (NOT amended). Operational Foundation: DONE e1eadb2. Discovery: DONE ce6e9b5. SYNC / SCHEDULER CUTOVER: NEXT REQUIRED SLICE, NOT STARTED. Backfill: NOT STARTED. Generic Execution-Eligibility Abstraction: IN PROGRESS. Second connector: FRAMEWORK-READY, DEFERRED BY SEQUENCING. Item 10: IN PROGRESS. V037 highest, V038 ABSENT. RETAINED FINDINGS: S-1 (a runtime hint erased by the whole-row health write that followed it) is FIXED in BOTH the Sync health path and Test Connection, and closed by a permanent real-PostgreSQL regression - hint patch -> health write -> hint survives, plus the tester's actual live ordering auto-detect -> hint -> health. S-2 the documented threshold model is IMPLEMENTED (1-2 healthy, 3-9 degraded, 10+ failed, already-failed sticky, success resets to healthy/0) and "degraded" is now genuinely reachable for CONNECTOR health, not only for the unrelated platform health subsystem. S-3 execution health no longer clobbers Manage-owned fields, proven on real PostgreSQL against polling_interval_sec, the ues_mapping runtime hint and the configuration revision columns. SOURCE-CONNECTIVITY HEALTH BELONGS TO orqentra-api connector execution; CLICKHOUSE OWNS events_ingested_today AT READ TIME and the V017 column stays vestigial and is NOT dropped (no migration); DISABLED IS STICKY and owned by the control plane, with the no-op enforced by the SQL predicate rather than by a caller checking first. STILL DEFERRED: the Enabled-in-eligibility question is UNCHANGED and still open - operational eligibility does not consult ConnectorRecord.Enabled, and the disabled health no-op does NOT address that; scheduler admission on Enabled; reset_sync_state gating; configuration_revision columns on odoo_discovery_snapshots / odoo_sync_runs (needs V038+). B-3, removal of the scheduler pre-eligibility Vault check, REMAINS APPROVED for the Sync / Scheduler cutover and was deliberately NOT implemented here. ALSO RECORDED: last_successful_sync_at now advances on any CLEAN cycle (source authenticated, model loop completed, TotalFailed == 0) including zero upstream changes, all duplicates and zero dispatched events - it previously advanced only when TotalDispatched > 0 - while a Test Connection NEVER advances it. A Vault infrastructure outage writes NO connector health. One non-vacuity probe was VACUOUS and is recorded as such: deleting AND organization_id = @org_id failed nothing because RLS refuses the cross-tenant row first, so that behavioural test proves RLS and the defence-in-depth predicate is proven separately and structurally.  Generic Execution-Eligibility: IN PROGRESS. Backfill: NOT STARTED. Second connector: FRAMEWORK-READY / DEFERRED. Item 10: IN PROGRESS. ODOO DISCOVERY CUTOVER IS DONE (`ce6e9b5`, `feat: route odoo discovery through generic execution`, pushed, `HEAD == origin/main`, 0 ahead / 0 behind after fetch; full SHA `ce6e9b5085a63d41936f91aaff63c960dafd692f`; 26 files, 2716 insertions / 504 deletions). DISCOVERY IS THE FIRST LIVE OPERATIONAL CONSUMER of the generic operational orchestrator and OdooDiscoveryExecutor IS THE FIRST PRODUCTION IConnectorOperationExecutor<,,>. Both HTTP entry points - the generic connector-id route through OdooConnectorAdapter and the legacy sole-instance POST /v1/connectors/odoo/discovery/run - funnel through ONE thin OdooDiscoveryService facade into IConnectorOperationOrchestrator<OdooRuntimeConfiguration, OdooDiscoveryRequest, OdooDiscoverySnapshot>, so there is exactly ONE ordinary discovery source-execution implementation. WIRE UNCHANGED: no status, message, HTTP code, route, DTO, migration or frontend change; docs/05 and contracts/ had ZERO diff. GENERIC-ROUTE CONNECTOR-ROW READS WENT 3 -> 2 (controller tenant-boundary GetByIdAsync + generic eligibility GetOwnershipRowAsync). The removed OdooConnectorInstance.RequireAsync -> FindAsync read supplied nothing that survived scrutiny: the connector id was an ECHO (FindAsync filters WHERE c.id = @id), AssertIsOdoo is superseded TWICE by ordinal source-identity checks against the SAME eligibility row version, its null branch was DEAD CODE because RequireAsync throws, and it supplied no health (discovery writes none), no response field and no configuration. Legacy route is sole-instance ListByOrgAsync + one ownership read, with no redundant FindAsync. NO post-gate ownership/configuration reread anywhere. D-3 PROVEN BEFORE THE READ WAS REMOVED: ConnectorAdapterResolver is a Dictionary keyed with StringComparer.Ordinal that rejects duplicates, so a persisted source_system other than exactly 'odoo' resolves its own adapter or 409 UNSUPPORTED_CONNECTOR_SOURCE and can never reach OdooConnectorAdapter.DiscoverCoreAsync; the legacy resolver filters SourceSystem == 'odoo' ordinally before choosing a sole instance. Identity chain is exact ordinal end to end: persisted source -> adapter -> eligibility row vs builder -> resolution vs OdooDiscoveryExecutor.SourceSystem. No normalisation, no aliases, no client-selected source. DELETION-RACE AND CROSS-TENANT REMAIN 404: ConnectorOperationalRun.NotFound makes the facade throw the existing KeyNotFoundException; ordinary eligibility blocks return a failed OdooDiscoverySnapshot at HTTP 200 status failed. The two are NOT collapsed, and no reread was added to reconstruct the 404 - the run already reports it (its Reason is null, so the facade mints the message). BOTH HTTP ENTRY POINTS PRESERVE TRUTHFUL REQUEST PROVENANCE through ONE shared controller-boundary helper, HttpContext.GetConnectorRequestProvenance() in Common/ConnectorRequestProvenanceExtensions.cs (RequestIdMiddleware id, NOT TraceIdentifier; HttpContext.Connection.RemoteIpAddress with IPv4-mapped IPv6 normalised via MapToIPv4; null when there is no peer; X-Forwarded-For / Forwarded / X-Real-IP NOT trusted). ConnectorExecutionController's private BuildProvenance was removed in favour of it. A pre-commit correction fixed the legacy route, which an earlier draft left at ConnectorRequestProvenance.System - that would have made an authenticated HTTP request describe itself as internal execution and the pattern would have spread into Sync and Backfill before any audit consumer made it visible. System REMAINS correct for actual non-HTTP/system callers. Provenance stays DESCRIPTIVE ONLY, never an authorization/tenant/connector/source/eligibility input, and the inertness guard is unchanged and green. HttpContext stops at the controller boundary; there is NO IHttpContextAccessor anywhere in orqentra-api (proven by comment-stripped sweep). EXECUTOR BOUNDARY: OdooDiscoveryExecutor is the ONLY production executor, with exactly four dependencies - ISecretStore, IOdooApiClientFactory, IOdooDiscoveryRepository, ILogger<OdooDiscoveryExecutor>. The unread IConfiguration the old service carried was DROPPED. It holds no ConnectorRecord, no IConnectorRepository, no ConnectorOwnershipRow, no IConnectorConfigurationRepository, no eligibility service, no runtime builder, no old Odoo resolver, no ApprovedExecutionFacts, no verification candidate and no CAS. Only ConnectorOperationOrchestrator<,,> may invoke an executor. FAILURE SEMANTICS PRESERVED, extracted BY EXACT LINE RANGE rather than rewritten because a code move is exactly when exception boundaries drift: structurally invalid credential reference is blocked BY the gate and never asks the credential store; a valid reference whose Vault secret is absent is admitted then fails with the existing 'No API key configured' message; Vault unavailable still propagates to 503 SECRET_STORE_UNAVAILABLE; GetContextInfoAsync failure is still swallowed around that ONE call with no logging added and configured-timezone precedence intact; one model failure does NOT abort the run (try/catch stays inside the loop) and the snapshot still persists; snapshot persistence failure remains LogWarning-only with the successful snapshot still returned. NO health write, NO audit, NO sync-history row - none added merely because a generic orchestrator now runs the operation. START-TIME ADMISSION UNCHANGED: no post-run ownership reread, no verification-style CAS, no pending-mutation polling, no configuration_revision column. A snapshot may finish and persist if configuration advances mid-run. LEGACY FALLBACK: LegacyManaged and LegacyAdoptionCandidate execute through the generic gate against the same shared legacy projection; there is no Odoo-only fallback outside the gate and the executor does NOT branch on configuration Scope (discovery reads none). STRUCTURAL LEDGER AFTER THIS COMMIT: OdooDiscoveryService = orchestrator YES / old resolver NO; OdooConnectorService = orchestrator NO / old resolver YES; OdooBackfillService = orchestrator NO / old resolver YES; OdooSchedulerService unchanged (no orchestrator, no executor, no resolver). Production old-resolver operational callers are EXACTLY {OdooConnectorService, OdooBackfillService}. ResolveOperationalAsync is NOT retired; ResolveDesiredAsync and ResolveCandidateForActivationAsync untouched. Guards advanced deliberately, never loosened: emptiness claims became exact sets for both the production-executor inventory and the migrated-consumer inventory, the executor purity sweeps became GENUINELY NON-VACUOUS, and context-addressed operations were exempted from the parameter-shape rule only in exchange for a STRONGER behavioural proof that an id-less context is refused. EVIDENCE: DiscoveryCutoverLiveRlsTests 13 passed / 0 failed / 0 SKIPPED against the disposable orqentra_rls_test database as the actual restricted orqentra_api role, proved from the database's own answer (session_user = current_user = orqentra_api, rolsuper = false, rolbypassrls = false); Tenancy real-RLS 155 / 0 / 0; full orqentra-api suite with RLS 2135 passed / 0 failed / 38 skipped (the 38 are the pre-existing real-Vault harness on its own env var). Snapshot assertions read back AS THE RUNTIME ROLE, which holds SELECT on that table. Only the Vault and Odoo-network seams are faked, and a positive composition test asserts the host resolves the production orchestrator, executor, eligibility service, PostgresConnectorRepository, OdooDiscoveryService and PostgresOdooDiscoveryRepository. THE REAL DATABASE CAUGHT A FIXTURE DEFECT MOCKS COULD NOT: a RecoveryRequired row seeded with verified == revision violates V036's connectors_pending_secret_mutation_not_verified - the FIXTURE was corrected, not the schema. After the provenance correction: focused 119 passed / 0 failed / 0 skipped and full API without RLS 1970 passed / 0 failed / 205 skipped; the real-RLS gate was correctly NOT rerun because provenance changed no SQL, RLS, eligibility, persistence, tenant-lookup or source-execution surface. STILL DEFERRED, NOT FIXED HERE: connector 'enabled' is confirmed NOT part of ordinary operational eligibility (CONNECTOR_DISABLED is unused in orqentra-api) and changing that needs a separate product/security decision; discovery snapshots and sync runs record no configuration_revision and adding either requires V038 or later with NO compensating post-operation CAS; reset_sync_state gating remains APPROVED and NOT IMPLEMENTED for the Backfill cutover. NO migration, NO SQL, NO grant/RLS change, NO public contract change, NO frontend change. V037 head, V038 absent. - those three paths still run on IOdooExecutionConfigurationResolver, which performs its own ownership-row read, so they do not yet share the single-row-version guarantee. That is why GENERIC EXECUTION-ELIGIBILITY ABSTRACTION and ITEM 10 both remain IN PROGRESS. Migration state is unchanged: V037 is head and there is no V038 - slice B added no migration, no SQL, and no RLS or grant change. REAL-POSTGRESQL GATE NOW GREEN - AND THE PREVIOUS "HARNESS UNAVAILABLE" REPORT WAS WRONG: the disposable orqentra_rls_test database exists and is reachable through the repository's own tooling (infra/docker/.env supplies host/port 5433 and the admin role; scripts/api-db-credential.ps1 -Action load supplies the orqentra_api password into the process without printing it), so the two ORQENTRA_RLS_TEST_* connection strings can be assembled per-session exactly as the C+1 sessions did. Nothing was weakened to achieve this. THE AUDIT-WRITER RLS TESTS WERE NECESSARY BUT INSUFFICIENT: they drove ConnectorTestConnectionAuditWriter directly and exercised ZERO HTTP, ZERO orchestrator, ZERO CAS and ZERO Postgres configuration repository, so a new class TestConnectionVerificationLiveRlsTests was added to prove the LIVE path. It runs the authenticated connector-id route end to end against real PostgreSQL as the restricted orqentra_api role with ONLY IConnectorConnectionTester faked (the external Odoo/Vault seam), and a POSITIVE composition test asserts the host resolves the production orchestrator, the production PostgresConnectorRepository for both the connector and configuration surfaces, and the production audit writer - not merely that no override was added, because the shared ApiWebApplicationFactory deliberately substitutes an in-memory orchestrator for the ordinary suite and its CreateHost runs AFTER WithWebHostBuilder, so a derived factory could not have overridden it. RESULTS: 10 live tests passed - GenericInitialUnverified epoch 7 and GenericUnverifiedUpdate epoch 6 each certified their EXACT tested epoch in the real database; a sibling connector in the same organization untouched; a cross-tenant connector id 404 with tester invocations 0, no verification and NO audit row for either tenant; both audit events landed with resource_type=connector and bounded safe content; and the STALE RACE proved on the LIVE path by advancing the epoch to 8 while the source test was held open - the request returned partially_succeeded, epoch 8 was left uncertified, and the trail recorded verification=blocked_stale against tested epoch 7. Role posture proved from the database's own answer, not a connection-string name: session_user = current_user = orqentra_api, rolsuper=f, rolbypassrls=f, and SELECT on audit_log refused with SQLSTATE 42501 while both INSERTs succeed - so audit is genuinely INSERT-only and the writer's absence of RETURNING is load-bearing. ip_address: the live route correctly persists NULL because a TestServer request has no socket peer (no production code was bent to fake one), and the non-null binding is proved separately by the writer-level test with explicit trusted provenance; both prove the SQL names and binds the column. 6 audit-writer RLS tests passed. Whole Tenancy real-RLS suite 142 passed / 0 failed / 0 SKIPPED. Full API suite WITH the RLS environment present: 2022 passed / 0 failed / 38 skipped (the 38 are the pre-existing real-Vault harness on its own separate env var, not RLS). No grant, policy or schema changed. REAL-RLS GATE: PASSED. PRE-COMMIT CORRECTION - ONE SOURCE IDENTITY, ENFORCED AT EVERY HAND-OFF: a boundary review found that the orchestrator did NOT validate the composed tester's SourceSystem, which left IConnectorConnectionTester<TConfiguration>.SourceSystem as decorative metadata - a registration naming the wrong adapter would have authenticated one source's connector against another source's client and then certified the epoch on the strength of it. The binding rule is now persisted source_system == runtime builder SourceSystem == connection tester SourceSystem, EXACT ORDINAL, no trim/case-fold/alias/normalisation. The eligibility gate already compared the composed builder against the row; the orchestrator now compares the composed tester the same way BEFORE invoking it. The identity compared is the PERSISTED one, newly carried on ConnectorExecutionResolution<TConfiguration>.SourceSystem from the SINGLE ownership row already read - never re-read, never taken from a request, never inferred from TConfiguration (which a miswired registration would get wrong the same way). A mismatch throws InvalidOperationException because each collaborator arrives by construction, so disagreement is a COMPOSITION fault, not a connector state; it gets no blocked reason and no wire value, reaches no HTTP response since nothing is live, and NO PUBLIC ERROR CODE was added. Two guards pin it, both verified NON-VACUOUS by injection: a runtime test (mismatched tester -> throws, tester invocations 0, CAS calls 0) and a composition test resolving the REAL DI graph so a miswired pair fails during development rather than on first contact with a connector. OPEN ITEM DELIBERATELY NOT CORRECTED: OdooConnectionTester still performs ONE connector READ - OdooConnectorInstance.RequireAsync -> FindAsync(connectorId, organizationId) - to obtain the ConnectorRecord that Odoo's health write mutates and saves. It is exact-instance, both arguments come from the trusted ConnectorExecutionContext, and it enumerates nothing, but it IS a read and a tester ideally performs none. It is PINNED by an inventory test rather than omitted from the purity guard, so the exception stays review-visible and cannot silently grow. Removing it needs either a health-write primitive that takes no record (new SQL, out of scope) or the record threaded down from a caller that already has one. TESTS AFTER THE CORRECTION: full API suite 1829 passed / 0 failed / 180 skipped / 2009 total (+4 over the pre-correction 2005: two orchestrator, one composition, one structural).

**GENERIC EXECUTION-ELIGIBILITY ABSTRACTION - FOUNDATION SLICE is DONE (`c83d4f9`, `feat: add generic execution eligibility foundation`, pushed, `HEAD == origin/main`, 0 ahead / 0 behind; full SHA `c83d4f93b3154cd575d3837fad260cbcb1663c02`). THE OVERALL WORKSTREAM REMAINS IN PROGRESS - the generic test-connection verification CAS is the NEXT REQUIRED SLICE and is NOT IMPLEMENTED, so a SECOND CONNECTOR REMAINS BLOCKED.** [SUPERSEDED by 8db998b: Slice A of that CAS is DONE; Slice B, the live Odoo test-connection cutover, is NEXT REQUIRED and NOT STARTED, so the second connector remains blocked.] Descriptive name only; the repository names no successor phase to C+1 and none was invented (not C+2, not C+1-F, not D7). ZERO runtime and ZERO HTTP change: the Odoo execution services still resolve through IOdooExecutionConfigurationResolver and nothing in production calls the new framework - it is registered so composition and lifetimes are proven, and exercised only by tests. The correction it implements: a shared eligibility helper each provider was supposed to call is a CONVENTION a compiler cannot enforce, so the decision moved into the framework. IConnectorExecutionEligibilityService<TConfiguration> (Scoped) performs ONE GetOwnershipRowAsync read and enforces the platform invariant for every source - pending-mutation fence, one-way verification latch, verified==current revision, schema-version equality, generic unconfigured handling, credential_ref structural resolvability - and only then invokes IConnectorRuntimeConfigurationBuilder<TConfiguration>, a pure projection holding no repository, no secret store and no connector id, so there is nothing for it to bypass the invariant WITH. It receives ApprovedExecutionFacts, an immutable projection of that ONE row version. THE GATE IS ENCAPSULATED, NOT MERELY CORRECT - a defect found in review and corrected BEFORE commit. An intermediate shape passed the builder INTO each Resolve call: the invariant was still enforced, but the gate was NOT unbypassable at the consumer boundary, because a source execution service had to HOLD a builder in order to call the gate, and anything holding a builder can call Build() directly and skip the fence, the latch, revision equality, schema matching and credential validation entirely. Correctness that depends on a caller choosing the longer route is a convention again. The service is therefore CLOSED OVER ITS CONFIGURATION TYPE and OWNS ITS BUILDER THROUGH CONSTRUCTION: a consumer injects IConnectorExecutionEligibilityService<TConfiguration> and NOTHING ELSE on that path, so it holds nothing it could bypass the gate with. Dependency direction is source consumer -> eligibility service -> builder, never consumer -> builder. NO REGISTRY was built - each source registers a CLOSED GENERIC PAIR (its builder and its eligibility service, both Scoped; a second connector is two DI lines) and gets its exact type with no marker interface, no downcast and no object/dynamic/JsonElement. VISIBILITY DECISION, ACCEPTED: the contracts stay PUBLIC because OrqentraApi is ONE assembly, so `internal` would not strengthen same-assembly enforcement at all while foreclosing out-of-assembly connector extensibility; the real narrowing is CONSTRUCTION - ApprovedExecutionFacts has a private constructor and an internal factory, so no builder can MINT approved facts for a connector the gate would have blocked, and OdooRuntimeConfigurationProjection is internal static - backed by permanent structural source guards that make accidental bypass explicit and review-visible. Two intents, never a boolean: ResolveOperationalAsync and ResolveDesiredForVerificationAsync, the latter relaxing ONLY the latch and revision equality. Odoo legacy stays Odoo's: the generic layer knows only that a source-managed fallback exists and is permitted, never reading a key or naming a migration state. Odoo projection was EXTRACTED into the pure shared OdooRuntimeConfigurationProjection used by both the live resolver and the new builder - mapping only, every eligibility decision stayed put. Internal block reasons map 1:1 to existing meanings and reach no wire: ConnectorOperationOutcome, docs/05_API_SPEC.md and contracts/error-codes.md are all unchanged. EVIDENCE: seven-state equivalence in both intents against the live resolver on the same rows; a hostile builder that would make anything runnable is NEVER INVOKED for any blocked shape; structural tests forbid a builder depending on a repository/ISecretStore/the live resolver or mentioning GetOwnershipRowAsync; structural tests ALSO pin that NO Resolve method declares a builder parameter or is generic in the configuration type, that the concrete service DOES obtain its builder by construction, that ONLY ApprovedExecutionFacts.cs / ConnectorExecutionEligibilityService.cs / IConnectorRuntimeConfigurationBuilder.cs / OdooRuntimeConfigurationBuilder.cs / OrqentraApiServiceRegistration.cs may name the builder contract or the approved facts, and that NO live Odoo execution service (OdooConnectorService, OdooDiscoveryService, OdooBackfillService, OdooSchedulerService) references any of them - proving no consumer was switched. Each new guard was verified NON-VACUOUS by injecting a violation, observing the precise expected failure, then reverting and confirming byte-identity by SHA-256. TESTS: 28 foundation + 12 structural pass; 46 focused foundation/structural/composition pass; 72 focused including the Odoo regression surface pass; full API suite 1799 passed / 0 failed / 180 skipped / 1979 total. That was measured against the SAME suite at cdd62b6 in the SAME session and environment (1939 total, IDENTICAL 180 skips), so the delta is exactly +40 - the two new test classes and nothing else. The 180 skips are the infra-gated real-PostgreSQL/Vault harnesses, which were not running in that session; the earlier 1938 / 0 / 38 figure was recorded with that infrastructure UP. The single failure in the base measurement was an ARTIFACT OF THE COMPARISON WORKTREE, not a defect at cdd62b6: OdooDiscoveryProjectionTests locates the repository root via Directory.Exists(".git"), and in a linked git worktree `.git` is a FILE. No migration; V037 head; V038 absent; no RLS/grant/query change so no new real-RLS proof required. RECORDED BLOCKER - GENERIC TEST-CONNECTION REVISION VERIFICATION IS NOT IMPLEMENTED: TryMarkConfigurationVerifiedAsync is the only writer of verified_configuration_revision and its ONLY production caller is legacy activation; ordinary test-connection does NOT verify. So GenericInitialUnverified and GenericUnverifiedUpdate have no production path to become verified, and a brand-new connector could only ever reach GenericInitialUnverified and be PERMANENTLY BLOCKED for discovery/sync/backfill. SECOND CONNECTOR: STILL BLOCKED until that path exists. It must certify the EXACT revision tested through the existing CAS, discarding a stale result rather than applying it to a newer revision. That is its own audit/design/implementation slice and was deliberately not attempted here; a pinned caller-inventory test will fail and must be updated deliberately when it lands, so the blocker closes on purpose rather than by being forgotten. **C+1-D (frontend cutover) is DONE (`ba06d83`) — its
verification gate is GREEN (37/37 frontend files, 603/603 executable tests outside the known
GlobalSearch hang whose 21 tests stay unexecuted and which was baseline-reproduced at 068b8b7;
zero new TypeScript errors, four removed; vite build exit 0; no live browser harness exists so
that proof is recorded as unavailable rather than substituted). C+1-E is DONE (`cdd62b6`),
completing PHASE C+1 under its frozen scope.** See
`docs/ORQENTRA_CONTINUITY_HANDOFF.md` for the full subphase breakdown. **Item 10 is NOT DONE and
C+1 itself is NOT DONE** — three committed subphases are not the whole workstream.

C+1 is a **sequencing label INSIDE the existing Phase C+ workstream**. It is not a new top-level
roadmap phase, and it is not D7 — **there is no D7.** It is named only so the frontier has one
unambiguous starting point. It was chosen because it is the tail of BOTH supported dependency
edges above, so no other C+ workstream is blocked by starting here.

**Purpose — high level:**

- design connector-ID-scoped generic read/history surfaces;
- cover the current `sync-history` and `discovery` read use cases;
- preserve adapter-specific data where it is genuinely adapter-specific;
- preserve exact connector-instance and tenant isolation;
- determine the frontend migration away from the source-wide Odoo reads;
- determine the compatibility / tombstone ORDER for the replaced source-wide reads;
- establish what history and discovery abstraction a second adapter actually requires.

**Approved architectural headline** (full detail in `docs/06_CONNECTOR_FRAMEWORK.md`'s
"Phase C+1" section and `docs/ORQENTRA_CONTINUITY_HANDOFF.md`):

- optional, `source_system`-keyed history/discovery read providers, SCOPED (request-lifetime),
  never singleton — corrected from an earlier draft that wrongly modeled them on the singleton
  configuration-provider lifetime;
- generic connector-ID routes: `GET /v1/connectors/{connectorId}/sync-history` and
  `GET /v1/connectors/{connectorId}/discovery` (a READ of the latest persisted snapshot; execution
  stays on the existing `POST .../discovery`);
- a separate, strongly typed, Odoo-specific connector-ID route,
  `GET /v1/connectors/{connectorId}/odoo/discovery-detail`, carrying only the four fields the live
  UI actually renders — not a shared polymorphic "detail provider" abstraction;
- cursor pagination on history (`started_at DESC, sync_run_id DESC`, opaque cursor, default limit
  20 / max 100, `pagination.total = null` per the existing nullable contract);
- **no migration** — no V038, no table rename, no new table, no index change, no RLS/grant/policy
  change; the existing RLS hardening inconsistency on three `odoo_*` tables stays deferred debt;
- frontend cutover happens before source-wide route retirement, which remains its own, later,
  separately approved step.

**C+1-B (audit-accepted contracts only) has SHIPPED** — see above. Nothing above authorizes
route wiring, frontend changes or schema work yet — those are later subphases (starting with
C+1-C1), each with its own review, exactly as D5 and D6 proceeded.

**Explicitly OUT of C+1**, unless the C+1 audit proves a hard dependency:

- second connector implementation
- scheduler identity
- scheduler fence removal
- data-driven mapping engine
- `retry_policy` consumption
- `rate_limit_policy` consumption
- `event_type_definitions` execution
- broad `odoo_*` table renaming or generalization
- Kafka
- ClickHouse
- pipeline changes

**Whether a migration is required is UNDECIDED.** Do not pre-decide that C+1 needs V038, and do
not pre-decide that it does not — the C+1 audit determines that. V037 remains the head until an
approved migration says otherwise.

### Item 10 completion rule

> **SUPERSEDED / HISTORICAL (reconciled through functional baseline `ec07849`):** Item 10 is DONE (`7e5f2a5`). See **CURRENT ROADMAP POSITION** at the top and **CURRENT LEDGER** at the end of this file.

**Item 10 remains IN PROGRESS.** It must NOT be marked DONE merely because D6 is complete: the end
of the D-series is not the end of Item 10. Phase C+ is outstanding.

Completion is **not** "every hypothetical generic feature exists." Item 10 is complete when the
explicit Phase C+ workstreams recorded in this section have been resolved through their own
approved subphase decisions — each one either delivered, or explicitly deferred or dropped by an
approved decision. An UNASSIGNED item (`retry_policy`, `rate_limit_policy`, `event_type_definitions`)
is neither silently a completion requirement nor silently excluded; it needs a decision.

Authoritative detail — route set, authorization model, the desired-configuration model, the
one-epoch write rule, ETag namespaces, audit model, secret-safety rules, the RLS runtime login
posture requirement, and recorded debt — lives in `docs/ORQENTRA_CONTINUITY_HANDOFF.md`, not
here. This section remains the statement of INTENT.

### Phase C+2 — approved disposition (Item 10 closeout)

Item 10 closes by disposition. Every explicit Phase C+ workstream is resolved, and no previously
UNASSIGNED item remains unassigned. The durable decisions (A Odoo persistence, B data-driven mapping,
C scheduler identity) are now recorded in tracked `docs/06_CONNECTOR_FRAMEWORK.md`, section
"Phase C+2 — Item 10 Disposition and Closeout".

| Workstream | Disposition | Destination |
|---|---|---|
| Generic connector-id reads / history | DELIVERED | C+1 `d90d5c9` `f9fb460` `068b8b7` |
| Source-wide read retirement | DELIVERED | `193c987` |
| Four legacy Odoo execution POSTs | MOVED | Item 11 |
| Frontend connector-id cutover + adapter registry | DELIVERED | `ba06d83`, `770eee3` |
| Second connector (Business Central S1–S5) | DELIVERED | framework proof, `af3a20c`…`b5c459e` |
| Generic configuration / execution / eligibility / Test Connection / Discovery / Sync | DELIVERED | Phases A–D6, generic eligibility, S1–S5 |
| Generic persistence | DELIVERED | V038 (`1e77dd6`) |
| Generic health | DELIVERED | `IConnectorHealthWriter` |
| Generic raw-event dispatcher | DELIVERED | `b5c459e` |
| Semantic configuration versioning | DELIVERED | configuration schema version enforced |
| `odoo_*` persistence migration | DROPPED as Item 10 requirement | Odoo RLS / legacy-state hardening → Item 11 |
| Scheduler identity | DEFERRED | Connector Scheduler Identity frontier |
| Data-driven mapping interpreter | DEFERRED | Item 12 / platform; typed adapter mapping stays approved |
| `retry_policy` | declaration DELIVERED; runtime DEFERRED | future policy engine (Item 12) |
| `rate_limit_policy` | declaration DELIVERED; runtime DEFERRED | future policy engine (Item 12) |
| `event_type_definitions` | storage + required-type validation DELIVERED; global enforcement MOVED | Item 12 pipeline |
| Raw dispatcher / Odoo convergence | MOVED | Item 11 |
| Ingest authentication | MOVED — HIGH-PRIORITY SECURITY DEBT | Item 12 / security |
| Validate / classify contract enforcement | MOVED | Item 12 |
| DLQ alignment | Item 12 pipeline work | Item 12 |
| Health | DELIVERED | — |

> **SUPERSEDED / HISTORICAL (reconciled through functional baseline `ec07849`):** Of the rows moved above: ingest authentication was DELIVERED by Item 12; DLQ alignment and consumer structural/envelope verification were DELIVERED by Platform Pipeline Hardening (`017b542`–`948d2bf`); the declarable catalog and a read-only declaration preflight exist (`fbfdfd8`, `ec07849`). Global `event_type_definitions` enforcement and the validate/classify contract lookups are still NOT LIVE. See **CURRENT ROADMAP POSITION** at the top and **CURRENT LEDGER** at the end of this file.

**Item 10 status:** DONE (`7e5f2a5`). **Second connector:** DELIVERED.
**Next:** Item 11 — Harden Odoo as reference connector — NOT STARTED. *(HISTORICAL — Item 11 DONE + CLOSED `b1df733`.)*

This is a major prerequisite before SAP, Jira, Wazuh, industrial connectors, etc.

Target:

```text
Generic Connector Framework
        ├── Odoo
        ├── Dynamics
        ├── SAP
        ├── Oracle ERP Cloud
        ├── Jira
        ├── Slack
        ├── Wazuh
        └── future sources
```

Generic framework must cover:

- registration
- connector metadata
- connector type
- source system
- credential reference
- event definitions
- UES mappings
- entity mappings
- sync state
- sync runs
- discovery
- backfill
- polling
- webhooks
- gRPC streaming
- retries
- rate limits
- DLQ
- health
- semantic versioning
- capabilities

Invariant:

```text
Connector
   ↓
orqentra-ingest
   ↓
raw Kafka event (orqentra.raw.events.*)
   ↓
generic Orqentra pipeline
```

A new connector must not require changes to:

- AI engines
- dashboard
- ClickHouse event core schema
- notification engine
- forecasting
- RCA
- tenant lifecycle
- existing connectors

---

# 16. Odoo Reference Connector Hardening

> **SUPERSEDED / HISTORICAL (reconciled through functional baseline `ec07849`):** Item 11 is DONE + CLOSED (`b1df733`); O2–O6 all landed. See **CURRENT ROADMAP POSITION** at the top and **CURRENT LEDGER** at the end of this file.

**STATUS: IN PROGRESS. This is Item 11, the frontier since Item 10 closed (`7e5f2a5`).** O1 (Odoo extraction correctness) design FROZEN with H1 full current-state reconciliation approved. **O1 — DONE AND PUSHED 2026-09-19 as one deployable unit: O1a `a98c980` (state ownership foundation; V039 applied + FROZEN; pre-existing `odoo_sync_run_models` grant defect fixed) and O1b `d09c962` (paged extraction, source-derived cursor, H1 reconciliation, backfill paging, owned-generation completion).** `origin/main` = `d09c962`. Nothing deployed; the API stays stopped. **O2 (outbound security/privacy) is the next ordered subphase — NOT STARTED.** O3–O6 NOT STARTED. Details: tracked `docs/06_CONNECTOR_FRAMEWORK.md` ("Item 11, O1a") and the continuity handoff.

**Moved here by the Item 10 closeout** — a boundary list, not authorization to implement all of it:
retirement or hardening of the four legacy execution POSTs; generic raw-event dispatcher convergence
(including `Odoo:IngestUrl` defaults); generic run/checkpoint/claim convergence where justified; Polling
capability truthfulness; Odoo scheduler behaviour and hardening; RLS hardening of three `odoo_*` tables;
retry and backfill hardening; legacy configuration and state debt; live Odoo verification.

**A working Odoo connector is NOT completion of this item.** The real connector is
`GENERIC_ACTIVE`, has been cut over, and a live connector-id Test Connection succeeded against
Odoo `saas~19.3+e` — that is *evidence toward* this section, not a substitute for it. This item is
complete only when every capability listed below has been explicitly hardened and verified.

Odoo is already functional. Do not rebuild.

Turn it into the reference implementation of the generic connector framework.

Verify:

- sales
- purchasing
- inventory
- stock movements
- invoices
- payments
- customers
- vendors
- manufacturing
- deliveries
- historical backfill
- incremental sync
- discovery
- retries
- idempotency
- Vault credentials
- health
- event contracts

---

# 17. ERP Connector Suite

**STATUS: NOT STARTED — Item 12, after Item 10 and Item 11.** Sections 17–20 describe INTENDED
connector suites. **Two connectors exist in this repository: Odoo (the reference connector) and
Microsoft Dynamics 365 Business Central (the Item 10 second-connector framework proof — TestConnection,
Discovery, Sync and IncrementalSync, manual only).** Business Central is NOT a complete Dynamics 365
suite connector; its future features (Backfill, dedicated UI, live acceptance) stay Item 12. Do not mark any connector in sections 17–20 as started or complete without
repository evidence that it was actually built, and do not import connector requirements from
outside this roadmap.

After framework generalization:

## Odoo
Existing reference connector.

## Microsoft Dynamics 365

## SAP

## Oracle ERP Cloud

Later:

- NetSuite
- Sage
- Zoho
- custom SQL connector
- CSV/SFTP import

---

# 18. Collaboration Connector Suite

Build:

- Jira
- Slack
- Microsoft Teams
- Gmail
- Exchange
- Zoom
- Google Meet where applicable

Signals:

- ticket delays
- sprint failures
- workload
- escalations
- communication patterns
- response times
- meetings
- action items

---

# 19. IT Infrastructure Connector Suite

## Wazuh

Consume:

- security alerts
- authentication events
- file integrity
- vulnerabilities
- anomaly events

## Native Orqentra Agent

Go-based agent for:

- Windows
- Linux
- VMware
- Proxmox
- Docker
- Kubernetes
- firewalls
- routers
- switches
- wireless controllers
- VPN gateways

Vendor integrations may include:

- Cisco
- Fortinet
- Palo Alto
- pfSense
- MikroTik
- Juniper

---

# 20. Industrial / SCADA Connector Suite

Build:

- SCADA
- MES
- PLC
- OPC-UA
- MQTT
- Siemens S7
- Industrial IoT

Signals:

- temperature
- pressure
- vibration
- flow
- process deviations
- machine state
- production output
- quality
- alarms
- emergency stop
- connectivity loss

---

# 21. Ingestion and Normalization Pipeline

**Moved here by the Item 10 closeout:** ingest authentication (**HIGH-PRIORITY SECURITY DEBT** — `POST /v1/events` has no caller authentication and trusts `organization_id` from the body); global event-type enforcement; replacing the validate and classify contract placeholders; the classify `source_raw`-versus-event-type defect; DLQ topic alignment; the future data-driven mapping interpreter; a generic `retry_policy` / `rate_limit_policy` policy engine.

> **SUPERSEDED / HISTORICAL (reconciled through functional baseline `ec07849`):** Ingest authentication is DELIVERED (Item 12). The classify `source_raw` defect is fixed (carrier, `9af2b42`). DLQ alignment and consumer envelope verification are DELIVERED (`017b542`–`948d2bf`). Global event-type enforcement and the real validate/classify contract lookups are NOT LIVE; the mapping interpreter and the policy engine remain open. See **CURRENT ROADMAP POSITION** at the top and **CURRENT LEDGER** at the end of this file.

Existing services must be audited and hardened rather than blindly rebuilt.

```text
orqentra-ingest
        ↓
orqentra-validate
        ↓
orqentra-resolve
        ↓
orqentra-classify
        ↓
orqentra-enrich
        ↓
orqentra-store
```

## Ingest
- connector authentication
- quotas
- Kafka
- idempotency

## Validate
- schema validation
- UES version
- event declaration
- deduplication

## Resolve
- canonical entities
- aliases
- identity matching
- *(Build Order Step 13, 2026-10-05: design DONE, implementation NOT STARTED — see the `docs/03_BACKEND_RULES.md` section "Build Order Step 13"; current runtime is still the `ent_proposed_*` placeholder.)*

## Classify
- category
- subcategory
- severity
- rules

## Enrich
- graph context
- dependencies
- business impact
- contextual metadata

---

# 22. Data Platform

## ClickHouse

- immutable event store
- partitions
- retention
- tiering
- materialized views
- analytics queries
- historical event context

## PostgreSQL
Control plane / metadata.

## Redis
- cache
- quota state
- ephemeral state

## Graph

Initially:

```text
PostgreSQL + AGE
```

High-scale Enterprise:

```text
Neo4j
```

## Pinecone
- semantic event search
- organizational knowledge
- historical incident similarity

## S3
- archival
- reports
- long-term objects

---

# 23. Entity Registry and Dependency Graph

Core tables:

```text
entity_canonical
entity_aliases
entity_merge_proposals
```

Example cross-system resolution:

```text
Odoo customer
SAP customer
email identity
Jira project
server
warehouse
machine
employee
department
          ↓
Canonical Orqentra entities
```

Example dependency chain:

```text
Machine
  ↓
Production line
  ↓
Warehouse
  ↓
Order
  ↓
Customer
```

This layer is foundational for RCA and forecasting.

---

# 24. Admin Portal

Pages/features:

- organization settings
- connector management
- connector health
- user management
- invitations
- roles
- tenant plans
- quotas
- entity registry
- merge proposals
- audit log
- API/security configuration
- usage/billing

---

# 25. Live Operations Dashboard

Build/harden:

- live event feed
- severity filtering
- incidents
- correlation surface
- dependency visualization
- anomaly heatmaps
- event details
- causal chain
- assign
- acknowledge
- resolve

Primary workflow:

```text
Alert
  ↓
Event
  ↓
Causal chain
  ↓
Entity
  ↓
Recommended action
  ↓
Resolution
```

---

# 26. Anomaly Detection Engine

Service:

```text
orqentra-anomaly
```

Responsibilities:

- baselines
- event-time scoring
- historical patterns
- statistical deviation
- seasonal behavior
- Redis state
- ClickHouse history
- `anomaly_score`

Important:

```text
anomaly_score != severity_score
```

---

# 27. Root Cause Correlation Engine

Service:

```text
orqentra-correlate
```

Pipeline:

```text
incident
   ↓
ClickHouse time window
   ↓
dependency graph
   ↓
related events
   ↓
historical semantic search
   ↓
Claude reasoning
   ↓
evidence-backed RCA
```

Output:

- likely root cause
- causal chain
- evidence
- confidence
- impacted entities
- recommended actions

---

# 28. Forecast Engine

Service:

```text
orqentra-forecast
```

Build:

- trend detection
- co-occurrence models
- leading indicators
- probability
- confidence
- explainability
- model versioning
- forecast alerts

---

# 29. Organizational Knowledge Base

Resolved incidents become organizational memory.

```text
Incident
   ↓
Root cause
   ↓
Resolution
   ↓
Actions
   ↓
Outcome
   ↓
Knowledge entry
   ↓
Embedding
   ↓
Pinecone
```

Provide:

- similar incident search
- known fix search
- recurring problem identification
- organizational pattern memory

---

# 30. Executive AI Console

Natural-language operational intelligence.

Example:

```text
"Why are deliveries late this week?"
                  ↓
events + graph + KPI + KB + RCA
                  ↓
evidence-backed answer
```

Features:

- SSE streaming
- natural-language questions
- cited evidence
- drill-down
- follow-ups
- exports
- permission-aware answers

---

# 31. Notifications and Incident Workflow

Service:

```text
orqentra-notify
```

Channels:

- email
- Slack
- Teams
- PagerDuty
- SMS
- FCM

Features:

- rules
- assignments
- acknowledgment
- escalation
- suppression
- deduplication
- escalation chains

---

# 32. Reports and Organizational Memory Outputs

Service:

```text
orqentra-reports
```

Generate:

- incident reports
- post-mortems
- RCA reports
- executive summaries
- operational reports
- PDF exports
- secure S3 URLs

---

# 33. Mobile Intelligence App

React Native.

Features:

- executive digest
- alerts
- incidents
- RCA summaries
- push notifications
- assignment
- acknowledgment
- AI queries
- evidence chain

---

# 34. Enterprise Governance and Compliance

Build:

- SAML
- OIDC SSO
- SCIM
- MFA enforcement
- audit-log API
- data residency
- retention
- GDPR workflows
- access reviews
- BYOK-ready encryption architecture

---

# 35. Developer Platform

Build:

- .NET SDK
- generated OpenAPI client
- API documentation
- connector SDK
- connector development guide
- webhook guide
- rate-limit docs
- developer portal
- connector marketplace
- registry UI

---

# 36. Tenant Provisioning

Service:

```text
orqentra-provision
```

Tenant lifecycle:

```text
Create organization
        ↓
Plan
        ↓
Quota
        ↓
database configuration
        ↓
Kafka quota
        ↓
ClickHouse resources
        ↓
Vault namespace/path
        ↓
first administrator
        ↓
default policies
```

Also:

- suspend
- reactivate
- delete
- GDPR deletion

---

# 37. Usage Metering and Billing

Measure:

- event volume
- storage
- connectors
- users
- API calls
- AI usage
- retention

Then:

```text
usage
  ↓
plan enforcement
  ↓
billing
  ↓
upgrade / downgrade
```

---

# 38. Production AWS Infrastructure

Complete production infrastructure:

```text
AWS
├── EKS
├── VPC
├── RDS PostgreSQL
├── MSK Kafka
├── ElastiCache Redis
├── S3
├── Route53
├── ACM
├── IAM
└── production Vault
```

Kubernetes:

- Istio
- Kong
- OPA
- HPA
- PDB
- NetworkPolicy
- ServiceAccounts
- security contexts

Observability:

- OpenTelemetry
- Prometheus
- Grafana
- Loki
- alerting

---

# 39. CI/CD

Pipeline:

```text
Pull Request
    ↓
lint
    ↓
unit tests
    ↓
integration tests
    ↓
security scan
    ↓
container build
    ↓
image scan
    ↓
staging
    ↓
smoke tests
    ↓
production approval
```

Also:

- GitHub Actions
- semantic versioning
- migration checks
- rollback
- environment promotion
- container registry
- SBOM
- dependency scanning

---

# 40. Production Reliability and Scale

Perform:

- connector scale tests
- Kafka throughput tests
- ClickHouse performance tests
- API concurrency tests
- WebSocket scale tests
- AI workload testing
- multi-tenant noisy-neighbor testing
- rate-limit verification
- database failover testing

Tools/processes:

- k6 / Gatling
- chaos engineering
- backup restore
- DR drills
- RPO verification
- RTO verification

---

# 41. Security Audit

Before production launch:

- penetration testing
- tenant escape attempts
- IDOR testing
- JWT security
- RLS audit
- Vault audit
- IAM audit
- secret leakage audit
- SQL injection
- SSRF
- rate-limit bypass
- Kafka ACL review
- AWS IAM review
- Kubernetes RBAC
- network segmentation
- dependency scanning
- container image scanning

---

# 42. Compliance Readiness

Prepare evidence/processes for:

- SOC 2
- ISO 27001
- GDPR
- access control
- change management
- incident management
- retention
- deletion
- audit logging
- backup
- disaster recovery
- security monitoring

---

# 43. Marketing Website

Build only after the product experience is proven.

Prerequisites:

- working dashboard
- real ERP connector story
- validated product message
- real use cases
- pricing decision

Pages:

- Home
- Product
- Integrations
- Use Cases
- Security
- Pricing
- About
- Blog
- Book a Demo

Brand message:

```text
Every system. Every signal. One intelligence.
```

---

# 44. Production Launch

Final launch gate:

```text
Vault                ✅
RLS                  ✅
IAM                  ✅
Gateway / OPA        ✅
Tenant isolation     ✅
Kafka                ✅
UES                  ✅
Connectors           ✅
ClickHouse           ✅
Graph                ✅
AI                   ✅
Dashboard            ✅
Notifications        ✅
Reports              ✅
Billing              ✅
Observability        ✅
Backup / DR          ✅
Load tests           ✅
Penetration test     ✅
Documentation        ✅
```

No production launch until critical gates are verified.

---

# 45. Post-Launch Continuous Development

```text
Production telemetry
        ↓
bugs + performance
        ↓
connector improvements
        ↓
new connectors
        ↓
better normalization
        ↓
better entity resolution
        ↓
better anomaly baselines
        ↓
better RCA
        ↓
better forecasts
        ↓
larger organizational memory
```

---

# 46. Claude Code Skills Installation Timing

Core project skills should remain installed permanently:

1. `orqentra-architecture`
2. `tenant-security`
3. `postgres-rls`
4. `vault-credentials`
5. `connector-framework`
6. `kafka-ues`
7. `polyglot-backend`
8. `testing-gates`
9. `devops-observability`
10. `enterprise-ui`

Install specialist skills only when entering that stream.

Future specialist skills:

- `iam-sessions-mfa`
- `api-contracts-resource-api`
- `data-platform-clickhouse-redis`
- `entity-resolution-graph`
- `compliance-data-lifecycle`
- `realtime-notifications-reports`
- `tenant-provisioning-quotas`
- `anomaly-detection`
- `root-cause-correlation`
- `forecasting-risk-models`
- `vector-search-knowledge-base`
- `native-agent-infrastructure-monitoring`
- `industrial-scada-iot`
- `collaboration-connectors`
- `mobile-intelligence-app`
- `billing-usage-metering`
- `production-hardening`

Before a specialist phase begins, ChatGPT should provide the PowerShell installer and full `SKILL.md`.

---

# 47. New Conversation Resume Procedure

When moving to a new ChatGPT conversation:

1. Upload or provide this file.
2. Upload/provide the latest `docs/ORQENTRA_CONTINUITY_HANDOFF.md` and source-of-truth docs if needed.
3. Ask Claude Code for a fresh repository status report.
4. Provide ChatGPT:
   - current branch
   - latest commit
   - `git status --short`
   - last completed phase
   - current test totals
   - current blocker/current task
5. ChatGPT should reconcile this roadmap with the actual repository before giving the next implementation prompt.

Suggested Claude request when resuming:

```text
Read all Orqentra source-of-truth documents and inspect the repository.
Do not change anything.

Return:
1. current branch and HEAD commit,
2. git status,
3. implemented services,
4. current database migrations,
5. currently configured runtime services,
6. tests and latest available results,
7. security posture,
8. connector status,
9. current Vault status,
10. current RLS/IAM status,
11. work that is partially implemented,
12. next task according to ORQENTRA_MASTER_CLAUDE_CODE_ROADMAP.md.

Separate verified repository evidence from assumptions.
Do not implement anything.
```

Then send Claude's report back to ChatGPT before continuing.

---

# 48. Current Checkpoint

**Latest committed security milestone**

```text
7ba0891 security: harden local credential and Vault tooling
```

> **SUPERSEDED / HISTORICAL (reconciled through functional baseline `ec07849`):** This checkpoint block is a cumulative historical record; the current functional baseline is `ec07849`. See **CURRENT ROADMAP POSITION** at the top and **CURRENT LEDGER** at the end of this file.

The current approved implementation checkpoint is **`f9fb460`**. The CURRENT ROADMAP POSITION
block at the top of this document is authoritative for phase status; the chain below is a
cumulative HISTORICAL record.

Full verified chain since Vault Phase A, oldest to newest:

```text
1589bab  security: add Vault credential foundation             (Phase A)
691c656  security: complete Vault credential migration         (Phase B)
03ee9e2  security: cut over connector runtime secrets to Vault  (Phase C)
a047273  security: harden Vault runtime failure handling
85d75fd  fix: clear resolved connector health errors
255bef0  dev: add safe local API launcher
18726b6  security: harden local Vault operator workflow
3f0c556  dev: add safe local stack startup
3d3e214  dev: align local postgres host port
d238cd4  feat: add platform readiness and health monitoring
aae6c42  security: retire legacy connector secret runtime       (Phase D)
454a4f1  security: retire legacy connector secret storage        (Phase D, V031)
cfd03bb  security: enforce api runtime row level security       (orqentra_api cutover)
225b1cc  security: contain legacy anonymous tenant access       (Security Batch 0)
d26b84c  security: wire iam jwt to api                          (IAM Batch A)
a7c82b7  security: harden refresh session lifecycle             (IAM Batch B)
b14085f  security: authenticate web dashboard                   (IAM Batch C1)
040ddab  security: retire development auth bypass               (IAM Batch C2)
46a612e  security: enforce iam database least privilege         (IAM Batch D)
a29310e  security: add MFA backend and adversarial proofs       (MFA Stage B)
f7f3347  feat: add MFA enrollment and login UX                  (MFA Stage C)
f134d08  security: stabilize MFA audit and auth flows           (post-Stage-C stabilization)
e3dc777  dev: harden local development startup lifecycle        (Local Startup Hardening, COMPLETE)
6747337  feat: add generic connector execution contracts        (Connector Framework Phase A)
c6c0d12  feat: add canonical connector identity and capabilities (Connector Framework Phase B)
fcf64d1  fix: make connector execution instance-safe           (Connector Framework Phase C1)
d1c16f2  feat: add generic connector execution api              (Connector Framework Phase C2)
e3e045a  fix: protect legacy connector configuration metadata   (Connector Framework Phase D0)
2010f01  feat: add connector configuration schema contracts      (Connector Framework Phase D1)
29ad7ef  feat: add connector configuration persistence           (Connector Framework Phase D2)
77c2dcc  feat: add safe connector secret mutation routing        (Connector Framework Phase D3B)
d37eb32  feat: add fenced connector secret mutation recovery      (Connector Framework Phase D3C-B)
8ec0c3c  feat: add authorized connector secret recovery           (Connector Framework Phase D3C-C)
25c868a  security: enforce tenant roles on connector routes       (Connector Framework Phase D3D-B)
a49b24b  feat: align connector UI with tenant permissions         (Connector Framework Phase D3D-C)
da3958d  feat: add generic connector configuration API            (Connector Framework Phase D4)
da1e184  feat: generalize connector configuration and execution   (Connector Framework Phase D5)
7ba0891  security: harden local credential and Vault tooling      (post-D5 hardening)
c6c05af  feat: add secure company-name tenant login               (PRE-D6; not in the D-series)
770eee3  feat: add connector adapter UI registry                  (Connector Framework Phase D6)
d90d5c9  feat: add generic connector read contracts               (Connector Framework Phase C+1-B)
f9fb460  feat: add generic connector sync history                (Connector Framework Phase C+1-C1)
```

**Local Startup Hardening = COMPLETE, committed and pushed at `e3dc777`.** `HEAD == origin/main`
verified post-push. A full real stop→start→stop→start lifecycle proof ran against the live stack
after commit, with no manual service startup at any point: IAM PID 19476 → 17016, API PID 6060 →
21788, frontend PID 22708 → 24416 — each pair independently confirmed via both the tracked state
file and raw port ownership (`Get-NetTCPConnection`), and all three answering 200 after the fresh
start (frontend via `[::1]`, its IPv6-only bind). `stop-local-dev.ps1` correctly refused to claim
false success across an elevation boundary encountered mid-proof (Access is denied stopping a
process owned by an elevated window from a non-elevated one — a Windows privilege boundary, not a
script defect) rather than silently reporting the port free.

This stream also picked up two blocker fixes found during closeout validation, both live-proven
and included in the `e3dc777` commit:

- **IAM log-redaction fix** (`services/orqentra-iam/src/logging/pino-http-options.ts`) — pino-http's
  default `res` serializer had been logging `res.headers` verbatim (including `Set-Cookie`), which
  put a live refresh token into a durable log file during this session's own smoke testing. Fixed
  with a custom `res` serializer plus a `redact.paths` entry for `res.headers["set-cookie"]` as a
  second line of defense; regression-tested non-vacuously (reverted and confirmed the test catches
  the exact original leak). The specific exposed session was confirmed dead via live database check
  (idle-timeout elapsed) before the contaminated log was deleted.
- **Process-manager redesign** (`scripts/lib/process-manager.ps1`, port-authoritative rewrite) — a
  live smoke test found a wrapper's child process (node/dotnet) can survive the wrapper being
  killed (no automatic parent-child termination cascade on Windows), producing an orphan that a
  later launch's own readiness check could mistake for proof of a new instance. `Start-ManagedProcess`
  now hard-refuses to launch into a port held by an unrecognised process and resolves the real
  service PID by asking who is listening, never by assuming the wrapper is the service.
  `Stop-ManagedProcess` never reports success while its canonical port still answers. 56 regression
  checks including the exact orphan reproduction and a normal start→stop→start→new-PIDs lifecycle.

The real-development **V034 cutover** is also "uncommitted" in the sense that it is a database
operation with no corresponding source diff. This runtime operation advanced `orqentra` to
V034 at that historical checkpoint; the current migration head is **V037** (V038 absent). There
was nothing pending to commit for it.

**Connector Framework Phase A = COMPLETE, committed and pushed at `6747337`** (`HEAD ==
origin/main` verified). A generic, source-system-independent execution boundary now wraps the
existing Odoo connector — `IConnectorAdapter` (test connection, discovery, sync, backfill, health),
declared `ConnectorCapabilities`, a tenant-scoped `ConnectorExecutionContext`, strongly typed
operation contracts, `ConnectorAdapterBase`, and a deterministic `ConnectorAdapterResolver`.
Purely additive: 14 files, 1856 insertions, zero deletions.

- **Odoo is the first and only adapter.** `OdooConnectorAdapter` is a thin translation layer that
  composes `OdooConnectorService`, `OdooDiscoveryService` and `OdooBackfillService` — none of which
  was widened to satisfy one large interface. They remain the implementation owners.
- **Nothing about Odoo changed**: persistence (`odoo_*` tables), `/v1/connectors/odoo/*` routes and
  their rich DTOs, the Vault `credential_ref` boundary, the orqentra-ingest raw-event boundary, and
  the cross-tenant scheduler fence are all untouched. Tests assert the Odoo controller still depends
  on the three services and NOT on the adapter/resolver, and that no controller yet takes the
  resolver.
- **Capabilities are honest**: Odoo declares TestConnection, Discovery, Sync, IncrementalSync,
  Backfill, Polling — not Webhook or GrpcStreaming, which it does not implement. An undeclared
  capability throws; a declared-but-unimplemented one throws as a wiring error.
- Gates: full API suite 744 passed / 0 failed / 33 skipped (from a 694/0/33 baseline — +50 new,
  zero regressions); Odoo 280/0; Vault+credential 83/0; scheduler fence + tenancy 23/0;
  `git diff --check` clean; secret scan clean; Flyway still V034; no schema change.

**OPEN DESIGN ISSUE — canonical connector identity.** Adapter dispatch keys on
`connectors.source_system` matched EXACTLY (ordinal, case-sensitive), which is what the three
existing Odoo call sites already do. But `source_system` is free text: no PostgreSQL CHECK
constraint and only `[Required][MinLength(1)]` on `RegisterConnectorRequest`, unlike
`connector_type` / `auth_method` / `transport_mode` which carry `[AllowedValues]`. A registration
storing `"Odoo"` or `"odoo "` would match no adapter. **This must NOT be closed by loosening the
resolver** — a trim/case-insensitive match would resolve an adapter for a record the three Odoo
call sites would then fail to find. It is closed at registration time, in Phase B, before any
generic execution route depends on identity.

**Connector Framework Phase B = COMPLETE, committed and pushed at `c6c0d12`** (`HEAD ==
origin/main` verified).

- **`source_system` is validated against the registered adapter identities** in
  `ConnectorService.RegisterAsync` — the only caller of `IConnectorRepository.CreateAsync` in the
  service, so every normal application write path is covered, not just the controller. Matching is
  exact/ordinal with **no normalization**; `Odoo`/`ODOO`/`odoo `/` odoo` are rejected, nothing is
  persisted on rejection, and the failure uses the existing 422 `VALIDATION_ERROR` convention.
  `source_system` remains **immutable** after creation.
- **No CHECK constraint, no migration — Flyway stays V034.** Identity is enforced at the
  application boundary on purpose: registered adapters are extensible application capabilities, and
  a schema change per connector would couple plugin registration to migrations.
- **`GET /v1/connectors/{id}/capabilities` is live** — the first API consumer of the resolver.
  Lookup order is validated-JWT org → connector by `(id, organization)` → persisted `source_system`
  → adapter, never the inverse. Cross-tenant and unknown ids are indistinguishable (same 404, same
  code). It reads **no credential** (proven with an `ISecretStore` that throws on every member) and
  causes no sync, discovery, backfill, event, ClickHouse write or mutation. The pre-existing
  `GET /v1/connectors/{id}/health` was retained, not duplicated.
- **Unsupported persisted rows stay visible** to control-plane reads and fail adapter resolution
  explicitly with 409 `UNSUPPORTED_CONNECTOR_SOURCE` — never hidden, reinterpreted, or auto-modified.
- **Multi-tenant AND multi-connector invariant explicitly proven** (11 dedicated tests): an
  organization may own many connector instances, including several of the SAME `source_system`;
  `connector.id` is the instance identity, `source_system` is the adapter TYPE; two Odoo instances
  resolve to the same adapter object but keep distinct ids and distinct `credential_ref`s; the
  registry holds no tenant/instance state. **No `UNIQUE (organization_id, source_system)` exists or
  may be added** — pinned by a real-PostgreSQL test, verified non-vacuous.
- Gates: full API **810 passed / 0 failed / 12 skipped** with the real RLS environment;
  Tenancy/RLS **28/28 with ZERO skipped** as the real `orqentra_api` role; Odoo **283/0**;
  scheduler fence **2/0**; `git diff --check` clean; secret scan clean; real Odoo row unchanged.

**⚠ NEWLY PROVEN DEFECT — ODOO EXECUTION IS STILL SINGLE-INSTANCE.**
`OdooConnectorService.GetConnectorAsync` and `OdooBackfillService.GetOdooConnectorAsync` resolve a
tenant's connector as `ListByOrgAsync(org).FirstOrDefault(c => c.SourceSystem == "odoo")` — by
adapter TYPE, arbitrarily taking the first row. For an organization owning "Odoo Main" and "Odoo
Subsidiary", configure/test/sync/discovery/backfill can use the **wrong instance's credentials** and
write the **wrong instance's state**. This predates Phase A and Phase B and was correctly not
changed inside Phase B. The framework layer is already instance-correct; only Odoo execution is not.

**Connector Framework Phase C1 = COMPLETE, committed and pushed at `fcf64d1`** (`HEAD ==
origin/main` verified).

Three single-instance execution defects removed, all of the shape
`ListByOrgAsync(org).FirstOrDefault(c => c.SourceSystem == "odoo")` — including a **newly found
scheduler defect** that was worse than the two already known: the scheduler had already selected a
connector, keyed its overlap guard on it and checked THAT instance's credential, then called
`SyncNowAsync` with only the organization. Both loop iterations re-resolved to the same first row,
so one instance synced twice and the other never synced, while the log lines still printed the
loop's connector id — actively describing work that had not happened.

- **`connectorId` is MANDATORY (`Guid`, not `Guid?`) on every core execution method.** A nullable
  id was behaviourally safe today but would let a future caller omit the instance, work perfectly
  in development and in every single-instance tenant, then start operating the wrong connector the
  day a customer registered a second one.
- **Sole-instance resolution is confined to two explicitly named legacy helpers**, used only by the
  id-less `/v1/connectors/odoo/*` routes (0 → 404, 1 → that instance, 2+ → 409
  `AMBIGUOUS_CONNECTOR_INSTANCE`). The adapter and scheduler have no access path to them, enforced
  by a structural test.
- **No schema change.** All five `odoo_*` tables already carry `connector_id`,
  `odoo_model_sync_state` is keyed on it, and the idempotency key already hashes it.
  **Flyway remains V034.**
- Gates: full API **837 / 0 failed / 12 skipped** with real RLS; Tenancy/RLS **28/28, zero
  skipped**; Odoo **303/0**; Vault **89/0**; framework A+B **92/0**; scheduler fence **2/0**.
  Non-vacuity proven twice — reintroducing `FirstOrDefault` failed 7 of 18 behavioural tests, and
  regressing the scheduler failed 2 structural tests.

**Connector Framework Phase C2 = COMPLETE, committed and pushed at `d1c16f2`** (`HEAD ==
origin/main` verified). Generic instance-addressed execution routes are live:

```
POST /v1/connectors/{connectorId}/test-connection
POST /v1/connectors/{connectorId}/discovery
POST /v1/connectors/{connectorId}/sync
POST /v1/connectors/{connectorId}/backfill
```

The three-identity architecture is now proven end to end:

```
organization_id = TENANT boundary       (validated JWT — never the request)
connector_id    = INSTANCE boundary     (the ROUTE — the only client choice)
source_system   = ADAPTER-CODE boundary (persisted row — never the request)
```

- **Resolution order is the security property**: tenant-scoped connector lookup FIRST, then
  adapter. Cross-tenant ids are indistinguishable from non-existent ones, and nothing runs after a
  rejection — no adapter constructed, no credential read, no state touched. Proven non-vacuous:
  inverting the order failed 13 of 29 tests.
- **No identity is trusted from a request body**; `sync` takes no body at all, so a client cannot
  claim the `scheduled` trigger that sync history uses to distinguish automated runs.
- **No `source_system` branching in the generic controller** — dispatch is resolver-driven,
  enforced structurally.
- **Capability gating stays adapter-owned**; generic contracts reused rather than duplicated; no
  Odoo DTO is exposed. Existing sync overlap/idempotency guards are preserved, not bypassed.
- **Still open and recorded honestly:** configuration remains source-specific (no generic configure
  route), the frontend does not use these routes yet, and Odoo remains the only production adapter
  — so source-agnostic behaviour is proven STRUCTURALLY but not yet by a second adapter.
- No schema change; **Flyway remains V034**. Gates: full API 868/0/12 with real RLS; Tenancy/RLS
  29/29 zero skipped; Odoo 304/0; Vault 89/0; framework A+B+C1 120/0; scheduler fence 2/0.

**Connector Framework Phase D0 = COMPLETE, committed and pushed at `e3e045a`** (`HEAD ==
origin/main` verified). Closed a LIVE integrity hole found by the Phase D audit: Odoo's non-secret
configuration temporarily lives under the reserved key `_odoo_config` inside
`connectors.ues_mapping`, and `PUT /v1/connectors/{id}` replaced that column wholesale — so an
ordinary generic update that only meant to edit event mappings silently destroyed the connector's
Odoo configuration, and a client could equally inject its own.

- Generic writes now preserve server-owned reserved entries; a request that SUPPLIES one is
  rejected with 422 rather than silently stripped. Normal UES mapping semantics are unchanged
  (null = no change, supplied map fully replaces, `{}` clears).
- Matching is exact/ordinal — a case variant is a different key and cannot address the reserved one.
- Generic connector responses no longer expose the reserved entry (audited: no frontend, pipeline
  or generic consumer reads it).
- `_odoo_config` REMAINS A TEMPORARY COMPATIBILITY STORE until Phase D5. The reserved-key list must
  shrink to empty then, never grow.
- Non-vacuity proven: removing the protection failed 8 of 15 tests, including the exact original
  defect. Gates: full API 883/0/12 with real RLS; Tenancy/RLS 29/29 zero skipped; Odoo 305/0;
  connector service/controller 119/0; framework A/B/C1/C2 149/0. Flyway V034, real Odoo row and its
  `_odoo_config` verified unchanged.

**Connector Framework Phase D architecture audit = ACCEPTED (design only).** Recommended model:
adapter-owned typed DTO + framework-visible schema (Option E hybrid); a separate
`IConnectorConfigurationProvider` rather than more methods on `IConnectorAdapter`; secret fields
read as `configured: true` with omit-to-retain update semantics; non-secret values in a future
`connectors.configuration jsonb` column. Full record, including rejected alternatives and the
Odoo/WinCC/Slack design test, is in `docs/ORQENTRA_CONTINUITY_HANDOFF.md` section 13.

**Binding amendments for D1/D2:** (A) health is NOT configuration verification; (B)
`configuration_schema_version` (adapter definition) / `configuration_revision` (this instance's
config + secrets) / `verified_configuration_revision` are three DIFFERENT concepts, a secret-only
change still increments the revision and invalidates verification, and no existing field may be
repurposed without evidence — note `connectors.version` currently holds the Odoo product version;
(C) enable eligibility is `configuration valid AND verified_configuration_revision ==
configuration_revision`, never `health == healthy`.

**Connector Framework Phase D1 = COMPLETE, committed and pushed at `2010f01`** (`HEAD ==
origin/main` verified). The generic configuration-definition contracts exist and Odoo describes
itself through them. **Nothing is persisted** — no migration, Flyway remains V034.

- Three concepts stay separate: definition (global, per adapter TYPE), document (one instance's
  non-secret values), secret input/state (one instance's credential material).
- `IConnectorConfigurationProvider` is separate from `IConnectorAdapter` and **optional** — its
  absence is the signal, so **no `Configure` capability flag exists**. Identity is the same
  canonical exact/ordinal `source_system`; duplicates and identity/definition mismatches fail at
  construction.
- Definitions hold no tenant state and need **no Vault and no database** to describe a schema.
- Bounded models: six field types, three typed value kinds, **no `object`/`dynamic`/`JsonElement`**.
- Secrecy is a characteristic, not a type. Writes are explicit Retain/Set/Clear; an empty value is
  **rejected, never treated as a clear**; reads expose configured-state only with no value property;
  secret defaults are rejected at construction.
- Validation layers stay apart and **test-connection is not one of them**. Unknown fields are
  rejected, defaults are server-owned, all errors are reported at once, and no message contains a
  field value.
- Odoo `SchemaVersion = 1`, describing only — runtime still uses `_odoo_config` + Vault `api_key`.
  **`detected_api_mode`/`detected_odoo_version` are excluded** and a structural test enforces it.
- Test-only industrial and collaboration shapes share **zero** field keys with Odoo, proving no
  universal field set exists.
- Gates: full API 936/0/12 with real RLS; framework A/B/C1/C2 149/0; Odoo 312/0; D0 15/0; D1 62/0.

**CONNECTOR FRAMEWORK PHASE D3D = COMPLETE.** D3D-A (audit + access matrix), D3D-B (`25c868a`,
backend) and D3D-C (`a49b24b`, frontend) together deliver **CONNECTOR SURFACE TENANT RBAC
HARDENING**, committed and pushed (`HEAD == origin/main` verified).
**No migration in either phase. Real development stays at Flyway V037; V035/V036/V037 remain FROZEN.**

- **Backend (`25c868a`).** All 27 connector actions carry a named tenant policy; zero bare
  `[Authorize]` remain. `ConnectorRead` = all five roles, `ConnectorOperate` = admin/executive/
  manager, `ConnectorManage` = admin, `OrganizationAdmin` = admin (recovery). Exact ordinal matching,
  no hierarchy arithmetic, `platform_role` grants nothing. Authorization runs BEFORE the tenant
  lookup, so 403 is a property of the caller and never of the target; a sufficient role still gets an
  indistinguishable 404 for foreign and nonexistent ids.
- **Frontend (`a49b24b`).** The dashboard now projects those exact sets. **A ROLE-FORBIDDEN CONTROL
  IS NOT RENDERED** — not disabled, not greyed, not behind a tooltip. **A DISABLED CONTROL MEANS ONE
  THING ONLY:** the role IS authorized and connector STATE prevents the action. An admin on an
  unconfigured connector sees Sync disabled with a reason; an analyst sees no Sync at all.
- **The shared primitive D4 must reuse:** `connectorPermissionsForRole(role)` +
  `useConnectorPermissions()`. Identity comes from `AuthContext`, which already decoded the claim —
  no second role store, nothing Odoo-specific.
- **Graceful 403:** "You don't have permission to perform this action." Names no policy, role or
  internal rule. 403 still does not refresh, log out, or burn a rotation.
- **THE SECURITY BOUNDARY IS THE BACKEND.** The frontend is a UX projection. A token and curl bypass
  every control in the dashboard. Proven live: analyst `POST /v1/connectors/odoo/sync-now` -> **403**.
- **Evidence classified exactly:** component-rendered proof for all five roles (forbidden elements
  ABSENT from the DOM); live source proof that Vite served the current modules; live BACKEND
  authorization smoke with real RS256 tokens. Backend HTTP status testing is **not** a live UI proof
  and is never called one; five-role browser automation was unavailable and was not fabricated.
- **Test gate:** one deterministic aggregate run (`pnpm exec vitest run … --no-file-parallelism
  --reporter=json`, vitest 2.1.9) — **29 files passed / 0 failed; 450 tests passed / 0 failed /
  0 skipped; exit 0**, all six MFA files passing inside that same invocation, **no test modified**.
- **BINDING WORDING:** *"All 450 executable frontend tests outside the known pre-existing
  `GlobalSearch.test.tsx` hang passed in one aggregate run."* **Not** "complete frontend suite =
  450/450" — 21 tests remain unexecuted.
- **GlobalSearch test debt:** that file hangs and never reaches a summary; 21 tests unverified;
  **reproduced identically at `25c868a` with all D3D-C edits stashed**, so pre-existing. A
  prerequisite only if D4 touches Global Search.
- **TypeScript baseline unchanged:** 13 before, 13 after, same five files. Zero new. Vite build
  exit 0. **Non-vacuity 9/9.**

**HISTORICAL — the D4 entry brief, discharged.** D4 shipped at `da3958d`; D5 (`da1e184`), the
D5-C runtime cutover and D6 (`770eee3`) followed. This block is kept because the ten binding
entry requirements it records remain authoritative constraints. **It is NOT the current next
task** — that is Phase C+1 (see the CURRENT ROADMAP POSITION block at the top, and section 15).

```text
CONNECTOR FRAMEWORK PHASE D4 — GENERIC CONNECTOR CONFIGURATION API
                                              [HISTORICAL — DONE da3958d]

D4 IS NOW UNBLOCKED. The RBAC prerequisite that gated it is closed on both
the backend and the frontend.

D1 defined the contracts. D2 persisted them with CAS epoch semantics. D3 added
secret-mutation coordination, Vault CAS fencing and an authorized recovery
surface. D3D closed authorization. D4 is where a tenant can finally configure a
connector through a GENERIC API rather than the legacy Odoo route.

D4-ENTRY REQUIREMENTS - all ten binding
  1. reuse ConnectorManage for configuration writes
  2. reuse the frontend canRead/canOperate/canManage primitive
  3. GENERIC CONFIGURATION WRITES MUST AUDIT FROM BIRTH - legacy
     odoo/configure writes Vault credential material with NO audit record;
     that gap must not be reproduced
  4. no secret value may ever be returned - response, log, error or audit row
  5. D1 Set/Retain/Clear secret semantics remain authoritative
  6. D2 configuration_revision / verified_configuration_revision semantics
     remain authoritative
  7. D3 PostgreSQL marker + Vault CAS mutation protocol remains authoritative
  8. PRODUCTION-COMPOSITION VALIDATION IS A D4 ENTRY GATE - D3C-C shipped a DI
     lifetime defect every test host masked; D4 puts new services on the
     request path, which is where the next one would hide. Build it FIRST.
  9. multi-instance connector identity remains mandatory
 10. legacy Odoo remains authoritative until D5

HARD BOUNDARIES
  - never edit V033/V034/V035/V036/V037; any correction is V038+
  - no new organization role vocabulary
  - no change to D3D-B's policy sets or route matrix - settled
  - no D5 cutover work
  - frontend gating stays UX; the API remains the authorization boundary
```


**Do not yet:**

- ~~migrate real Odoo API key~~ DONE
- ~~switch API runtime to Vault~~ DONE
- ~~delete `connector_secrets`~~ DONE
- ~~perform normal `orqentra_api` cutover~~ DONE
- ~~wire IAM JWT to API~~ DONE
- ~~remove temporary organization fallback~~ DONE
- ~~complete MFA backend~~ DONE
- ~~complete MFA frontend~~ DONE
- ~~apply V034 to real development~~ DONE (Stage D, approved and executed)
- start new ERP/collaboration/industrial connector streams
- rewrite Odoo
- start AI engine expansion
- ~~implement connector framework generalization Phase A~~ DONE 6747337 (execution contracts only)
- ~~implement Connector Framework Phase B~~ DONE c6c0d12 (canonical identity + capability surface)
- ~~implement Connector Framework Phase C1~~ DONE fcf64d1 (instance-safe execution plumbing)
- ~~implement Connector Framework Phase C2~~ DONE d1c16f2 (generic execution API)
- ~~implement Connector Framework Phase D1~~ DONE 2010f01 (configuration schema contracts)
- ~~implement Connector Framework Phase D2~~ DONE 29ad7ef (configuration persistence; V035 live
  and FROZEN)
- **EDIT V035** — it is applied to real development and frozen; any correction is V036+
- **mutate a Vault secret before advancing the PostgreSQL epoch** — the D3 ordering is locked
- ~~implement Connector Framework Phase D3B~~ DONE 77c2dcc (secret-mutation coordination; V036 live and FROZEN)
- **EDIT V036** — it is applied to real development and frozen; any correction is V037+
- **clear a pending secret-mutation marker on a timer, on restart, or because Vault became reachable** — explicitly rejected
- ~~implement Connector Framework Phase D3C-B~~ DONE d37eb32 (Vault CAS fencing + safe recovery; V037 live and FROZEN)
- ~~implement Connector Framework Phase D3C-C~~ DONE 8ec0c3c (authorized operator recovery surface + R2 row-lock closure; no migration)
- ~~implement Connector Framework Phase D3D-B~~ DONE 25c868a (connector surface tenant RBAC; 27/27 named policies; no migration)
- ~~implement Connector Framework Phase D3D-C~~ DONE a49b24b (permission-aware connector UX; frontend only; no migration)
- ~~Connector Framework Phase D3D~~ **COMPLETE** (A + B + C) - connector surface tenant RBAC hardening
- **EDIT V037** — applied to real development and frozen; any correction is V038+
- **guess or retrofit a Vault base version for a pre-V037 pending marker** — it is legitimately unfenceable
- **reintroduce an unconditional generic Vault mutation** or a patch-then-create fallback
- **add a generic configure route** — not until Phase D designs the configuration model
- **invent a universal connector configuration DTO** — explicitly rejected
- **reintroduce a nullable connectorId** on any core execution method — explicitly rejected
- ~~generic execution routes blocked on instance-safety~~ UNBLOCKED by Phase C1 — now Phase C2's subject
- **add a second connector** — not until execution plumbing is instance-safe
- **loosen adapter identity matching** to trim/case-insensitive — explicitly rejected
- **introduce `UNIQUE (organization_id, source_system)`** or any equivalent application validation
  — architecturally forbidden; an organization may own many instances of one source system
- administrator MFA reset (real gap, not designed)
- mandatory-MFA policy (not designed)

**Recorded connector-architecture decisions for the next phase (audit/design only — NOT
implemented, no code exists for any of these yet)**

These were recorded ahead of Phase A specifically so Phase A does not silently decide them by
default when it starts. Restated in full in `docs/ORQENTRA_CONTINUITY_HANDOFF.md` section 12.

- **Decision A — do not migrate/retire `odoo_*` state tables in Phase A.** Phase A extracts generic
  execution/domain contracts (`IConnectorAdapter` etc.) and adapts the EXISTING Odoo implementation
  to satisfy them, preserving Odoo's current persistence and behavior unchanged. Generic schema
  migration for connector state is a later phase, only after the abstraction is proven against a
  real implementation — migrating storage before that risks designing the wrong generic schema.
- **Decision B — do not make the connector engine data-driven yet.** `event_type_definitions` and
  `ues_mapping` (JSONB already on `connectors`) stay metadata/contracts, not an interpreted DSL the
  engine executes generically. Mapping stays code-driven until UES versioning and mapping semantics
  are frozen — building a generic interpreter now would lock in a data format ahead of
  understanding what it needs to express.
- **Decision C — do not widen `ListAllEnabledBySourceSystemAsync` in Phase A.**
  `PostgresConnectorRepository.ListAllEnabledBySourceSystemAsync` throws `NotSupportedException`
  unconditionally (added in the API RLS guardrail hardening step) because cross-tenant connector
  enumeration is unsafe under the current runtime-role model. Generic polling/scheduling across
  tenants requires an explicitly designed scheduler service identity and tenant-routing model, as
  its own dedicated security subphase — not a side effect of generalizing execution contracts.

**Next approval gate**

The connector-framework audit/design report must be reviewed and an implementation phase
explicitly approved before any refactoring of `services/orqentra-api/src/OrqentraApi/Connectors/`
begins. Decisions A/B/C above apply regardless of when that approval happens — they are not
open questions Phase A gets to re-decide.

---

# 49. Guiding Product Principle

Orqentra is not intended to replace ERP, CRM, monitoring, SIEM, BI, or industrial platforms.

Its role is:

```text
CONNECT
   ↓
NORMALIZE
   ↓
CORRELATE
   ↓
UNDERSTAND
   ↓
PREDICT
   ↓
ADVISE
   ↓
REMEMBER
```

The architecture must remain source-system agnostic so every future integration becomes a connector rather than a new hard-coded platform branch.

---

**BUSINESS CENTRAL S5 REGISTRATION PREREQUISITE — COMMITTED AND PUSHED: DONE `b8f0e342a8ce74272053317b030b80ecb3cbeb95` ("feat: require connector event type declarations", 10 files changed, 515 insertions / 24 deletions), parent `5f4f948b696e5067a367dcc4f1f23d6a9dffe2d0` (S4 NOT amended); fast-forward push 5f4f948..b8f0e34, no force; HEAD == origin/main == `b8f0e34`, 0 ahead / 0 behind.** S5 Sync implementation was STOPPED at its own §64/§88 gate and this prerequisite built instead. THE BLOCKER: registration validated `event_type_definitions` for SHAPE ONLY (non-empty list, non-empty `event_type`), operational eligibility never reads event types, and both downstream contract checks are permissive placeholders — `orqentra-validate` returns an empty `allowed_source_systems` (its check is a no-op) and `orqentra-classify` returns a null contract and falls through to "declared" — so a Business Central connector could have reached S5 dispatch emitting `sales_order_upserted` / `inventory_ledger_entry_upserted` while declaring neither, with no enforcement point refusing it and permanent, irreversible dispatch claims as the result. The only canonical spelling of the two families lived in a TEST FIXTURE. AS BUILT: `ConnectorAdapterDescriptor.RequiredEventTypes` (optional, ordinal, source-neutral, null = unchecked — the same convention as `SupportedAuthMethods` / `SupportedTransportModes`) plus `MissingRequiredEventTypes(...)` returning the absent types in ordinal order so a refusal names what is missing without echoing submitted input; `BusinessCentralEventTypes` (NEW production file) holding both constants and the frozen required set, which the future S5 mapper MUST consume; the adapter declaring `RequiredEventTypes = BusinessCentralEventTypes.Required`; and `ConnectorService.AssertDeclaresRequiredEventTypes` enforced on CREATE and on UPDATE ONLY WHEN `event_type_definitions` IS SUPPLIED — an omitted field leaves stored declarations untouched (supplied-fields-only preserved), a supplied set REPLACES and must still carry every required type, and missing types are refused rather than merged in. Extra declarations are accepted (MINIMUM set, not a whitelist); matching is ORDINAL so `Sales_Order_Upserted` satisfies nothing. NO CAPABILITY CHANGE: Business Central remains exactly TestConnection + Discovery and `POST /v1/connectors/{id}/sync` still answers 422 CONNECTOR_OPERATION_NOT_SUPPORTED, pinned. ODOO UNCHANGED AND PROVEN: no required set, its own fixture (which declares `inventory_threshold` and neither Business Central family) still registers, and updates may still replace its declarations with anything. NO MIGRATION: V038 unchanged (`c84e025f…db565`), no V039, real development still V038. EVIDENCE: FULL api with RLS active **3012 total / 2974 passed / 0 failed / 38 skipped**, zero RLS skips (S4 baseline 2989/2951/0/38 → +23 tests, no new skip, same four env-gated real-Vault suites); Business Central + ConnectorService + composition 608/0 with the new create matrix (both required accepted; each single-type, unrelated, wrong-case and duplicate-without-the-other refused; extras accepted; empty list still refused by the pre-existing shape rule) and update matrix (omitted field preserves declarations; explicit replacement dropping a required type refused and nothing changed). NON-VACUITY P1–P7 ALL DETECTED, each restored SHA-256 byte-identical: P1 descriptor drops a required type; P2 comparison made case-insensitive; P3 CREATE rule skipped; P4 UPDATE rule skipped when supplied; P5 omitted UPDATE field judged as empty; P6 source-system branch added to ConnectorService; P7 Business Central required set applied to Odoo. **P2 INITIALLY REPORTED NOT DETECTED AND EXPOSED A REAL GAP IN THE NEW TESTS** — every wrong-case case declared only ONE family, so it was refused for the missing one regardless of comparer; case-wrong declarations covering BOTH families were added for create and update, after which P2 detects. DOCS: docs/03 gained two descriptor-driven registration rules plus the rationale for enforcing at registration rather than dispatch; docs/05's registration table gained the `event_type_definitions` row and the update-replacement sentence; docs/06 gained the prerequisite section. PLATFORM DEBT DELIBERATELY UNTOUCHED: permissive validate/classify contract stubs, classify comparing declared types against `source_raw` instead of the event-type hint, and orqentra-ingest having no authentication. REMOTE VERIFIED: the pushed commit contains exactly the 10 approved paths (0 apps/, 0 migrations/, 0 sync executor, 0 dispatcher, 0 history provider, 0 scheduler, 0 continuity docs); remote adapter Capabilities = TestConnection | Discovery with RequiredEventTypes declared; remote V038 blob SHA-256 c84e025f...db565 unchanged; no V039. S1 DONE af3a20c; S2 DONE 5ba7ad6; S3 DONE 1e77dd6; S4 DONE 5f4f948; S5 prerequisite DONE b8f0e34. Second connector IN PROGRESS; Item 10 IN PROGRESS. NEXT: S5 SYNC IMPLEMENTATION - NOT STARTED.


---

## BUSINESS CENTRAL S5 — MANUAL INCREMENTAL SYNC — IMPLEMENTED + TESTED, PENDING REVIEW / COMMIT (2026-09-14)

**Uncommitted working-tree state.** HEAD remains `b8f0e342a8ce74272053317b030b80ecb3cbeb95` ==
`origin/main`, 0 ahead / 0 behind, nothing staged.

**Capabilities are now `TestConnection`, `Discovery`, `Sync`, `IncrementalSync`.** Backfill, Polling,
Webhook and GrpcStreaming stay undeclared. No scheduler. No V039; V038 unchanged; real development V038.

**As built.** `POST /v1/connectors/{id}/sync` (no body, server-minted Manual trigger) runs through the
generic operational path into `BusinessCentralSyncExecutor`. ONE captured clock; per-stream bounded
window `lastModifiedDateTime ge {lower} and le {cutoff}`, `$orderby ... asc`, `$select` allowlist;
`Prefer: odata.maxpagesize=200` and `Data-Access-Intent: ReadWrite` on the initial request AND every
continuation; no `$skip`/`$top`/`$expand`/`$count`. Resume is INCLUSIVE from `watermark - 10 minutes`
(an Orqentra reconciliation heuristic, NOT a Business Central visibility guarantee) with
`tie_breaker_key` always NULL, because BC refuses OR across two fields and documents no GUID ordering.
Checkpoints advance at most once per page, only to an OBSERVED row's timestamp ending a contiguous
terminal prefix; a zero-row scan moves NOTHING; a lost CAS is contention, never overwritten. Claims:
`AcquireClaim` → dispatch → mark, with a 5-minute lease and no DB transaction across HTTP. Idempotency
key `v1|orqentra.connector.sync|org|connector|source|stream|event_type|id|timestamp|fingerprint`, where
the selected-payload fingerprint closes the same-millisecond hole, and ONE canonicalization drives both
the key and the dispatched bytes. New generic `IConnectorRawEventDispatcher` + `connector-ingest` client
(15 s): **202 and only 202 is acceptance**; 400/413 permanent; 401/403/404/unexpected-2xx transient and
abort the run; the rest transient. Source retries: 429/502/503 only, 3 attempts, 2 s/8 s ±20 % jitter,
`Retry-After` ≤ 15 s honoured; **504 never retried**, 408 ends the stream. One run-status policy; one
source health observation per run; `RecordSuccessfulSyncAsync` only on `success`; bounded 5-second
cleanup closes the run row when the caller disconnects. History provider ships in the same slice
(`mode = "real"` projected, revision not exposed). Odoo untouched.

**Evidence.** FULL api with RLS active **3202 / 3164 / 0 / 38**, zero RLS skips (prerequisite baseline
3012 / 2974 / 0 / 38, so +190 tests, no new skip). S5 real-PostgreSQL **10 / 0 / 0** as the restricted
`orqentra_api` login, including two concurrent first syncs dispatching a version exactly once, two
concurrent zero-row syncs creating no checkpoint, a permanent rejection staying terminal across runs,
and DELETE refused on runs/claims/checkpoints. Executor 38, query/continuation 33, mapping 29,
dispatcher 22, retry 21, status policy 20, history 8, HTTP API 8. **Twenty non-vacuity probes, all
detected, all restored byte-identically.**

**Found and fixed by the new tests:** a stream-scoped failure completed the run with a NULL message.
**Found by probes as TEST gaps (not code defects), then closed:** the ReadWrite/Prefer headers were
unasserted; the checkpoint-CAS-loss path was untested; the bounded cleanup token was unpinned.

**Docs updated:** 06 (S5 section), 05 (capabilities + sync semantics), 08 (vendor continuation URLs,
per-row window re-proof, source projection/PII rule), 03 (raw-event dispatch boundary rule).

**Known debt, unchanged:** ingest has no authentication; validate/classify contract checks are
permissive stubs; classify compares declared types against `source_raw`; a hard crash can strand a
`running` run row.

**Next step:** review and commit S5. Do not start S6.


## S5 PRE-COMMIT CORRECTION PASS (2026-09-14, uncommitted)

Two closures, no S5 redesign. Cursor, checkpoint, claim, idempotency, payload mapping, source retry,
ingest status mapping, run status, health, nextLink policy, capabilities, history and the generic
execution path are all UNCHANGED.

**A. Source-of-truth documentation corrected.** The master documentation claimed connectors output
final Universal Events and that undeclared event types are rejected at `orqentra-validate`. Neither
was true. Invariant 1 now says a connector emits a normalization-compatible RAW event through
`orqentra-ingest` and the pipeline produces the final UES; invariant 2 says the connector reaches
Kafka only through the ingest boundary; invariant 4 separates CURRENT registration-level enforcement
(per adapter, refused by `ConnectorService`) from TARGET validate/classify enforcement, and records
that both checks are permissive stubs and that classify compares declared types against `source_raw`.
`docs/06` corrects the polling flow (typed code-driven mapper, durable claim, ingest stamps the key,
`ues_mapping` is unconsumed metadata, no timer implied), `docs/03` corrects the Kafka and HTTP(sync)
boundary rows, and `contracts/connector-contract.schema.json` carries the same CURRENT/TARGET split
in a description only.

**B. The ingest destination is required, environment-backed configuration.** `ConnectorIngestOptions`
binds `Connectors:IngestBaseUrl` (`Connectors__IngestBaseUrl`), validated at STARTUP by
`ConnectorIngestOptionsValidator`: present, absolute, http/https, real host, no userinfo, no fragment,
and the base must not already carry `/v1/events`. No hostname is pinned — loopback, a cluster DNS name
and a gateway path all pass — and the failure message never echoes the value. The concrete URL is GONE
from both tracked appsettings files: a repository default would silently choose an ingest destination
for every deployment that forgot to set one. `scripts/run-api-local.ps1` supplies the local address
through a new `-IngestBaseUrl` parameter (default `http://127.0.0.1:3001`) and reports it. The
dispatcher composes the endpoint from the options value ONLY and appends `/v1/events` exactly once;
no connector configuration and no source record can influence it, pinned by a structural test that
forbids any Business Central file from naming the destination.

**Test hosts.** Six real-API hosts (`ReadinessEndpointTests`, `RuntimeSecretStoreRegistrationTests`,
the three cutover live-RLS suites, `TestConnectionVerificationLiveRlsTests`) and the five
`AuthBypassRemovedTests` fail-closed hosts now supply `Connectors:IngestBaseUrl` from
`ApiWebApplicationFactory.UnusedTestIngestBaseUrl` (`http://ingest.invalid:1`) — hermetic, unroutable,
and in the AuthBypass cases it keeps each refusal provably about the setting under test.

**Evidence.** FULL api with RLS active **3227 / 3189 / 0 / 38**, zero RLS skips (S5 baseline
3202 / 3164 / 0 / 38; +25 tests, same 38 Vault-harness skips). Dispatcher + ingest options +
composition + Business Central **753 / 0**. Odoo regression **552 / 0**. Launcher wrapper suite PASS.
V038 SHA unchanged, no V039, nothing staged.

**Residual, deliberately NOT changed in this pass:** the Odoo connector still carries
`Odoo:IngestUrl` in tracked appsettings with a `?? "http://localhost:3001"` code default (three
files), and `HealthOptions` keeps concrete stage base URLs. Those are pre-existing and out of this
pass's scope. `CLAUDE.md` still states "Connectors must publish raw events only to Kafka", which is
directionally right but describes the mechanism as direct production rather than through ingest.

**Next step:** review and commit S5. Do not start S6.


## BUSINESS CENTRAL S5 — SYNC — DONE (commit b5c459e)

**Commit.** `b5c459ea6d6c945584900e2a20f1e1e83b5ac6c6` — *feat: add business central incremental sync* —
parent `b8f0e342a8ce74272053317b030b80ecb3cbeb95`, 53 files, 6553 insertions / 101 deletions. Pushed;
`HEAD == origin/main`, 0 ahead / 0 behind.

**Slice ledger.**
S1 DONE `af3a20c` · S2 DONE `5ba7ad6` · S3 DONE `1e77dd6` · S4 DONE `5f4f948` ·
S5 prerequisite (required event-type registration) DONE `b8f0e34` · S5 Sync DONE `b5c459e`.

**Business Central capabilities:** exactly `TestConnection`, `Discovery`, `Sync`, `IncrementalSync`.
`SupportedTransportModes` = `polling`. **Sync is MANUAL ONLY.** Polling: not implemented (capability
undeclared, no scheduler). Backfill: not implemented. Webhook / GrpcStreaming: undeclared.

**Database.** V038 APPLIED TO REAL DEVELOPMENT and FROZEN; committed blob SHA-256
`c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565`, identical to the working tree.
V039 ABSENT. No migration was written, staged or applied by this slice; no run/checkpoint/claim rows
were created in real development for the commit.

**Evidence relied upon.** Full API suite with RLS active **3227 / 3189 / 0 / 38** (Vault-gated skips
only), zero RLS skips. Business Central + dispatcher + ingest options + composition **753 / 0 / 0**.
Odoo regression **552 / 0 / 0**. Real-PostgreSQL S5 RLS suite 10 / 0 / 0 as the restricted
`orqentra_api` login. Twenty S5 non-vacuity probes, all detected, all restored byte-identically.
Finalization changed documentation only (`CLAUDE.md` wording, `docs/06` completion status), so no
gate was rerun; `git diff --check` clean.

**Ingest boundary, as committed.** `Connectors:IngestBaseUrl` / `Connectors__IngestBaseUrl` is
required, typed (`ConnectorIngestOptions`) and validated at startup; there is NO tracked appsettings
default, and both appsettings files are byte-identical to the parent commit. The dispatcher appends
`/v1/events` exactly once and takes the destination from configuration only.

**Documentation truth.** `CLAUDE.md` now says connectors submit raw events through the
`orqentra-ingest` boundary and never publish to Kafka directly. Master documentation invariants 1, 2
and 4, `docs/03`, `docs/05`, `docs/06`, `docs/08` and the connector contract description all agree:
raw events through ingest, ingest owns publication, normalization produces the final UES, and
event-type enforcement is REGISTRATION-level today with validate/classify enforcement still TARGET.

**Known debt, unchanged:** ingest has no authentication; validate/classify contract checks are
permissive stubs; classify compares declared types against `source_raw`; a hard crash can strand a
`running` run row; Odoo keeps its own `Odoo:IngestUrl` defaults (acknowledged debt, not S5 cleanup).

**Status.** Business Central S5 DONE. Second connector IN PROGRESS. Item 10 IN PROGRESS.
**Next: S6 — NOT STARTED.** S6 is not yet named or scoped in this roadmap; it is defined by the next
approved instruction. DO NOT START S6 without one.

## ITEM 10 CLOSEOUT — PHASE C+2 DISPOSITION RECORD (working tree, pending review / commit)

**HEAD == origin/main == `b5c459e`.** The closeout is documentation only; no closeout commit exists yet.

Phase C+2 resolved every explicit Phase C+ workstream (matrix in section 15). **Phase C+: RESOLVED.
Item 10: READY TO CLOSE — marked DONE in tracked docs/06, pending review / commit. Second connector:
DELIVERED AS FRAMEWORK PROOF.**

Business Central: S1 DONE `af3a20c` · S2 DONE `5ba7ad6` · S3 DONE `1e77dd6` · S4 DONE `5f4f948` ·
S5 prerequisite DONE `b8f0e34` · S5 Sync DONE `b5c459e`. Capabilities exactly TestConnection, Discovery,
Sync, IncrementalSync; manual-only sync; no Polling, Backfill, Webhook or GrpcStreaming.

Tracked edits in this closeout: `docs/06_CONNECTOR_FRAMEWORK.md` (new Phase C+2 section with decisions A–C
and the matrix; "declared, not enforced" truth for `retry_policy` / `rate_limit_policy`; add-a-connector
steps 6 and 9 aligned with typed mapping and the ingest boundary; C+1 and S5 status lines marked
superseded), `docs/03_BACKEND_RULES.md` (the scheduler enumeration fence is tied to the Connector Scheduler
Identity frontier). No code, test, configuration, schema or contract change. V038 frozen
`c84e025f…d565`; V039 absent.

**Next: Item 10 closeout review / commit. Then Item 11 — Harden Odoo as reference connector — NOT STARTED.**

## ITEM 10 — DONE (closeout commit 7e5f2a5)

**Commit.** `7e5f2a5c9e259369719c3b32ac0b4b69511affda` — *docs: close connector framework generalization* — parent `b5c459ea6d6c945584900e2a20f1e1e83b5ac6c6`, 3 files
(`docs/03_BACKEND_RULES.md`, `docs/06_CONNECTOR_FRAMEWORK.md`, `docs/Orqentra_Master_Documentation.md`),
170 insertions / 8 deletions. Pushed without force; after fetch `HEAD == origin/main == 7e5f2a5`, 0 ahead /
0 behind. The remote commit contains only those three docs; V038 is unchanged at `c84e025f…d565`; no V039.

**Ledger.** Business Central S1 DONE `af3a20c` · S2 DONE `5ba7ad6` · S3 DONE `1e77dd6` · S4 DONE `5f4f948` ·
S5 prerequisite DONE `b8f0e34` · S5 Sync DONE `b5c459e` · **Item 10 closeout DONE `7e5f2a5`**.

**Status.** **ITEM 10 DONE. Phase C+ RESOLVED. Second connector DELIVERED AS FRAMEWORK PROOF.** The approved
disposition matrix and its destinations are unchanged and authoritative in tracked `docs/06_CONNECTOR_FRAMEWORK.md`
("Phase C+2 — Item 10 Disposition and Closeout"): Item 11 receives the Odoo legacy routes, dispatcher and
state convergence, Polling truthfulness and Odoo RLS/retry/backfill/legacy hardening; Connector Scheduler
Identity receives cross-tenant enumeration and a real Polling capability; Item 12 receives ingest
authentication (HIGH-PRIORITY SECURITY DEBT), global event-type enforcement, the validate/classify
placeholders, DLQ alignment, the mapping interpreter and a retry/rate-limit policy engine.

**Next: ITEM 11 — HARDEN ODOO AS REFERENCE CONNECTOR — NOT STARTED.** It opens with its own audit / design;
Odoo stays functional and Item 11 is targeted hardening, not a rebuild. Connector Scheduler Identity: NOT STARTED.

## ITEM 11 — O1a — DONE LOCALLY (`a98c980`), NOT PUSHED

**Scope delivered.** Odoo state ownership foundation: V039 (`odoo_model_sync_state.version`,
`odoo_synced_records.claim_token`) APPLIED to real development and FROZEN (`517ee6b7…619a`, checksum
-1710959514); runtime DELETE revoked on `odoo_model_sync_state` in the operator grants; token claim
acquisition with a 15-minute database-clock lease; token-fenced marks; version compare-and-set model-state
writes; atomic reset tombstone; cancellation handling; controlled run finalization with a fresh 10-second
token. No extraction semantics changed.

**Evidence (after the grant correction).** Full `orqentra-api` with RLS active 3294 / 3256 / 0 / 38 (zero RLS
skips); real-PG ownership suite 33 / 0 / 0 as `orqentra_api`; Tenancy 339 / 0 / 0; eleven non-vacuity probes
plus the SELECT-revocation probe all detected and restored.

**Pre-existing defect — FIXED IN O1a.** `orqentra_api` could not write `odoo_sync_run_models` (its ON CONFLICT writer needs SELECT; the grant was INSERT, UPDATE since `cfd03bb`), so real syncs persisted neither per-model runs nor model state from 2026-08-17. SELECT restored in the operator grants script (applied to the disposable DB and real development); end-to-end `SaveModelRunsAsync` restricted-role proofs restored; missing history not reconstructed. Full API after the fix 3294 / 3256 / 0 / 38.

**Git.** Local commit `a98c98083c3d68ea0acbc6749131ffe357919c93` (*feat: harden odoo sync state ownership*, parent `7e5f2a5`, 22 files, 3300 insertions / 353 deletions). **NOT PUSHED**: local ahead 1 / behind 0; `origin/main` still `7e5f2a5`.

**Deployment safety.** O1a MUST NOT be pushed or deployed without O1b: the grant correction restores model-state persistence, so a real sync could advance the old capped, wall-clock cursor past unseen records until O1b (pagination, source-derived watermark, H1 reconciliation) lands. The local API (pid 17440 + wrapper 11900) was stopped and not restarted; a read-only check found no Odoo sync after the grant correction (latest run 2026-09-14 18:17 UTC; model state untouched since 2026-08-14, all version 0).

**Status.** Item 10 DONE. **Item 11 IN PROGRESS. O1 IN PROGRESS. O1a DONE LOCALLY, NOT PUSHED.** O1b NEXT — NOT STARTED. V039 APPLIED + FROZEN; next migration V040, NOT RESERVED. O2–O6 NOT STARTED.
Connector Scheduler Identity NOT STARTED. Item 12 NOT STARTED.

**Next: O1b implementation on top of local `a98c980`. Do not push yet.**

## ITEM 11 — O1b — IMPLEMENTED AND TESTED, UNCOMMITTED, PENDING REVIEW

**Scope delivered.** Odoo paged extraction (probe cutoff, 200-row `write_date asc, id asc` pages, second-boundary id
cohort), the source-derived `last_seen_write_date` watermark with O1a CAS, H1 full current-state reconciliation,
closed-terminal-prefix watermark, page/time/cohort ceilings, JSON-2 fail-closed, full-snapshot paging, and Backfill
paging with per-page ClickHouse lookup. No migration.

**Correction before commit.** A CAS loser no longer re-reads model state for its completion write: it persists
history only, so it cannot bump the winner's generation; the winner finishes the window in the same run. Owned
generation carried in memory (`OdooModelStateOwnership`); no API, schema, migration or grant change. Final
structural correction: `OdooSyncRunModel.StateOwnership` is required and non-nullable, and the null
read-latest-then-advance compatibility path is removed — the completion writer never reads model state.

**Evidence.** Full `orqentra-api` with RLS active 3395 / 3357 / 0 / 38 (zero RLS skips); real-PG
paged-sync suite 9 / 0 / 0 (controlled winner/loser race); 22 O1b + 11 O1a non-vacuity probes detected.

**Git.** Working tree only; local HEAD still O1a `a98c980`; `origin/main` still `7e5f2a5`. Nothing staged or pushed.

**Local posture after the push.** An API started outside the controlled session (pid 16252 on 127.0.0.1:5000,
wrapper `scripts/run-api-local.ps1`) was stopped through `Stop-ManagedProcess -Name api -Port 5000` — API only, no
infrastructure touched — and not restarted; port 5000 refuses connections. A read-only check confirmed no real Odoo
execution: 0 sync runs since 2026-09-15, latest still 2026-09-14 18:17 UTC, model state 14 rows all version 0 with no
cursors or tombstones, 0 claim tokens.

**Status.** Item 10 DONE. **Item 11 IN PROGRESS. O1 DONE — PUSHED (`a98c980` + `d09c962`; origin/main = `d09c962`).**
V039 APPLIED + FROZEN; V040 absent, not reserved. **O2 NEXT — NOT STARTED.** O3–O6 NOT STARTED. API stopped; no live
Odoo call.

**O2 audit + design DONE 2026-09-19 (not implemented).** Odoo outbound runs on an UNREGISTERED `"odoo"` HTTP
client: redirects followed, 100 s timeout, cookies shared, no byte cap, no per-operation deadline, destination
validated only at save time with no userinfo/host/port check and no runtime revalidation; the URL and vendor fault
text reach logs, `connectors.last_error`, `odoo_sync_runs.error_message` and tenant responses. Design: a BC-style
per-request outbound guard + pinned DNS, redirects off, deadlines, bounded reads, sanitized messages. Slices O2a
(destination/redirect/SSRF), O2b (transport bounds), O2c (privacy/error surface). No migration; V040 stays absent.
**OPEN DECISION D1:** private/on-prem Odoo support — recommended operator-owned allowlist, deny infrastructure
always. Details in the continuity handoff.

**O2a DONE + PUSHED 2026-09-19 — commit `a9b95806e4370f8ec148eb260c972289b024b1ad` (parent `d09c962`, 18 files);
`origin/main` = `a9b9580`.** D1 resolved as an operator-owned exact
private-destination allowlist (`Connectors:Odoo:Outbound`, empty by default, no tenant authority, no database).
The `"odoo"` client is now registered with redirects, cookies and proxy off and the connection pinned to the
validated address; `OdooOutboundGuardHandler` fences every Odoo operation; Orqentra's own configured dependencies
are refused whatever an operator lists; userinfo is refused at save time and runtime. A private authorization is
an EXACT ENDPOINT — host/address AND port, portless entries invalid (review correction, 2026-09-19). 70 tests,
19 probes all detected. No migration; V040 still absent. O2b (transport bounds) next, then O2c (privacy/error surface).

**O2b AUDIT + DESIGN DONE 2026-09-19 (not implemented).** The `"odoo"` client still has no timeout (100 s
default), no `HttpCompletionOption`, no byte cap; O1's budget is checked only between pages; Discovery makes
98-141 sequential calls; the clients swallow cancellation; ingest uses the unregistered `"ingest"` name.
Design: infinite client timeout + one linked per-exchange deadline (auth 15 s, metadata 30 s, page 60 s, ingest
15 s) clamped by the remaining model budget, an Odoo-local bounded reader (auth 256 KiB, metadata 4 MiB, page
8 MiB), a 5-minute Discovery budget, XML DTD pinning, and the ingest client switched to `"connector-ingest"`
with `AssumedIngestTimeout` 100 s → 15 s (lease invariant still holds; no migration). One slice.

**O2b design finalized 2026-09-19.** Measured on this runtime: `HttpClient.Timeout` does not bound a body under
`ResponseHeadersRead` (hung past 12 s at a 2 s timeout), so Odoo ingest gets its OWN `"odoo-ingest"` client with an
infinite client timeout and one linked 15 s deadline; `"connector-ingest"` and Business Central are untouched.
Discovery's 5-minute budget clamps EVERY call (`min(category, remaining)`), starts no call after expiry, and
reports exhaustion through existing fields (`status = "partial"` + fixed `error`, unattempted models omitted, never
labelled unavailable). The bounded reader returns pooled bytes parsed as UTF-8/XmlReader, not strings. Caps and
deadlines are immutable in production. ONE slice, implementation-ready.

**O2b IMPLEMENTED AND TESTED 2026-09-19 — NOT COMMITTED, NOT PUSHED.** One linked deadline per exchange
(auth 15 s / metadata 30 s / page 60 s / ingest 15 s) with both named clients on an infinite `HttpClient.Timeout`;
per-category byte ceilings (256 KiB / 4 MiB / 8 MiB / 64 KiB) with a declared-length precheck and a cap + 1
detector; pooled bodies returned cleared on every path; Odoo's own `"odoo-ingest"` client, leaving
`"connector-ingest"` and Business Central untouched; XML doctypes prohibited; the O1 model budget and a new
5-minute Discovery budget extended over work ALREADY IN FLIGHT, with unattempted models omitted and exhaustion
reported as `partial` with fixed text. `AssumedIngestTimeout` 100 s → 15 s, so `MaxExpectedRecordOwnership`
falls 205 s → 120 s (900 ≥ 3 × 120). 44 new tests, full suite 3103 passed / 0 failed, 28 probes all detected and
restored. No migration; V040 still absent.

**O2b VERIFIED 2026-09-20 — one defect found and fixed, still NOT COMMITTED.** The RLS gap is closed through the
repository's own credential routes against the disposable `orqentra_rls_test` database: **Tenancy/RLS 349/349,
0 failed, 0 skipped**, and the **full API suite 3511 total / 3473 passed / 0 failed / 38 skipped**, every skip
real-Vault gated (the O2a baseline set). Test counts reconcile exactly against a detached `a9b9580` worktree:
3408 → 3454 discovered, +46 = 25 transport + 14 budget + 7 composition, the only removals being 2 renamed lease
tests and 2 Business Central theory cases whose display names embed a fresh GUID each run. THE DEFECT: an ingest
dispatch that hit its own 15-second deadline was marked failed, although a deadline only means no response
arrived — delivery is ambiguous and downstream suppression is a one-hour Redis window, not exactly-once. The
dispatch now releases the claim when the send never started, marks failed only when delivery was impossible
(connect-phase error), and leaves it owned whenever it is ambiguous. 31 probes all detected and restored.

**O2b DONE LOCALLY 2026-09-20 — commit `6aea5be9bf4588094dccf7c95ce1980467cba335`
(*feat: bound odoo transport operations*, parent `a9b9580`, 29 files, 2476 insertions / 238 deletions). NOT
PUSHED** — `origin/main` still `a9b9580`, local ahead 1 / behind 0. One deadline per exchange with both Odoo
clients on an infinite `HttpClient.Timeout` (`connector-ingest` untouched); caps 256 KiB / 4 MiB / 8 MiB /
64 KiB with a declared-length precheck and a cap + 1 detector; `ResponseHeadersRead` and pooled bytes cleared on
every release path; XML DTDs prohibited; content type deliberately unenforced, decompression off, no retries;
the O1 model budget and discovery's 5-minute budget extended over work in flight, unattempted models omitted and
exhaustion reported as `partial`; ownership arithmetic 120 s against a 900 s lease; and the dispatch claim
released when nothing was sent, failed only when delivery was impossible, left owned whenever ambiguous. Real
RLS 349/349/0/0; full API 3511/3473/0/38 (all Vault-gated); 31/31 probes detected. No migration; V040 absent.

**O2b NARROW HARDENING 2026-09-20 — working tree on top of `6aea5be`, NOT COMMITTED, NOT AMENDED, NOT PUSHED.**
The pre-push review accepted the commit but flagged that `HttpRequestError.ConnectionError` alone is a broad,
runtime-dependent basis for "this was never delivered". The proof is now two-gated: `NameResolutionError`, or
`ConnectionError` together with a DIRECT `SocketException` whose code is `ConnectionRefused`, `HostUnreachable`,
`NetworkUnreachable` or `AddressNotAvailable`. `SecureConnectionError` and `ProxyTunnelError` are no longer
proofs. Everything else — our own deadline, post-send reset or close, nested socket errors, `Unknown`, future
enum values — keeps its claim for lease recovery. Pinned by a fourteen-shape matrix plus three tests against the
real runtime (loopback refusal releases; a peer that reads the request then drops it keeps), and 36 probes all
detected. Full API 3527/3489/0/38, RLS 349/349/0/0.

**CORRECTION REVIEW 2026-09-20 — narrowed again, still working-tree only.** Two findings acted on: (1) "released"
and "marked failed" are the SAME fenced write (`status='failed'`, `claim_token=NULL`, reclaimable without a
lease) while the alternative is NO write at all, so tests and docs now use the persisted vocabulary; (2)
`HostUnreachable` and `NetworkUnreachable` were REMOVED from the whitelist — ICMP-derived codes the socket API
permits on a send over a connected socket, so they were not logical proofs. Final rule: `NameResolutionError`,
or `ConnectionError` with a DIRECT `SocketException` whose code is `ConnectionRefused` or `AddressNotAvailable`.
37 probes all detected; the runtime loopback tests repeated 20× with 0 failures; full API 3527/3489/0/38,
RLS 349/349/0/0.

**CORRECTION COMMITTED LOCALLY 2026-09-20 — `624fd085ace1a92725885520e0ff9feccf641432`
(*fix: preserve ambiguous odoo ingest claims*, parent `6aea5be`, 4 files, 369 insertions / 48 deletions).
`6aea5be` was NOT amended.** The chain is `a9b9580 → 6aea5be → 624fd08`, ahead 2 / behind 0, **NOT PUSHED**.
A record is marked failed — the fenced write that clears the token and makes it reclaimable without a lease —
only for pre-send cancellation, `NameResolutionError`, or `ConnectionError` with a DIRECT
`SocketException(ConnectionRefused | AddressNotAvailable)`. Everything else, including `HostUnreachable`,
`NetworkUnreachable`, `ConnectionReset`, nested socket errors, `SecureConnectionError`, `ProxyTunnelError`,
`Unknown`, our own 15-second deadline and any post-send reset or close, leaves the claim row untouched for lease
recovery. 37/37 probes detected; runtime loopback tests 20× with 0 failures; RLS 349/349/0/0; full API
3527/3489/0/38.

**TWO-COMMIT REVIEW 2026-09-20 FOUND A BLOCKER, third correction now in the working tree (NOT COMMITTED).**
Tracing `orqentra-ingest` showed a rejected `producer.send()` becomes a 500 without proving the broker refused
the batch (no try/catch), and the ingest address may traverse a gateway that rewrites a status — so treating
any non-2xx as proof of non-delivery released claims on evidence Orqentra does not have. **Exactly HTTP 202 now
marks a record dispatched; every other status writes nothing and the lease decides.** `IsSuccessStatusCode` is
gone and no generic 4xx/5xx split is used. Four ingest doubles that answered 200 were corrected to the real
202, and five O1 tests were rewritten to the new meaning. Discovery 3408 → 3488 (+80); 41 probes all detected;
RLS 349/349/0/0; full API 3545/3507/0/38. Open finding, deliberately out of scope: backfill's republish still
uses `IsSuccess`.

**THIRD CORRECTION EXTENDED TO BACKFILL 2026-09-20 (still working-tree only).** Backfill's republish wrote a
TERMINAL dispatched row on `IsSuccess`; it now requires exactly 202, and so does the dead mock-sync path, so no
Odoo path reads a generic 2xx as an enqueue acknowledgement. Source-side 2xx checks against Odoo's own RPC
answers are untouched — Odoo has no 202 contract. Discovery 3408 → 3499 (+91); 44 probes all detected; RLS
349/349/0/0; full API 3556/3518/0/38.

**COMPLETENESS PASS 2026-09-20.** 302, 308 and 405 added to the sync acknowledgement matrix (20 non-202
statuses). A Business Central deadline test (200 ms deadline, 5 s window) failed twice under full-suite load and
was never reproduced; the speculative `odoo-timing` non-parallel collection added for it has been **REMOVED**
before commit, with no substitute serialization, because a suite-wide scheduling workaround without evidence
does not belong in a commit. The semantic stalled-body hardening was kept. Under normal scheduling: timing
classes + the BC deadline class 20×, 0 failures; full API ×3, 3559/3521/0/38 each; RLS 349/349/0/0; discovery
3408 → 3502 (+94).

**O2b COMPLETE LOCALLY 2026-09-20 — THREE COMMITS, NOT PUSHED.** `a9b9580` → `6aea5be` (*bound odoo transport
operations*, 29 files) → `624fd08` (*preserve ambiguous odoo ingest claims*, 4 files) → `7a07912`
(*require exact odoo ingest acknowledgement*, 13 files). None amended; ahead 3 / behind 0; `origin/main` still
`a9b9580`. Exact HTTP 202 is the only connector → ingest acknowledgement on all three dispatch paths; sync
non-202 keeps its claim, backfill non-202 writes no terminal republish state, the narrow pre-send proof decides
the only immediate failure, and everything ambiguous waits for the lease. 44/44 probes detected; timing classes
+ the BC deadline class 20× with 0 failures; full API ×4 at 3559/3521/0/38; RLS 349/349/0/0; discovery
3408 → 3502 (+94). No migration; V040 absent.

**O2b DONE + PUSHED 2026-09-20.** `origin/main` = `7a07912f35434c5aaec56068e6dc7b01c5864981`, ahead 0 /
behind 0, fast-forward `a9b9580..7a07912` with all three commits in order (`6aea5be` bound odoo transport
operations, `624fd08` preserve ambiguous odoo ingest claims, `7a07912` require exact odoo ingest
acknowledgement). Combined 31 paths, 3127 / 264. No migration, grant, schema or infra; V040 absent; zero
Business Central and zero orqentra-ingest changes. One deadline per exchange, per-category caps, pooled bytes
cleared, DTDs prohibited, exact-202 acknowledgement on every dispatch path, sync non-202 keeps its claim,
backfill non-202 writes no terminal republish, the narrow pre-send proof is the only immediate failure, and
everything ambiguous waits for the lease. 44/44 probes; RLS 349/349/0/0; full API 3559/3521/0/38.

**O2c AUDITED + DESIGNED 2026-09-20 — NOT IMPLEMENTED.** `HEAD` = `origin/main` = `7a07912`, ahead 0 /
behind 0; no code, no tracked doc, no migration, no commit, no push. O2c is not new policy: `08_SECURITY_RULES`
already binds Odoo to "a refusal names a class, never a value ... never the URL ... or vendor text", and
`03_BACKEND_RULES` to "a vendor-controlled string must never reach a run's error message, a log line or an
operator's screen". Business Central already complies; Odoo predates the rules. Five confirmed leak paths:
`BuildDiagnosticError` (URL + two vendor strings into the Test Connection message, `last_error` and
`odoo_sync_runs.error_message`), the whole XML-RPC `faultString` into auth errors and discovery
`access_error`, backfill's `InvalidOperationException` reaching a **409 with `ioe.Message` verbatim** through
`GlobalExceptionFilter`, the orqentra-ingest response snippet in backfill's returned `error`, and discovery
`warnings[]` carrying vendor text. Cleared: the API key never reaches a log, message or response; no Odoo log
template carries url/database/username; no Odoo file passes an exception object to `ILogger`. Historical
(READ ONLY, counts only): 2 sync-run errors max 107 chars, 576 short `access_error` values, **zero URLs and
zero tracebacks**; dev logs clean and gitignored — **no scrubbing, no data migration**. Design: discard raw
vendor detail after classification (non-collection over redaction), one central `OdooFailure` closed-kind type
extending `OdooTransportMessages`, status retained in logs only, health/run semantics unchanged, **V040 stays
absent**, ONE implementation slice; the global filter's `ioe.Message` pass-through is recorded as Item 12
platform debt. **Pre-flight discrepancy: `OrqentraApi.dll` was RUNNING (PID 15764, 127.0.0.1:5000) although
the run required it stopped; nothing in the audit depended on it and it was not stopped.**

**ENVIRONMENT CORRECTED 2026-09-20 — LOCAL API STOPPED.** The O2c audit found a repository-managed API
instance running on `127.0.0.1:5000` (PID 15764, wrapper 7228, generation `69856b7f2a7b4053b854c09d8fc43f98`,
`Running=True / Stale=False / PortOccupiedByUnknown=False`). The earlier "API stays stopped" assertion was
therefore too strong for the O2b window; historical entries are left unedited and this is the correction. The
audit itself made no API and no Odoo request. Stopped with the approved
`Stop-ManagedProcess -Name api -Port 5000` from `scripts/lib/process-manager.ps1`, graceful, no `-Force`, no
`taskkill`, no PID kill, no manual state edit, no other service touched: `Stopped=True`. Verified at 0 s, 8 s
and 20 s — no process, no `:5000` listener, wrapper gone, state file gone, no supervisor respawn, and no HTTP
probe used. Read-only DB counts identical before and after (sync runs 60, run models 193, snapshots 33, synced
records 110, connectors 1 / 0 `last_error`, 0 runs left `running`); every Odoo timestamp predates that
instance's start, so it executed no Odoo work at all. `HEAD` = `origin/main` = `7a07912`, ahead 0 / behind 0,
tree clean, nothing staged, V038/V039 frozen, V040 absent.

**O2c stays DESIGN READY — ONE IMPLEMENTATION SLICE, NOT IMPLEMENTED**, with two carried guardrails:
`OdooFailure`/`OdooFailureKind` is INTERNAL (no new public JSON or DTO field; message content only), and the
seven Odoo `LogError(ex, ...)` sites are NOT assumed safe — each must be proven unable to carry URL, host,
database, username, `credential_ref`, Vault material, configuration values, record data or a vendor body, or
be converted to classification-only logging.

**O2c IMPLEMENTED LOCALLY 2026-09-20 — NOT COMMITTED.** `HEAD` = `origin/main` = `7a07912`, ahead 0 / behind 0,
nothing staged. 20 files: 2 new (`OdooFailure.cs`, `OdooErrorSurfacePrivacyTests.cs`), 13 production, 4 tests,
3 tracked docs. Closed all five audited leaks: `BuildDiagnosticError` deleted and replaced by a chooser with no
`url` parameter; the XML-RPC `faultString` classified at the parser into a closed fault class the exception
cannot carry text for; backfill's URL-bearing `InvalidOperationException` reduced to a fixed sentence while
KEEPING its 409; the orqentra-ingest response body no longer read at all (`failureBodyMaxBytes` stays 0 and the
executor no longer takes `OdooResponseLimits`); and discovery `warnings[]` carrying the fixed sentence rather
than a prefix around vendor text. `OdooFailureKind`/`OdooFailure` are INTERNAL — no public JSON field, no DTO
change, no new error code, no OpenAPI change, no HTTP status change, no `GlobalExceptionFilter` change, no BC,
no frontend, **no migration and V040 still absent.** Six of the seven exception-object log sites converted; the
survivor is the narrowly-typed `CredentialReferenceException` catch, whose single producer throws only fixed or
approved-set text. Full API ×2 at **3588/3550/0/38** (+29 tests, skips unchanged and all Vault-gated);
Tenancy/RLS **349/349/0/0**; BC 669; **11/11 probes DETECTED** and restored byte-identically.
`GlobalExceptionFilter`'s platform-wide message pass-through is recorded as Item 12 debt.

**O2c PRE-COMMIT REVIEW DONE 2026-09-20 — FIVE BLOCKERS FOUND AND CORRECTED.** (1) `AuthFailureMessage` and
`OdooFailure.TransportKind` had been made public solely for tests — now `internal` and `private`, reached by
reflection and through the real operation. (2) and (3) the two DURABLE columns
(`odoo_sync_runs.error_message`, `odoo_sync_run_models.error`) had no write-boundary proof — two new tests drive
a real XML-RPC fault through the real executor and orchestrator and read the exact repository arguments.
(4) `06_CONNECTOR_FRAMEWORK.md` still documented a live 64 KiB ingest diagnostic-body read that production no
longer performs — corrected, and the cap recorded as dormant for Odoo. (5) the one retained exception-object log
site was not airtight (`CredentialReferenceException` exposes `(string)` and `(string, Exception)` constructors)
— converted, so **Odoo now logs zero exception objects**. Fences re-proven from the diff: only
`OdooTransportMessages.cs` and the new `OdooFailure.cs` changed under `Outbound/`, and every claim/202 diff line
is a log line. Full API ×2 **3590/3552/0/38** (+31 = exactly the privacy tests); all Odoo 905/905/0/0; BC
694/694/0/0; Tenancy/RLS **349/349/0/0**; **14/14 probes DETECTED**, all restored byte-identically.

**O2c VISIBILITY CORRECTED 2026-09-20 — THE CLASSIFICATION IS ASSEMBLY-INTERNAL.** My earlier justification
("consumed across two namespaces") was wrong: a namespace is not an accessibility boundary. Proved first — three
projects reference `OrqentraApi`, and the two tools name no Odoo failure type in source, so there is no
cross-assembly production consumer, and the repo has no `InternalsVisibleTo` (O2c adds none). `OdooFailureKind`,
`OdooFailureMessages`, `OdooFailure` and `OdooXmlRpcFaultClass` are now `internal`;
`OdooXmlRpcFaultException` keeps its pre-O2c public type visibility with an internal constructor and internal
`FaultClass`. **O2c's public C# surface delta is now NOTHING ADDED** — only removals. Tests reach the catalog by
reflection (`Connectors/OdooInternals.cs`), and three permanent tests fail if it is widened again, one of them
scanning every exported type in the assembly. Full API ×2 **3593/3555/0/38** (+34 = exactly the privacy tests);
all Odoo 908/908/0/0; BC 694/694/0/0; Tenancy/RLS **349/349/0/0**; **16/16 probes DETECTED**.

**O2c COMMITTED LOCALLY 2026-09-20 — NOT PUSHED.** `7434af43445e6d782930df3c829d2f80da143761`
(*fix: harden odoo error privacy*), parent `7a07912`, **23 files, 2311 / 262**, one commit, not amended.
`origin/main` is still `7a07912`; local `main` is **ahead 1 / behind 0**. The pre-commit "21 paths" was a
miscount; the reconciled set is 23 and 23 was staged, by literal path only. Committed invariants: internal
Odoo-local closed classification with **no new public C# API** and no `InternalsVisibleTo`; classify-then-drop
for the XML-RPC faultString; legacy `error.message` never read; `BuildDiagnosticError` gone; both DURABLE sync
columns proven at the repository call; backfill reads zero response bytes; zero exception-object loggers; no
record ids in ordinary logs; no internal topology; API/DTO/HTTP contract unchanged including backfill's 409;
`GlobalExceptionFilter` untouched and still Item 12 debt; no migration and **V040 absent**. Evidence: 34 focused
privacy tests, **16/16 probes DETECTED** and byte-identically restored, RLS **349/349/0/0**, full API ×2
**3593/3555/0/38**.

**O2c DONE + PUSHED 2026-09-21.** The final deployable-unit review passed and
`7434af43445e6d782930df3c829d2f80da143761` (*fix: harden odoo error privacy*) was pushed to `origin/main` by a
**NORMAL FAST-FORWARD** — `7a07912..7434af4  main -> main`. No force, no lease, no merge, no rebase, no squash,
no amend. Parent is exactly `7a07912f35434c5aaec56068e6dc7b01c5864981`; one commit, 23 files, 2311 / 262.
`git ls-remote origin refs/heads/main` = `7434af4` = local HEAD, **ahead 0 / behind 0**, and the remote chain
reads `7434af4 → 7a07912 → 624fd08 → 6aea5be → a9b9580` with no interposed or merge commit.

**Pushed O2c invariants.** Odoo-local INTERNAL failure classification (`OdooFailureKind`, `OdooFailureMessages`,
`OdooFailure`, `OdooXmlRpcFaultClass` all `internal`; `OdooXmlRpcFaultException` keeps its pre-O2c public TYPE
with an internal constructor and internal `FaultClass`); **no new public O2c classification API** and no
`InternalsVisibleTo`; classify-then-drop for the XML-RPC `faultString`; legacy JSON-RPC `error.message` never
read; `BuildDiagnosticError` absent; fixed safe sentences on both DURABLE sync columns, on Discovery persistence
and on health `last_error`; backfill reads **zero** ingest failure-body bytes and O2b's 64 KiB ingest ceiling is
**dormant** for Odoo; **zero** Odoo exception objects reach a logger; no record ids in ordinary log lines; no
internal ingest topology in public or persisted text; API / DTO / HTTP status contract unchanged including
backfill's `InvalidOperationException → 409 CONFLICT`; no migration and **V040 absent and unreserved**;
`GlobalExceptionFilter` untouched, its message pass-through still **Item 12 debt**; the pre-existing public
`OdooTransportException(string)` constructor remains a future hardening candidate, not an O2c disclosure path.

**Pushed evidence.** 34 focused privacy tests; **16/16 probes DETECTED**, all restored byte-identically; all
Odoo **908/908/0/0**; Tenancy/RLS **349/349/0/0**; full API **3593 / 3555 passed / 0 failed / 38 skipped**.
V038 `c84e025f…` and V039 `517ee6b7…` (Flyway checksum `-1710959514`) verified unchanged at push time.

**Phase state: O1 DONE + PUSHED. O2a DONE + PUSHED. O2b DONE + PUSHED. O2c DONE + PUSHED. O2 IN PROGRESS.**

**Next: O3 — ODOO INGEST DISPATCHER CONVERGENCE (AUDIT / DESIGN FIRST). NOT STARTED.**
API STOPPED. Nothing deployed.

**O3 AUDITED + DESIGNED 2026-09-21 — NOT IMPLEMENTED. VERDICT: B, MULTIPLE ORDERED SLICES.** Audit and design
only: zero production code, zero tracked-doc edits, zero migration, no commit, no push, no live Odoo call.
HEAD = `origin/main` = `7434af4` throughout, ahead 0 / behind 0, V040 absent.

**Pre-flight deviation.** Port 5000 held a live `OrqentraApi.dll` (PID 18376, Release, started 21:41:08) that
this run did not start and that was absent at the O2c closeout. `OdooSchedulerService` self-gates on
`Odoo:PollingEnabled`, false in both appsettings files and in the code default, so autonomous live Odoo calls
were unlikely — but an environment override could not be ruled out without elevation. The process was stopped on
instruction and port 5000 re-verified free before any audit work.

**Three Odoo ingest POST sites**, all via `OdooTransport.SendIngestAsync`: the Sync orchestrator (reachable),
the Backfill executor (reachable) and `OdooConnectorService.RunMockSyncAsync` (**zero callers — dead, O4 owns
retirement**). Three private `IngestBaseUrl()` resolvers all fail OPEN to `http://localhost:3001`, where the
generic path uses one validated, required, no-default `Connectors:IngestBaseUrl` that fails the service at
startup.

**The generic dispatcher already satisfies most O2b/O2c invariants** — exact-202 (other 2xx → `ProtocolFailed`),
`ResponseHeadersRead`, zero body read, no retry, fixed messages, configuration-only destination, no auth — and
the two envelopes ALIGN field for field with identical `Web` serializer options.

**Two findings block direct convergence.** (1) `ConnectorDispatchOutcome` collapses *connection refused before
send* and *own-deadline timeout after send* into one `TransientFailed`, and reports nothing about whether the
send started — Odoo Sync needs that distinction to decide between releasing a claim and leaving it for lease
recovery. Backfill does NOT need it and could converge on today's contract. (2) Ingest derives
`source_idempotency_key` from `event_time` VERBATIM; Odoo sends `"O"` (7 fractional digits) and the dispatcher
re-formats to `.fffZ` (3), so naive convergence **re-identifies every Odoo event downstream**. Also found: the
generic dispatcher logs an exception object (an O2c violation), and `connector-ingest` leaves redirects, cookies
and proxy ON with a competing 15-second `HttpClient.Timeout` against O2b's one-timer rule.

**Slices: O3a** harden the generic contract additively (delivery certainty, framework-owned never-sent
predicate, no exception-object logging, hardened handler, one linked deadline) — no Business Central semantic
change; **O3b** Backfill converges; **O3c** Sync converges. **NO MIGRATION REQUIRED**; no API, DTO, status or
frontend change. Event-type/descriptor enforcement is NOT closed by convergence — Odoo's descriptor declares no
`RequiredEventTypes` where Business Central does, which is a separate, named gap. Ingest authentication remains
Item 12 debt and was not absorbed.

**Named decision required before O3b:** preserve Odoo's `event_time` bytes (dispatcher accepts a pre-formatted
instant) or accept a documented one-time event re-identification.

**Next: the O3a implementation slice — DO NOT START WITHOUT EXPLICIT INSTRUCTION.** API STOPPED. Nothing deployed.

**O3a IMPLEMENTED LOCALLY 2026-09-21; PRE-COMMIT REVIEW DONE — ONE BLOCKER FOUND AND CORRECTED. NOT COMMITTED.** O3a hardened the GENERIC
dispatch boundary so Odoo can converge safely later; it did NOT converge Odoo. Zero Odoo production files, zero
Business Central files, zero `orqentra-ingest`, zero frontend, **no migration (V040 still absent)**. Diff: 7
tracked files, 339 insertions / 43 deletions, plus 5 new untracked source/test files.

**The `event_time` decision was implemented as a validated preserved STRING, not a format enum, and the audit
proved an enum could not have worked.** Odoo emits TWO spellings of the same instant today —
`…0000000+00:00` from its `DateTimeOffset` paths and both fallbacks, `…0000000Z` from its
`iso8601_with_timezone` branch — and which one appears depends on which parser branch ran, not on the instant.
Parsing either back into a `DateTimeOffset` collapses the difference. Since orqentra-ingest hashes `event_time`
VERBATIM into an event's downstream identity, canonicalizing Odoo would have re-identified every Odoo event.
`ConnectorRawEvent.EventTimeWire` is internal and validated — bounded, exactly ISO-8601, UTC, and the same
instant as the typed `EventTime` to the tick — and **fails closed** on disagreement. Business Central passes
nothing, so its bytes are unchanged and it needed no edit.

Also delivered: a source-neutral `ConnectorDeliveryCertainty` (`PossiblyDelivered` as the conservative zero
value, `Acknowledged`, `DefinitelyNotSent`) added **additively** as an init-only member so every existing
`switch` still compiles; the narrow never-sent proof moved out of Odoo into the framework, structural and
direct-inner-only; a certainty-carrying `OperationCanceledException` subtype that distinguishes pre-send from
post-send cancellation; ONE dispatcher-owned 15-second deadline with the client moved to
`Timeout.InfiniteTimeSpan`; redirects/cookies/proxy/decompression off; zero response-body read; and no
exception object reaching `ILogger`. The client composition moved to its own `ConnectorDispatchRegistration`
file **specifically so Business Central's whole-file structure invariants stayed true** — the same rule O2a
followed for Odoo.

Evidence: **17/17 non-vacuity probes DETECTED, 0 undetected**, all restored byte-identically. Two harness
defects were found and FIXED rather than reported around (an inertness guard that compared the snapshot to
itself, and a probe that hung then crashed the test host); both are now written into `09_TESTING_RULES.md`,
because each would otherwise have faked a pass. Full API **3669 / 3631 passed / 0 failed / 38 skipped**
(baseline 3593/3555/0/38 — +76 tests, skips unchanged, all Vault-gated); Tenancy/RLS **349/349/0/0** with zero
skips; **Business Central 694/694/0/0, exactly the baseline**; all Odoo 909/909/0/0; Connectors 2777/2777/0/0.

Still open and deliberately untouched: ingest authentication (**HIGH-PRIORITY Item 12** debt), Odoo's missing
`RequiredEventTypes`, retirement of the dead `RunMockSyncAsync` path (O4).

**Next: O3a PRE-COMMIT REVIEW. DO NOT COMMIT OR PUSH WITHOUT IT.** API STOPPED. Nothing deployed.

**O3a PRE-COMMIT REVIEW DONE 2026-09-21 — ONE BLOCKER FOUND AND CORRECTED.** `EventTimeWire` validation
enforced UTC only through the PARSED OFFSET, and the `K` specifier matches an ABSENT timezone — so a
timezone-less timestamp inherited the HOST's offset. It was rejected on this UTC+03 machine by accident and
would have been **ACCEPTED in a UTC container**, which is how the service is deployed, emitting a designator-less
`event_time` that downstream reads as LOCAL time and hashes into a different identity. The designator is now
checked structurally against the TEXT. The first regression test was itself vacuous — asserting only "it
throws" passed with the fix deleted — so it now asserts the DESIGNATOR refusal specifically; both lessons are
recorded in `09_TESTING_RULES.md`. Second finding, corrected as documentation plus two invariant tests: my own
comment claimed a default-constructed `ConnectorDispatchResult` was conservative, but `Accepted` is its
outcome enum's ZERO value, so a default reads as ACCEPTED with a null message. Nothing in production
constructs one. Also REPORTED BUT NOT CORRECTED (it would mean editing Odoo production, which the review
forbids): two Odoo comments now falsely claim the shared client keeps a 15-second timeout — to be fixed in
O3b/O3c. Evidence: **18/18 probes DETECTED** (0 compile-only, 0 hangs, 0 crashes), cancellation tests **20×
clean**, full API **3675/3637/0/38** (+82 = 75 + 7 exactly), Tenancy/RLS **349/349/0/0**, BC **694/694/0/0**.

**O3a PRE-COMMIT STATUS: READY FOR LOCAL COMMIT. Next: the local O3a commit — DO NOT PUSH.** API STOPPED.

**O3a DONE + PUSHED 2026-09-22.** `30a1aad58bf1e2cf272693855ecb2aa408b2d1b1`
(*feat: harden connector raw event dispatch*), parent `7434af4`, **12 files, 1664 / 43**, one commit.
Amended ONCE from `654975fc85a7697e8fafa4b6750ad55144e91083` via `git commit --amend --no-edit`, to close
the single tracked source-of-truth omission the final pre-push review found: `06_CONNECTOR_FRAMEWORK.md`
now records that `PossiblyDelivered = 0` is conservative for the CERTAINTY dimension ONLY, that
`default(ConnectorDispatchResult)` is therefore not a trustworthy verdict because
`ConnectorDispatchOutcome.Accepted` is the legacy zero value, that production must take results from
`DispatchAsync` / the approved factories rather than default struct construction, that O3a did not
redesign the legacy public result shape, and that the mismatch remains a latent shared-contract trap.
**No production or test byte changed** — the non-`docs/` tree SHA-256 is identical at both commits
(`257f16f2…`) and `654975f..30a1aad` touches `docs/06_CONNECTOR_FRAMEWORK.md` alone (+17 / −0), so all
test evidence below stands byte-for-byte and was not re-run. Subject, parent and the 12-path set are
unchanged. `origin/main` is still `7434af4`; local `main` is **ahead 1 / behind 0**. Staged by literal path
only: 2 new + 3 modified shared production files, 3 new + 1 modified test files (the Odoo one is TEST ONLY),
and 3 tracked docs. Committed invariants: generic source-neutral delivery certainty with a conservative
`PossiblyDelivered = 0`; exact-202 acknowledgement with `Acknowledged` reachable only through the `Accepted()`
factory; a narrow structural `DefinitelyNotSent` proof with no chain walking; caller pre/post-send
cancellation distinguished with a false `DefinitelyNotSent` not constructible; ONE dispatcher-owned 15-second
deadline with the client at `InfiniteTimeSpan`; redirects/cookies/proxy/decompression off; zero response-body
read; no exception-object logging; no retry; `EventTimeWire` internal and validated with an EXPLICIT UTC
designator checked against the text; default and Business Central wire bytes unchanged; Odoo's two historical
spellings reproducible byte-for-byte; **Odoo not converged**; ingest auth still Item 12 debt; Odoo
`RequiredEventTypes` still a separate gap; no migration and **V040 absent**.

Evidence: 82 new permanent tests (75 hardening + 7 composition, exactly the suite delta); **18/18 probes
DETECTED** with 0 compile-only, 0 hangs, 0 crashes, all restored byte-identically; cancellation/deadline
**20 runs clean**; BC **694/694/0/0**; RLS **349/349/0/0**; full API **3675/3637/0/38**.

Carried forward deliberately: (A) `default(ConnectorDispatchResult)` is a latent legacy trap because
`ConnectorDispatchOutcome.Accepted` is that enum's pre-existing zero value — centralized construction plus
invariant tests, not redesigned here; (B) two stale Odoo production comments still claim the shared client
keeps a 15-second timeout — fix when O3b/O3c edits those files.

The FINAL O3a DEPLOYABLE-UNIT / PRE-PUSH REVIEW was completed on `654975f` and returned **READY TO PUSH**
with one deviation: a tracked-documentation omission about the default-result trap. That omission was
corrected, the commit amended to `30a1aad` (documentation only; every executable and test byte identical),
and a SHORT FINAL SHA REVALIDATION of `30a1aad` returned **READY TO PUSH** with **zero deviations**.

**PUSHED 2026-09-22**, normal fast-forward: `git push origin main` → `7434af4..30a1aad  main -> main`.
No force, no lease, no ref rewriting. `origin/main` == `ls-remote` == local `HEAD` == `30a1aad`,
**ahead 0 / behind 0**; remote chain `30a1aad` → `7434af4` → `7a07912` → `624fd08` → `6aea5be` → `a9b9580`
with no interposed commit. **O3a is CLOSED.**

**O3b AUDITED + DESIGNED 2026-09-22 — NOT IMPLEMENTED.** Verdict: **DESIGN READY, ONE SLICE**, no migration.
Key finding: Backfill posts `SerializeToElement(mapped.Payload).GetRawText()` as the ENTIRE body —
`BuildBaseEvent` already produces the 7-field envelope — so convergence is a DECOMPOSITION into
`ConnectorRawEvent`, and the payload's key order plus its explicit nulls are what carry ingest identity
(`sha256(source_system:connector_id:event_time:JSON.stringify(payload))`). All four identity components
reach parity: `source_system` literal, `connector_id` via `Guid.ToString()` ≡ `"D"`, `event_time` via
O3a's `EventTimeWire` (Odoo emits exactly two forms, `…0000000Z` and `…0000000+00:00`, both already valid
under O3a's validator), and `payload` via `SerializeToNode(...).AsObject()` which preserves order.
Backfill's ownership model is confirmed distinct from Sync: no pre-dispatch claim, and
`RecordRepublishedAsync` CONTAINS the fresh claim and the fenced mark rather than preceding them. Success
predicate must be the closed pair `Accepted && Acknowledged`, never `IsAccepted` alone. `odoo-ingest` and
`OdooTransport.SendIngestAsync` stay — Sync needs them until O3c. See the continuity handoff for the full
audit. **DEVELOPER TOOLING, DONE + PUSHED 2026-09-22 — NOT part of O3b or Item 11.**
`c1b31f59d6ac8006388e0d6159e19073d1d5f890` (`c1b31f5`) — *fix: resolve and forward local launcher ingest
base url* — **5 files, 184 / 17**, parent `30a1aad`, one commit, staged by literal path
(`scripts/run-api-local.ps1`, `scripts/start-local-dev.ps1`, `scripts/test-run-api-local.ps1`,
`scripts/test-start-local-dev.ps1`, `scripts/test-support/stub-env-dump-launcher.ps1`). Zero `.cs`, zero
migration, zero tracked docs. The one-command local launcher now propagates the generic
`Connectors:IngestBaseUrl` with precedence explicit parameter → inherited environment → `localhost:3001`;
`-ValidateOnly` reports the resolved value instead of a variable assigned after its own early exit;
top-level forwarding reaches the API only and an omitted parameter stays UNBOUND; the launcher never
appends `/v1/events`; the test stub records bound parameters through an explicit four-name allowlist.
Evidence: 82/0, 57/0, 56/0, 28/0 with P-LAUNCH01 and P-LAUNCH02 both DETECTED and restored
byte-identically. Recorded non-blocking edge case: a whitespace-only value is forwarded and rejected
fail-closed by `ConnectorIngestOptionsValidator` rather than falling back. **PUSHED** by normal fast-forward
(`30a1aad..c1b31f5  main -> main`); `origin/main` == `ls-remote` == `HEAD` == `c1b31f5`, **ahead 0 /
behind 0**. The local-dev stack was then stopped via `scripts/stop-local-dev.ps1` (exit 0, Docker left
running): ports 5000/3101/5174 verified FREE at 0s, ~8s and ~20s with no respawn and no stale state file.

**O3b CLEAN BASE ESTABLISHED.** `HEAD` == `origin/main` == `c1b31f59d6ac8006388e0d6159e19073d1d5f890`,
ahead 0 / behind 0, tracked tree clean, nothing staged, only the two continuity docs untracked, all three
developer ports free, V040 absent and unreserved (highest tracked migration V039).

**O3b DONE + PUSHED 2026-09-22.**
`f8f8abcf8b2d69568ad7f8249b9e844dd5f47a73` (`f8f8abc`), parent `c1b31f5`, **11 files, 949 / 90** (the
reviews' 261/90 counted only the 9 tracked-modified files; the 2 new test files add 688 lines). `origin/main`
**PUSHED** by normal fast-forward (`c1b31f5..f8f8abc  main -> main`); `origin/main` == `ls-remote` ==
`HEAD` == `f8f8abc`, **ahead 0 / behind 0**; remote chain `f8f8abc` -> `c1b31f5` -> `30a1aad` -> `7434af4`
-> `7a07912` with no interposed commit. The reviews' 261/90 figure is obsolete: it counted only the 9
tracked-modified files, and the deployable unit is **949 / 90** (688 from the two new test files). The
stat-fence stop was a **PROCEDURAL DEVIATION — CONTENT RECONCILED**, no commit change required. One production file
(`OdooBackfillExecutor.cs`), 6 test files, 3 tracked docs. Backfill now dispatches through
`IConnectorRawEventDispatcher`; its private ingest URL resolver and localhost fallback are deleted and it
holds no HTTP client, configuration or transport deadline at all. Raw-event identity is preserved byte for
byte — `EventTimeWire` keeps both Odoo `event_time` spellings, `JsonObject.Create` keeps payload order and
explicit nulls — and success is the closed pair `Accepted && Acknowledged`, never `IsAccepted` alone.
Full API **3708/3670/0/38** (+33), BC **694/694/0/0** exactly baseline, RLS **349/349/0/0**, all Odoo
**942/942/0/0**. **19/19 probes DETECTED, 0 undetected**, all restored byte-identically
(P-O3b15 and P-O3b16 were initially and wrongly recorded as unconstructible; both have compiling
mutations and both are caught by the structural/dependency gates). The permanent payload-identity fixture
now carries a binary artifact (`0.30000000000000004`), seventeen significant digits
(`1234567890.1234567`), 2^53 (`9007199254740992`) and a small magnitude (`1E-07`), each asserted as exact
serialized text; `P-O3b05N` degrades nested payload numbers to single precision and is DETECTED. No migration; V040 still absent. Sync remains direct until O3c.

**O3b is CLOSED.** **Next: O3c — ODOO SYNC CONVERGENCE. Do not start without an explicit instruction.**
O3c also retires `odoo-ingest`, `OdooTransport.SendIngestAsync` and the two stale Odoo timeout comments.

---

**O3c AUDITED + DESIGN CLOSED 2026-09-22 — verdict: ONE DEPLOYABLE SLICE.** The design closure resolved a
contradiction the user caught in the first audit, which had asserted BOTH that `Accepted +
DefinitelyNotSent` must retain AND that certainty alone triggers release. Resolved from the production
factories: the generic dispatcher constructs exactly five pairs — `Accepted + Acknowledged` (line 154),
`TransientFailed + PossiblyDelivered` (128/141/179), `TransientFailed + DefinitelyNotSent` (**141 only**),
`ProtocolFailed + PossiblyDelivered` (161/175) and `PermanentRejected + PossiblyDelivered` (167). Only
`TransientFailed(certainty)` forwards the classifier's verdict, so **`DefinitelyNotSent` pairs with
`TransientFailed` and nothing else**, and safe release is the CLOSED PAIR. Certainty alone was rejected
because `Accepted` is the enum's zero value: any partially-initialised or future construction path defaults
to it, and a one-field predicate would release live claims on a contradictory result.

**O3c IMPLEMENTED LOCALLY 2026-09-23 — NOT COMMITTED, NOT PUSHED.** Base
`f8f8abcf8b2d69568ad7f8249b9e844dd5f47a73`, ahead 0 / behind 0, tracked tree clean at start, only the two
continuity docs untracked, API STOPPED, ports 5000/3101/5174 free, V040 absent and unreserved.

**Production — exactly 3 files.** `OdooModelSyncOrchestrator.cs` (injects
`IConnectorRawEventDispatcher`; drops `IHttpClientFactory`, `IConfiguration`, `OdooHttpDeadlines` and
`OdooResponseLimits`; drops the `ingestBaseUrl`/`HttpClient` threading through `RunAsync` →
`RunModelAsync` → `ProcessRowAsync`; deletes `ProvablyNeverSent` + `IsConnectAttemptFailure`; adds private
`IsAcknowledged`, `IsProvablyNeverSent` and `TryDecompose`), `OdooSyncExecutor.cs` (deletes
`IngestBaseUrl()`, the `ingestUrl` local and argument, and its now-unused `IConfiguration`) and
`OdooStateOwnership.cs` (repoints `AssumedIngestTimeout` to
`ConnectorRawEventDispatcher.DispatchDeadline`). **`OdooConnectorService.cs`, `OdooTransport.cs`,
`OdooOutboundRegistration.cs`, Backfill production, generic dispatcher production, Business Central,
frontend, ingest and migrations were NOT touched.**

**CORRECTION TO THE O3b CLOSING NOTE ABOVE.** That note said O3c "also retires `odoo-ingest`,
`OdooTransport.SendIngestAsync` and the two stale Odoo timeout comments." **It does not.** The O3c brief
fenced all of that to **O4**: `RunMockSyncAsync` on `OdooConnectorService` is unreachable dead code and
remains its one production consumer, so the client, the transport method and `OdooHttpDeadlines.Ingest`
all stay registered and referenced. Only the stale timeout comment INSIDE `OdooModelSyncOrchestrator.cs`
was updated, because O3c made that one false; `OdooOutboundRegistration.cs`'s comment is O4 debt.

**Semantics.** Sync stays CLAIM-FIRST and mapping stays BEFORE the claim. Success is the closed pair
`Accepted && Acknowledged`; result-based release is the closed pair `TransientFailed &&
DefinitelyNotSent`; **everything else retains the claim** for lease recovery and writes nothing — every
non-202, every `PossiblyDelivered`, the dispatcher's own deadline, `default(ConnectorDispatchResult)` and
all seven contradictory pairs. Typed `ConnectorDispatchCanceledException` is caught separately: its
certainty is the sole authority (`DefinitelyNotSent` → `ReleaseUnstartedClaimAsync` then rethrow;
`PossiblyDelivered` → retain then rethrow), and it REPLACED the coarse pre-send check, which could only
approximate the boundary. One dispatch per claimed record, no in-loop retry on any shape. All terminal
writes stay fenced by the acquired claim token.

**Lease anti-drift, in the SAME uncommitted worktree.** `AssumedIngestTimeout` now references the generic
deadline. Numerically identical — 15 s, `MaxExpectedRecordOwnership` 120 s, lease 900 s, 900 ≥ 3×120 —
which is exactly why the reference and not the number had to move. **A probe repointing it back at
`OdooHttpDeadlines.Default.Ingest` was initially NOT DETECTED**, because the permanent test compared
values and both are 15 s; that was a real gap in the test, and it is now pinned at the SYMBOL in source.
On re-run the probe is DETECTED.

**Tests.** +54 permanent tests. New `OdooSyncDispatcherConvergenceTests` (50) and
`OdooSyncDispatchHarness.cs`; `OdooStateOwnershipTests` gains the symbol pin; `ProductionCompositionTests`
gains 3 real-DI tests. `TheSyncDispatch_ResolvesOdoosOwnIngestClient` was **INVERTED, not deleted**, and
now also seeds a record because the converged orchestrator resolves its ingest client lazily at dispatch
rather than eagerly at run start. 16 further test files took mechanical constructor/argument updates; four
name-keyed fake `IHttpClientFactory` classes alias `connector-ingest` onto the existing `odoo-ingest`
entry so their handlers keep receiving the dispatch instead of falling through to a real `HttpClient`.

**Results.** Full API **3762 / 3724 passed / 0 failed / 38 Vault-gated skipped** (baseline 3708/3670/0/38,
so **+54**, skips unchanged). Under the AUTHORITATIVE RLS harness: all Odoo **994 / 994 / 0 failed /
0 skipped** and Business Central **694 / 694 / 0 failed / 0 skipped** — exactly the BC baseline, with
**zero BC production change**. A plain `dotnet test` reports 48 and 25 skips respectively; all of them
are RLS-gated `Tenancy.*` tests that skip without the two `ORQENTRA_RLS_TEST_*` connection strings, and
none is a skip O3c introduced.
Tenancy/RLS **349 / 349 / 0 failed / 0 skipped** against real PostgreSQL as `orqentra_api`, exactly
baseline. **20/20 probes DETECTED** (P-O3c01–19 plus the lease anti-drift probe), every one restored SHA-256
byte-identically. P-O3c14 (response-body
read) and P-O3c15 (source-health contamination) were upgraded into REAL forbidden-behaviour mutations
rather than unused-dependency ones, and **P-O3c14 is proven by all THREE behaviour-bearing variants**:
(a) the orchestrator constructs its own `HttpClient` and performs a real `GetAsync` +
`Content.ReadAsStringAsync` on the REACHABLE non-acknowledged branch and LOGS the body; (b) the same read
through an injected `IHttpClientFactory`; and (c) the same read with the result **silently DISCARDED**.
All three are DETECTED by `TheModernSyncFiles_HoldNoHttpTransportCapability`, whose failure names the
forbidden transport capability itself. P-O3c15 calls the REAL
`IConnectorHealthWriter.RecordSourceUnreachableAsync` on that same reachable branch — DETECTED by
`TheOrchestrator_HoldsNoHealthWriter` and the constructor inventory. **No migration. V040 still absent and unreserved.**

**Still open after O3c.** Ingest authentication remains HIGH-PRIORITY **Item 12** debt. Odoo's missing
`RequiredEventTypes` remains a separate **Item 11** gap. `default(ConnectorDispatchResult)` remains the
latent shared-contract trap, defended at the consumer. **O4 is NOT started and NOT complete**: it owns
retiring `RunMockSyncAsync`, `odoo-ingest`, `OdooTransport.SendIngestAsync`, `OdooHttpDeadlines.Ingest`
and the `OdooOutboundRegistration` comment.

**Next: O3c PRE-COMMIT REVIEW. DO NOT COMMIT OR PUSH WITHOUT IT.** API STOPPED. Nothing deployed. No live
Odoo call was made.

**O3c COMMITTED LOCALLY 2026-09-23 — NOT PUSHED.**
`0c45838fe90f404c041a0e20949a8a33985104e1` (`0c45838`), subject
*feat: converge odoo sync dispatch*, **single parent**
`f8f8abcf8b2d69568ad7f8249b9e844dd5f47a73`, **25 files, 1829 insertions / 237 deletions**.

**The stat arithmetic was computed BEFORE staging, deliberately.** The tracked-modified stat is
668 / 237 over 23 files; `git diff --stat` omits untracked files, so the two new test files were
counted separately with `git diff --no-index --numstat` — 1109 (`OdooSyncDispatcherConvergenceTests.cs`)
and 52 (`OdooSyncDispatchHarness.cs`) — giving 668 + 1109 + 52 = **1829** and 23 + 2 = **25**. The staged
stat matched exactly, so there is no repeat of the O3b stat-fence discrepancy, where a tracked-only figure
was compared against a deployable-unit figure.

**Committed set:** 3 production (`OdooModelSyncOrchestrator.cs`, `OdooSyncExecutor.cs`,
`OdooStateOwnership.cs`), 19 tests (17 modified + the 2 new above), 3 tracked docs
(`06_CONNECTOR_FRAMEWORK.md`, `08_SECURITY_RULES.md`, `09_TESTING_RULES.md`). Staged by explicit literal
path — never `git add .`/`-A`/`--all`. **The two continuity docs were NOT staged and remain untracked.**
Zero staged changes to Backfill, `OdooConnectorService`, `OdooTransport`, `OdooOutboundRegistration`,
generic dispatcher production, Business Central, frontend, `orqentra-ingest`, migrations, infra or
contracts. `origin/main` and `ls-remote` still read `f8f8abc` after the commit; **ahead 1 / behind 0**;
`origin/main..HEAD` contains exactly one commit. Tracked tree clean, nothing staged. API STOPPED, ports
5000/3101/5174 free, V040 absent, no live Odoo call.

**O3c is COMMITTED LOCALLY. Next: O3c FINAL IMMUTABLE COMMIT / PRE-PUSH REVIEW. DO NOT PUSH without it.**
O4 is NOT started: it owns retiring `RunMockSyncAsync`, `odoo-ingest`, `OdooTransport.SendIngestAsync`,
`OdooHttpDeadlines.Ingest` and the stale `OdooOutboundRegistration` legacy timeout comment.

**O3c DONE + PUSHED 2026-09-23.** `0c45838fe90f404c041a0e20949a8a33985104e1` (`0c45838`),
*feat: converge odoo sync dispatch*, parent `f8f8abcf8b2d69568ad7f8249b9e844dd5f47a73`, **25 files,
1829 insertions / 237 deletions** (3 production, 19 tests, 3 tracked docs). Pushed by **normal
fast-forward** — `f8f8abc..0c45838  main -> main`, no force, no rebase, no merge, no squash. Verified three
ways: local `HEAD` == `origin/main` == `git ls-remote` == `0c45838`, **ahead 0 / behind 0**. Remote chain
`0c45838` → `f8f8abc` → `c1b31f5` → `30a1aad` → `7434af4` → `7a07912`, no interposed commit.

**Modern Odoo Sync now dispatches through `IConnectorRawEventDispatcher`.** With O3b before it, no
reachable Odoo dispatch path owns transport. Sync stays CLAIM-FIRST with mapping before the claim
(map → claim → decompose → dispatch → terminal action). `Accepted + Acknowledged` is the sole success;
`TransientFailed + DefinitelyNotSent` the sole result-based safe release; every contradictory pair RETAINS.
Typed cancellation reads certainty then always rethrows. No automatic retry. Claim-token fencing unchanged.
Lease authority is `ConnectorRawEventDispatcher.DispatchDeadline`, pinned at the SYMBOL. `event_time` and
payload/idempotency identity preserved byte for byte. Modern Sync owns no direct HTTP ingest capability and
**even a silently discarded response-body read is structurally forbidden**. Source health stays separate.
`OdooSyncExecutor`'s old ingest URL resolver is gone.

**Evidence:** convergence 50/50, structure 40/40, privacy 34/34, production composition 12/12, dispatcher
composition 7/7, outbound composition 11/11, Odoo **994/994/0/0**, Business Central **694/694/0/0**,
Tenancy/RLS **349/349/0/0**, full API **3762 / 3724 / 0 failed / 38 Vault-gated skipped**. **20/20 semantic
probes DETECTED**, including all three P-O3c14 variants (14a logged, 14b factory-injected, 14c
silent-discard). No migration; V040 absent and unreserved.

**O3 IS CLOSED.** O1, O2a, O2b, O2c, O3a, O3b, O3c are all DONE + PUSHED. **Next: O4 — retire the legacy
direct-ingest path** (`RunMockSyncAsync`, `odoo-ingest`, `OdooTransport.SendIngestAsync`,
`OdooHttpDeadlines.Ingest`, and the stale `OdooOutboundRegistration` legacy timeout comment). **NOT
STARTED.** Other debt unchanged: ingest authentication (HIGH-PRIORITY Item 12), Odoo `RequiredEventTypes`
(separate Item 11 gap), `default(ConnectorDispatchResult)` (latent shared-contract hardening candidate).

**LADDER OBSERVATION, NOT CHANGED HERE:** the Item 11 ladder still reads `O2 … IN PROGRESS` while its only
listed subphases — O2a, O2b, O2c — are each DONE + PUSHED, and no O2d appears anywhere in this document.
That status looks stale rather than tracking real open work; it is left as written because closing it was
not in scope for this run, and it is recorded here so the next audit can settle it deliberately.

---

**O4 IMPLEMENTED LOCALLY 2026-09-23 — NOT COMMITTED, NOT PUSHED.** Base
`0c45838fe90f404c041a0e20949a8a33985104e1`. **5 production paths, 16 test paths (15 modified + 1 new),
3 tracked docs.**

**Production (5):** `OdooConnectorService.cs` (dead `RunMockSyncAsync` island + `IngestBaseUrl()`,
`ComputeIdempotencyKey`, `BuildMockRecords`, `MapOrderToRecord`, `MockOrderData`, `MockEventBase`,
`MockWriteDate`, `MappedRecord`, `JsonOpts` deleted; `IHttpClientFactory` and `IConfiguration` dropped from
the constructor), `Outbound/OdooTransport.cs` (`SendIngestAsync` + `OdooIngestClient` deleted;
`SendAsync`/`OdooExchangeOutcome` kept), `Outbound/OdooOutboundRegistration.cs` (`odoo-ingest` registration
+ stale comment deleted), `Outbound/OdooHttpDeadlines.cs` (`Ingest` member removed), `OdooStateOwnership.cs`
(comment-only — the sentence claiming `OdooHttpDeadlines.Ingest` still exists would have become false).

**THE SECURITY DECISION.** `Odoo:IngestUrl` is **KEPT**. `OdooProtectedDestinations.cs`, `appsettings.json`
and `appsettings.Development.json` are **byte-identical** to their pre-O4 baselines
(`420a893f…d5d5`, `87119708…23f7`, `e0b71372…cb84`). The key no longer drives dispatch, but its host still
seeds the protected-destination set that outranks the operator allowlist, and the two ingest keys hold
DIFFERENT host tokens — deleting it would shrink that set, not tidy it.

**TWO PROCEDURAL SCOPE DISCOVERIES**, both halted at the fence and resumed only on authorization; neither
changed the production design:
1. **`OdooOperationBudgetTests.cs` (path #15)** — two rigs used `OdooHttpDeadlines.Ingest` as a vestigial
   carrier for the GENERIC dispatcher deadline. Migrated to `TimeSpan DispatchDeadline`; 2 carriers, 4
   constructions, 2 reads; discovery count unchanged at 62.
2. **`Tenancy/TenantIsolationTests.cs` (path #16)** — reflected into the deleted
   `OdooConnectorService.ComputeIdempotencyKey`. **O4 did not weaken tenant isolation**: the guard moved to
   BOTH live producers (`OdooModelSyncOrchestrator`, `OdooBackfillExecutor`), checked independently, in the
   SAME single `[Fact]`. Case delta 0.

**Results — net-zero test delta as contracted.** Removed 6 (five `SendIngestAsync` transport facts, one
`odoo-ingest` registration fact); added 6 (four retirement absence proofs in the new
`OdooLegacyIngestRetirementTests`, the one-reader `Odoo:IngestUrl` scan, and the two-key security-config
proof). **All gate figures are under the AUTHORITATIVE RLS HARNESS** (`ORQENTRA_RLS_TEST_ADMIN_CONNSTRING`
and `ORQENTRA_RLS_TEST_API_CONNSTRING` set, real PostgreSQL as `orqentra_api`): Odoo
**994 / 994 / 0 failed / 0 skipped**, Business Central **694/694/0/0**, Tenancy/RLS **349/349/0/0**, full
API **3762 / 3724 / 0 failed / 38 Vault-gated skipped**. Without the harness the Odoo filter still discovers
994 but reports 946 passed / **48 skipped**, so a zero-skip claim must always name the harness.

**19 SEMANTIC PROBES, EVERY ONE DETECTED, ACROSS 20 VALID MUTATION EXECUTIONS**, all restored
byte-identically. The totals differ because **`P-O4-16` is ONE semantic probe with two required variants**,
16A (Sync) and 16B (Backfill), and both were detected. Final labels: `P-O4-01`–`06`, `06b`, `06c`, `06d`,
`07`–`16`. *(This entry previously read "17/17" — that total collapsed the `06` family into its base label.
The probes were always 19 semantic / 20 executions; only the arithmetic was wrong.)*

**FOUR probes initially failed as INVALID and were rewritten honestly, not excused — excluded from both
totals:** `P-O4-04` used the wrong `SendAsync` signature (did not compile); `P-O4-08` was inert (the
forbidden literal `"odoo-ingest"` is not in the Backfill guard — re-aimed at `IHttpClientFactory`);
`P-O4-09` used a non-existent enum member `PrivateRequiresOperator` (did not compile — corrected to
`Private`); `P-O4-15` was inert (`Outbound.OdooTransport.SendAsync` still contains the asserted substring —
fixed by aliasing the type).

**`P-O4-06c` WAS GENUINELY NOT DETECTED**, which exposed a real test gap: the presence proof read the
composed `IConfiguration`, where `appsettings.Development.json` masks a deletion from `appsettings.json` —
the file production reads. The existing test now asserts BOTH shipped files on disk; no case was added, and
the same mutation is now DETECTED. Classification: **NOT DETECTED — SUPERSEDED BY PERMANENT TEST
HARDENING.**

**O2 STATUS CORRECTED (continuity metadata only).** O2 is **DONE + PUSHED**: O2a, O2b and O2c are each DONE
+ PUSHED, the roadmap decomposes O2 into exactly those three, no O2d exists and no document states an open
O2 criterion. The former `IN PROGRESS` was stale status text, not open work.

**No migration; V040 absent and unreserved.**

**O4 PRE-COMMIT AUDIT — NOT READY, FOR EVIDENCE REASONS ONLY.** The audit re-verified every production,
security, composition, isolation and test claim and reproduced all four gates exactly; the three security
byte fences were byte-identical. It returned NOT READY because the probe total was misstated as **17** in
`docs/06_CONNECTOR_FRAMEWORK.md` (tracked) and in both continuity docs, several comments still described
pre-O4 state in the present tense — including one test header that asserted the opposite of its own renamed
test, and a **dangling `<see cref>`** to a method O4 renamed — and the new O4 heading in
`docs/09_TESTING_RULES.md` had split an O3c bullet list, reparenting an O3c rule under O4.

**O4 EVIDENCE CORRECTION — DOCUMENTATION AND COMMENTS ONLY, ZERO EXECUTABLE CHANGE.** Probe accounting
corrected to **19 semantic probes / 20 valid mutation executions, all DETECTED**; the historical O3a
`17 / 17` entries are correct for O3a and were left untouched. Stale O3c prose in `docs/06` and `docs/09` is
now explicitly historical with supersession statements; the `docs/09` heading no longer splits the O3c list.
XML docs corrected in `ProductionCompositionTests.cs`, `OdooSyncDispatcherConvergenceTests.cs`,
`OdooOutboundCompositionTests.cs` and `OdooStateOwnershipTests.cs`, plus an authorized **COMMENT-ONLY fence
extension** to `OdooBackfillDispatcherConvergenceTests.cs` whose assertions are unchanged. The
no-behaviour-change fence was proven by hashing each touched file's code with comments stripped (string,
verbatim, interpolated and char literals respected): **all five code digests IDENTICAL**, with the stripper
itself controlled to detect a real code edit and a string-literal edit first.

**Recorded, not fixed:** `OdooTransportMessages.IngestTimedOut` is now UNREACHABLE RESIDUAL (its producer was
retired; still declared, mapped and privacy-tested) — SEPARATE SCOPE DECISION REQUIRED. And Odoo has no
independent permanent test varying `connector_id` in the idempotency preimage, though both live producers
include it — PRE-EXISTING TEST-COVERAGE GAP, NOT INTRODUCED BY O4.

**Path accounting after the comment-only extension: 24 tracked modified** (5 production, 16 existing test
paths, 3 tracked docs) plus 3 untracked. Total O4 test path set: **17** = 16 existing + 1 new.

**O4 FINAL TRACKED-DOC SUPERSESSION CLEANUP — COMPLETE.** The last defect was a wrong TENSE, not a wrong
fact: passages true for their own slice read strongly enough in the present that an old phase snapshot
could be mistaken for current architecture. **Seven passages corrected in `docs/06_CONNECTOR_FRAMEWORK.md`
and `docs/08_SECURITY_RULES.md`** — the O3b section opener, the O3b "Still open" list, the O2b transport
inventory entry for Odoo's own ingest client, the O2c `SendIngestAsync` call-site paragraph, the `docs/08`
O3c lease rule's "Both are 15 seconds", plus two the §8 sweep turned up beyond the original five: the
**`### The ingest boundary` reference section**, which stated outright that "Odoo has NOT converged — it
still owns `odoo-ingest`", and the O3c lease narrative's own "Both are 15 seconds". Every one is now
anchored to its checkpoint and followed by an explicit supersession statement; **no historical fact was
deleted**, and the anti-drift and privacy lessons are preserved verbatim.

**FENCE: ZERO executable change.** All 27 executable and configuration paths were SHA-256 hashed before the
pass and verified byte-identical after — **27 / 27 OK**. No build or test run was needed. Evidence carried
forward unchanged: Odoo **994 / 994 / 0 / 0** under the RLS harness, BC **694 / 694 / 0 / 0**, RLS
**349 / 349 / 0 / 0**, full API **3762 / 3724 / 0 / 38**; **19 semantic probes / 20 valid mutation
executions, all DETECTED**. Path accounting unchanged: **24 tracked modified, 3 untracked** — only
`docs/06` and `docs/08` changed, and both were already in the O4 tracked-doc set.

**O4 COMMITTED LOCALLY 2026-09-23 — NOT PUSHED.** Commit
`5ab8373107b0a9ddc3d26c5139a404ad0f301ffa` (`5ab8373`), subject
`feat: retire legacy odoo ingest transport`, **single parent**
`0c45838fe90f404c041a0e20949a8a33985104e1`, stat **25 files changed, 697 insertions(+), 627 deletions(-)**,
exactly **one** create-mode file (`OdooLegacyIngestRetirementTests.cs`). `origin/main..HEAD` holds exactly
one commit: **ahead 1 / behind 0**. `origin/main` and `git ls-remote` were re-checked after the commit and
are both still `0c45838…` — **the remote did not move**.

**Committed scope: 25 paths** — 5 production, 17 tests (16 existing + 1 new), 3 tracked docs — each staged
as a literal path, never by `git add .`/`-A`/`-u` or a directory add. The two continuity docs were NOT
staged and remain untracked. `OdooProtectedDestinations.cs`, `appsettings.json` and
`appsettings.Development.json` were NOT staged and are byte-identical to their pre-O4 baselines.

**The untracked new test was reconciled into the stat BEFORE staging**, since `git diff --stat` cannot see
it: `git diff --no-index --numstat /dev/null <file>` gave **N = 160**, predicting 25 files / 697 / 627 —
which is exactly what the staged stat returned.

**Evidence carried forward (bytes unchanged, nothing re-run):** Odoo **994 / 994 / 0 / 0** under the
authoritative RLS harness, BC **694 / 694 / 0 / 0**, Tenancy/RLS **349 / 349 / 0 / 0**, full API
**3762 / 3724 / 0 / 38**; **19 semantic probes / 20 valid mutation executions, all DETECTED**. No
migration; V038 `c84e025f…db565` and V039 `517ee6b7…b619a` unchanged, V039 Flyway checksum `-1710959514`,
**V040 absent and unreserved**.

**Still recorded and unfixed:** the unproducible `OdooTransportMessages.IngestTimedOut` residual, the
missing independent Odoo `connector_id` idempotency-variance test, and one minor present-tense fragment in
the `docs/06` O3c probe-findings paragraph ("both are 15 seconds") that the last cleanup's case-sensitive
sweep missed — each a separate scope decision.

**O4 DONE + PUSHED 2026-09-24 — `5ab8373107b0a9ddc3d26c5139a404ad0f301ffa`.** Normal fast-forward
(`0c45838..5ab8373  main -> main`); no force, no lease, no rebase, no merge. **Verified three ways after
the fetch — `git rev-parse HEAD`, `git rev-parse origin/main` and `git ls-remote origin refs/heads/main`
are all `5ab8373107b0a9ddc3d26c5139a404ad0f301ffa`, ahead 0 / behind 0.** Subject
`feat: retire legacy odoo ingest transport`; single parent `0c45838fe90f404c041a0e20949a8a33985104e1`;
stat read back FROM `origin/main`: **25 files changed, 697 insertions(+), 627 deletions(-)**, scope
**5 production / 17 tests / 3 tracked docs**, exactly one create-mode path
(`OdooLegacyIngestRetirementTests.cs`), zero continuity docs. The five production digests re-computed from
the REMOTE blobs match the accepted pre-push fence. Remote chain:
`5ab8373 → 0c45838 → f8f8abc → c1b31f5 → 30a1aad → 7434af4 → 7a07912`.

`OdooProtectedDestinations.cs`, `appsettings.json` and `appsettings.Development.json` are not in the commit
and remain byte-identical. No migration; V038 `c84e025f…db565`, V039 `517ee6b7…b619a` (Flyway
`-1710959514`), **V040 absent and unreserved**.

Evidence: test delta **6 removed / 6 added / net 0**; Odoo **994 / 994 / 0 / 0** under the authoritative
RLS harness, BC **694 / 694 / 0 / 0**, Tenancy/RLS **349 / 349 / 0 / 0**, full API
**3762 / 3724 / 0 / 38**; **19 semantic probes / 20 valid mutation executions, all DETECTED**.

**ITEM 11 REMAINS IN PROGRESS — this push closes O4 ONLY.** O5 (optional RLS consistency) and O6
(verification / docs closeout) are still open, and the Odoo `RequiredEventTypes` gap needs an explicit
ownership and resolution decision before Item 11 can close. Carried forward unfixed: ingest authentication
(**HIGH-PRIORITY Item 12**), `RequiredEventTypes` (Item 11), `default(ConnectorDispatchResult)`, the
unproducible `OdooTransportMessages.IngestTimedOut` residual, the missing Odoo `connector_id`
idempotency-variance test, and the lowercase `"both are 15 seconds"` narrative (classified ACCEPTABLE
HISTORICAL NARRATIVE, non-blocking).

**O5 IMPLEMENTED LOCALLY 2026-09-24 — REHEARSED, NOT APPLIED TO REAL DEVELOPMENT, NOT FROZEN, NOT
COMMITTED, NOT PUSHED.** `migrations/postgresql/V040__odoo_rls_policy_normalisation.sql`, SHA-256
`b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`, Flyway checksum `1477635714`. Six
catalog-only statements normalising `odoo_discovery_snapshots`, `odoo_model_sync_state` and
`odoo_sync_run_models` to the canonical `NULLIF(...)` policy shape with an explicit identical `WITH CHECK`,
plus `FORCE ROW LEVEL SECURITY`. Rehearsed on disposable `orqentra_rehearsal_v040` and `orqentra_rls_test`:
policy names and **OIDs** unchanged, **relfilenodes** unchanged, row counts unchanged, grants unchanged,
`orqentra_api` still LOGIN / NOSUPERUSER / NOBYPASSRLS. **Real development remains at V039 with no V040
history row.** Zero production code, zero grant-script change.

"O5" is sequencing shorthand coined in the O4 closeout, not historically named roadmap work — but the fix
itself was approved and deferred in permanent test evidence long before it was written.

**Four permanent test paths, +1 total discovered case.** Two were frozen in design
(`RealRlsHarnessCoverageTests` +1, `TenantIsolationTests` 0); two were **procedural scope discoveries**
found during implementation — `OdooStateOwnershipRlsTests` (0) pinned the empty-context behaviour V040
intentionally changes, and `Migration/V039MigrationFreezeTests` (0) broke because V040 merely EXISTS as a
file. That second one was invisible to all three filtered gates, because its FQN contains none of `Odoo`,
`BusinessCentral` or `Tenancy` — only the full-suite run caught it.

**Gates, one clean run each:** Odoo **995 / 995 / 0 / 0**, BC **694 / 694 / 0 / 0**, Tenancy/RLS
**350 / 350 / 0 / 0**, full API **3763 / 3725 / 0 / 38**. **6 semantic probes / 7 valid mutation
executions, all DETECTED**, every mutation restored.

**ITEM 11 REMAINS IN PROGRESS.** RequiredEventTypes is OPEN and takes its own closure slice after O5 and
before O6. O6 remains final verification and documentation closeout.

**O5 REAL-DEVELOPMENT CUTOVER COMPLETE 2026-09-24 — V040 APPLIED AND FROZEN FOREVER.** SHA-256
`b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`, Flyway checksum `1477635714` (identical
to the rehearsal), `success = true`, 20 ms. Real-development head is now **V040** with exactly one V040
history row; post-migrate `validate` passed against 41 migrations with no ignore flags. **The file must
never be edited again — any correction is V041 or higher.**

A fresh custom-format backup (`orqentra-pre-v040-20260924-163419.dump`, 548,800 bytes, SHA-256
`9b56392847b521b4856c77ffc3985e87c761c56fd4da153daa2d0ed1654ee250`) was taken, retained outside the
repository, and **restore-proven into a disposable database** before anything touched real development.
Applied through Flyway alone, 5-second `lock_timeout`, stack stopped, zero client sessions. Verified
catalog-only: policy names and **OIDs** unchanged, **relfilenodes** unchanged, row counts unchanged, grants
and owners unchanged, `orqentra_api` still LOGIN / NOSUPERUSER / NOBYPASSRLS. Read-only direct-login smoke
on real development: empty context → zero rows on all five Odoo tenant tables with no `22P02`; malformed
context → still `22P02`; same-org positive control matched on every table.

The `V039MigrationFreezeTests` successor guard is now `V039_IsFollowedOnlyByTheFrozenV040Migration`,
pinning the successor sequence **and** V040's SHA. Case delta 0. Both halves proven non-vacuous.

**Evidence:** migration tests **11/11**, final full API **3763 / 3725 / 0 / 38** (one clean run); carried
forward Odoo **995/995/0/0**, BC **694/694/0/0**, Tenancy/RLS **350/350/0/0**; **6 semantic probes / 7
valid mutation executions, all DETECTED**; production diff zero, grant diff zero.

**O5 COMMITTED LOCALLY 2026-09-24 — NOT PUSHED.** Commit
`899a927110f147dc2137a11f8a2bfda228fcbadb` (`899a927`), subject
`feat: normalize odoo rls policies`, **single parent** `5ab8373107b0a9ddc3d26c5139a404ad0f301ffa`, stat
**9 files changed, 525 insertions(+), 41 deletions(-)**, exactly one create-mode path
(`migrations/postgresql/V040__odoo_rls_policy_normalisation.sql`). `origin/main..HEAD` holds exactly one
commit: **ahead 1 / behind 0**. `origin/main` and `git ls-remote` were re-checked after the commit and are
both still `5ab8373…` — **the remote did not move.**

Committed scope: 9 paths — 1 migration, 4 tests, 4 tracked docs — each staged as a literal path, never by
`git add .`/`-A`/a wildcard. **No production path, no grant path, and the two continuity docs were NOT
staged.** The nine-file SHA-256 fence was verified before staging, after staging and after the commit —
9/9 every time — and V040's committed blob hashes identically to its worktree file.

**V040 remains APPLIED and FROZEN:** real `orqentra` still reports head **040**, one successful V040 row,
checksum `1477635714`.

**Evidence:** migration tests **11/11**, Odoo **995/995/0/0**, BC **694/694/0/0**, Tenancy/RLS
**350/350/0/0**, full API **3763/3725/0/38**; **6 semantic probes / 7 valid mutation executions, all
DETECTED**; discovered-case delta **+1**; production and grant diffs **zero**.

**O5 PUSHED AND REMOTE-VERIFIED 2026-09-24 — DONE + PUSHED.** `git push origin main` printed
`5ab8373..899a927  main -> main`: a **normal fast-forward**, two-dot form, no force, no refspec rewriting.
Verified three ways afterwards — local `HEAD` == `origin/main` == `git ls-remote origin refs/heads/main` ==
`899a927110f147dc2137a11f8a2bfda228fcbadb` — with **ahead 0 / behind 0** and zero local-only commits on any
branch.

The remote commit was re-read from `origin/main` rather than assumed: subject
`feat: normalize odoo rls policies`, **single parent** `5ab8373107b0a9ddc3d26c5139a404ad0f301ffa`, 9 paths,
**9 files changed, 525 insertions(+), 41 deletions(-)**, one create-mode path
(`migrations/postgresql/V040__odoo_rls_policy_normalisation.sql`). The **nine committed-basis hashes were
re-verified against blobs reachable from `origin/main` — 9/9 OK**. First-parent chain from the remote:
`899a927 -> 5ab8373 -> 0c45838 -> f8f8abc -> c1b31f5 -> 30a1aad -> 7434af4 -> 7a07912`, zero merges.

**HASH FENCES ARE COMMITTED-BASIS.** `TenantIsolationTests.cs` is CRLF in the worktree
(`core.autocrlf=true`) while `.gitattributes` declares `*.cs text eol=lf`, so its blob is LF: committed
`d38f525c72bd1a876a49452b920e79f7fa978b57a1b5f8bf6977c05eea1c4221`, **not** the worktree `fbe8247c...`.
`git diff HEAD` is empty and the difference is exactly 346 CR bytes — identical content. Hash blobs with
`git cat-file blob <ref>:<path>`, and always state the basis.

**V040 remains APPLIED and FROZEN:** re-verified after the push — head **040**, one successful V040 row,
checksum `1477635714`, file SHA `b216879a...c440`, no V041.

**Evidence as pushed:** migration tests **11/11**, Odoo **995/995/0/0**, BC **694/694/0/0**, Tenancy/RLS
**350/350/0/0**, full API **3763/3725/0/38**; **6 semantic probes / 7 valid mutation executions, all
DETECTED**; freeze guard: V041 successor detected, historical byte mutation detected; discovered-case delta
**+1**; production and grant diffs **zero**.

**ITEM 11 REMAINS IN PROGRESS.** RequiredEventTypes is OPEN and is the **NEXT** closure slice, after O5 and
before O6. O6 NOT STARTED.

**RequiredEventTypes CLOSURE IMPLEMENTED LOCALLY 2026-09-24 — VERIFIED, NOT COMMITTED, NOT PUSHED.** The
decision: **Odoo's `RequiredEventTypes` stays NULL, intentionally.** It is adapter-global compile-time
minimum-set metadata; Odoo's emitted families are discovery/module-gated per connector, so requiring all 32
would reject valid Odoo tenants and every registration that exists today. No production declaration, no
constants class, **production diff ZERO**.

What was actually missing was the vocabulary: 30 of 32 emitted identifiers were pinned by nothing. Now
pinned from real `MapRecord` behaviour via `OdooAdapterRegistry` — **19 adapters, 9 conditional, 24 branch
cases, 10 single-family, 34 invocations, 32 distinct types, 2 new Facts, delta +2.**

**Deployable scope 3 paths:** new `OdooEmittedEventTypeVocabularyTests.cs`, modified `docs/06` and
`docs/09`. `BusinessCentralRegistrationTests.cs` untouched — its existing Fact remains the null guard.

**Evidence (one clean authoritative RLS-harness run):** new class **2/2/0/0**, Odoo **997/997/0/0**, BC
**694/694/0/0**, full API **3765/3727/0/38**; Tenancy/RLS **350** and Migration **11** carried forward after
verifying neither namespace was touched. **5 semantic probes / 5 valid executions / all DETECTED**, all
restored byte-exact. **P-RET-02 (transposing the `sale.order` `"cancel"`/`"sale"` arms) proved Fact #1 PASS
and Fact #2 FAIL** — the empirical case that set equality cannot see a branch swap.

**V040 untouched** (`b216879a…c440`, head 040, checksum `1477635714`); **V041 absent**; no database
operation. The local dev stack was found running at pre-flight and was stopped with authorisation — **it is
still stopped.**

**ITEM 11 REMAINS IN PROGRESS.** After this closure is committed and pushed, **no functional Item 11 work
remains**.

**RequiredEventTypes COMMITTED LOCALLY 2026-09-24 — NOT PUSHED.** Commit
`1ab8c8881ba15158eaba74273c8a1720ce14f612` (`1ab8c88`), subject `test: pin odoo event type vocabulary`,
**single parent** `899a927110f147dc2137a11f8a2bfda228fcbadb`, stat **3 files changed, 461 insertions(+),
1 deletion(-)**, one create-mode path (`OdooEmittedEventTypeVocabularyTests.cs`, +341). `origin/main..HEAD`
holds exactly one commit: **ahead 1 / behind 0**, and `origin/main` and `git ls-remote` were re-checked after
the commit — both still `899a927…`, so **the remote did not move.**

Three literal paths staged one at a time; **zero production, migration, grant, contracts, frontend and
continuity paths**. **Odoo's `RequiredEventTypes` remains NULL, intentionally** — production diff empty.

The three-file SHA-256 fence held **pre-stage, post-stage, in the index and from the committed blobs**, the
same value each time. All three files are pure LF, so worktree, index and committed content coincide — the
O5 measurement-basis problem did not recur.

**Coverage as committed:** 32 event types, 19 adapters, 9 conditional, 24 branch cases, 34 mapper cases,
2 Facts, delta **+2**. **Evidence:** focused 2/2, Odoo **997/997/0/0**, BC **694/694/0/0**, full API
**3765/3727/0/38**; **5 semantic probes / 5 valid executions / all DETECTED**; **P-RET-02 gave Fact #1 PASS
and Fact #2 FAIL**.

**V040 unchanged and frozen** (head 040, checksum `1477635714`, SHA `b216879a…c440`); **V041 absent**; no
database operation.

**RequiredEventTypes PUSHED AND REMOTE-VERIFIED 2026-09-24 — DONE + PUSHED.** `git push origin main`
printed `899a927..1ab8c88  main -> main`: a **normal fast-forward**, two-dot form, no force. Verified three
ways afterwards — local `HEAD` == `origin/main` == `git ls-remote origin refs/heads/main` ==
`1ab8c8881ba15158eaba74273c8a1720ce14f612` — with **ahead 0 / behind 0** and zero local-only commits on any
branch.

The remote commit was re-read from `origin/main` rather than assumed: subject
`test: pin odoo event type vocabulary`, **single parent** `899a927110f147dc2137a11f8a2bfda228fcbadb`,
3 paths, **3 files changed, 461 insertions(+), 1 deletion(-)**, one create-mode path
(`OdooEmittedEventTypeVocabularyTests.cs`). The **three committed-basis hashes were re-verified against
blobs reachable from `origin/main` — 3/3 OK**, and the remote carries **zero `RequiredEventTypes`
occurrences in Odoo production** with a **zero production diff**. First-parent chain from the remote:
`1ab8c88 -> 899a927 -> 5ab8373 -> 0c45838 -> f8f8abc -> c1b31f5 -> 30a1aad -> 7434af4 -> 7a07912`, zero
merges.

**Odoo's `RequiredEventTypes` intentionally remains NULL** — adapter-global metadata cannot express Odoo's
discovery/module-gated families, and requiring all 32 would reject valid tenants. Coverage as pushed:
32 event types, 19 adapters, 9 conditional, 24 branch cases, 34 mapper cases, 2 Facts, delta **+2**.
**Evidence:** focused 2/2, Odoo **997/997/0/0**, BC **694/694/0/0**, full API **3765/3727/0/38**; **5
semantic probes / 5 valid executions / all DETECTED**; **P-RET-02 gave Fact #1 PASS and Fact #2 FAIL**.

**V040 APPLIED + FROZEN, unchanged** (head 040, one row, checksum `1477635714`, SHA `b216879a…c440`);
**V041 ABSENT**; no database operation. The local dev stack remains **stopped** from the implementation
slice — restart with `scripts/start-local-dev.ps1` when resuming development.

**O6 CLOSEOUT IMPLEMENTED LOCALLY AND VERIFIED 2026-09-24 — NOT COMMITTED, NOT PUSHED.** Documentation only:
`docs/04_DATABASE_SCHEMA.md` and `docs/06_CONNECTOR_FRAMEWORK.md`, **2 tracked paths**, zero production,
test-source, migration, grant, frontend and contracts changes, **test-case delta 0**. HEAD before the O6
commit is `1ab8c8881ba15158eaba74273c8a1720ce14f612`; the O6 commit SHA is not recorded because it does not
exist yet.

All six slices were re-verified intact read-only before any edit (O1 fence throws, O2 outbound guards whole,
O3 zero body reads + 15s deadline + no retries, O4 retired symbols absent from production `src/`, O5 five
tables FORCE+NULLIF+WITH CHECK, RequiredEventTypes still null). **Current unresolved Item 11 functional
requirements: 0.**

One genuine stale claim was found and corrected, and it **predated O6**: `docs/04` still said O1a was
"committed locally and not pushed" — false since 2026-09-15. Historical checkpoint prose in `docs/06` was
**preserved and anchored**, never rewritten, and one authoritative *Item 11 — FINAL CLOSEOUT* section was
added. Stale sweep across all tracked `.md`: **zero currently stale Item 11 claims**.

**Closeout gate, one clean authoritative run: full API 3765 / 3727 / 0 failed / 38 established Vault-gated
skipped, zero mandatory PostgreSQL/RLS skips.** No redundant gates; no live stack; no database write. **V040
APPLIED + FROZEN** (head 040, checksum `1477635714`, SHA `b216879a…c440`); **V041 ABSENT**. All carried debt
preserved and unpromoted, `orqentra-ingest` authentication still the HIGH-PRIORITY Item 12 item. Local dev
stack remains **STOPPED**.

**ITEM 11 IS FUNCTIONALLY COMPLETE**, and closes remotely once O6 is committed and pushed. **Item 12: NOT
STARTED.**

**O6 COMMITTED LOCALLY 2026-09-24 — NOT PUSHED.** Commit `b1df733732339f184206bcfd03e6c82c26417594`
(`b1df733`), subject `docs: close item 11 odoo hardening`, **single parent**
`1ab8c8881ba15158eaba74273c8a1720ce14f612`, stat **2 files changed, 113 insertions(+), 9 deletions(-)** —
**docs-only**, `docs/04` (+14/−5) and `docs/06` (+99/−4). `origin/main..HEAD` holds exactly one commit:
**ahead 1 / behind 0**, and `origin/main` and `git ls-remote` were re-checked after the commit — both still
`1ab8c88…`, so **the remote did not move.**

Two literal paths staged one at a time; **zero production, test-source, migration, grant, frontend,
contracts and continuity paths**; **test-case delta 0**. The two-file SHA-256 fence held **pre-stage, in the
index and from the committed blobs** — both files pure LF, so all three bases coincide.

**Accepted closeout gate (not rerun):** full API **3765 / 3727 / 0 failed / 38 established Vault-gated
skipped**, **0 mandatory PostgreSQL/RLS skips**. **V040 APPLIED + FROZEN** re-verified after the commit
(head 040, one row, checksum `1477635714`, SHA `b216879a…c440`); **V041 ABSENT**; no database operation.

**ITEM 11 IS FUNCTIONALLY COMPLETE and its closeout is COMMITTED LOCALLY — not yet closed remotely.**
Remaining Item 11 functional work: **NONE**. **Item 12: NOT STARTED.** Local dev stack **STOPPED**.
**ITEM 11 IS DONE + CLOSED — O6 PUSHED AND REMOTE-VERIFIED 2026-09-24.** `git push origin main` printed
`1ab8c88..b1df733  main -> main`: a **normal fast-forward**, two-dot form, no force. Verified three ways —
local `HEAD` == `origin/main` == `git ls-remote origin refs/heads/main` ==
`b1df733732339f184206bcfd03e6c82c26417594` — with **ahead 0 / behind 0**, `origin/main..HEAD` = 0,
`HEAD..origin/main` = 0, and zero unpushed commits on any branch.

O6 commit `b1df733`, subject `docs: close item 11 odoo hardening`, **single parent**
`1ab8c8881ba15158eaba74273c8a1720ce14f612`, **2 files changed, 113 insertions(+), 9 deletions(-)**,
docs-only. The remote commit was re-read from `origin/main`: 2 paths, **zero** production, test, migration,
grant, frontend, contracts and continuity paths; both committed-basis hashes re-verified against blobs
reachable from `origin/main` — **2/2 OK**. Global stale sweep over the remote's tracked `.md` blobs: **zero
currently stale Item 11 claims**.

**ALL SLICES DONE + PUSHED:** O1 `a98c980`+`d09c962`; O2 `a9b9580`, `6aea5be`+`624fd08`+`7a07912`, `7434af4`;
O3 `30a1aad`+`c1b31f5`, `f8f8abc`, `0c45838`; O4 `5ab8373`; O5 `899a927`; RequiredEventTypes `1ab8c88`;
O6 `b1df733`.

**Final verification:** full API **3765 / 3727 / 0 failed / 38 established Vault-gated skipped**, **0
mandatory PostgreSQL/RLS skips**; migration **11/11**, Odoo **997/997/0/0**, BC **694/694/0/0**, Tenancy/RLS
**350/350/0/0**, RequiredEventTypes **2/2**; O5 probes **6/7 all detected**, RequiredEventTypes probes
**5/5 all detected**.

**Real development: Flyway head V040, APPLIED + FROZEN FOREVER** (SHA `b216879a...c440`, checksum
`1477635714`, one row); **V041 ABSENT**. All carried debt preserved and unpromoted —
**`orqentra-ingest` authentication remains the HIGH-PRIORITY Item 12 item**, alongside
`GlobalExceptionFilter`, `default(ConnectorDispatchResult)`, Connector Scheduler Identity, and generic
`event_type_definitions` / `ues_mapping` / `retry_policy` / `rate_limit_policy` consumption, plus the
`OdooTransportMessages.IngestTimedOut` residual.

**REMAINING ITEM 11 FUNCTIONAL WORK: NONE. NEXT MAJOR ROADMAP ITEM: ITEM 12 — NOT STARTED.** Local dev stack
remains **STOPPED**. **Next: ITEM 12 CLOSEOUT HANDOFF / FIRST-SLICE AUDIT.**

### SOURCE-OF-TRUTH ALIGNMENT — DONE + PUSHED, REMOTE VERIFIED THREE WAYS

| | |
|---|---|
| **Commit** | `79b16985dd596c0b7c35b11e6a98e71f08440c6d` (`79b1698`) |
| **Subject** | `docs: align post-item-11 source truth` |
| **Parent** | `b1df733732339f184206bcfd03e6c82c26417594` — single parent, no merge |
| **Stat** | **3 files changed, 53 insertions(+), 0 deletions(-)** — docs-only, pure addition |
| **Push** | `git push origin main` -> `b1df733..79b1698  main -> main` — **normal fast-forward, no force** |
| **Remote verified** | local `HEAD` == `origin/main` == `git ls-remote origin refs/heads/main` == `79b1698...` |
| **Relation** | **ahead 0 / behind 0**; `origin/main..HEAD` = 0, `HEAD..origin/main` = 0; zero unpushed commits on any branch |

**THE REMOTE WAS RE-READ, NOT ASSUMED.** From `origin/main`: subject, single parent `b1df733...`, 3 paths,
3/53/0, and **zero** production, test, migration, grant, frontend, contracts and continuity paths. The three
committed-basis hashes were re-verified against blobs reachable from `origin/main` — **3/3 OK** — and the
remote content itself was checked: `docs/02` carries the blueprint-not-tracker clarification, `docs/06` carries
**both** supersession anchors, and the master document carries the Dynamics-family distinction, the SAP and
Oracle **NOT IMPLEMENTED** notes and the ingest TARGET-vs-CURRENT separation.

**Zero deletions.** No historical checkpoint was rewritten anywhere; the two `docs/06` checkpoints were
anchored, not edited.

### Current truth, now remote *(HISTORICAL — as of `79b1698`; Item 12 has since closed)*

**Item 10 DONE + PUSHED · Item 11 DONE + CLOSED · source-of-truth alignment DONE + PUSHED · Item 12 NEXT —
NOT STARTED.** Real development at Flyway **V040**, **APPLIED + FROZEN FOREVER**, SHA
`b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`, checksum `1477635714`; **V041 ABSENT**
on disk and in history. No database operation was performed.

**Production connector adapters: 2.**

| Connector | State |
|---|---|
| **Odoo** (`odoo`) | **DELIVERED** |
| **Microsoft Dynamics 365 Business Central** (`dynamics365_business_central`) | **DELIVERED** |
| Dynamics 365 Finance | **NOT IMPLEMENTED** |
| Dynamics 365 Supply Chain Management | **NOT IMPLEMENTED** |
| Dynamics 365 Sales / Dataverse | **NOT IMPLEMENTED** |
| SAP | **NOT IMPLEMENTED** |
| Oracle ERP Cloud | **NOT IMPLEMENTED** |

**Business Central dedicated UI: NO** (generic connector experience; the frontend adapter registry holds one
key, `odoo`). **Business Central real-development instance: ABSENT** (the `connectors` table holds one row,
`odoo`).

**Add Connector control: USER-OBSERVED DISABLED — NOT independently reproduced, reason UNKNOWN.** The local
stack was never started during this work, so no UI was opened. **Item 12 audit evidence only.**

**`orqentra-ingest` authentication: NOT IMPLEMENTED — HIGH-PRIORITY Item 12 security / tenant-isolation
debt.** Re-verified from production source before the push: no `APP_GUARD` and no middleware, the only global
pipe is a `ValidationPipe`, zero guard/Passport/Bearer/ApiKey matches in the service source,
`organization_id` and `connector_id` arrive from the request body, and no connector-to-organization binding
check exists or can — the service has no datastore access and no database driver.

**Item 12 implementation: NOT STARTED.** No phase invented, no connector selected, no ingest-auth mechanism
selected. **Local application stack: STOPPED** (ports 5000 / 3101 / 5174 free, Docker up).

**Next: ITEM 12 FIRST-SLICE AUDIT.**

<!-- superseded local-commit record follows -->
### SOURCE-OF-TRUTH ALIGNMENT — COMMITTED LOCALLY, NOT PUSHED *(SUPERSEDED — pushed, see above)*

| | |
|---|---|
| **Commit** | `79b16985dd596c0b7c35b11e6a98e71f08440c6d` (`79b1698`) |
| **Subject** | `docs: align post-item-11 source truth` |
| **Parent** | `b1df733732339f184206bcfd03e6c82c26417594` — single parent, no merge |
| **Stat** | **3 files changed, 53 insertions(+), 0 deletions(-)** — docs-only, pure addition |
| **Tracked paths** | `docs/02_BUILD_ORDER.md` (+9), `docs/06_CONNECTOR_FRAMEWORK.md` (+15), `docs/Orqentra_Master_Documentation.md` (+29) |
| **Chain** | `origin/main..HEAD` = exactly **1** commit; **ahead 1 / behind 0** |
| **Push** | **NOT PUSHED.** `origin/main` and `git ls-remote` both still `b1df733…` after the commit |

**ZERO DELETIONS.** No historical checkpoint, dated migration statement or past test total was rewritten;
the two `docs/06` checkpoints were **anchored**, not edited. The three-file SHA-256 fence held pre-stage,
in the **index**, and from the **committed blobs** — identical every time; all three are pure LF, so
worktree, index and committed content coincide.

| | |
|---|---|
| `docs/06_CONNECTOR_FRAMEWORK.md` | `15c77e6e51936594576d3a0e6e5940c05163d8a3154d1d149fca6630969bcf11` |
| `docs/02_BUILD_ORDER.md` | `d214f2f52c5af3258cc6b6d61b886be9875aa26f128523f4fb9494cbf9dc86a6` |
| `docs/Orqentra_Master_Documentation.md` | `5b5bda472b4dfeaf78b32b439b08897df6251601bff29d5d12e4b3e6e44654df` |

**Zero production, test, migration, grant, frontend, contracts and continuity paths. No database write.**

### Current truth as committed *(HISTORICAL — superseded)*

**Item 10 DONE + PUSHED · Item 11 DONE + CLOSED · Item 12 NEXT — NOT STARTED.** Current migration **V040**,
**APPLIED + FROZEN FOREVER**, SHA `b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`,
checksum `1477635714`; **V041 ABSENT**.

**Production connector adapters: 2.**

| Connector | State |
|---|---|
| **Odoo** (`odoo`) | **DELIVERED** |
| **Microsoft Dynamics 365 Business Central** (`dynamics365_business_central`) | **DELIVERED** |
| Dynamics 365 Finance | **NOT IMPLEMENTED** |
| Dynamics 365 Supply Chain Management | **NOT IMPLEMENTED** |
| Dynamics 365 Sales / Dataverse | **NOT IMPLEMENTED** |
| SAP | **NOT IMPLEMENTED** |
| Oracle ERP Cloud | **NOT IMPLEMENTED** |

**Business Central dedicated UI: NO** — it uses the generic connector experience; the frontend adapter
registry holds exactly one key, `odoo`. **Business Central real-development instance: ABSENT** — the
`connectors` table holds one row, `odoo`.

**Observed "Add Connector" UI state: USER-OBSERVED DISABLED.** **Not independently reproduced** in this
docs-only slice — the local stack is stopped and was not started, so no UI was opened. **Carry forward to
the Item 12 audit**; no inference drawn about the cause.

**`orqentra-ingest` authentication: NOT IMPLEMENTED — HIGH-PRIORITY Item 12 security / tenant-isolation
debt.** Verified independently from production code for this commit: no `APP_GUARD` and no middleware, the
only global pipe is a `ValidationPipe`, zero `UseGuards`/`canActivate`/`Passport`/`Bearer`/`ApiKey` in the
service source, `organization_id` and `connector_id` arrive from the request body, and no
connector-to-organization binding check exists or can — the service has no datastore access and no database
driver. The master document now separates that **TARGET** responsibility from the **CURRENT** gap.

**Item 12 implementation: NOT STARTED.** No phase invented, no connector selected, no ingest-auth mechanism
selected. **Local application stack: STOPPED** (ports 5000 / 3101 / 5174 free, Docker up).

*(superseded)* **Next: SOURCE-OF-TRUTH ALIGNMENT IMMUTABLE PRE-PUSH REVIEW.**

*(superseded)* **Next: ITEM 11 / O6 — FINAL VERIFICATION +
DOCS CLOSEOUT AUDIT** (verification and documentation only, no new functionality).

---

### ITEM 12 / INGEST AUTH — S1a — DONE + PUSHED, REMOTE VERIFIED THREE WAYS *(HISTORICAL checkpoint record, 2026-09-28 — Item 12 has since closed; see CURRENT LEDGER at the end of this file)*

| | |
|---|---|
| **Commit** | `1b74188cb030ab1eff9f646c26f1273dd76cdecf` (`1b74188`) |
| **Subject** | `feat: add IAM service token issuance` |
| **Parent** | `79b16985dd596c0b7c35b11e6a98e71f08440c6d` — single parent, no merge |
| **Stat** | **31 files changed, 2935 insertions(+), 51 deletions(-)** — 22 modified, 9 added, 0 deleted, 0 renamed |
| **Push** | `1b74188…:refs/heads/main` -> `79b1698..1b74188` — **normal fast-forward, no force, no tags, no other ref** |
| **Remote verified** | local `HEAD` == `origin/main` == `git ls-remote origin refs/heads/main` == `1b74188…` |
| **Relation** | **ahead 0 / behind 0**; the push added exactly one commit whose remote parent is `79b1698` |
| **Blob fence** | **31 / 31 committed blobs** matched the approved SHA-256 fence, hashed byte-safely via `git cat-file blob HEAD:<path>` |

**ITEM 12: IN PROGRESS. S1a: DONE + PUSHED. S1b: NOT STARTED.** Item 12 is **not** complete.

> **SUPERSEDED — this is the S1a checkpoint, true when written.** S1b has since landed as
> `f34bad0 security: enforce API token resource isolation` (pushed). Everything below that says the API
> does not yet validate `aud`/`token_use`, or that S1b is the next slice, describes the state BEFORE
> that commit. The current state is the **S1b checkpoint at the end of this file**. Item 12 remains
> IN PROGRESS; **S2 is now the next slice**.

#### What landed — human tokens

Every human access token now carries **`aud: ["orqentra-api", "orqentra-iam"]`** and
**`token_use: "user"`**. Both are set at `AuthService.issueAccessToken`, the single `jwtService.sign` call
in the service, so **login, MFA verify and refresh converge on one minting path** — there is no second
human claim builder. The audience is passed in the **per-call** sign options, deliberately not in
`JwtModule.signOptions`, so the service-principal path cannot inherit it. The issuer stays universal.

Both audiences are named because both are genuine resource servers for the same session: `orqentra-api`
serves the product, `orqentra-iam` serves the user's own account-security surface (logout plus the five MFA
self-service routes). This does **not** isolate the API from IAM for human tokens; the isolation it
delivers is **human vs service**.

#### What landed — IAM validation

IAM's protected human routes now require **`aud` to contain `orqentra-iam`** and **`token_use` to equal
exactly `user`**. Both are enforced during **authentication** — the audience by passport-jwt, `token_use`
inside `validate()` — before any guard, interceptor or authorization rule. A wrong or missing audience, and
a wrong, missing or case-variant `token_use`, are **401**, never a later 403. There is no compatibility
path: a token minted before this change carries neither claim and is rejected, with automatic recovery via
the cookie-authenticated refresh route.

The validator's input is typed as genuinely untrusted (`Readonly<Record<string, unknown>>`, local and
unexported), because `jsonwebtoken` establishes only signature, algorithm, `iss`, `aud` and numeric
`exp`/`nbf` — never `sub`, `org`, `role` or any custom claim.

#### What landed — service-token capability

IAM now contains a **conditional** `POST /v1/auth/service-token` taking exactly **`clientId`**,
**`clientSecret`** and **`organizationId`**. A body carrying `audience`, `scope`, `role` or `connectorId`
is **rejected with 400**, not silently stripped.

| | |
|---|---|
| No principal configured | route **unmapped — ordinary 404**; the controller never enters module metadata |
| Partial configuration | **boot refusal** — the process exits before it listens |
| Stored credential | **Argon2id verifier only**; no plaintext principal secret is stored anywhere |
| Service token | RS256 · `aud` **`orqentra-ingest`** · `token_use` **`service`** · `scope` **`events:publish`** · `org` = requested `organizationId` · `sub`, `iss`, `jti`, `iat`, `exp` |
| TTL | default **300 s**, minimum **120**, maximum **900** |
| Forbidden claims | **`role`, `platform_role`, `amr` — absent, and unexpressible by the payload type** |
| Not involved | no refresh credential, no session row, no user/membership lookup, **no connector lookup** |

**Service-principal authority is platform-wide, structurally.** It may mint for any organization and is
**not** scoped to an allowlist. That is deliberate and accepted; no per-tenant principal restriction exists.

**Rate limiting.** Failed authentication is counted per **`clientId` + socket IP**, failure-only. Issuance
is counted per **`clientId` + `organizationId`**, charged **only after** the principal authenticates, so an
unauthenticated caller cannot spend a tenant's allowance. **No global client-only issuance ceiling** — with
one principal that would be a cross-tenant denial. Redis unavailable **fails closed (503)**.
`X-Forwarded-For` is not trusted for this identity.

#### THE ACTIVATION GATE — read before deploying or configuring anything

**`orqentra-api` still does NOT validate `aud` or `token_use`.** Before S1b, a correctly signed IAM service
token **could technically authenticate to the API**, whose fallback authorization policy admits any
authenticated principal. **Do not state or assume that the current API rejects service tokens.**

> **NO LONGER CURRENT (S1b, `f34bad0`).** The API now rejects both a wrong resource audience and a
> wrong principal class during authentication. The DEPLOYMENT rule immediately below is unchanged and
> still binding: code in Git is not a deployed environment.

> **SAFE DEPLOYMENT RULE: the service-principal configuration MUST REMAIN ABSENT in every deployed
> environment until S1b API `aud` + `token_use` enforcement is deployed AND verified in that same
> environment.** The capability may exist in code; the principal stays unconfigured and the issuing route
> stays 404.

**The human-token soak is a different, weaker rule and does not satisfy this gate.** Deploying IAM claim
changes first and waiting at least one human access-token lifetime (`JWT_EXPIRES_IN`, default 900 s) before
API enforcement avoids a recoverable 401 burst from old tokens. **Elapsed time alone never authorizes
service-principal activation** — only verified S1b enforcement does.

#### S4 boundary — do not pull it forward

**No production `orqentra-api` -> `orqentra-iam` service-token acquisition client exists.** S1a added no IAM
URL, no token cache and no acquisition helper anywhere in `orqentra-api`; its production diff is zero. That
runtime edge begins only with the later dispatcher/token-acquisition work (**S4**). Do not fold S4 into
S1b, and do not add dead IAM configuration in anticipation.

#### S1b — the approved next slice, not yet started *(SUPERSEDED — S1b landed as `f34bad0`)*

**S1b is API enforcement only.** Expected primary production file:
`services/orqentra-api/src/OrqentraApi/OrqentraApiServiceRegistration.cs`.

Target behaviour: `ValidateAudience = true` with `ValidAudience = orqentra-api`, plus authentication-stage
rejection when `token_use` is not exactly `user`. Wrong resource audience -> **401**; service token ->
**401**; missing `token_use` -> **401**. **Do not silently expand S1b into ingest authentication or token
acquisition.**

**Deployment order:** (1) S1a IAM behaviour is landed. (2) The service principal stays **unconfigured**.
(3) Observe the human-token soak where operationally required. (4) Implement and deploy S1b. (5) Verify S1b
in the target environment. (6) **Only then** may service-principal configuration be provisioned. (7) It may
remain absent until S4 actually needs it.

#### Preserved frozen designs for later ingest slices — no implementation here

**Dispatcher delivery certainty stays frozen.** Exact **202** -> `Accepted` + `Acknowledged`. Every non-202
-> **`PossiblyDelivered`**, and that includes future ingest **401 / 403 / 503**. `DefinitelyNotSent` remains
reserved for structural proof that nothing was transmitted, and **must not widen** merely because ingest
claims it did not publish. Odoo Sync retains its claim on a non-202.

**Ingest RLS design stays frozen**, on the same leased PostgreSQL connection:

```
BEGIN
set_config('app.current_organization_id', <authenticated org>, true)   -- transaction-local
<tenant-scoped connector SELECT>
COMMIT / ROLLBACK        -- either clears the context
```

Transaction-local context only; **no session-scoped tenant context in ingest**. The binding predicate
eventually includes the connector id, `enabled = true` and `source_system`, and the RLS organization comes
from the **authenticated claim, never the request body**. A pool-leak proof remains mandatory.

#### Database, migration and connector truth — unchanged by S1a *(HISTORICAL — real development is now at V041, applied 2026-09-30)*

**V040 remains the latest applied and frozen migration**, SHA-256
`b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`. **V041 is ABSENT.** S1a added **no
migration, no grant script and no database role** — `orqentra_ingest` does not exist yet, and no database
operation was performed in the commit or push passes.

Production connector adapters remain **two**: **Odoo** (reference connector, Item 11 **CLOSED**) and
**Microsoft Dynamics 365 Business Central** (production adapter with Test / Discovery / Sync / Incremental;
**no Backfill execution, no Scheduler execution**). The framework remains ready for additional connectors.
The **Add Connector frontend workflow remains absent/disabled** and is **not** an S1b blocker.

**The remaining Item 12 connector suites — ERP, collaboration, IT and industrial — are still Item 12 work**,
together with downstream enforcement. None is out of scope, and none has started.

#### Known debt carried forward — recorded, deliberately NOT fixed

1. **Human JWT body claims are validated by truthiness, not primitive shape.** `sub`, `org` and `role` are
   checked only for truthiness, so a correctly signed body carrying a truthy malformed value passes. This
   **predates S1a**; S1a added audience and `token_use` validation and did **not** worsen it. Tightening it
   would change which tokens authenticate and needs its own authorization.
2. **`JWT_EXPIRES_IN` raw-string coercion hazard.** `ConfigService` returns the raw environment string and
   jsonwebtoken would read `"900"` as **milliseconds**. Harmless today because no launcher sets it, so the
   numeric default applies. **S1a's service-token TTL does not depend on it** — it has its own numeric
   parsing and range validation.
3. **A duplicate pre-existing `ARGON2_OPTIONS`** remains in `mfa/recovery-code.service.ts` with identical
   values. S1a reduced copies from three to two but did not remove that historical one.
4. **IAM lint remains unrunnable** — eslint is undeclared, uninstalled and unconfigured in this repository.
   **Do not report lint as PASS.**

#### S1a verification evidence

| Gate | Result |
|---|---|
| Full IAM unit suite | **563 total / 422 passed / 0 failed / 141 infra-gated skipped** |
| Disposable integration (7 suites) | **141 / 141 passed**, development database verified untouched |
| Focused after the strict-type work | **160 / 160 passed** |
| IAM build · shared-auth build | **PASS · PASS** |
| `tsc --noEmit` over src + test | **CLEAN** |
| Mutation probes | required security mutations **DETECTED**, each compiling, each restored byte-exact |
| Post-commit blob fence | **31 / 31** committed blobs matched |
| Push | **normal one-commit fast-forward** |
| Lint | **PRE-EXISTING NOT RUNNABLE** — not reported as passing |

**Local application stack: STOPPED** (ports 5000 / 3101 / 5174 free; Docker infrastructure may remain up).
Real development database unchanged.

**Next: ITEM 12 / INGEST AUTH — S2 PRE-IMPLEMENTATION AUDIT.**

---

## ITEM 12 / INGEST AUTH — S1b: API RESOURCE + PRINCIPAL-CLASS ENFORCEMENT — DONE AND PUSHED *(HISTORICAL checkpoint record, 2026-09-28 — Item 12 has since closed; see CURRENT LEDGER at the end of this file)*

| | |
|---|---|
| **Commit** | `f34bad0a6c57a9e3e4a377fe7b3a32a293f89273 security: enforce API token resource isolation` |
| **Parent** | `1b74188cb030ab1eff9f646c26f1273dd76cdecf` — one parent, no merge |
| **Stat** | **8 files changed, 815 insertions(+), 40 deletions(-)** — 7 modified, 1 added, 0 deleted, 0 renamed |
| **Push** | `f34bad0a…:refs/heads/main` -> `1b74188..f34bad0` — **normal fast-forward, no force, no tags, no other ref** |
| **Remote verified** | local `HEAD` == `origin/main` == `git ls-remote origin refs/heads/main` == `f34bad0a…`, ahead 0 / behind 0 |
| **Blob fence** | **8 / 8 committed blobs** matched the approved SHA-256 fence, hashed byte-safely via `git cat-file blob HEAD:<path>` |

> **SUPERSEDED / HISTORICAL (reconciled through functional baseline `ec07849`):** Every Item 12 slice S2 → S6 has landed and Item 12 is DONE + CLOSED (`9fa1b80`). See **CURRENT ROADMAP POSITION** at the top and **CURRENT LEDGER** at the end of this file.

**ITEM 12: IN PROGRESS. S1a: DONE + PUSHED. S1b: DONE + PUSHED. S2: NEXT — NOT STARTED.** Item 12 is
**not** complete. S1 (the IAM issuance + API audience/principal-class foundation) is now
**repository-complete**; that is a statement about Git, not about any environment.

### What S1 delivered, end to end

**S1a (`1b74188`) — issuance.** Human access tokens carry `aud: ["orqentra-api", "orqentra-iam"]` and
`token_use: "user"`. IAM requires `orqentra-iam` among the audiences and `token_use = user` on its own
protected routes. A conditional `POST /v1/auth/service-token` mints service tokens with
`aud: orqentra-ingest`, `token_use: "service"`, `scope: events:publish` — registered only when a service
principal is configured, so with none configured the route is unmapped and answers an ordinary 404.

**S1b (`f34bad0`) — enforcement at the API.** `orqentra-api` accepts exactly one resource identity,
`orqentra-api`, and exactly one principal class, `token_use = user`. Wrong or missing audience → **401**.
Wrong, missing or duplicated `token_use` → **401**. A service/ingest token → **401** at the API. Both
rejections happen during **authentication**, never authorization, so such a token never becomes an
authenticated principal and cannot reach the fallback policy, the organization context middleware or any
handler. **There is no compatibility bypass**: a pre-S1a token carrying neither claim is rejected, not
grandfathered.

### The final audience contract — carry this forward, not the earlier simpler design

`ValidateAudience = true` and `ValidAudience = orqentra-api` remain as declarative configuration, but the
**load-bearing** mechanism is a custom `TokenValidationParameters.AudienceValidator` using
`StringComparison.Ordinal` exact membership. It is invoked regardless of the `ValidateAudience` flag —
measured, not assumed — so anyone reasoning about or mutating this boundary must target the validator.
`IgnoreTrailingSlashWhenValidatingAudience = false` is also set as declarative defence in depth.

Near misses are rejected: `orqentra-api/` (which the library default would have **accepted**, because it
treats a single trailing slash as insignificant), case variants, and leading or trailing whitespace. A human
token naming both `orqentra-api` and `orqentra-iam` is accepted on membership of the array.

**The audience failure is log-safe.** The default validator builds its rejection out of the caller's own
`aud` value and `JwtBearerHandler` logs it, which would let an unauthenticated caller write text of their
choosing into this service's authentication log. The custom validator instead **throws** its own
`SecurityTokenInvalidAudienceException` with the fixed message `Token is not valid for this resource.`,
leaves `InvalidAudience` unset, and throws rather than returning `false` so the library cannot re-raise with
the serialised audience list. `IncludeErrorDetails = false` closes the client half. A rejected audience
therefore reaches **neither** the API authentication logs, **nor** the response body, **nor**
`WWW-Authenticate`.

### The token_use contract

The API requires exactly **one** raw `token_use` claim (raw because `MapInboundClaims = false`) with the
exact ordinal value `user`. Missing → 401. `service` → 401. Case variants → 401. Duplicate `user`/`user`
→ 401. Duplicate `user`/`service` → 401. An array claim materialises as one claim per element, so reading
only the first would authenticate a machine credential as a human; `FindAll` plus an exactly-one check is
what prevents that. All of this happens during authentication, not authorization.

### S1b evidence

`IamTokenContractTests` **16/16** · `CrossResourceTokenIsolationTests` **36/36** ·
`AnonymousTenantAccessTests` **37/37** · `AuthBypassRemovedTests` **10/10** · focused Auth filter
**222/222** · Auth namespace **99/99** · full API **3807 total / 3769 passed / 0 failed / 38 skipped**,
all 38 Vault-gated and **0 RLS-gated**, under the restricted harness role `orqentra_api`
(`rolsuper=false`, `rolbypassrls=false`) against the disposable database at V040. Solution build PASS.
Lint **unavailable / N/A — not PASS**. OpenAPI parse PASS. Structural contract test **32/32**.
**Q1–Q12 semantic mutations: all DETECTED, all restored byte-exact.** Committed blob fence **8/8**. Push:
one normal fast-forward.

### THE SERVICE-PRINCIPAL ACTIVATION GATE IS STILL ACTIVE *(SUPERSEDED — the service principal was configured by the S5 real-development cutover, 2026-09-29)*

**Pushing S1b to Git does not prove it is deployed anywhere.** The service-principal configuration MUST
REMAIN ABSENT in an environment until S1b is **DEPLOYED** *and* **VERIFIED** in that same environment.
Only then may it be provisioned — and it may reasonably stay absent until S4 actually needs it. Current
verified state: **service principal UNCONFIGURED**. Do not write that the S1b push authorises activation.

**The human-token soak is a separate, environment-level concern** and is not satisfied by anything in this
repository: roll out the S1a IAM token format first, then — where operationally needed — allow at least one
existing access-token lifetime (default 900 s) to pass, then enable S1b enforcement. It is not a repository
wait, not a unit test, and it does **not** authorise service-principal activation.

### Carried debt — unchanged by S1b

**A.** IAM human JWT `sub`/`org`/`role` still use historical truthiness-oriented validation rather than
strict primitive validation. Pre-existing; not worsened by S1.
**B.** `JWT_EXPIRES_IN` raw string / `jsonwebtoken` milliseconds hazard. Current launchers do not set it;
service-token TTL is independent.
**C.** A duplicate historical `ARGON2_OPTIONS` remains in the IAM recovery-code service.
**D.** IAM lint remains unavailable / unrunnable.
**E.** API framework **wrong-issuer** and **lifetime** failures were observed during S1b verification to put
token-derived values into SERVER LOG messages (`IDX10205` / `IDX10223` families). This is pre-existing, was
**not** introduced or worsened by S1b, and is **NOT fixed** by it. `IncludeErrorDetails = false` prevents
those exception details reaching the client challenge, and the S1b **audience** path itself is log-safe.
Do not treat E as harmless merely because the values are not credentials.

### S2 — the next slice, not started *(SUPERSEDED — S2 landed as `b1d402c`)*

**Next task: `ITEM 12 / INGEST AUTH — S2 PRE-IMPLEMENTATION AUDIT`.**

S2 delivers a restricted PostgreSQL runtime role, **`orqentra_ingest`**, plus operator-managed grants, so a
least-privilege connector-binding read path exists *before* any ingest code consumes it. **S2 is not ingest
authentication, not dispatcher token acquisition, and not S4.**

**Role ownership is frozen.** Role creation is a **PRIVILEGED OPERATOR, OUT-OF-BAND** action — never
Flyway, never application startup, never the grant script itself. That is the discipline already followed
for `orqentra_api`, `orqentra_iam`, `orqentra_auth` and `orqentra_migrator`. Current truth: the
**`orqentra_ingest` role is NOT CREATED**.

**Privilege ceiling is frozen** — and is deliberately narrower than `orqentra_api`:

| | |
|---|---|
| Role attributes | `LOGIN`, `NOSUPERUSER`, `NOCREATEDB`, `NOCREATEROLE`, `NOREPLICATION`, `NOBYPASSRLS` |
| Database | `CONNECT` on the application database |
| Schema | `USAGE` on `public` |
| Tables | `SELECT` on `connectors` **only** |
| Explicitly none | `INSERT`, `UPDATE`, `DELETE`, `TRUNCATE`, sequence privileges, any other tenant table, audit writes |

Do not broaden this in continuity prose.

**Grants are not Flyway migrations.** The expected S2 repository surface is operator tooling / infra grant
handling following the existing API and IAM grant-script pattern. **No V041. No schema migration.** The S2
pre-implementation audit must derive the exact file path from repository truth rather than inventing one.

**S2 must prove before acceptance**, on a **disposable** database: role posture (`session_user` /
`current_user` as appropriate, `NOSUPERUSER`, `NOBYPASSRLS`, `NOCREATEDB`, `NOCREATEROLE`,
`NOREPLICATION`), `CONNECT` only where intended, `USAGE` on `public`, `SELECT connectors` succeeding under
tenant context, cross-tenant RLS isolation, no-context failing closed, `INSERT`/`UPDATE`/`DELETE`/`TRUNCATE`
denied, other tenant-table `SELECT` denied, audit writes denied, sequence privileges absent, and pool /
context safety as applicable to the harness. **Do not mutate the real development database during the S2
audit**, and do not imply that continuity alignment authorises role creation. Real-development mutation is
limited to the separately authorised operator role/grant action at S2's accepted cutover step.

### Later slices — preserved, not started *(SUPERSEDED — S3a `7b1e60c`, S3b `dd93bd0`, S4 `f941b3a`, S5a `74f2030`, S5b `a92e7f7`, cutover 2026-09-29, `93f9b8b`, S6 `9fa1b80`)*

**S3 — ingest verifier + connector binding, built UNMOUNTED.** No feature flag, no shadow bypass, no
dual-accept mode. Binding uses the authenticated org identity: the body's organization is compared against
the authenticated org *before* any database work, and the connector query ultimately verifies connector id,
`enabled = true` and `source_system`, with RLS supplying organization scope from the authenticated claim.

**Frozen ingest RLS connection design.** Same leased pg connection: `BEGIN` →
`set_config('app.current_organization_id', authenticated_org, true)` → tenant-scoped `SELECT` →
`COMMIT`/`ROLLBACK`. Transaction-local context only, never session-scoped. Pool-reuse A→B and
rollback-clears-context proofs remain mandatory.

**S4 — the first production `orqentra-api` → `orqentra-iam` token-acquisition edge.** S1, S2 and S3 add no
IAM URL, no token cache, no client-secret loader, no acquisition helper and no `Authorization` injection
into ingest requests. S4 later proves per-org cache isolation, single-flight refresh, IAM-down behaviour,
and token-acquisition order relative to connector claims.

**S5 — mount the ingest verifier, fail-closed cutover.** Dispatch certainty stays frozen: exactly `202`
means Acknowledged; **every** non-202 — including `401`, `403` and `503` — is PossiblyDelivered.
`DefinitelyNotSent` remains reserved for structural/local proof that nothing was transmitted. Never infer
"not transmitted" from an HTTP status. Odoo Sync retains its claim on a non-202. No new retry loop, and no
release-on-auth-failure path.

**S6 — docs and ingest-security closeout.**

**Item 12 scope beyond ingest security is unchanged:** the ERP, collaboration, IT-infrastructure and
industrial connector suites remain **Item 12** work. S2 is simply the next sequencing slice within it.

---

## CURRENT LEDGER — Item 12 closeout, Platform Pipeline Hardening and the event-type workstream

*First reconciled at `ec07849`; now current through the event-type declaration repair implementation. This section is the current
record for everything after the S1b checkpoint above; the S1a/S1b/S2 records above are dated history. The
documentation-reconciliation commit that added this section is documentation-only and does not move the
functional baseline. Detailed evidence lives in the tracked `docs/06_CONNECTOR_FRAMEWORK.md`.*

### Item 12 — authenticated ingest — DONE + CLOSED *(migration statements below are HISTORICAL — real development is now at V041)*

| Slice | Commit | Delivered |
|---|---|---|
| S1a | `1b74188` | IAM service-token issuance; human JWT audience + `token_use` |
| S1b | `f34bad0` | API exact audience + `token_use=user` enforcement |
| S2 | `b1d402c` | `orqentra_ingest` least-privilege grant script (`CONNECT`, `USAGE` on `public`, `SELECT` on `connectors` only; no migration) |
| S3a | `7b1e60c` | ingest service-token verifier |
| S3b | `dd93bd0` | ingest connector binding under `orqentra_ingest` + RLS; token/body organization equality |
| S4 | `f941b3a` | API → IAM service-token acquisition (caching provider) |
| S5a | `74f2030` | authenticated ingest boundary enforced; API dispatch sends `Authorization: Bearer` |
| S5b | `a92e7f7` | real-development cutover tooling |
| S5 cutover | — | **runtime-only**, real development, 2026-09-29 (no commit): `orqentra_ingest` provisioned, service principal configured, anonymous `POST /v1/events` answers 401 |
| post-cutover | `93f9b8b` | cutover state-check hardening |
| S6 | `9fa1b80` | docs/closeout; phase-aware disposable harnesses; no functional code |

Item 12 added **no migration**: V040 remains the frozen head, V041 absent. The authoritative closeout is
docs/06 → "Item 12 — FINAL CLOSEOUT (S6)". The S6 closeout opened no next numbered phase.

### Platform Pipeline Hardening — delivered (descriptive owner, not a numbered phase)

| Commit | Delivered |
|---|---|
| `debfa97` | validate delivery integrity |
| `8b58775` | store delivery integrity |
| `9af2b42` | classify canonical event-type carrier (`_source_event_type`, not `source_raw`) |
| `b885824` | five-header Kafka producer alignment |
| `166cb55` | request-id hygiene (one canonical id per connector operation, canonicalized by ingest) |
| `3a7dff4` | validate raw-ingress envelope verification |
| `017b542` | canonical pipeline DLQ record (`contracts/pipeline-dlq-record.schema.json`) — validate |
| `185295b` | resolve validated-topic envelope verification + DLQ branch |
| `3ec26eb` | classify resolved-topic envelope verification + DLQ branch |
| `948d2bf` | enrich classified-topic envelope verification + DLQ branch |

**The distinction that matters:** structural/envelope validation (five headers, header/body
`organization_id` authority) and canonical terminal-refusal DLQ behaviour are **delivered** across
validate, resolve, classify and enrich. The **connector-declaration lookup and runtime rejection of an
undeclared `_source_event_type` are NOT LIVE**: the validate and classify contract lookups are still
permissive placeholders.

### Event-type workstream

| Commit | Delivered |
|---|---|
| `fbfdfd8` | adapter declarable event-type catalogs (`OdooEventTypes`, `BusinessCentralEventTypes`) and truthful registration (Slice 1) |
| `cecb0e2` | repository fixture/harness declaration alignment (18 paths; two adapterless fixtures deliberately excluded as future `UNKNOWN_ADAPTER` cases) |
| `ec07849` | read-only event-type declaration preflight tool `tools/OrqentraEventTypeDeclarationPreflight/` (`--org` tenant mode under RLS, `fleet` operator mode, explicit READ ONLY transactions, counts-and-status output, exit `0`/`1`/`2`) and a permanent fixture-declaration gate |
| `fix: repair event type declaration seed state` | event-type declaration repair: `tools/OrqentraEventTypeDeclarationRepair` (dry-run default, `repair --yes`, restricted `orqentra_api` identity only, expected-state fence on discovery snapshot / configuration revision / declaration hash, one-column CAS write, audited) and data-only `V041__event_type_declaration_seed_repair.sql` (owns the untouched V018 seed only) — **current functional implementation baseline** (`0523356`); applied to real development on 2026-09-30 (see Frontier) |

### Frontier

1. **Documentation reconciliation** — DONE (`5cd03bf`, documentation-only); both authority files are tracked.
2. **Real-data fleet preflight** — DONE (separately authorized, 2026-09-30): exit `1`, one row `LEGACY_EMPTY`
   — the live Odoo connector `a1b2c3d4-…` in organization `…0001`, declaring `'[]'` (the V018 seed value).
3. **Repair design audit** — DONE (read-only): the live connector's current discovery snapshot selects 14
   adapter-backed models, whose complete branch vocabulary is 24 event types; an untouched seed on a fresh
   database falls back to `sale.order` only (3 types). Two coordinated pieces: an operator tool for the live
   row, a data-only V041 for rebuilds.
4. **Repair implementation** — DONE and PUSHED (`0523356`, the current functional implementation baseline):
   `tools/OrqentraEventTypeDeclarationRepair` and `V041__event_type_declaration_seed_repair.sql`, with
   permanent unit, RLS and migration tests. See docs/06 → "Event-type declaration repair — operator tool and V041".
5. **Live repair dry run** — DONE (separately authorized, 2026-09-30, read-only): state unchanged since the
   design audit; every fence matched; `ELIGIBLE`.
6. **Live declaration repair** — DONE (separately authorized, 2026-09-30; runtime-only, no commit): the tool ran
   `repair --yes` once as the restricted `orqentra_api` identity. Exactly one row changed
   (`event_type_definitions`, plus the trigger-maintained `updated_at`); one atomic
   `connector.event_type_definitions.repaired` audit row. The live Odoo connector now declares the 24 approved
   types — `VALID`, SHA-256 `b6e74a7a66cc69565d71d2b325ab3124ca840fd0d9cf4a1ed474008a3651f126` — with snapshot
   `b7b42c92-2ba8-4b48-8ccb-a5f562adee6b`, configuration revision 1 = verified revision 1, `GenericActive`.
7. **V041 real-development application** — DONE (separately authorized, 2026-09-30; runtime-only, no commit):
   Flyway V040 -> V041 through the repository path (fresh `pg_dump` first), checksum `2139402412`, installed
   rank 19. V041 took its already-repaired no-op path: the live row's full fingerprint
   (`6200847e20fc4dfc36a0fb6c1bb81d24`) and every schema / grant / role / RLS fingerprint were identical before
   and after. **Real development's migration head is V041.**
8. **Post-repair real-data fleet preflight** — DONE / **PASS** (separately authorized, 2026-09-30; read-only,
   runtime-only, no commit): the committed Release `tools/OrqentraEventTypeDeclarationPreflight` ran `fleet`
   exactly once as the operator identity (session default read only + the tool's own `READ ONLY`
   transaction). **Exit `0`; rows `1`; `VALID=1`, `LEGACY_EMPTY=0`, `LEGACY_UNKNOWN=0`,
   `LEGACY_MISSING_REQUIRED=0`, `MALFORMED=0`, `UNKNOWN_ADAPTER=0`.** The only row is the live Odoo connector
   (24 entries, `VALID`, declaration SHA-256 unchanged `b6e74a7a…f126`). Flyway head V041 and `validate`
   clean before; every connector / history / schema / grant / role / RLS fingerprint identical before and
   after. Recorded at documentation baseline `22ee9ed` → this documentation checkpoint.
9. **Gate:** the runtime event-type **data gate is SATISFIED** by that PASS. Runtime event-type enforcement
   itself is **NOT IMPLEMENTED** (the validate and classify lookups are still permissive placeholders), and
   the PASS does not authorize implementing it.
10. **Runtime event-type enforcement design / implementation plan** — DONE (documentation-only, on
    `46068c0`): enforce **once, at `orqentra-validate`** (connector in the verified organization → stored
    `source_system` → usable declaration → ordinal membership of `payload._source_event_type`), refusing with the
    canonical `CONNECTOR_UNKNOWN_EVENT_TYPE`; database failures throw (no DLQ, no commit); new least-privilege
    role `orqentra_validate` with column-level `SELECT` on `connectors` via an operator grant script — **no V042**;
    no runtime flag, no cache; classify's placeholder to be retired. Full design, decision matrix, test plan and
    slices E1–E7 in docs/06 → "Runtime event-type enforcement — design and implementation plan". Open decisions
    D1–D4 recorded there (all APPROVED with E1 — item 11).
11. **Decisions D1–D4 — APPROVED** with E1: enforce once in validate (classify's placeholder and synonym
    retired later, E4); the enforcement record is the canonical DLQ plus closed logs, with no sync-log write
    grant; the dedicated `orqentra_validate` role with a four-column `SELECT`. **D4 is amended:** implementation
    may proceed, but **E6 (real-development enforcement cutover) is BLOCKED until a discovery-coverage guard, or
    an equivalent enforced declaration-update gate (H1), exists.** A one-time snapshot check is not sufficient.
12. **E1 — VALIDATE CONTRACT-READ DATABASE AUTHORITY — DONE + PUSHED** (`feat: add validate contract read
    authority`, NON-ACTIVATING):
    - the operator script `infra/docker/postgres/operator/orqentra_validate_grants.sql` (fail-closed posture
      guard, normalization, `SELECT (id, organization_id, source_system, event_type_definitions)` on
      `connectors` only, effective-privilege verification, one transaction);
    - 15 permanent guards in `ValidateGrantScriptGuardTests`;
    - `scripts/test-validate-contract-rls-harness.ps1`: a throwaway cluster with 100 executed checks as a direct
      login, plus mutation / probe non-vacuity.

    **The real-development `orqentra_validate` role is NOT PROVISIONED**; no grant, credential, migration or
    service change. V041 stays the head; V042 is absent. See docs/06 → "E1 — validate contract-read database
    authority".
13. **Runtime enforcement — NOT IMPLEMENTED** (at E1). *(Superseded by items 14–15.)*
14. **E2 — VALIDATE CONTRACT LOOKUP + PURE DECISION CORE — DONE + PUSHED, NOT MOUNTED** (`feat: add validate
    event contract core`):
    - `services/orqentra-validate/src/contract/`: `PgConnectorContractLookup` (verified organization + connector
      id; `BEGIN READ ONLY`, transaction-local tenant context, explicit `organization_id` predicate; selects only
      `source_system` and `event_type_definitions`; every database failure throws a fixed error), the strict
      stored-declaration parser (empty or malformed → `Unusable`; "empty = accept all" removed), the
      `payload._source_event_type` carrier reader (no `source_raw` fallback, no normalization) and the pure decision
      core (closed results; precedence connector → source system → declaration usable → carrier / membership);
    - `pg` / `@types/pg` added to validate; no pool, no configuration, no Nest wiring;
    - 212 new unit tests, a permanent import-graph not-mounted guard, and
      `scripts/test-validate-contract-lookup-harness.ps1` (disposable cluster, the committed E1 grant script,
      25 checks, 42 / 42 real-PostgreSQL tests as the direct `orqentra_validate` login), plus mutation probes.

    **The E2 components are NOT MOUNTED; the active validate runtime still uses the permissive placeholder.** No
    real-development role, grant, credential or database access; no Kafka, DLQ or classify change. V041 stays the
    head; V042 is absent. See docs/06 → "E2 — validate contract lookup + pure decision core".
15. **Runtime enforcement — NOT ACTIVE** (at E2). *(Superseded by items 16–17.)*
16. **E3 — MOUNT EVENT-TYPE ENFORCEMENT IN VALIDATE — DONE + PUSHED** (`feat: enforce event type contracts in
    validate`): validate's committed source now REQUIRES its contract database — `POSTGRES_*` configuration with the
    literal `orqentra_validate`, a 5-connection pool (3 s connect / 3 s statement timeout) and a startup posture check
    against the E1 contract, all before the consumer exists, fail closed. The permissive placeholder (`src/connector/`)
    is deleted; `ValidationService` runs the E2 lookup → carrier reader → pure decision after the dedup check;
    refusals are `CONNECTOR_UNKNOWN_EVENT_TYPE` on the canonical DLQ (`event_type_contract` added to validate's closed
    detail vocabulary, `connector_contract`, `body.source_system`), dedup marked only after the DLQ publish; database
    failures THROW (no DLQ, no mark, no commit). Proved by unit tests, a permanent mounted-architecture guard and
    `scripts/test-validate-enforcement-harness.ps1` (disposable PostgreSQL + Kafka + Redis, the production startup
    and `AppModule`). **NOT DEPLOYED:** no real-development role, grant, credential, compose change, rebuild or
    restart; real-development enforcement is NOT ACTIVE. See docs/06 → "E3 — mount event-type enforcement in validate".
17. **NEXT — REQUIRES SEPARATE EXPLICIT AUTHORIZATION:** **E4 — RETIRE CLASSIFY DECLARATION PLACEHOLDER / SYNONYM**.
    Classify placeholder retirement and H1 are NOT DONE; the real-development cutover (E6) remains BLOCKED by the D4
    discovery / declaration coverage dependency (H1). E5 (credential + runtime tooling) must precede any deployment.
18. **E3 VERIFICATION CLOSEOUT — PASS** (documentation-only checkpoint; no executable, test or runtime change).
    The E3 report's sharded API aggregate had 2 failures in `OdooOutboundCompositionTests`, caused by the run's own
    isolation: it replaced service URLs with `http://127.0.0.1:1`, and `OdooProtectedDestinations` stores IP-literal
    hosts in its ADDRESS set while those tests probe `Contains(host, [])` by NAME. Re-run with the URLs isolated as
    unresolvable `.invalid` host NAMES (RFC 6761) and Kafka on a disposable broker: the class 12 / 12, then the full
    `OrqentraApi.Tests` in 16 namespace shards **4298 total / 3879 passed / 0 failed / 419 skipped** — all skips
    infrastructure-gated (338 + 42 real-RLS, 18 D4 Vault, 11 disposable Vault, 10 S5a end-to-end). One shard host hit
    the documented librdkafka crash (WER: `librdkafka.DLL` @ `0x4bfd1`, `0xC0000005`) and was re-run in full. **E3 is
    DONE + PUSHED + VERIFIED** at `f699bfd789293752501fea494cd4eba6b4f0ad18`; it remains NOT DEPLOYED / NOT ACTIVE in
    real development.
19. **E4 — RETIRE CLASSIFY DECLARATION PLACEHOLDER / SYNONYM — DONE + PUSHED** (`refactor: retire classify event
    type contract placeholder`). Classify's permissive `EventTypeContractService` / `ContractModule` (`src/contract/`,
    a lookup that always returned `null` and a "null or empty means declared" check that logged the event type) is
    deleted, with its injection and the never-reachable refusal branch. The classify-only synonym
    `CONNECTOR_UNDECLARED_EVENT_TYPE` and classify's `event_type_contract` detail code are retired from classify's
    vocabulary and its branch of `contracts/pipeline-dlq-record.schema.json` (no other producer existed).
    **Validate is the sole declaration authority in committed source** (`CONNECTOR_UNKNOWN_EVENT_TYPE`). Classify
    still reads `payload._source_event_type` through its one reader, ONLY for rule selection. Guards:
    `declaration-authority.guard.spec.ts` and `test-pipeline-dlq-contract.ps1` (classify checks inverted, 54 / 54).
    Not deployed; real-development enforcement NOT ACTIVE; `orqentra_validate` NOT PROVISIONED; H1 NOT DONE; V042
    absent. See docs/06 → "E4 — retire classify declaration placeholder / synonym".
20. **E5 — VALIDATE CREDENTIAL + RUNTIME TOOLING** was NEXT at E4. *(Superseded by items 21–22.)*
21. **E5 — VALIDATE CREDENTIAL + RUNTIME TOOLING — DONE + PUSHED (tooling only)** (`feat: add validate runtime
    credential tooling`). `scripts/validate-db-credential.ps1` (status / load / provision-role / rotate-password /
    verify-role; literal `orqentra_validate`; DPAPI store outside the repo; an existing role refused, never altered; the
    committed E1 grant script, byte-identical to `HEAD`, the only privilege authority; scram proofs over the container
    network address), the non-auto-merged overlay `infra/docker/docker-compose.validate-db.yml` and
    `scripts/validate-runtime.ps1` (validate / render / snapshot / activate / rollback / status; the secret only in one
    `docker compose` child's environment; contamination and bypass names fail closed; rollback = previous image). Tool
    tests 87 / 87 and 87 / 87; disposable harness 61 / 61 (incl. a genuine pre-E3 image and rollback); 30 / 30
    mutations caught; full API 4298 / 3879 / 0 failed / 419. **Real-development `orqentra_validate`, its credential and
    grants are NOT PROVISIONED; E3/E4 are NOT DEPLOYED; the tools were never run against real development.** V041
    head; V042 absent. See docs/06 → "E5 — validate credential + runtime tooling".
22. **H1 — DISCOVERY / DECLARATION COVERAGE GUARD** was NEXT at E5. *(Superseded by items 23–24.)*
23. **Runtime Event-Type H1 — Discovery / Declaration Coverage Guard — DESIGN DONE** (documentation-only, `docs: plan event type coverage guard`, on E5
    `b3a5eb0`). Audit: Odoo's executed model set follows the LATEST discovery snapshot (recommended ∧ accessible ∩ 19
    adapters; `sale.order` fallback), so a discovery refresh alone changes what a connector can emit; backfill's
    explicit `entities` are honoured as-is; `PUT /connectors/{id}` replaces the declaration with no lock, CAS or audit;
    Business Central is structurally covered (Required = both types). Design: `ProducibleEventTypes(frozen plan) ⊆
    Declared` is checked at EXECUTION ADMISSION before Vault / vendor / run-row work (the authority), plus a locked,
    audited declaration-replacement guard, a discovery coverage report, per-adapter `EmittableEventTypes` tests and a
    fleet coverage preflight. Over-declaration allowed; widen-first expansion; no persisted state — **V042 not
    required**. The live Odoo connector is COVERED (14 models → 24 = 24 declared). Open decisions D-H1-1…D-H1-5.
    Implementation NOT STARTED; real-development enforcement NOT ACTIVE; V041 head. See docs/06 → "Runtime Event-Type H1 — Discovery / Declaration Coverage Guard".
24. **H1a** was NEXT at the H1 design. *(Superseded by items 25–26.)*
25. **H1a — COVERAGE AUTHORITY + PRODUCIBLE-SET CALCULATION — DONE + PUSHED, NOT WIRED** (`feat: add event type
    coverage authority`). The pure `Connectors/Framework/EventTypeCoverage/` authority (strict declaration parsing with
    validate's semantics; `Producible ⊆ Declared`, ordinal; closed results; the D-H1-2 code / 409 and D-H1-5
    configuration-fault classification defined, returned by nothing); Odoo `EmittableEventTypes` on all 19 adapters +
    `OdooProducibleEventTypes.ForFrozenPlan` (audited 14-model plan → exactly the live 24; `sale.order` fallback → 3);
    Business Central `BusinessCentralProducibleEventTypes` (enabled streams; required minimum covers every valid
    combination; stale "every tenant" comments corrected). Code-evolution invariants ACTIVE in CI (behavioural both
    directions, exploratory, source scan). A permanent guard proves nothing in the API or tools uses it yet. D-H1-1…D-H1-5
    APPROVED; D-H1-3 amended: narrowing is blocked while ANY execution can still emit a removed type — lease age alone
    is not enough unless H1c proves expired runs are fenced from publishing. 14 / 14 mutations caught; full API
    4411 total / 3992 passed / 0 failed / 419. No runtime behaviour, database, migration or real-development change; V041 head; V042 absent.
26. **H1b** was NEXT at H1a. *(Superseded by items 27–28.)*
27. **H1b — EXECUTION ADMISSION GUARD — DONE + PUSHED** (`feat: guard connector execution event type coverage`).
    Every emitting run (Odoo sync — manual, legacy route, scheduler; Odoo backfill rebuild / force-republish / dry run
    with explicit entities as supplied; Business Central sync) is coverage-checked by the generic orchestrator AFTER
    eligibility and a read-only plan freeze and BEFORE any Vault, vendor, run-row, claim, cursor or dispatch work; the
    declaration comes from the same ownership-row read; the executor runs the FROZEN request (Odoo's snapshot is read
    once, before the run row, and never again). Refusal: 409 `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE` + configuration
    fault, no pipeline traffic; transient snapshot / DB failures throw. `reset_sync_state` and discovery are
    non-emitting. `backfill_started` stays a REQUEST-INTENT audit before eligibility / coverage (the one approved
    exception). Fixtures reconciled to the smallest truthful declarations; contention waits bounded. 26 / 26 mutations
    caught; full API 4442 total / 4022 passed / 0 failed / 420. **The declaration-replacement / in-flight narrowing race is still OPEN (H1c).**
    Not deployed; V041 head; V042 absent.
28. **H1c** was NEXT at H1b. *(Superseded by items 29–31.)*
29. **H1c — BLOCKED (no commit)**: the concurrency audit found no cross-process fence — the only per-connector execution
    lock is an in-process `SemaphoreSlim` on Odoo sync; backfill and Business Central have none; claim leases never stop an
    old executor from publishing. Option A (advisory lock) was REJECTED: a dropped lock connection lets a live executor
    emit after narrowing. **Option B APPROVED**: a persisted fencing generation verified by ingest.
30. **H1c-F1 — EVENT-TYPE FENCING REDESIGN — DESIGN DONE** (documentation-only, `docs: design event type fencing
    protocol`). Monotonic `connectors.event_type_fence_generation` + immutable-per-generation history
    `connector_event_type_declaration_generations` (V042, trigger-maintained by a NOLOGIN SECURITY DEFINER owner;
    advances on any non-widen-only replacement); runs freeze the generation at admission and send it
    (`X-Orqentra-Event-Type-Fence`); ingest verifies it in its existing binding read (409 on mismatch / missing /
    malformed, no publish) and stamps raw header `event_type_fence_generation`; validate judges each event against the
    declaration of THAT generation (closes the ingest→validate race; the verify→publish race is safe by construction).
    Narrowing supersedes in-flight runs instead of waiting. Decisions DF-1…DF-6 open. **V042 NOT CREATED; nothing
    implemented.**
31. **H1c-F2 — V042 FENCE PERSISTENCE — BLOCKED (no commit)**: the SECURITY DEFINER trigger owner did not exist and
    the Flyway identity is SUPERUSER + BYPASSRLS. DF-1…DF-6 APPROVED. Ordering **(b) prerequisite-first APPROVED**: the
    NOLOGIN owner exists before V042; V042 asserts it, refuses on absence / drift, and transfers function ownership
    inside the migration. Flyway-owned-then-repaired was REJECTED.
32. **H1c-F2a — EVENT-TYPE FENCE OWNER BOOTSTRAP — DONE + PUSHED** (`feat: add event type fence owner bootstrap`).
    `infra/docker/postgres/operator/orqentra_event_type_fence_grants.sql` creates `orqentra_event_type_fence`
    (`NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT`, no password, no membership,
    no grant, no object) and refuses every dangerous drift (only INHERIT is normalized); its delimited posture contract
    is what V042 will embed. Disposable real-PostgreSQL harness 71/71; 5 static guards; mutation probes all caught.
    **The role has NOT been created in real development. V042 NOT CREATED. No runtime source changed.**
    F5 carries a gate: the raw-Kafka pre-fence backlog must be drained or accounted for before validate requires
    the fence header.
33. **H1c-F2 — V042 FENCE PERSISTENCE — DONE + PUSHED** (`feat: add event type fence persistence`). V042
    (`V042__event_type_fence_persistence.sql`, SHA-256 `5eca24010a0278c082f69197fee8ba7a411e31ccd169433d91da8eb6816b5225`, **FROZEN**; a correction
    is V043) adds `connectors.event_type_fence_generation BIGINT NOT NULL DEFAULT 1 CHECK (>= 1)` and the RLS-forced
    `connector_event_type_declaration_generations` (PK `(organization_id, connector_id, fence_generation)`, composite FK
    to `connectors (organization_id, id)` ON DELETE NO ACTION, one current row per connector by a unique partial index).
    Trigger-maintained for every writer: a BEFORE trigger classifies (unchanged / reorder / duplicates / widening keep
    the generation and widen the current row in place; narrowing, mixed or any unusable side advance it; malformed is
    never "safe"; a writer can never set it), an AFTER trigger records atomically, and a guard keeps superseded
    generations immutable. Five `event_type_fence_*` functions, `search_path = pg_catalog`, no PUBLIC EXECUTE, owned by
    `orqentra_event_type_fence` (transferred inside V042 before any trigger exists; the superuser migration identity
    needs no temporary privilege; a non-superuser migrator is refused). The owner holds exactly `public` USAGE + history
    SELECT/INSERT/UPDATE. Epoch backfill: every connector at generation 1. Hash = the repair tool's SHA-256. Harness
    214 checks; DB-backed Tenancy / Migration / Connectors suites green on a disposable V042 database; mutation
    probes all caught. **V042 NOT APPLIED to real development; the owner role NOT created there; no runtime component
    consumes the fence; no runtime role gained a grant.** Recorded: the five `localhost:5433` harnesses refuse at V042
    until the E6 owner bootstrap; seven disposable harnesses are pinned to V041; the raw-Kafka pre-fence backlog gate
    is mandatory before F5.
34. **H1c-F3 — API FENCE PROPAGATION — DONE + PUSHED, NOT DEPLOYED** (`feat: propagate event type fence from connector
    runs`). The H1b ownership statement also selects `event_type_fence_generation` (one row observation with the
    declaration); the eligibility service alone makes the immutable `ConnectorEventTypeFence` (null / non-positive →
    `ConnectorEventTypeFenceStateException`, 500, never "assume 1"); the orchestrator hands it to
    `ExecuteAsync(…, fence, ct)`; every production dispatch passes the run's frozen fence to the now fence-required
    `DispatchAsync`, sent as exactly one `X-Orqentra-Event-Type-Fence` header (body, Authorization and X-Request-Id
    unchanged; no caller control; never logged). Ingest 409 → `FenceRejected` (DefinitelyNotSent): Odoo sync releases
    the claim and aborts the run, backfill aborts writing nothing, Business Central marks the claim Transient and aborts
    without blaming the source; closed reason `event_type_fence_superseded`. Mid-run narrowing never changes a run's
    fence (deterministic barrier test); the next run reads the new one. **F3 must not be activated as an isolated
    production step**: ingest does NOT verify or stamp the fence yet, raw Kafka does NOT carry it, validate does NOT
    read history. V042 unchanged; no V043; no ingest / validate / Kafka-header / declaration-PUT change. Debt: a
    future non-superuser `orqentra_migrator` needs an approved ownership-transfer model before it may run V042 or any
    successor with the same ownership pattern.
35. **H1c-F4 — INGEST FENCE ENFORCEMENT — DONE + PUSHED, NOT DEPLOYED** (`feat: enforce event type fence at
    ingest`). Ingest requires exactly one `X-Orqentra-Event-Type-Fence` (raw-header duplicate detection in any case,
    comma-joined = repeated; canonical `[1-9][0-9]{0,18}` ≤ BIGINT max, exact — never a JavaScript Number), and only
    AFTER authentication and a successful binding compares it with `event_type_fence_generation::text` read in the
    EXISTING binding statement (one read, per event, no cache, no history, no grant change). Missing / repeated /
    malformed / stale / future → one fixed 409 (`event_type_fence_rejected`), zero Kafka calls; foreign connector stays
    the existing 403 (no oracle); DB failure stays 503. Accepted events carry exactly one new raw header
    `event_type_fence_generation` = the VERIFIED persisted generation (ASCII decimal; body unchanged). 409 on
    `POST /v1/events` is reserved for the fence (guard). Verify→narrow→publish publishes the verified G1 (barrier tests,
    in-process and real PostgreSQL); the next G1 is 409. Disposable harness `scripts/test-ingest-fence-harness.ps1`
    (F2a + V042 + real orqentra_ingest; no real-development contact). **F4 must not be activated without F5**; validate
    production unchanged (compat spec). **MANDATORY F5 PREREQUISITE: the pre-F4 raw-Kafka backlog (no fence header)
    must be drained or safely transitioned before F5 makes the header mandatory.**
36. **H1c-F5 — VALIDATE GENERATION-BOUND CONTRACT ENFORCEMENT — DONE + PUSHED, NOT DEPLOYED** (`feat: validate events
    against fenced declarations`). Validate now REQUIRES the raw-hop `event_type_fence_generation` (a sixth mandatory
    raw header; canonical `[1-9][0-9]{0,18}` ≤ BIGINT max, exact — BigInt range check, never a JavaScript Number;
    missing → `ENVELOPE_HEADER_MISSING`, repeated / malformed → `ENVELOPE_HEADER_MALFORMED`, both with detail
    `event_type_fence_generation`, before dedup and before any lookup; KafkaJS decodes a repeated header as an array —
    proved against its own wire codec and a real broker). The ONE contract statement is now generation-bound:
    `connectors c LEFT JOIN connector_event_type_declaration_generations h ON h.organization_id = $2 AND h.connector_id =
    c.id AND h.fence_generation = $3 WHERE c.id = $1 AND c.organization_id = $2` — the connector's source system plus
    the IMMUTABLE declaration of exactly the event's generation; never `connectors.event_type_definitions`, never the
    current generation, no comparison with it (a superseded generation is valid; widening in place is safe). No history
    row for the generation → `CONNECTOR_UNKNOWN_EVENT_TYPE` / `connector_contract`, closed cause
    `fence_generation_unknown` (no number, no chronology); a foreign or missing connector stays the one NotFound for any
    generation (no oracle). Decision precedence: not found → source mismatch → generation unknown → unusable → carrier →
    membership. Infrastructure failure still throws (no DLQ, no dedup, no commit). The fence is never logged, put in a
    DLQ record or forwarded: validated / classify / store header contracts unchanged. **Validate role V2 (F5 posture):**
    `connectors(id, organization_id, source_system)` + `connector_event_type_declaration_generations(organization_id,
    connector_id, fence_generation, event_type_definitions)`, column SELECT only; the E1 grant of the current declaration
    is REVOKED; the grant script refuses a database without V042 before changing anything; startup posture
    (`contract_database_verified`) and the E5 tools require the exact F5 posture. **Raw-backlog activation barrier:**
    `services/orqentra-validate/tools/raw-backlog-barrier` (not in the image) captures every raw partition's log-end
    offset with the cluster id and the literal `orqentra-validate` group, and verifies the group's COMMITTED offsets
    exactly (BigInt) — KafkaJS commits only after eachMessage resolves, so a committed offset proves processing.
    `scripts/validate-runtime.ps1 -Action barrier-capture` (refused while orqentra-ingest runs, before or after the read;
    never overwrites) / `barrier-status`; `-Action activate` is REFUSED without a DRAINED proof — no force, skip or env
    bypass. Harnesses (all disposable): E1 RLS/grant 134/134, E2 lookup 31/31 (spec 62/62), E3 enforcement 27/27
    (spec 59/59 — production AppModule, the already-accepted race), structural 8/8, delivery 8/8, barrier + F4→F5
    activation `scripts/test-validate-fence-harness.ps1` 23/23, E5 hermetic credential 101/101 and runtime 125/125, the
    E5 compose harness (genuine pre-E3 image drains the barrier), F4 ingest 21/21; validate 688 unit tests; 33 mutation
    probes caught (one exposed a vacuous pre-existing `V04[3-9]__*` guard — .NET search patterns have no character
    classes — now a real highest-version check). **No live barrier captured; nothing deployed; real development not
    contacted.** E6 OPERATIONAL REQUIREMENT: legacy ingest quiesced → barrier captured → F4 ingest authoritative → old
    validate drains → F5 activates; never a rolling old+F4 ingest state after capture; never reset the validate group
    offsets in between.
37. **H1c — DECLARATION REPLACEMENT GUARD + AUDIT + DISCOVERY COVERAGE REPORT — DONE + PUSHED, NOT DEPLOYED**
    (`feat: guard event type declaration replacement`). A PUT that supplies `event_type_definitions` runs the existing
    422 validation, a strict parse, then coverage against the connector's CURRENT NORMAL plan (per-adapter
    `IConnectorCurrentPlanCoverageSource`: Odoo = the latest snapshot's plan or the `sale.order` fallback; Business
    Central = the stored stream toggles) — under-cover is 409 `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE` with nothing
    written and no health write — then ONE transaction: tenant-scoped row lock, CAS on the observed declaration text
    AND fence generation, an UPDATE of the declaration plus only the supplied fields (reserved `ues_mapping` carried
    from the locked row), V042's triggers (widen / same set keep the generation, narrow / mixed advance it by one,
    exact no-op changes nothing), the resulting generation verified, the `connector.event_type_definitions.updated`
    audit (generations, hashes, counts, added/removed identifiers, request id — never the declaration or its
    metadata), COMMIT; an audit failure rolls back everything. A stale writer (including ABA and a row-lock waiter) →
    409 `CONFLICT`; health writes never conflict. The whole-row `UpdateAsync` no longer writes
    `event_type_definitions`, so a declaration-free PUT / enable / disable cannot revert a replacement. Discovery
    returns an observational `event_type_coverage` (`covered` | `incomplete` | `declaration_unusable` |
    `undeterminable`) for the next normal run, judged against the declaration the gate already read; it never
    mutates anything. No run coordination of any kind. Proofs: disposable V042 cluster as the literal
    `orqentra_api` role — H1c live suite 18/18, every Tenancy real-PostgreSQL suite 392/392 (0 skipped); 21 mutation probes, all caught on valid runs (12 unit/guard, 9 on real PostgreSQL; L09 first SURVIVED — RLS masked the lock read's explicit tenant predicate — until an RLS-bypassing test was added);
    API aggregate 4188 passed / 0 failed / 440 env-gated skipped (validate 688, ingest 455 unchanged). V042 unchanged; no V043; no grant change. **Nothing deployed; real development
    not contacted; no live barrier captured.**
38. **H1d — FLEET COVERAGE PREFLIGHT — IMPLEMENTATION DONE + PUSHED; REAL-DATA SCAN NOT RUN** (`feat: add fleet event
    type coverage preflight`). `orqentra-event-type-declaration-preflight fleet-coverage` (fleet operator identity
    only; `fleet` and `--org` unchanged): ONE `REPEATABLE READ READ ONLY` transaction reads every connector —
    disabled included, ordered by organization then connector — and, inside the same snapshot, each Odoo
    connector's latest discovery snapshot (shared production "latest" filter; only the `model`, `accessible`,
    `sync_enabled_recommended` keys). The PRODUCTION plan sources (`ConnectorCurrentPlanReadOnlyScan`; Odoo
    `sale.order` fallback for no / failed snapshot, recommended ∧ accessible, unsupported models contribute
    nothing; Business Central stored stream toggles) and the H1a authority decide `COVERED`,
    `COVERAGE_INCOMPLETE` (missing identifiers, ordinal-sorted), `DECLARATION_UNUSABLE`, `PLAN_UNDETERMINABLE` or
    `UNKNOWN_ADAPTER`; the declaration status is kept beside it. Exit 0 only if every row is COVERED; 1 otherwise;
    2 on failure. No Vault / vendor / discovery / run / dispatch / Kafka path, no write, no repair option, no new
    role or grant, no migration. Proofs: disposable V042 harness 32/32 checks, FleetCoveragePreflightRlsTests 11/11, every Tenancy real-PostgreSQL suite 392 passed with the H1c harness; 30 mutation probes, all caught on valid runs (M10 first did not compile and was rewritten; M19 first SURVIVED — the bad-invocation test was vacuous — until it was made to require a usage refusal); API aggregate 4229 passed / 0 failed / 451 env-gated skipped (transport-deadline timing flakes rerun alone).
    **The real-development fleet scan has NOT been run.** source H1d implementation DONE → ONE separately authorized REAL-DATA READ-ONLY `fleet-coverage` scan against real development → it must exit `0` → only then may the H1 closeout be authorized. Exit `1`: the H1 closeout stays BLOCKED until every failing connector is fixed through the audited declaration PUT (never by the tool) and a new authorized scan exits `0`. Exit `2`: no trustworthy result; the H1 closeout stays BLOCKED.
39. **H1d REAL-DATA READ-ONLY FLEET COVERAGE GATE — PASSED** (separately authorized; 2026-10-02 14:46:53–14:46:54 UTC; operational, read only, no source change). The Release build of `tools/OrqentraEventTypeDeclarationPreflight` from commit `ce3d51ab` (`ce3d51abde42205a1948ae41a47e5f924b958ed5`, built from the clean tree) ran `fleet-coverage` exactly once against real development (`orqentra-postgres`, database `orqentra`, Flyway head `041`, no V042 artifact) as the fleet operator identity (SUPERUSER), inside the tool's `REPEATABLE READ` + `SET TRANSACTION READ ONLY` transaction with the session also defaulted to read only. **Exit `0`; `rows_examined=1`; `COVERED=1`, `COVERAGE_INCOMPLETE=0`, `DECLARATION_UNUSABLE=0`, `PLAN_UNDETERMINABLE=0`, `UNKNOWN_ADAPTER=0`.** The only connector (the live Odoo connector in organization `…0001`, enabled, `VALID`, 24 declared entries) covers its current normal plan (24 producible types, 0 missing). A safe aggregate fingerprint (connector rows, discovery snapshots, audit rows, Flyway history) was identical before and after. No connector, declaration, discovery or credential changed; no Vault, vendor or Kafka contact; V042 still NOT APPLIED; F3/F4/F5 still NOT DEPLOYED; no live Kafka barrier captured.
40. **H1 FINAL CLOSEOUT (first attempt, 2026-10-02, at `7bc3d62`) — BLOCKED, nothing committed.** The full closeout gate (16 disposable harnesses, ingest / validate / classify / store jest, H1a / H1b / F3 / H1c / H1d / Odoo / Business Central / migration suites, Tenancy on disposable V042, the full API aggregate) found exactly two assertion failures, both test-determinism defects and neither a product defect: (A) the raw-backlog barrier real-Kafka spec's test 3 ("NO group offset at all") got `BARRIER_ERROR kafka_or_io` (exit 1) instead of `BARRIER_REFUSED group_offset_missing` (exit 2) — the first-ever OffsetFetch on a freshly started broker met COORDINATOR_NOT_AVAILABLE while `__consumer_offsets` was created, and the CLI's deliberately tight `retries: 2` budget correctly failed closed; (B) one API-aggregate wall-clock deadline test failed under load and passed alone (the session had seen five such classes do the same: real `CancelAfter` deadlines and `Task.Delay` safety windows losing to a starved scheduler).
41. **H1 TEST-DETERMINISM REMEDIATION — DONE + PUSHED** (`test: stabilize runtime event type closeout gates`; test, fixture and documentation only). (A) The barrier spec's `beforeAll` now waits, through its own admin client, until an OffsetFetch for EVERY group it asks the CLI about succeeds — a real coordinator-readiness signal, read-only (it commits nothing, so test 3's premise holds), paced by KafkaJS's own backoff, test-only bound, no sleep; the assertion stays exact. A source guard (`barrier.fixture-readiness.spec.ts`) pins the warmup's place before the first test, its coverage of every group, the absence of any sleep or commit, the exact refusal assertion and the CLI's unchanged budget (retries 2, connection 5 s, request 15 s). (B) The real-timer test classes run in a new non-parallel xUnit collection, `WallClockTiming` (DisableParallelization — xUnit runs it after the parallel collections, alone); membership is DERIVED by `WallClockTimingCollectionGuardTests` (exactly the test classes that construct a production Business Central or Odoo HTTP client or wait through `TestStageWaits.ReachAsync` — 18 classes; the five observed in the closeout plus the same family, two of which failed the same way during this remediation), assembly-wide parallelism stays on. No production source, timeout, deadline, retry policy or assertion changed; no test retry. Proofs: 5/5 consecutive cold-start barrier harness runs on a fresh broker each (23/23 each; test 3 reached `group_offset_missing` every time); 10/10 stress iterations of all real-timer classes together with the Odoo and Business Central namespaces (1696 passed / 0 failed each); two full API aggregates from clean binaries, 4232 passed / 0 failed / 451 env-gated skipped each; guard probes caught and restored byte-identically. **H1 remains OPEN** until one fresh final-closeout run passes with zero assertion failures.
42. **RUNTIME EVENT-TYPE H1 — DONE + VERIFIED** (final closeout rerun, 2026-10-02/03, at `e069f88`; documentation-only commit `docs: close runtime event type h1`). H1 design (`b3ac500`), H1a coverage authority (`7654985`), H1b run admission (`4a70f78`), H1c — fencing design F1 (`b25fb23`), fence-owner bootstrap F2a (`ab02864`), V042 F2 (`aebc43a`), API propagation F3 (`34f4f4a`), ingest enforcement F4 (`f89aacb`), validate generation-bound enforcement F5 (`7c78749`) and the declaration replacement guard / audit / discovery report (`25a563b`) — H1d fleet coverage implementation (`ce3d51a`), the H1d real-data gate PASSED (`7bc3d62`: exit 0, 1 row, COVERED=1, real development at V041, nothing mutated — accepted evidence, not rerun), and the test-determinism remediation (`e069f88`) after the first closeout attempt was BLOCKED. The rerun gate, from a clean baseline with nothing else running, had ZERO assertion failures: F2a 71 checks; V042 214; F4 21 (spec 8); E1 134; E2 31 (spec 62); E3 27 (spec 59, including the already-accepted G1-event proof); validate structural 8, delivery 8; barrier harness 3/3 fresh-broker cold starts, 23/23 each, test 3 reaching `group_offset_missing`; E5 runtime 125, credential 101, compose 76; classify 7 (spec 10), store 9 (spec 5); H1c harness 18 + Tenancy on disposable V042 392 (11 skips = the fleet-coverage suite, covered by the H1d harness); H1d harness 32 (spec 11); jest ingest 455 / validate 693 / classify 333 / store 107; API H1a 114, H1b 50, F3 53, H1c 50, H1d 108, Odoo 1016, Business Central 718, migration 186, WallClockTiming guards 3, 5/5 timing-stress iterations (1696 passed / 0 failed each), and two full API aggregates from a clean bin/obj rebuild, 4232 passed / 0 failed / 451 env-gated skipped each. **Not deployment:** real development is still at V041; V042 is NOT APPLIED; `orqentra_event_type_fence` is NOT CREATED live; F3 (API fence propagation), F4 (ingest enforcement) and F5 (validate generation-bound enforcement) are NOT DEPLOYED; the F5 validate grants and the validate credential are NOT PROVISIONED; no live raw-Kafka barrier has been captured; no service was restarted by the closeout. Recorded non-blocking debt: a permanent cross-language pin feeding `EventTypeFenceParityVectors.json` to validate's `parseStoredDeclaration` (40/40 agreement checked ad hoc at closeout); a future non-superuser `orqentra_migrator` needs a separately approved ownership-transfer model before it can run V042's SECURITY DEFINER pattern. **NEXT: E6 — REAL-DEVELOPMENT RUNTIME EVENT-TYPE CUTOVER**, under separate explicit authorization and in its committed order (fence-owner bootstrap → V042 → exact roles / grants / credentials → coordinated API / ingest / validate deployment → legacy-ingest quiescence → raw-Kafka barrier capture → old-validate drain proof → F5 activation → readiness verification, with its rollback / stop conditions). E6 is NOT STARTED.
43. **E6-P1 — REAL-DEVELOPMENT CUTOVER PREFLIGHT + EXECUTION PLAN — PASSED (READ ONLY, NO MUTATION)** (2026-10-03, at
    `e55c5bb`; documentation-only commit `docs: verify event type cutover readiness`). Live facts: compose project
    `docker`, PostgreSQL system id `7649818963451138082`, Kafka cluster `0HiIGPWVTGef2LFn6Qw9Gg`; Flyway head 041, no
    failed row, no V042 artifact, `orqentra_event_type_fence` and `orqentra_validate` absent, `orqentra_ingest` /
    `orqentra_api` postures unchanged; migration identity `orqentra_dev` (SUPERUSER + BYPASSRLS) = the F2-supported
    ownership-transfer model. Deployed (proven from image content): ingest `c8a17210…` pre-F4, validate `e486208d…`
    pre-E3/pre-F5, classify pre-E4 (always permissive), API and IAM not running. Fresh `fleet-coverage` exit 0, rows 1,
    COVERED 1. One raw producer (the ingest container); the only scheduler is in the API (disabled). Raw topics 5 × 3
    partitions, group `orqentra-validate` Stable, lag 0, 12 empty partitions (vacuous in the barrier). Tools: F2a
    bootstrap script, Flyway 10.22.0 `-target=042`, `validate-db-credential.ps1 provision-role / verify-role`,
    `validate-runtime.ps1 snapshot / barrier-capture / barrier-status / activate`, `ingest-runtime.ps1 activate`,
    `run-api-local.ps1`. Config diff: validate only (`POSTGRES_*` through the reviewed overlay). Disposable rehearsal
    with the DEPLOYED legacy images by image ID: 63/63. Recorded constraints: `ingest-runtime.ps1 -Action rollback`
    (restores the pre-AUTHENTICATION `pre-s5` image) is FORBIDDEN for E6; after capture the only ingest rollback is
    stop-and-fix-forward; a legacy restart after capture retires the barrier; the pre-E3 validate marks dedup before
    publishing, so a publish error during the drain is a STOP. Still: V042 NOT APPLIED; fence owner and F5 validate
    posture NOT PROVISIONED; F3/F4/F5 NOT DEPLOYED; no barrier captured. Full record: docs/06, "E6-P1".
44. **E6-P2A — QUIESCE + BACKUP + V042 + INERT VALIDATE POSTURE — DONE** (2026-10-03, at `2a17209`; runtime
    operation; documentation-only commit `docs: record event type cutover database gate`). Identity re-proven; legacy
    ingest stopped (base compose files; the auth overlay's secret interpolation refuses even `stop`) and quiescence
    proven by process / port / session / offset observation; `orqentra-validate:pre-e3` snapshot and
    `orqentra-ingest:pre-f4` tag (no restart); pre-V042 `pg_dump -Fc` 552,949 bytes, SHA-256 `7ff3f198…3f26e`, outside
    the repository, restored into a disposable container (head 041, 17 data components identical); committed F2a
    bootstrap (twice, idempotent; exact NOLOGIN posture); Flyway 10.22.0 pre-validate → `-target=042 migrate` (one
    migration, checksum `-525464683`) → post-validate clean; live catalog = F2 contract (column, PK / FK / current-row
    index, RLS enabled + forced, five owner-owned functions, no PUBLIC EXECUTE, no runtime history privilege); epoch
    backfill 1 connector / 1 current generation-1 row, hash = the documented declaration SHA; 19-component
    application-data fingerprint identical before / after; `validate-db-credential.ps1 provision-role` + `verify-role`
    → exact F5 posture, scram login, 11 denials. **Live: V042 APPLIED; fence owner and validate role / grants /
    credential PROVISIONED (validate INERT); API DOWN; legacy ingest STOPPED; old validate RUNNING (unchanged); F3 /
    F4 / F5 NOT DEPLOYED; barrier NOT CAPTURED; no smoke / sync / discovery.** Full record: docs/06, "E6-P2A".
45. **E6-P2B — LIVE RAW-KAFKA BARRIER + F4 INGEST + F3 API + OLD-VALIDATE DRAIN — DONE** (2026-10-03, at `0000ad1`;
    runtime operation; documentation-only commit `docs: record event type barrier and fenced ingress gate`). Hard
    quiescence gate passed; `validate-runtime.ps1 -Action barrier-capture` → 15 partitions at 09:00:23.588Z, file
    SHA-256 `95ce145040ebb5ffffdefd2550fdbd3eabe046e7e90beb43d5ea78b7d1018c6c` (integrity hash `bafb2f2e…3d72`),
    offsets = pre-capture log-ends; `ingest-runtime.ps1 -Action activate` → F4 image `1e4e5751…0339`, ready
    09:01:46Z, anonymous 401, no history access, raw offsets unchanged; IAM started by the operator
    (`start-local-dev.ps1 -SkipDockerStack -SkipFrontend`, human-gated CONFIRM; the orchestrator's 150 s port wait
    expired before IAM finished building, so it never reached its API step) — healthy 09:08:45Z; F3 API started
    alone via `api-token` + `api-db-credential load` + `run-api-local.ps1 -IamBaseUrl http://127.0.0.1:3101` — healthy
    09:13:12Z, F3 literal in the binary, `PollingEnabled=false`. Order F4 → IAM → API proven. P2A data fingerprint
    identical (no connector activity); `BARRIER_DRAINED partitions=15 vacuous=12`; old validate unchanged (same
    container, same group member); F5 inert. Full record: docs/06, "E6-P2B".
46. **E6-P2C — F5 VALIDATE ACTIVATION + CONTROLLED SMOKE — F5 LIVE, SMOKE INCONCLUSIVE** (2026-10-03, at `242668f`;
    no commit). `validate-runtime.ps1 -Action activate` (barrier `BARRIER_DRAINED` enforced, `verify-role` exact) →
    F5 `5b15aa14…b094`, `POSTGRES_USER=orqentra_validate`, `contract_database_verified`, one new group member. The
    operator-run single-use smoke first failed at IAM login (the wrapper used the V018 company name; organization
    `…0001` had been renamed `Int` — accepted operator state; no credential change), then sent the one sync: run
    `a065ec0c…`, 52 fetched / 0 published / 52 duplicates → BLOCKED — CONTROLLED SMOKE PRODUCED NO EVENT.
47. **E6-P2C-R1 — CONTROLLED SMOKE DATA PREPARATION + SINGLE RETRY — DONE; E6 DONE + VERIFIED** (2026-10-03, at
    `242668f`; documentation-only commit `docs: close event type runtime cutover`). Emission audit: incremental
    `write_date` windows (30 min overlap) and the `…:recordId:eventType:writeDate` claim key → any saved edit yields a
    new key. One operator edit (Odoo `product.template` 3, Internal Notes, saved once; `product_snapshot` declared in
    generation 1) + one retry (run `3dc9b90d…`): 52 fetched / 2 published / 50 duplicates; ingest 2 × 202; both raw
    records carry `event_type_fence_generation` (names-only, non-committing read); F5 validated both (history index
    scan at 11:08:43.317Z); validated / classified / resolved / normalized +2, ClickHouse write, all groups lag 0; DLQ
    and 409 delta 0; no fence / declaration / credential in logs; declaration and history unchanged; fresh
    `fleet-coverage` exit 0 (rows 1, COVERED 1); barrier `95ce1450…8c6c` unchanged + drained. Full record: docs/06,
    "E6-P2C" and "E6-P2C-R1".
48. **CONNECTOR SCHEDULER IDENTITY — CURRENT-STATE AUDIT + SECURITY DESIGN — DESIGN COMPLETE** (2026-10-03, at
    `03dc57f`; documentation-only commit `docs: design connector scheduler identity`). Audit: the scheduler runs inside
    `orqentra-api` (3–20 replicas), has no identity of its own, reads only `(organization_id, connector_id)` from
    enumeration, and everything below the fence is already the shared H1b-admitted funnel; the overlap lock is
    process-local and no singleton exists; the gate ignores `enabled`; Odoo's static `Polling` claim is untruthful.
    Design: `orqentra_scheduler` (LOGIN, NOSUPERUSER, NOBYPASSRLS, NOCREATEDB, NOCREATEROLE, NOREPLICATION, NOINHERIT)
    with column SELECT on four `connectors` columns + one role-scoped SELECT policy (Option A; SECURITY DEFINER and
    BYPASSRLS rejected); separate `ConnectionStrings:Scheduler` pool; `ListAllEnabledBySourceSystemAsync` deleted from
    the API repository; trusted hand-off to the existing gate; session advisory leader lock; DPAPI credential tool;
    readiness scoped to `PollingEnabled = true`; Polling = descriptor ∧ enabled ∧ verified. New persisted object
    required (policy) — number not reserved. Decision D-SI-1 (enabled at the gate) needs approval before SI-3. Slices
    SI-1 … SI-5. **Implementation NOT STARTED; fence closed; Polling disabled.**
49. **SI-1 — SCHEDULER DATABASE AUTHORITY — DONE + PUSHED** (2026-10-03, on `15757e0`; commit `feat: add scheduler
    database authority`). `infra/docker/postgres/operator/orqentra_scheduler_bootstrap.sql` (exact role, refuses
    dangerous drift, normalizes only INHERIT, tolerates an SI-2 password, ends with the posture contract);
    `migrations/postgresql/V043__scheduler_enumeration_policy.sql` (SHA-256
    `bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d`, FROZEN: non-owner refused, contract byte-for-byte,
    V016 topology asserted, one `PERMISSIVE FOR SELECT TO orqentra_scheduler USING (true)` policy, post-asserted);
    `infra/docker/postgres/operator/orqentra_scheduler_grants.sql` (requires both policies + forced RLS; exactly CONNECT,
    USAGE, SELECT on four `connectors` columns). Proof: `scripts/test-scheduler-authority-harness.ps1` 200 / 200 (no-role
    and wrong-role refusal, exact role + one V043, 30 columns and 29 tables denied by real probes, API / ingest views
    identical before / after, policy / grant / role mutation matrices); `SchedulerDatabaseAuthorityGuardTests` 10;
    24 static + 2 harness mutation probes caught; regression F2a 71, V042 214, H1d 32, F4 21, E1/F5 134, barrier 23, H1c
    23 + Tenancy 392 / 0, E5 76, full API aggregate 4242 / 0 failed / 451 skips. Seven disposable harnesses pinned to
    `-target=042`; the five 5433-cluster harnesses refuse at V043 until SI-5 (V042 precedent). **Nothing provisioned or
    applied live; enumeration FENCED; Polling DISABLED; D-SI-1 OPEN.** Full record: docs/06, "SI-1".
50. **SI-2 — scheduler credential + launcher — DONE + PUSHED** (2026-10-03, source + disposable only; commit `feat: add scheduler database credential tooling`). `scripts/scheduler-db-credential.ps1` (literal role `orqentra_scheduler`; actions status / load / provision-credential / rotate-password / verify-role / verify-login; 48-character CSPRNG password stored FIRST as a DPAPI CLIXML at `%USERPROFILE%\.orqentra-pg-scheduler.xml`, then `ALTER ROLE … PASSWORD` on stdin with statement logging off; refuses an absent role, any SI-1 posture drift and a database without V043; only the password changes; scram direct-login proof with denials) and the Polling-aware `scripts/run-api-local.ps1` (Polling off: the scheduler credential is never read, decrypted or contacted and `ConnectionStrings__Scheduler` is never set; Polling on: `verify-login` must pass in a child with no owner credential, else the API is NOT started and no other identity is substituted; the connection is set for the API child only and removed afterwards; `ConnectionStrings__Postgres` stays `orqentra_api`). Proof: `scripts/test-scheduler-credential-harness.ps1` 98 / 98
    (disposable; refusal without V043 / on a V042-only database / unwritable store / failed ALTER; exact provisioning
    with the SI-1 surface byte-identical; 18-case drift matrix; stale / corrupt / foreign-role / cross-tool files;
    rotation and interrupted promotion; launcher success and 8-case refusal matrix; Polling-off launch with an
    unreachable database and corrupt store); `scripts/test-run-api-local.ps1` 121 / 121; `SchedulerDatabaseAuthorityGuardTests`
    12; 21 mutation probes caught; full API aggregate 4244 / 0 failed. **Nothing provisioned or applied live; enumeration
    FENCED; Polling DISABLED; D-SI-1 OPEN.** Full record: docs/06, "SI-2".
51. **D-SI-1 — disabled connector admission — APPROVED** (2026-10-03; decision / documentation only, commit `docs: resolve disabled connector admission`; NOTHING IMPLEMENTED). `connectors.enabled = false` is the authoritative kill-switch for NEW emitting executions: a disabled connector cannot begin a new emitting execution — Manual or Scheduled, Odoo sync, Odoo backfill (rebuild / force-republish, dry run included) and Business Central sync alike. SI-3 will carry `enabled` on the ONE H1b ownership read (`GetOwnershipRowAsync`, no second read) and refuse in the operational orchestrator after the read-only plan freeze, when the plan emits, BEFORE coverage, Vault, run row, source and dispatch: HTTP **409 `CONNECTOR_DISABLED`** (the existing registered code, status re-aimed from 422; no producer exists today), scheduler outcome `SKIPPED_BY_ADMISSION` / `connector_disabled`; no health change, no run row, no new audit action (backfill's `backfill_started` request audit stays first). Non-emitting operations stay available while disabled (test-connection, discovery, `reset_sync_state`, configuration, enable / disable, reads). Already-admitted runs are not cancelled; enumeration keeps `enabled = true`; ingest keeps its own disabled-binding refusal. Full record: docs/06, "D-SI-1 decision".
52. **SI-3 — scheduler runtime wiring — DONE + PUSHED** (2026-10-04, source + disposable only; commit `feat: wire secure connector scheduler runtime`; D-SI-1 IMPLEMENTED as part of it). The API now contains the dedicated `orqentra_scheduler` data source (unpooled, NOT in the DI container — built by `OdooSchedulerService` from `ConnectionStrings:Scheduler` only when `Odoo:PollingEnabled = true`), its exact identity + SI-1 posture verification (at startup and at every leader tick), a session-level leader lock (`pg_try_advisory_lock(1330795859, 1)` held on ONE connection for the whole tick, released in `finally`), the fleet read (`organization_id, id` of `source_system = 'odoo' AND enabled = true`, ordered), sequential tenant re-entry into the shared `SyncNowAsync(Scheduled)` → H1b funnel, the D-SI-1 kill-switch (`c.enabled` in the ONE ownership read; emitting plans of a disabled connector refused after the read-only freeze, before coverage / Vault / run row / source / dispatch, 409 `CONNECTOR_DISABLED`, scheduler `SKIPPED_BY_ADMISSION` / `connector_disabled`), the `scheduler_database_verified` readiness check (polling on only), and truthful Polling (Odoo lists `polling` only when declared ∧ enabled ∧ verified; Business Central never). `ListAllEnabledBySourceSystemAsync` was DELETED from the request repository (not re-enabled). Disposable harness `scripts/test-scheduler-runtime-harness.ps1` 28 / 28 (30 / 30 with `-FullTenancy`) (SchedulerRuntimeRlsTests 14 / 14 on a V042 → bootstrap → V043 → grants → SI-2-provisioned database; every real-PostgreSQL Tenancy suite 406 passed / 0 failed / 11 env-gated skips on the same V043 database); full API aggregate 4272 passed / 0 failed / 465 env-gated skips; 25 mutation probes caught. **Polling DISABLED by default (`Odoo:PollingEnabled = false` in both appsettings); V043 frozen and NOT APPLIED live; `orqentra_scheduler` and its credential NOT PROVISIONED live; no live scheduler tick.** The runtime is ready for explicit DISPOSABLE Polling enablement only. Full record: docs/06, "SI-3".
53. **SI-4 — scheduler disposable end-to-end — DONE + PUSHED** (2026-10-04, tests / harness / docs only; commit `test: rehearse scheduler identity end to end`; NO production source, SQL, grant, launcher, credential-tool, appsettings or compose change). `scripts/test-scheduler-e2e-harness.ps1` rehearsed the whole chain together from a clean disposable cluster (own labelled container, loopback-only ephemeral port, 5432 / 5433 refused, per-run marker on the database): F2a → Flyway V001..V042 → the committed SI-1 bootstrap (exact NOINHERIT posture, no password, owns nothing) → Flyway V043 exactly once (no V044) → the committed API and scheduler grant scripts (exactly SELECT `connectors(id, organization_id, source_system, enabled)`, no table-level, no write, no other relation) → the SI-2 tool (provision-credential into a TEMPORARY DPAPI store, SCRAM verifier, verify-role, verify-login with no owner credential, status consistent; the operator's profile store untouched) → the UNMODIFIED launcher `scripts/run-api-local.ps1`, twice: polling OFF (committed default, a corrupt scheduler store never read) and polling ON (only the established `Odoo__PollingEnabled` override; the launcher verified and injected `ConnectionStrings__Scheduler` child-scoped). The launcher's API child (its `-DotnetCommand` seam) is the rehearsal suite `Tenancy/SchedulerEndToEndRehearsalTests`: the PRODUCTION host (`WebApplicationFactory<Program>`, registered `OdooSchedulerService` included) configured only by the launcher's environment, with only Vault, the Odoo source (one HTTP-shaped source per tenant), the IAM token edge and the ingest transport faked; deterministic ticks drive the registered instance itself (its loop stopped by its own `StopAsync`, then its public `InitializeAsync` / `TickAsync`). Proven: polling off touches no scheduler authority (no session, lock, enumeration, tick or scheduled run) while manual sync works; polling on is verified, `scheduler_database_verified` healthy, ready, Odoo `polling` advertised and Business Central never; two replicas → exactly one leader, the non-leader does nothing, one physical scheduler connection holds the session lock (idle, last statement = the leadership check) through every candidate and releases it, then the other replica leads; the fleet is exactly enabled Odoo A1 + B1 as identity pairs; each candidate re-enters H1b under its own organization (ownership read → Vault → source → authenticated, fenced dispatch, in that order; distinct tenant data; no crossover); persisted run provenance `scheduled`, no Manual, no duplicate execution or dispatch; disable-after-enumeration → `SKIPPED_BY_ADMISSION` / `connector_disabled` with 0 run rows / Vault / source / dispatch / health change, re-enable admits again; a state-ineligible candidate is refused by the ordinary gate; a malicious cross-tenant hand-off is the privacy-preserving not-found; disappearance, source failure, enumeration failure (never an empty fleet), lost leader connection (no further candidate, no reacquire) and cancellation follow SI-3; unusable identities (wrong identity / password / unreachable / missing V043 policy / wrong grants / wrong policy) are refused, not ready, advertise no Polling and never fall back. The disposable cluster's statement log proves every statement of the scheduler pool ran as `orqentra_scheduler` and was identity / posture / lock / fleet only, while H1b reads and run rows were `orqentra_api`'s. Harness 102 / 102 with `-MutationProbes` (9 production mutations each caught and restored byte-identically; 82 / 82 without); secret scan clean. Regression: SI-1 authority harness 200 / 200; SI-2 credential harness 98 / 98; launcher suite 121 / 0 (PASS); SI-3 runtime harness 30 / 30 with `-FullTenancy` (SchedulerRuntimeRlsTests 14 / 14; every real-PostgreSQL Tenancy suite — H1b, D-SI-1, Odoo sync / backfill, Business Central, RLS — 406 passed / 0 failed / 24 env-gated skips on a V043 database); full API aggregate 4272 passed / 0 failed / 478 env-gated skips (465 before + the 13 SI-4 rehearsal tests, which run only as the launcher child). The two static inventories (scheduler scripts; connector-seeding fixtures) now list the SI-4 files. **Real development untouched: still V042 with V043 NOT APPLIED; `orqentra_scheduler` and its credential NOT PROVISIONED live; Polling DISABLED; no live tick, no live connector execution, no API restart.** Full record: docs/06, "SI-4".
54. **SI-5A — scheduler real-development cutover preflight — PASSED** (2026-10-04, read only + documentation; commit `docs: verify scheduler cutover readiness`; SI-5 IN PROGRESS). Live identity = the E6 environment (compose project `docker`, `orqentra-postgres` PostgreSQL 16.14, system identifier `7649818963451138082`, database `orqentra`, Kafka cluster `0HiIGPWVTGef2LFn6Qw9Gg`); Flyway head 042, 0 failed rows, no V043 row; no `orqentra_scheduler` role, policy, grant or credential; RLS enabled + forced on `connectors` with only `tenant_isolation` (every V043 precondition true); no scheduler session or advisory lock; F4 ingest (`1e4e5751…`), F5 validate (`5b15aa14…`, `contract_database_verified` true), classify and store ready. Fresh read-only `fleet-coverage` (Release build of the committed tool at `e9c0f1a`): exit 0, 1 row, 1 COVERED; 1 enabled Odoo candidate; data fingerprint identical before and after. **API STOPPED, IAM STOPPED and the durable Vault SEALED** (a host restart ended the manually launched API / IAM) are ACCEPTED as the safe pre-cutover state (SI-5A-R1, operator decision): the next API process must be the SI-3-capable build with Polling=false — the obsolete pre-SI-3 API is NOT restored. Bootstrap / V043 / grants / credential tooling, the pre-V043 backup + restore proof, the two-stage Polling=false → Polling=true rollout, the Polling override / disable mechanism, the live proof plan and the rollback boundaries are ready; no source remediation. **No live mutation: V043 NOT APPLIED; `orqentra_scheduler` and its credential NOT LIVE; Polling DISABLED.** Full record: docs/06, "SI-5A".
55. **SI-5B — scheduler real-development cutover — DONE + VERIFIED** (2026-10-04, operational; documentation commit `docs: close scheduler identity cutover`; no executable change). Pre-cutover state re-verified exact (system id `7649818963451138082`, V042, no scheduler artifact, API / IAM stopped, Vault sealed). Backup `orqentra-pre-v043-20261004-090600.dump` (575,377 bytes, SHA-256 `542b7ddc…f731ad38`) restored into a disposable container: `pg_restore` exit 0, head 042, every data component identical. Committed `orqentra_scheduler_bootstrap.sql` → exact posture (LOGIN, NOINHERIT, every other attribute false, no membership, owns nothing, no password) → Flyway pre-validate (44, V043 the only pending) → V043 applied once (09:07:47Z, checksum `-2097496559`, by `orqentra_dev`) → post-validate (44, no ignore flag) → committed `orqentra_scheduler_grants.sql` (exactly SELECT `connectors(enabled, id, organization_id, source_system)`; no table-level, write, other relation, sequence or schema CREATE; policy `orqentra_scheduler_fleet_select` exact; `tenant_isolation` intact; RLS enabled + forced). Application data unchanged by the database cutover. SI-2 `provision-credential` (DPAPI `%USERPROFILE%\.orqentra-pg-scheduler.xml`; direct SCRAM login; 14 denials; wrong password refused), `verify-role`, `verify-login`, `status` = consistent. The operator unsealed Vault and started IAM through the human-confirmed path. **Stage 1:** the SI-3 API built from HEAD (no `-SkipBuild`) with `-DisableOdooPolling` — readiness 200 without a scheduler check, no scheduler session / lock / tick / run, Odoo `polling` absent, authenticated read OK, foreign 404, anonymous 401. **Stage 2:** relaunched with `Odoo__PollingEnabled=true` in the launcher's process only — credential verified and injected child-only; `scheduler_database_verified` healthy; Odoo `polling` present. **First tick (09:29:54Z):** one `orqentra_scheduler` / `orqentra-scheduler` session held the session advisory lock (1330795859, 1) from before the run began until it finished, idle on the leadership check while the API identity did the tenant work, then released and closed; `ENUMERATED count=1`; candidate `a1b2c3d4…` / org `…0001` STARTED; run `e92f4d64…` `trigger=scheduled`, `success`, 52 fetched / 0 dispatched / 52 duplicates / 0 failed (legitimate dedup); no raw-topic, DLQ or ingest change; no SKIPPED / INFRASTRUCTURE_FAILED / OVERLAP; health unchanged. Post: head 043, no V044, role / policy / grants exact, API still no fleet view, credential consistent, fresh `fleet-coverage` exit 0 (1 row, 1 COVERED); connector identity / configuration / enabled / declaration / history / discovery / organizations unchanged; F4 / F5 (`contract_database_verified`) / classify / store ready; secret scan clean. **Polling is LIVE (operational override); the checked-in default stays false; emergency disable = stop the API and relaunch with `-DisableOdooPolling`.** Full record: docs/06, "SI-5B". **CONNECTOR SCHEDULER IDENTITY — DONE + VERIFIED** (2026-10-04).
56. **Add Connector frontend workflow — AUDIT + UX / SECURITY DESIGN COMPLETE; IMPLEMENTATION NOT STARTED** (2026-10-04, documentation only; commit `docs: design add connector workflow`). The control is a deliberately hard-disabled placeholder (`ConnectorsPage.tsx`: literal `disabled`, no handler, "coming soon" tooltip, rendered only for `canManage`) — the historical "reason UNKNOWN" is closed. The approved workflow is catalog → registration (`POST /v1/connectors`, server-owned `credential_ref` / organization / id, auto-enabled) → the existing schema-driven configuration + write-only secrets `PUT …/configuration` → Test Connection (verification) → optional Discovery with a guarded declaration update from the server's `missing_event_types`; partial creation is recoverable persisted state (no delete contract exists, so no fake rollback). **Backend gap: ADD CONNECTOR FRONTEND REQUIRES A NAMED BACKEND PREREQUISITE — AC-0, a read-only connector registration catalog (`GET /v1/connector-types`)**: no endpoint exposes adapter descriptors, declarable / required / initial event types or registration defaults before a connector exists. Also recorded: the frontend never reads the capabilities endpoint and Business Central has no action row (AF-4). Slices: AC-0 → AF-1 … AF-5, each separately authorized. Record: docs/06, "Add Connector frontend workflow".
57. **AC-0 — connector registration catalog — DONE + PUSHED** (2026-10-04; commit `feat: add connector registration catalog`). `GET /v1/connector-types` (`ConnectorManage`) returns, in ordinal `source_system` order, exactly the registered adapters (`dynamics365_business_central`, `odoo`) with display name, `connector_type`, type capabilities, offered auth / transport, default polling interval, declarable / required / initial event types (the registration wire model) and server registration defaults. Derived from the production adapter registry and each descriptor's new catalog-only `RegistrationProfile` — registration validation never reads it, so `POST /v1/connectors` (and `PUT`) accept exactly what they accepted before (16-case compatibility snapshot captured first, identical after; Odoo `oauth2` / `webhook` still accepted). Odoo offers `api_key` / `polling` and starts with the producible set of its no-snapshot fallback plan (computed, 3 `sale_order_*` types); Business Central offers `oauth2` / `polling` transport with no Backfill and no Polling capability and its exact required set. No database, Vault, source, scheduler or tenant data; no migration. 36 new tests; 19 / 19 mutation probes caught; aggregate 4308 / 0 / 478 env-gated skips. Record: docs/06, "AC-0".
58. **AF-1 — Add Connector entry + type choice — DONE + PUSHED** (2026-10-04; commit `feat: add connector type selection`; frontend only). The admin-only (`canManage`) Add Connector button is enabled and opens a Fluent v9 dialog that reads `GET /v1/connector-types` on open and offers exactly the server's entries, in the server's order, as a single-choice radio list labelled by `display_name` (a type unknown to the frontend renders like any other). Loading / empty / generic-error-with-Retry / 403 states; selection kept only in memory and dropped on close; Esc and Close return focus. No connector is created, no configuration or secret is collected, no create / continue action exists, no execution action or action row changed. Non-manage roles still get no control. The stale "coming soon" placeholder is gone. Tests: dialog, page, roles, service and a backend frontend-contract test (the TS types equal the AC-0 DTOs); 16 / 16 mutation probes caught. Pre-existing and unrelated: `GlobalSearch.test.tsx` hangs (also at clean HEAD), so the full frontend run is reported per file. Record: docs/06, "AF-1".
59. **AF-2 — Add Connector registration + configuration — DONE + PUSHED** (2026-10-04; commit `feat: add connector registration workflow`; frontend only, backend contracts unchanged). The admin Add Connector dialog now runs TYPE → REVIEW → CREATE → CONFIGURE. The review shows the selected `GET /v1/connector-types` entry; one offered auth method / transport is shown as platform-set, several require a choice among the offered values only; the polling interval is the catalog default (no editable field); the initial / required event types are checked and locked, other declarable types may be added explicitly. The `POST /v1/connectors` body is built field by field from that entry alone — no credential_ref, organization, id, enabled or health, no frontend defaults. Create is the first persistent mutation: one activation = one POST (synchronous guard + focusable-disabled button), never retried; 4xx keeps the review with safe copy (422/400 server validation messages); no answer / 5xx / 408 / unreadable 201 is reported as UNKNOWN, the list is refreshed and no further Create is offered. After 201 the list is refreshed through the page loader and the existing generic configuration editor opens — as a sibling dialog, after the Add dialog unmounts — for the RETURNED `connector_id` (schema-driven fields, ETag / If-Match, one coordinated PUT, write-only Retain / Set / Clear, recovery states unchanged). Closing it, or a failed save, leaves the connector persisted and recoverable from its row; there is no rollback, delete or second POST, and nothing is stored in the browser. Not claimed verified: Test Connection, Discovery and declaration repair are NOT in the Add flow (AF-3). Tests: workflow, builder, client, controlled panel, page add-flow and a backend contract pin (TS request ⊆ RegisterConnectorRequest, every [Required] field, no credential_ref); 31 / 31 mutation probes caught. `GlobalSearch.test.tsx` still hangs (pre-existing, unexecuted). Record: docs/06, "AF-2".
60. **AF-3 — Add Connector verification + discovery + declaration — DONE + PUSHED** (2026-10-04; commit `feat: add connector verification workflow`; frontend only, backend contracts unchanged). A successful configuration save in the Add flow now closes the editor and opens a separate "Verify connector" dialog for the returned `connector_id`. Test Connection is an explicit button (offered only when the catalog entry lists `test_connection`): one activation = one `POST /v1/connectors/{id}/test-connection` with no body, fenced while pending, never retried; afterwards the configuration is re-read and the server's `configuration_verified` alone decides "Connection verified." (a 200 or a `succeeded` status alone never does). Failure keeps the connector and configuration, with explicit Retry Test Connection and Edit configuration (the existing editor; saving there returns to a fresh, unverified VERIFY). Discovery is offered only after verification and only for `discovery`-capable types, never auto-run; its H1c `event_type_coverage` is shown. Missing event types are listed and declared ONLY on an explicit "Declare missing event types": each resolves by exact identity to the catalog's own `declarable_event_types` object (an unknown type fails closed with no repair), the current declaration is re-read from `GET /v1/connectors/{id}` and the partial `PUT /v1/connectors/{id}` sends only `event_type_definitions` = current (preserved) ∪ the missing definitions; no fence field, no retry, an unknown outcome withdraws Declare until Discovery runs again, and Discovery is never re-run automatically. No Sync, Backfill or Polling control. Tests: verification dialog, Add-flow integration (stale-verification, multi-instance, 404), merge helper, declaration client, backend contract pin; 24 / 24 mutation probes caught. Known limitation until AF-4: outside the Add flow, Test / Discovery remain available only through the existing Odoo row actions (no generic / Business Central row actions). Record: docs/06, "AF-3".
61. **AF-4 — Capability-driven generic connector actions — DONE + PUSHED** (2026-10-05; commit `feat: add capability-driven connector actions`; frontend only, backend production unchanged). A connector whose `source_system` has no registered adapter action component now gets `GenericConnectorActionRow` through `resolveActionRow(CONNECTOR_ADAPTERS, source_system, GenericConnectorActionRow)` (a compile-time fallback, never registered under a key; Odoo keeps `OdooActionRow` unchanged). The generic row reads `GET /v1/connectors/{connector_id}/capabilities` (ConnectorRead) once per mount and only for a ConnectorOperate role (admin / executive / manager); analyst / employee render nothing and request nothing. Each control needs BOTH that permission and the exact identifier in the per-connector response: `test_connection` -> Test Connection, `discovery` -> Run Discovery, `sync` -> Sync Now (`POST .../sync`, no body, server-recorded Manual); `incremental_sync` is the hint under the one Sync button, never a second button. Backfill, Polling, webhook and grpc_streaming never become row controls (Odoo's specialised Rebuild Events drawer is the only backfill UI). Nothing is inferred from source_system, connector_type, transport_mode or registration flags; loading and any load failure (403 / 404 / 409 / 5xx / malformed / another connector's id) offer no operation, with explicit Retry only for transient failures; a 404 reloads the list. One activation = one connector-id request with no body, fenced per row while pending, never retried; Discovery reports H1c coverage (missing event types listed) and never declares. The page list is not reloaded automatically after an operation (its reload unmounts every row and would erase the result); a successful sync reports its completion through `onLatestSync`. Business Central therefore gains Test Connection / Run Discovery / Sync Now and no Backfill or scheduled Polling, purely from its capability response. Tests: generic row (capability matrix, BC, failure, roles, operations, multi-instance, a11y, privacy, source guards), page + roles + registry + client, backend contract pin; 17 / 17 mutation probes caught.
62. **AF-5-H1 — Real-browser harness prerequisite — DONE + PUSHED** (2026-10-05; commit `test: add frontend browser harness`; test infrastructure only, no product, backend or migration change). AF-5 had blocked at its tooling gate (no real-browser runner existed). Playwright (`@playwright/test` 1.63.0, web-dashboard devDependency only; lockfile adds exactly `@playwright/test`, `playwright`, `playwright-core`) is adopted for isolated frontend real-browser tests; Chromium (Playwright build 1243) is provisioned machine-locally under `%LOCALAPPDATA%\ms-playwright` and never committed. `apps/web-dashboard/playwright.config.ts` runs `browser/**/*.pw.ts` (suffix keeps them out of Vitest) against its own Vite server on `127.0.0.1:5199` (never the operator's 5174) with `VITE_ORQENTRA_API_URL` / `VITE_ORQENTRA_IAM_URL` pointed at the unresolvable `api.orqentra.test` / `iam.orqentra.test`; projects `chromium-desktop` 1440x900 and `chromium-tablet` 1024x768; traces OFF (they would record request bodies), screenshots only on failure into the git-ignored `browser/.artifacts/`. `browser/harness.ts` routes every request: frontend origin continued, mock origins fulfilled only by registered mocks (calls recorded in memory with body text), everything else aborted and recorded, and the fixture fails any test that produced an unexpected request or foreign WebSocket. The session is a mocked IAM refresh returning an unsigned synthetic JWT — no password, token or production auth bypass. `pnpm --filter @orqentra/web-dashboard test:browser` runs it. The smoke (5 tests x 2 viewports, 10 / 10) proves Add Connector opens one Fluent dialog in real Chromium with the mocked catalog, focus enters the modal and returns to Add Connector, keyboard Tab / Enter / Space / Esc works, request bodies, storage and console are inspectable, and an escape attempt is blocked; 6 / 6 harness mutation probes caught. It does NOT close any AF-5 obligation.
63. **AF-5 — Add Connector accessibility + browser + regression closeout — DONE + PUSHED** (2026-10-05; commit `fix: keep connector workflow focus and row actions reachable`; frontend + browser tests + docs; backend, migrations and runtime unchanged). Run on the AF-5-H1 Playwright / Chromium harness (build 1243) at 1440x900 and 1024x768 against a stateful synthetic ConnectorWorld (registration, configuration revision / ETag / write-only secret, Test, Discovery coverage, declaration read / replace, per-connector capabilities, Sync) with the fail-closed network guard. Proven in real Chromium: the AF-1 entry (keyboard, one dialog, accessible title / description, announced loading, server order, settled focus return after Esc and Close); one representative KEYBOARD-ONLY Add flow type → review → Create (one POST under double activation, catalog-derived body) → configuration (Tab / Shift+Tab stay inside, field errors associated, write-only secret) → Verify (no automatic Test) → Test (one body-less POST, verified only after the authoritative re-read) → Discovery (not automatic, missing types listed, nothing declared) → explicit declaration (re-read, current ∪ missing catalog object, one PUT, no fence field, Discovery not re-run) → Finish (truthful notice; connector stays); a failed Test; partial recovery after a closed configuration (no DELETE, no second POST, row Configure recovers); catalog failure; Business Central generic row (Configure / Test / Run Discovery / Sync Now; no Incremental button, Backfill or Polling) with fenced, announced, body-less, unretried operations; a 403 operation; Odoo's specialised row (generic row and capability route unused); two same-source instances isolated; capability failure fails closed with explicit Retry. A rAF modal probe proved for every test: never two dialogs at once, never focus outside the active modal or on BODY for > 250 ms. The per-test synthetic secret appeared ONLY in the one configuration PUT — never in other requests, URL, storage, console, page errors or the DOM after save; traces off. Observed origins: the isolated frontend (HTTP + Vite HMR socket) and the two mock origins only; unexpected requests 0. THREE NARROW FRONTEND FIXES the browser exposed: (1) Verify's pending actions used `disabled`, dropping focus out of the modal (Tabster restored it to Add Connector behind it) — now `disabledFocusable`, and focus moves to Finish when Declare is removed; (2) at 1024 px the connector table's fixed columns collapsed the Connector column to 0 px so row controls lay under neighbouring cells — the table now has a 1000 px minimum inside a horizontally scrolling region (desktop unchanged); (3) the AF-4 generic row's capability alert did not wrap, leaving its Retry under the next cell — its MessageBars are now `layout="multiline"`. No new semantics. Browser 32 / 32 (x3 stable); Vitest 49 files / 821; browser mutation probes 20 / 20 caught. **ADD CONNECTOR FRONTEND WORKFLOW — DONE + VERIFIED.**
64. *(Superseded 2026-10-05 by item 65.)* **NEXT: NO NAMED FRONTIER.** The roadmap opened no next numbered phase after the Add Connector workflow; its remaining scope — connector suites (ERP / collaboration / IT / industrial) and the downstream platform services — was NOT STARTED and needed an explicit selection and authorization before any work began.
65. **NEXT FRONTIER SELECTION — operator selected Option A (2026-10-05): Build Order Step 13 — "Build entity registry, alias matching, merge proposals, and dependency graph bootstrapping" is the current named frontier.** The selection audit was read-only and had no commit. No new top-level phase was invented. ERP connector selection is not restarted, and anomaly detection is not started.
66. **Step 13 entity registry — AUDIT + DESIGN — DONE + PUSHED** (2026-10-05; documentation only; commit `docs: design entity registry and resolution`; no executable, migration, configuration or runtime change; V043 head, V044 ABSENT). The design is in `docs/03_BACKEND_RULES.md` → "Build Order Step 13" (decisions D-S13-1 … D-S13-15 and slices S13-1 … S13-9 + S13-G). The companion sections are in docs 04 / 05 / 07 / 08 / 09.
    - **Audit:** resolve's PostgreSQL exact lookup and fuzzy match are placeholders. Every event gets a non-persisted `ent_proposed_<uuid>`, which changes on redelivery. Resolve has no PostgreSQL access or role, `orqentra_api` has no entity grant, `EntitiesController` returns 501 on all five routes (with a wrong `{id:guid}` constraint for `TEXT ent_…` ids), `EntitiesPage` is a placeholder, and there is no graph engine.
    - **Input contract — STEP 13 DESIGN BLOCKER — ENTITY INPUT CONTRACT GAP.** `source_raw` is a display label, not an identifier. The organization / connector / source model / source record id are present (the last two as the adapter-stamped `_source_record_model` / `_source_record_id`). Entity type, eligibility and a clean name are absent, so they are resolved by prerequisite slice S13-1 (catalog-owned entity subject per source model + `_source_entity_type` / `_source_entity_name` carriers).
    - **Identity:** the exact key is corrected to `(organization_id, connector_id, source_model, source_id)`, because of the V038 multi-instance invariant and per-model Odoo ids. Canonical ids are `ent_<uuid>`; a display name is never identity.
    - **Matching:** the company-name normalizer is reused with its shared vectors. Jaro-Winkler runs over code points. **Auto-link `> 0.92`, unique and cross-source only; proposal `0.75 <= s <= 0.92`; new `< 0.75`.** The existing code's `>=` at 0.92 is corrected, and the thresholds become constants. Candidates are bounded by pg_trgm + `LIMIT 50`.
    - **Creation:** atomic transactions under the alias UNIQUE key (`23505` → one retry), with no advisory lock. Order: PostgreSQL commit → Redis → publish → offset. Infrastructure failure is never "no match". Resolve stays at-least-once.
    - **Proposals:** unordered-pair partial unique; created only at canonical birth; approve = target survives, aliases move, loser `merged` with a one-hop `merged_into_id`, siblings `superseded`; reject persists and is never auto-re-proposed; 409 `ENTITY_MERGE_CONFLICT`; audit in the same transaction.
    - **API / UX:** `EntityRead` (admin, analyst) and `EntityManage` (admin) policies over the unchanged V028 roles. The admin merge-review UI has no graph view.
    - **Historical events:** **FORWARD ONLY.**
    - **Graph:** **DEFER GRAPH BOOTSTRAPPING UNTIL STEP 12 GRAPH ENGINE.**
    - **Migration:** **FUTURE V044 REQUIRED** (responsibilities only, recorded in docs/04). The new `orqentra_resolve` role and grants are operator scripts.
    - *(Resolved by item 68.)* **Operator decisions that were pending:** D-S13-2 entity type vocabulary (recommended: add `party`, `product`) and D-S13-12 pg_trgm extension. **Both APPROVED 2026-10-05.**
67. *(Superseded by items 68–69: the D-S13-2 gate is closed.)* **NEXT: S13-1 — entity subject contract** (separately authorized connector change, gated on the D-S13-2 vocabulary approval): catalog-owned entity class per Odoo source model (`res.partner` → `party`, `product.template` → `product`, all other models and Business Central → none) and the `_source_entity_type` / `_source_entity_name` carriers, with catalog ↔ mapper guard and mock-source tests. **Not started.**
68. **Step 13 design correction + operator decision closeout — DONE + PUSHED** (2026-10-05; documentation only; commit `docs: close entity registry design decisions`; no executable, test, migration, SQL, configuration or runtime change; V043 head, V044 ABSENT, pg_trgm installed nowhere).
    - **D-S13-2 APPROVED:** vocabulary `equipment, team, location, system, person, party, product` (no customer/vendor split, no `company` type, no free-form adapter strings). S13-1 mapping: `res.partner` → `party`, `product.template` → `product` only; no Business Central mapping.
    - **D-S13-12 APPROVED:** pg_trgm in the future V044 for **candidate retrieval / bounding only** (`LIMIT 50`). The flow is pg_trgm → Jaro-Winkler → the unchanged thresholds.
    - **D-S13-16 frozen** (`docs/03_BACKEND_RULES.md`):
      - **Fingerprint:** `evidence_fingerprint` = `v<MATCHING_POLICY_VERSION>:` + SHA-256 over the length-prefixed tuple (domain tag, policy version, organization, type, `LEAST` / `GREATEST` canonical ids under `COLLATE "C"`, normalized names bound to pair positions). Source identity, score, message identity, timestamps and payload are excluded. HMAC was rejected (no new secret); the privacy threat check is recorded.
      - **Evaluation:** a per-alias `subject_evidence_digest` triggers the **evidence-change re-evaluation** on an exact hit. The **two evaluation points** (birth, re-evaluation) resolve the earlier birth-only contradiction. Re-evaluation proposes only in the proposal band, never re-links, and never changes the event.
      - **Suppression / reopen:** V044 **U1** (organization, pair, fingerprint) covers all statuses; **U2** allows one pending per pair. Same rejected evidence is suppressed; materially changed proposal-band evidence produces exactly one new pending row. Approved pairs are never evaluated. `superseded` is set only by an API approval that retired an entity.
      - **Immutability and authority:** terminal rows are guarded immutable by a V044 trigger. The resolver gains exactly one column-scoped UPDATE (`entity_aliases.subject_evidence_digest`).
    - The API adds `origin` to proposals; the UX reject wording is corrected; tests and the non-vacuity plan are extended.
69. *(Superseded by items 70–71.)* **NEXT: S13-1 — entity subject contract** — NOT IMPLEMENTED; requires separate explicit authorization. Unblocking criteria met: D-S13-2 and D-S13-12 recorded APPROVED; evidence fingerprint, reopen / suppression and proposal timing frozen; V044 uniqueness design updated; privacy review closed; tests and non-vacuity updated; the docs consistent. **Future V044: REQUIRED BY DESIGN / ABSENT. S13-G graph bootstrap: BLOCKED ON STEP 12 GRAPH ENGINE.**
70. **Step 13 — pending-proposal staleness + attribution design correction — DONE + PUSHED** (2026-10-06; documentation only; commit `docs: fix entity proposal staleness design`; no executable, test, migration, SQL, configuration or runtime change; V043 head, V044 ABSENT). Design: `docs/03_BACKEND_RULES.md` D-S13-17.
    - **Upheld:** the alias digest UPDATE, terminal immutability, and no silent re-link.
    - **Rejected and corrected:** "pending proposals are never replaced". A pending proposal attributed to an alias whose material evidence changes becomes `superseded (evidence_changed)` before anything else, and is never left approvable. The new evidence is then evaluated with the approved flow: proposal band → exactly one replacement; auto-link band → none and no re-point; new band → none.
    - **Attribution:** `entity_merge_proposals.subject_alias_id` (NOT NULL; composite FK to a new `entity_aliases UNIQUE (organization_id, id)`; immutable; survives merges; not API-exposed).
    - **Supersede metadata:** `superseded_at` and `superseded_reason` (`evidence_changed` | `entity_merged`). `reviewed_by` / `reviewed_at` stay operator-only. Exact consistency CHECKs are recorded.
    - **Uniqueness:** U1 (evidence history), U2 (one pending per pair), U3 (one pending per triggering alias).
    - **Transition guard:** a SECURITY INVOKER trigger (V042 pattern) bound to `current_user`. The resolver may perform only `pending → superseded (evidence_changed)`; the API may perform approve, reject and `superseded (entity_merged)`; any other role is refused, terminal rows are immutable, and there is no DELETE. The resolver gains column-scoped `UPDATE (status, superseded_at, superseded_reason)` on proposals.
    - **Transactions and locking:** the evidence-change transaction is frozen as alias lock → digest re-check → retrieval / scoring → lock the attributed pending row → supersede → insert any replacement → write the digest last → commit → Redis. The API approval lock order is alias → proposal, so approve versus supersede has exactly one winner (409 `ENTITY_MERGE_CONFLICT` for the loser).
    - The API, UX, security, test and non-vacuity docs are updated.
71. *(Superseded by items 72–73.)* **NEXT: S13-1 — entity subject contract** — NOT IMPLEMENTED; requires separate explicit authorization. Step 13: IN PROGRESS; design DONE; decision closeout DONE; staleness / attribution correction DONE + PUSHED. **Future V044: REQUIRED / ABSENT. S13-G: BLOCKED ON STEP 12 GRAPH ENGINE.**
72. **S13-1 — ENTITY SUBJECT CONTRACT — DONE + PUSHED** (2026-10-06; commit `feat: add Odoo entity subject carriers`; Odoo connector code inside `orqentra-api` + tests + docs only; record in `docs/06_CONNECTOR_FRAMEWORK.md` → "S13-1").
    - **Catalog and carriers:** the closed vocabulary is `Connectors/Framework/EntitySubjectTypes.cs` (the seven D-S13-2 literals). The per-model descriptor `OdooEntitySubject` (type, name field) is catalog metadata on `IOdooModelSyncAdapter` / `OdooAdapterBase`, declared only by `res.partner` (`party`, `name`) and `product.template` (`product`, `name`). `OdooAdapterBase.MapRecord` is now a template method (each model's `MapRecordCore` → one stamping step), so every path (sync and backfill) is covered and no mapper names a type. Eligible events with a non-blank string name get `_source_entity_type` + `_source_entity_name` appended to `payload`, verbatim.
    - **Unchanged:** ineligible models (`product.product`, the other 16, all of Business Central) are byte-identical, the same object never re-serialized. An unusable name (missing, null, Odoo `False`, blank, non-string) gives neither carrier and no fallback. Leaked reserved keys are removed; vendor keys never reach the envelope. `_source_record_id`, event types, declarations, H1 / fence, `source_system`, capabilities, AC-0 and the pipeline are unchanged.
    - **Not touched:** resolver, API outside the Odoo adapter, frontend, Business Central, migrations, SQL, operator scripts, configuration and real development. V043 is unchanged; V044 and pg_trgm are absent.
    - **Tests:** `OdooEntitySubjectContractTests` 38/38. API aggregate 4843 total / 4365 passed / 0 failed / 478 infrastructure-gated skips. Odoo filter 1114/1062/0/52; Business Central filter 770/744/0/26. The pipeline jest suites pass unchanged. The ingest pipe probe was temporary and not committed. Mutation probes: **19/19 caught**, restored byte-identically.
    - **Recorded impact:** eligible events get a one-time new ingest idempotency key after deployment. Not deployed.
73. *(Superseded by items 74–75.)* **NEXT: S13-2 — DATABASE AUTHORITY** — NOT STARTED; requires separate explicit authorization. The resolver does not consume the carriers yet. **Future V044: REQUIRED / ABSENT. S13-G: BLOCKED ON STEP 12 GRAPH ENGINE.**
74. **S13-2 — DATABASE AUTHORITY — DONE + PUSHED** (2026-10-06; commit `feat: add entity registry database authority`; migration + operator SQL + tests / harness + docs only; record in `docs/04_DATABASE_SCHEMA.md` → "S13-2").
    - **V044:** `migrations/postgresql/V044__entity_registry_authority.sql`, **FROZEN at SHA-256 `e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c`, NOT APPLIED to real development**. It refuses unless SUPERUSER / BYPASSRLS and unless all three entity tables are empty, before any change. It adds pg_trgm (IF NOT EXISTS + assertion); the canonical type vocabulary, `name_key`, status / merge pointer, CHECKs, composite key, self FK and trigram + candidate indexes; the alias exact identity `(organization_id, connector_id, source_model, source_id)` with founding / link-method / digest and tenant-safe FKs (the V009 key retired); proposal attribution, evidence, origin, supersede metadata, the four-status CHECK and U1 / U2 / U3; and the SECURITY INVOKER role-aware transition guard. RLS and FORCE are unchanged; no role, grant or policy.
    - **Operator tooling (source only; NOT provisioned live; no credential):** `orqentra_resolve_bootstrap.sql` and `orqentra_resolve_grants.sql` (exact posture; the 50-column matrix byte-identical in both); a V044-conditional entity section in `orqentra_api_grants.sql` (S13-6 columns only; no digests, INSERT or DELETE; the other grants unchanged).
    - **pg_trgm migration-authority gate** passed on disposable PostgreSQL 16.14 (trusted extension; the migration identity installs it; IF NOT EXISTS is idempotent; the container-init path is proved).
    - **Proof:** `scripts/test-entity-registry-authority-harness.ps1` **195 / 195** (3 clean controls, **26 / 26 mutations caught**). `EntityRegistryDatabaseAuthorityGuardTests` 10 / 10, plus 2 / 2 C# mutation probes. API aggregate 4853 / 4375 / 0 failed / 478 skipped. Scheduler authority harness 200 / 200 and scheduler e2e harness 82 / 82 (both now `-target=043`). Scheduler credential / runtime harnesses: unexecuted (pre-flight refusal: the live SI-5 credential is present).
    - **Untouched:** resolver, API C#, frontend, Odoo, Business Central, configuration, Docker runtime, Polling, Scheduler Identity, E6 / F3 / F4 / F5 / barrier, and real development. V043 is frozen and unchanged.
75. *(Superseded by items 76–77.)* **NEXT: S13-3 — RESOLVER CORE, NOT MOUNTED** — NOT STARTED; requires separate explicit authorization. **S13-G: BLOCKED ON STEP 12 GRAPH ENGINE.**
76. **S13-3 — RESOLVER CORE, NOT MOUNTED — DONE + PUSHED** (2026-10-07; commit `feat: add unmounted entity resolver core`; resolver-local code + tests / harness + the `pg` dependency + docs; record in `docs/03_BACKEND_RULES.md` → "S13-3 — resolver registry core, as delivered").
    - **Core:** `services/orqentra-resolve/src/entity-registry/` — `subject-carrier.ts`, `entity-vocabulary.ts`, `name-key.ts`, `jaro-winkler.ts`, `matching-policy.ts`, `evidence-digest.ts`, `canonical-id.ts`, `pg-entity-registry.ts`, `entity-cache.ts`, `registry-errors.ts`, `registry-result.ts`. PostgreSQL is the authority; one transaction per operation with a transaction-local tenant context; only the alias-identity 23505 is retried, exactly once; U1 / U2 / U3 suppress through `ON CONFLICT DO NOTHING`; infrastructure failure always throws.
    - **NOT MOUNTED:** `entity-registry-not-mounted.spec.ts` pins the `main.ts` import closure, the `AppModule` provider graph, `ResolutionService`, the placeholder `EntityRegistryService` and the Kafka consumer; `EntityRegistryDatabaseAuthorityGuardTests` now allows the `pg` dependency and keeps the driver and `orqentra_resolve` out of every mounted resolver file. The live path still emits `ent_proposed_<uuid>`.
    - **Proof:** `scripts/test-resolve-registry-core-harness.ps1` 128 / 128 checks (disposable PostgreSQL 16, Flyway V001 → V044, committed bootstrap + grants, a DIRECT LOGIN as `orqentra_resolve`); integration 32 / 32; resolver suite 464 passed / 8 infrastructure-gated skips; mutation matrix 36 / 36 caught, every file restored byte-identically.
    - **Untouched:** V043, V044 (SHA re-verified), Kafka runtime, API production, frontend, Odoo, Business Central, configuration, Docker runtime, Polling, Scheduler, and real development. No V045, no credential.
77. *(Superseded by items 78–79.)* **NEXT: S13-4 — RESOLVER MOUNT** — NOT STARTED; requires separate explicit authorization. **S13-G: BLOCKED ON STEP 12 GRAPH ENGINE.**
78. **S13-4 — RESOLVER MOUNT — DONE + PUSHED** (2026-10-07; commit `feat: mount persistent entity resolver`; record in `docs/03_BACKEND_RULES.md` → "S13-4 — resolver mount, as delivered", proof in `docs/09_TESTING_RULES.md` → "S13-4").
    - **Persistent core:** MOUNTED IN SOURCE (`src/config/resolve-env.ts`, `src/bootstrap.ts`, `src/entity-mount/`, `AppModule.forRoot`, `ResolutionService`, readiness). **Checked-in activation: FALSE** (`ENTITY_REGISTRY_PERSISTENT_ENABLED` absent = off; only exactly `true` enables; anything else refuses startup).
    - **Enabled behaviour:** startup proves the `orqentra_resolve` posture + frozen V044 contract from PostgreSQL (fail closed; a V043 database, the owner role, a SUPERUSER / BYPASSRLS drift, a wrong password or an unreachable host all refuse); valid approved subjects resolve through PostgreSQL; **cache: survivor-safe — PostgreSQL remains liveness authority** (every hit confirmed or overwritten); eligible infrastructure failure throws → redelivery, never `ent_proposed_*`; ineligible events keep the legacy path; wire contract unchanged; classify / enrich unchanged.
    - **Proof:** `scripts/test-resolve-mount-harness.ps1` 74 / 74 checks (disposable Kafka + Redis + PostgreSQL, literal `orqentra_resolve`); mounted E2E 34 / 34; resolver suite 546 passed / 40 infrastructure-gated skips (in-harness); mutations 21 / 21 caught (4 E2E-required mutations additionally failed the mounted E2E on its own); C# guard advanced (64 / 64 with the fixture gate, 4 / 4 probes).
    - **Not done (by design):** no live deployment, no V044 application, no pg_trgm install, no credential, no compose / launcher change, no API / UI, no V045.
    - **S13-3 evidence correction:** the S13-3 record's "second, fully unattended" mutation run was invalid (a `$null` exit code from `Start-Process` counted every mutant as caught). The harness was fixed and the S13-3 matrix re-run on 2026-10-07: 127 / 127 checks, 36 / 36 caught with real exit codes (`docs/09_TESTING_RULES.md` → S13-3, corrected run note).
79. *(Superseded by items 80–81.)* **NEXT: S13-5 — CREDENTIAL + RUNTIME TOOLING** — NOT STARTED; requires separate explicit authorization. **S13-G: BLOCKED ON STEP 12 GRAPH ENGINE.**
80. **S13-5 — CREDENTIAL + RUNTIME TOOLING — DONE + PUSHED** (2026-10-07; commit `feat: add resolver credential runtime tooling`; record in `docs/03_BACKEND_RULES.md` → "S13-5 — resolver credential + runtime tooling, as delivered", proof in `docs/09_TESTING_RULES.md` → "S13-5").
    - **Resolver credential tooling:** IMPLEMENTED IN SOURCE, DISPOSABLE-PROVEN, **NOT PROVISIONED LIVE** (`scripts/resolve-db-credential.ps1`; store `%USERPROFILE%\.orqentra-pg-resolve.xml`, never created on this workstation).
    - **Runtime launcher / tooling:** IMPLEMENTED IN SOURCE, DISPOSABLE-PROVEN, **NOT ACTIVATED LIVE** (`scripts/resolve-runtime.ps1`, `infra/docker/docker-compose.resolve-db.yml`).
    - **Proof:** `scripts/test-resolve-credential-runtime-harness.ps1` 89 / 89 suite checks (run 2); the matrix run 214 / 214 checks; static guard `scripts/test-resolve-tooling-guard.ps1` 49 / 49; bounded-process self-test 8 / 8; mutations 28 / 28 caught (21 by the static guard, 7 by the disposable suite with recorded evidence); C# guard + fixture gate 64 / 64.
    - **Unchanged:** V044 (frozen, source only, NOT applied live), real development (V043), the live resolver, Kafka, Redis, Odoo, Business Central, Scheduler Identity, Polling. No V045, no API / UI.
    - **S13-3 evidence (corrected record retained):** 127 / 127 checks, 36 / 36 mutations caught with real exit codes.
    - **Verification closeout (2026-10-08; commit `test: harden resolver grant verification proof`): S13-5 — DONE + VERIFIED.** Credential / runtime tooling: DONE + PUSHED. Grant-verification non-vacuity: **DIRECTLY PROVED** (grant drift refused with exactly `[refusal: GRANT_DRIFT]` by verify-role, rotate and the activation preflight; the gate-removal mutant passes the same fixture and is caught by the targeted assertion itself). The earlier indirect grant-mutation evidence is **SUPERSEDED / NOT AUTHORITATIVE**. Full matrix 240 / 240, 28 / 28 caught (grant / posture / V044 gate removals each DIRECT). V044 FROZEN / NOT APPLIED LIVE; real development UNCHANGED / V043. Record: `docs/09_TESTING_RULES.md` → "S13-5 verification closeout".
81. *(Superseded by items 82–83.)* **NEXT: S13-6 — ENTITY / PROPOSAL API** — NOT STARTED; requires separate explicit authorization. **S13-G: BLOCKED ON STEP 12 GRAPH ENGINE.**
82. **S13-6 — ENTITY / PROPOSAL API — DONE + PUSHED** (2026-10-08; commit `feat: add entity proposal api`; record in `docs/03_BACKEND_RULES.md` → "S13-6 — entity / proposal API, as delivered", contract in `docs/05_API_SPEC.md` → "S13-6 — the contract as implemented", proof in `docs/09_TESTING_RULES.md` → "S13-6").
    - **Entity / proposal API:** IMPLEMENTED IN SOURCE, DISPOSABLE-PROVEN, **NOT DEPLOYED LIVE**. Exactly the five frozen routes (`GET /v1/entities`, `GET /v1/entities/{ent_<uuid>}`, `GET /v1/entities/proposals`, `POST /v1/entities/proposals/{uuid}/approve`, `.../reject`); `EntityRead` (admin, analyst) / `EntityManage` (admin) over the unchanged V028 roles (no IAM / token change); tenant from the token + FORCE RLS as the literal `orqentra_api`; privacy-safe byte-identical 404s; explicit minimized DTOs (no fingerprint, digest, attribution or founding identity); the row-locked, pending-only, target-survives merge transaction with alias move, one-hop re-pointing, sibling `entity_merged` supersession and an in-transaction audit row; bodiless reject; 409 `ENTITY_MERGE_CONFLICT` for terminal rows and lost races. No PATCH / create / delete / graph route.
    - **Proof:** `scripts/test-entity-api-harness.ps1` (disposable postgres:16 at frozen V044; committed API grants unmodified; literal `orqentra_api` and `orqentra_resolve`): suites 119 / 119 (74 no-database + 35 real-PostgreSQL cases + 10 S13-2 guard), 0 skipped; mutation matrix **36 / 36 caught DIRECTLY** by their named target tests (107 / 107 harness checks; controls green before and after; no unknown exit; every file restored byte-identically; four environment mutations reverted with the role surfaces byte-identical); the full real-PostgreSQL Tenancy regression on V044 427 passed / 0 failed / 38 skipped; the API aggregate 4449 passed / 0 failed / 503 infrastructure-gated skips.
    - **Unchanged:** V044 (frozen `e85b76e6…167c`, source only, NOT applied live), no V045, the S13-2 grant scripts, the resolver (algorithms, cache, Kafka, activation) and its S13-5 tooling, Odoo, Business Central, Scheduler Identity, Polling, the frontend. Real development unchanged (V043); no live API restart, no live resolver credential or activation.
    - **Retained evidence:** S13-3 127 / 127, 36 / 36 genuine mutations; S13-5 240 / 240, 28 / 28 with the direct `GRANT_DRIFT` catch.
83. *(Superseded by items 84–85.)* **NEXT: S13-7 — MERGE REVIEW UI** — NOT STARTED; requires separate explicit authorization. **S13-G: BLOCKED ON STEP 12 GRAPH ENGINE.**
84. **S13-7 — MERGE REVIEW UI — DONE + PUSHED** (2026-10-09; commit `feat: add entity merge review ui`; record in `docs/07_UI_UX_SPEC.md` → "S13-7 — as delivered", proof in `docs/09_TESTING_RULES.md` → "S13-7 — what was proven and how").
    - **Entities frontend: IMPLEMENTED IN SOURCE. Merge Review UI: IMPLEMENTED IN SOURCE.** `apps/web-dashboard` only, NOT deployed: the Entities page (list with the frozen `type` / `status` / `q` filters, cursor Load more without a fake total, detail drawer with aliases, truncation notice and merged history → explicit survivor) and the merge-review tab (pending default; approved / rejected / superseded read-only history; SOURCE → TARGET with "target survives"; score with the frozen review band; admin-only, pending-only Approve / Reject through one confirmation dialog; bodiless POSTs; no optimistic finalization; 409 / 404 → re-read with safe copy; 5xx / network → unconfirmed, nothing changed; deterministic focus). Analysts read everything with no action controls; manager / executive / employee get no navigation, no functional page and no request. Exactly the five S13-6 routes; no internal fingerprint / digest / attributed-alias field in any frontend type, DOM, log or storage. No graph UI, no entity edit.
    - **Proof:** S13-7 Vitest 93 / 93; Playwright 46 / 46 (desktop + tablet, fail-closed mocked network, sentinel absence, zero unexpected requests); mutation 32 / 32 caught directly (harness 73 / 73; controls green before and after). Regression: Vitest aggregate 914 / 914 (baseline 821 / 821; known-hanging `GlobalSearch.test.tsx` excluded and still hanging identically at baseline); full Playwright 78 / 78; `tsc` shows only the 9 pre-existing baseline errors.
    - **Unchanged:** S13-6 backend (controller and DTO hashes pinned by the new contract guard), the resolver, connectors, V043, V044 (frozen `e85b76e6…167c`, NOT applied live), no V045, no grant, no live frontend / API deploy or restart, no resolver activation. Real development unchanged (V043).
    - **Retained evidence:** S13-6 API aggregate 4449 / 0 / 503 skips, V044 Tenancy 427 / 0 / 38, mutation 36 / 36, harness 107 / 107, controls 119 / 119; S13-3 127 / 127, 36 / 36; S13-5 240 / 240, 28 / 28.
85. *(Superseded by items 86–87.)* **NEXT: S13-8 — DISPOSABLE E2E** — NOT STARTED; requires separate explicit authorization. **S13-G: BLOCKED ON STEP 12 GRAPH ENGINE.**
86. **S13-8 — DISPOSABLE E2E — DONE + VERIFIED + PUSHED** (2026-10-10; commit `test: prove entity registry disposable e2e`; proof in `docs/09_TESTING_RULES.md` → "S13-8 — what was proven and how").
    - **Cross-service entity path: DISPOSABLE-PROVEN.** S13-1 Odoo mapper output (parity-pinned fixture) → real Kafka → the REAL persistent `orqentra-resolve` container (activated only by the real S13-5 tools, TEMPORARY credential store, as `orqentra_resolve`) → PostgreSQL at the frozen V044 → the REAL `orqentra-api` process as `orqentra_api` (real RS256 validation against a per-run key; no auth bypass) → the REAL dashboard in Chromium (entity routes forwarded, never mocked) → approve / reject → the resolver after the merge. Proved: new subject, replay, product, ineligible legacy, per-connector exact identity, Jaro-Winkler auto-link (not pg_trgm), proposal band (subject emitted), analyst read-only + API 403, admin browser approval with the full target-survives merge transaction (aliases moved, founding kept, one-hop re-point, sibling `entity_merged`, audit), resolver after the merge with and without a stale cache (survivor only), browser rejection + suppression + evidence-change re-proposal, a REAL 409 from a resolver supersede, tenant isolation across resolver / API / browser, PostgreSQL / Redis outage and genuine publish failure with redelivery, exact final counts, the S13-1 idempotency-key rehearsal.
    - **Proof:** CONTROL 29 / 29 Playwright (desktop G0–G8 + tablet) before and after; S13-1 fixture parity 2 / 2; static cross-slice guard green; mutation matrix 28 / 28 counted mutants (25 in run A + 3 repaired in run B; 1 equivalent excluded) caught directly. No production source changed (guard + git).
    - **Unchanged:** every production service, V043, V044 (frozen `e85b76e6…167c`, NOT applied live), no V045, no grant, no live deploy / restart, no resolver credential or activation, no vendor contact. Real development unchanged (V043). Frontend baseline debt retained as is (9 pre-existing tsc errors; `GlobalSearch.test.tsx` hang).
87. *(Superseded by items 88–89.)* **NEXT: S13-9 — REAL-DEVELOPMENT CUTOVER** — NOT STARTED; requires separate explicit authorization. **S13-G: BLOCKED ON STEP 12 GRAPH ENGINE.**
88. **S13-9A — REAL-DEVELOPMENT CUTOVER PREFLIGHT — PRE-CUTOVER READINESS GO** (2026-10-11; read only + documentation; commit `docs: record entity cutover preflight`; record and frozen S13-9B order in `docs/03_BACKEND_RULES.md` → "S13-9A").
    - **Verified read-only:** HEAD `6e9c9e26…` clean / synchronized; live head **V043** (0 failed, no 044 row; Flyway validate 45, V044 the only pending); entity tables **0 / 0 / 0** with FORCE RLS; **pg_trgm 1.6 already in `public`** (docker init — corrects "not installed live"); `orqentra_resolve` absent, no resolver store; `orqentra_api` = the committed non-entity grants, no entity privilege; `orqentra_scheduler` exact, credential consistent; E6 barrier `95ce1450…8c6c` exact, legacy ingest retired; 12 containers stable (resolve still the pre-S13 `00836480…` image, lag 0; DLQ 0 / 226 / 0); API / IAM / frontend NOT running, so Polling executes nothing.
    - **Gates cleared:** Docker Hub + npm reachable again (one `node:20-alpine` pull, 12 s); resolver image and API proof-built from HEAD (non-live outputs); durable Vault was SEALED → unsealed by the operator by hand (no secret seen by Claude); backup `pg_dump -Fc` + disposable restore fingerprint-identical (amendment: pre-create `orqentra_scheduler` NOLOGIN in the disposable cluster); operator stores byte-identical throughout; S13-1 idempotency boundary effect **ACCEPTED by the operator** (11 `res.partner` + 6 `product.template`, all dispatched, 0 pending; payload-independent claim key).
    - **Frozen for S13-9B:** resolver FIRST (activate = deploy + enable), then IAM + API with Polling OFF, then the frontend, a controlled smoke (one benign Odoo edit), then Polling via the launcher override; sequential builds only with ≥ 4 GB free and no `docker-scout` (it drove a 95-minute API build here); forward-only V044; fresh backup + restore proof again.
    - **Unchanged:** V043, V044 (frozen `e85b76e6…167c`, NOT applied), no V045, pg_trgm (not installed by this slice), roles / grants, no credential, no activation, no deploy / restart, Polling, Scheduler, Kafka, Redis, no vendor contact. S13-8 evidence qualification retained as recorded.
89. *(Superseded by items 90–91.)* **NEXT: S13-9B — REAL-DEVELOPMENT CUTOVER EXECUTION** — NOT AUTHORIZED; requires separate explicit authorization. **S13-G: BLOCKED ON STEP 12 GRAPH ENGINE.**
90. **S13-9B1 — DATABASE + RESOLVER CUTOVER — DONE + VERIFIED** (2026-10-11 21:16–21:52Z; operational + documentation; commit `docs: record entity database resolver cutover`; record in `docs/03_BACKEND_RULES.md` → "S13-9B1").
    - **Live now:** **V044 APPLIED LIVE + FROZEN** (exactly once, 21:43:34Z, checksum `865528881`, by `orqentra_dev`; pre / post validate 45; 0 failed; no V045); **pg_trgm PRE-EXISTED** (V044 skipped it); FORCE RLS, invoker transition guard, U1 / U2 / U3, alias identity key and tenant FKs verified; **`orqentra_resolve` LIVE + VERIFIED** (exact posture, exact committed column matrix); **resolver credential LIVE DPAPI + SCRAM VERIFIED** (`%USERPROFILE%/.orqentra-pg-resolve.xml`); `orqentra_api` gained only the S13-2 entity columns; **persistent resolver ACTIVE + HEALTHY** (`orqentra-resolve:local` = `998ce021…`, `entity_registry_persistent` + `entity_registry_database_healthy` true, restart 0, lag 0); rollback tag `orqentra-resolve:pre-s13` = `00836480…`.
    - **Safety:** fresh backup `orqentra-pre-v044-20261011-214140.dump` (608,765 bytes, SHA-256 `750029e0…d002`) restore-proven identical; one build, one restore container, `docker-scout` spike waited out; entity tables 0 / 0 / 0; DLQ / validated / resolved offsets unchanged; barrier unchanged; the 13 prior operator stores unchanged + the intended resolver store.
    - **Still OFF:** API, IAM, frontend, Polling; Odoo / Business Central not contacted; no live smoke; no backfill.
91. *(Superseded by items 92–93.)* **NEXT: S13-9B2 — API + FRONTEND + LIVE SMOKE + POLLING** — NOT AUTHORIZED; requires separate explicit authorization. **S13-G: BLOCKED ON STEP 12 GRAPH ENGINE.**
92. **S13-9B2A — API + IAM + FRONTEND ACTIVATION — DONE + VERIFIED** (2026-10-12; operational + documentation; commit `docs: record entity application activation`; record in `docs/03_BACKEND_RULES.md` → "S13-9B2A").
    - **Entry finding:** the overnight Windows sleep (00:58:58 local) had stopped every live container; with operator approval they were restarted by `docker start` (via `start-local-stack.ps1`, then the six pipeline containers directly after its known ClickHouse healthcheck stop); the persistent resolver configuration survived; the operator unsealed Vault by hand.
    - **Live now:** **IAM LIVE + HEALTHY** (:3101, operator-run launcher with CONFIRM); **API LIVE + HEALTHY** (:5000, HEAD `80cfd294…`, `orqentra_api`, ready without a scheduler probe); **frontend LIVE + SERVING** (S13-7 Vite :5174, local URLs only); **persistent resolver LIVE + HEALTHY**; V044 LIVE + FROZEN; **Polling OFF**; **entity registry EMPTY** (0 / 0 / 0); **vendor contact NONE** (Odoo runs 147, connector runs 0 unchanged). 5-minute stability diff: zero changes.
    - **Deferred to B2B:** the authenticated admin / analyst / 403 entity proof (no operator credential handled in B2A), the controlled Odoo smoke and the Polling restore.
93. *(Superseded by items 94–95.)* **NEXT: S13-9B2B — CONTROLLED ODOO SMOKE + POLLING RESTORE** — NOT AUTHORIZED; requires separate explicit authorization. **S13-G: BLOCKED ON STEP 12 GRAPH ENGINE.**
94. **S13-9B2B — CONTROLLED ODOO SMOKE + POLLING RESTORE — DONE + VERIFIED; S13-9 — REAL-DEVELOPMENT ENTITY REGISTRY CUTOVER — DONE + VERIFIED** (2026-10-12; operational + documentation; commit `docs: close entity registry live cutover`; record in `docs/03_BACKEND_RULES.md` → "S13-9B2B").
    - **Smoke:** operator edit of existing `res.partner` 9 → manual Sync (`fd586417…`, 1 dispatched) → persistent `party` canonical **`ent_818a2d02-3a12-470a-9e8f-1417d80d03cc`** (1 canonical, 1 alias, 0 proposals); second edit of the same record → manual Sync (`ee8efef1…`, 1 dispatched) → **the same canonical, `exact`**, no new row. DLQ unchanged; lag 0.
    - **Authorization live, no bypass:** admin read (UI + `GET /v1/entities` 200); analyst read-only (no controls; direct approve **403**); manager has no Entities. Existing principals, normal logins; no credential handled by Claude.
    - **Polling RESTORED:** API-only relaunch with `Odoo__PollingEnabled=true` in the launcher process (SI-5B method); `scheduler_database_verified` healthy; scheduled ticks `f3c24201…` and `60a3558b…` success (0 dispatched, nothing changed); scheduler session `orqentra_scheduler` NOSUPERUSER / NOBYPASSRLS; checked-in default still false. 6-minute stability: zero differences.
    - **Step 13 status:** S13-1 DONE; S13-2 DONE; S13-3 DONE; S13-4 DONE; S13-5 DONE + VERIFIED; S13-6 DONE; S13-7 DONE; S13-8 DONE + VERIFIED; **S13-9 DONE + VERIFIED**. Entity registry, persistent resolver, Entity API and Entities UI **LIVE**; V044 LIVE + FROZEN; V045 ABSENT. No backfill, historical republish, Business Central operation, rollback or graph work. **Step 13 entity-registry delivery is live and verified.**
95. **S13-G — DEPENDENCY-GRAPH BOOTSTRAPPING: STILL BLOCKED ON THE BUILD ORDER STEP 12 GRAPH ENGINE** (no AGE / Neo4j; `orqentra-graph` README-only). Requires separate roadmap resolution before any graph implementation. No graph delivery is claimed.
96. **S12-G0 — STEP 12 GRAPH-ENGINE GAP AUDIT + DESIGN — DONE + PUSHED** (2026-10-12; read only + documentation; commit `docs: design graph engine foundation`; record in `docs/03_BACKEND_RULES.md` → "S12-G0").
    - **Gap (exact):** no graph engine anywhere; `orqentra-graph` / `-correlate` / `-provision` / `-anomaly` / `-vector` README-only; enrich traversal returns `[]` as success; the resolver routing stamps `graph_engine = 'age'` for every org from a hardcoded default (the `organization_routing_config` table it names does not exist); the live PostgreSQL is the official `postgres:16-alpine` 16.14 with no AGE available (an AGE-capable server image is required); **both dev orgs are `enterprise` → `neo4j`**; no per-org engine / migration / endpoint record; no graph or entity-lifecycle topic (merges publish nothing); ClickHouse `entities` is a JSON string with no per-entity projection; no declarative-dependency contract; `final_severity` never populated.
    - **Frozen design:** `orqentra-graph` sole writer, enrich / correlate read-only traversers, provision owns engine lifecycle; Step 12 = engine, client port + adapters, routing, namespaces, identities, health, bounds, backup; S13-G = nodes, `DEPENDS_ON`, seed / inference / retroactive, maturity; node = (org, canonical id) with type only (no names / payloads); edge = (org, from, to) with confidence / evidence / lag / origin, evidence set-not-incremented; merges resolved through the PostgreSQL survivor mapping + reconciliation rewire; ≤ 5 hops, capped, timed, parameterized, no user Cypher, no cross-org traversal; fail closed, never an empty answer as success.
    - **Operator decisions open:** D-G1 AGE placement (recommend inside the primary PostgreSQL via a derived image on the same pinned Alpine base); D-G2 AGE isolation (recommend per-org graph namespace + defense-in-depth RLS proof); D-G3 local-dev engine for the `enterprise` dev orgs (recommend retiering them to `growth` with approval); D-G4 per-org routing record (recommend yes); D-G5 `DEPENDS_ON` direction (recommend dependent → dependency); D-G6 / D-G7 deferred to S13-G / the enrich mount.
    - **Unchanged:** live state (Flyway 044, registry 1 / 1 / 0, Polling ticking), V044, no V045, every service, Docker / WSL; nothing installed or contacted.
97. *(Superseded by item 98: S12-G1 was authorized after D-G1 / D-G2 Option A and is DONE.)* **NEXT (proposed, NOT authorized): S12-G1 — AGE-capable image source + graph client port + AGE adapter + per-org namespace primitive, disposable proof only** — requires operator decisions D-G1 and D-G2 first and separate explicit authorization. **S13-G remains BLOCKED; Step 14 not started.**
98. **S12-G1 — AGE ENGINE FOUNDATION, SOURCE + DISPOSABLE PROOF — DONE + PUSHED** (2026-10-12; commit `feat: add age graph engine foundation`; record in `docs/03_BACKEND_RULES.md` → "S12-G1").
    - **Decisions:** D-G1 Option A APPROVED for local development (pinned AGE-capable derivative of the live `postgres:16-alpine`; source + disposable proof only); D-G2 Option A APPROVED (per-org namespace from trusted identity, service-mediated access, proven defense in depth); AWS topology DEFERRED; D-G3 … D-G7 open.
    - **Delivered (source):** `infra/docker/postgres/age/Dockerfile` (base digest `16bc17c6…`, AGE 1.6.0 = tag `PG16/v1.6.0-rc0` / commit `2db2f060…`, SHA-512 re-verified each build, signature checked against Apache KEYS; final image `0e6d01d3…`, no toolchain; `$libdir/plugins/age.so` for non-superuser LOAD); `packages/shared-graph` (engine-agnostic port, AGE adapter, namespace primitive `orq_g_<32 hex>`, bounds 5 hops / 100 (max 500) results / 2000 ms (50–4000), typed failures, destroy-on-failure); `scripts/test-graph-age-harness.ps1`. **Not mounted; compose unchanged.**
    - **Proven (disposable):** Flyway V001 → V044 intact on the AGE image; locale / extensions identical to real development; AGE 1.6.0 loads; NOSUPERUSER / NOBYPASSRLS proof roles operate it; two-org isolation through the port; RLS + FORCE RLS on AGE label tables deny cross-org SQL and Cypher reads; **AGE writes bypass RLS WITH CHECK → the org-stamp CHECK refuses every cross-org Cypher write**; bounds, typed failures, idempotent replay (no duplicate elements). Harness **ALL 112 CHECKS PASSED**; mutation matrix **23 / 23 caught directly, 0 false catches**.
    - **AGE caveats recorded:** (1) WITH CHECK bypass (mitigated by the stamp CHECK); (2) SELECT-only roles can Cypher-SET / DELETE within their own tenant, even READ ONLY — read-only enforcement is an S12-G2 problem; (3) variable-length traversal has no interrupt checks — one unreproduced 9-minute runaway observed; client deadline + destroy-on-failure mitigate, server-side residual risk recorded.
    - **Unchanged:** real development (Flyway 044, V044 frozen, V045 absent, no AGE / graph / role, image `fff3594b…`, restart count 0, registry 1 / 1 / 0, resolver / API / IAM / frontend / Polling / Kafka / Redis / Vault), Docker / WSL not restarted, no vendor contact. `docs/02_BUILD_ORDER.md` unchanged.
99. *(Superseded by item 100: S12-G2 was authorized and is DONE.)* **NEXT (proposed, NOT authorized): S12-G2 — runtime graph writer / read identities, grants, credential tooling and graph health / readiness** (disposable proof; must resolve AGE caveat 2 and watch for runaway graph backends). Requires separate explicit authorization. **Live graph engine NOT cut over; S13-G remains BLOCKED; no Neo4j; Step 14 not started.**
100. **S12-G2 — AGE RUNTIME IDENTITIES, GRANTS, CREDENTIAL TOOLING, READ-ONLY / QUERY HARDENING + HEALTH / READINESS — DONE + PUSHED** (2026-10-12; source + disposable proof; commit `feat: harden age graph runtime security`; record in `docs/03_BACKEND_RULES.md` → "S12-G2"). S12-G1 DONE + ACCEPTED.
    - **Finding A closed:** runtime roles have no ag_catalog / graph-schema / table access and no AGE entry point; they call only the `orq_graph` SECURITY DEFINER wrappers (owned by NOLOGIN NOSUPERUSER NOBYPASSRLS executors that own no table). The reader cannot create / merge / set / delete / drop anything by any path (all 42501); fingerprints unchanged.
    - **Finding B closed:** no variable-length AGE traversal; bounded BFS of single hops, each under a server statement_timeout; 5 consecutive 150 ms-budget rounds on a 20,000-neighbour hub return SQLSTATE 57014, caller within budget + 1 s, 0 active backends 1 s later; no runtime termination right.
    - **Also:** port split (traversal / mutation / provisioning); exact posture verifier used by grants script, credential tool and readiness; separate writer / reader DPAPI credential tooling proven with temporary stores; fail-closed health / readiness incl. long-running-backend detection. Harness **ALL 124 CHECKS PASSED**; mutation matrix **26 / 26 caught directly, 0 false catches**.
    - **Unchanged:** real development (Flyway 044, V044 frozen, V045 absent, no AGE / graph / graph role / graph credential, live image and restart count, registry 1 / 1 / 0, resolver / API / IAM / frontend / Polling / Kafka / Redis / Vault); Docker / WSL not restarted; no vendor contact; `docs/02_BUILD_ORDER.md` unchanged.
101. *(Superseded by item 102: S12-G3 was authorized and is DONE.)* **NEXT (proposed, NOT authorized): S12-G3 — per-organization graph routing authority** (requires operator decision D-G4 first): routing record migration (effective engine, migration state, future Neo4j endpoint + Vault credential reference), resolver routing wired to it, graph-client engine selection through it; source + disposable proof. **Live AGE NOT cut over; S13-G BLOCKED; Neo4j NOT started; AWS deferred; Step 14 not started.**
102. **S12-G3 — PER-ORGANIZATION GRAPH ROUTING AUTHORITY — DONE + PUSHED** (2026-10-13; source + disposable proof; commit `feat: add per-org graph routing authority`; record in `docs/03_BACKEND_RULES.md` → "S12-G3"). Item 101 is superseded (S12-G3 authorized and DONE). D-G4 Option A APPROVED and implemented in source.
    - **V045** `V045__organization_graph_routing_authority.sql` — SHA-256 `f7ea0c7ff9731f914f5895697e9ec2002426d1105903b57663f0ec40e58c64f3`, Flyway checksum `108178196`; FROZEN SOURCE-ONLY. `organization_graph_routing`: one row per organization (PK + FK, cascade), effective engine, five-state provisioning / migration model (unprovisioned / ready / target_provisioning / dual_write / rollback_window), target / previous engine, Neo4j endpoint (`neo4j+s://` only) + Vault credential REFERENCE only, DB-maintained revision; RLS + FORCE RLS; route guard (born from the plan, legal transitions only, deleted only with its organization); creation trigger in the same statement as the organization; backfill 1:1 at the plan default, all `unprovisioned`.
    - **Resolver:** hardcoded `'age'` and the Redis routing cache removed; authoritative read under transaction-local tenant context, before any registry write; missing / invalid / unprovisioned / unsupported → typed failure, nothing published; wire unchanged. Database now required in both entity-registry modes. Grant source: column SELECT on three route columns (NOT applied live).
    - **shared-graph:** `graphRouteFromRecord` + `GraphEngineSelector` + `RoutedGraphClientProvider` — no fallback; Neo4j route with no adapter → `engine_unavailable`. Not mounted; no Neo4j adapter.
    - **Proven (disposable):** ALL 208 harness checks passed; fresh + upgrade migrations, corrupt-plan refusal, 81 SQL probes, the production resolver routing path (7 RS ids) and engine selection; mutation matrix 28 / 28 caught directly, 0 false catches; cleanup verified.
    - **Deployment gates:** a resolver built from this source must not go live before V045 + grants + serve-ready routes (all backfilled routes are unprovisioned); `resolve-runtime.ps1 preflight / activate` now refuses on live V044; V044-era disposable harnesses pin no-V045 and refuse at pre-flight (carried debt).
    - **Unchanged:** real development (Flyway 044, V044 frozen, no V045 row, no routing table, image `fff3594b…`, no AGE / graph / role / credential, registry 1 / 1 / 0), resolver / API / IAM / frontend / Polling, Kafka (no publication), Vault, Odoo / BC not contacted, Docker / WSL not restarted by the agent. Dev orgs NOT retiered; D-G3 UNRESOLVED. `docs/02_BUILD_ORDER.md` unchanged.
103. *(Superseded by item 104: S12-G4 was authorized and is DONE.)* **NEXT (proposed, NOT authorized): S12-G4 — Neo4j adapter + single-instance disposable proof** (on demand, never beside the live stack), registered under `neo4j` in `GraphEngineSelector`. Requires separate explicit authorization. **Live graph routing NOT cut over; live AGE ABSENT; D-G3 unresolved; S13-G BLOCKED; Step 14 not started.**
104. **S12-G4 — NEO4J ADAPTER + ISOLATED DISPOSABLE PROOF — DONE + PUSHED** (2026-10-13; source + disposable proof; commit `feat: add neo4j graph adapter foundation`; record in `docs/03_BACKEND_RULES.md` → "S12-G4"). S12-G1 / G2 / G3 DONE + ACCEPTED.
    - **Engine:** official `neo4j:5.26.31-enterprise` (5.26 LTS) pinned by digest `sha256:02d30e0a…f1e2e1ad`; Enterprise is required for RBAC; **Neo4j Evaluation Agreement (`eval`) accepted with explicit operator approval** for this local non-production proof; driver `neo4j-driver` 6.2.0 (Bolt 5.8). Bolt only on 127.0.0.1, HTTP/HTTPS off, TLS REQUIRED (ephemeral CA, process-local trust), usage reporting OFF, `db.transaction.monitor.check.interval=50ms` (required: the 2 s default defeats sub-second timeouts).
    - **Adapter (`packages/shared-graph/src/neo4j/`, NOT mounted):** `Neo4jTraversalClient` / `Neo4jMutationClient` / `Neo4jInstanceProvisioner` (capability split kept), `Neo4jAuthorityBootstrap`, `Neo4jGraphHealth`; one driver import, one Cypher site, parameters only, closed tokens; dedicated-instance binding node `OrqentraInstanceBinding` (unique singleton) checked before every graph operation; exact reader / writer / provisioner RBAC, PUBLIC hardened (no LOAD CSV, no procedure wildcard).
    - **V045 unchanged:** `neo4j_credential_ref` is a non-secret credential ROOT; runtime references derived `<root>/reader`, `<root>/writer` (separate Vault policies possible); provider must return the role's exact principal.
    - **Proven (disposable):** ALL 127 harness checks passed; 27 / 27 Neo4j proofs (TLS, RBAC, tenant binding, idempotency, traversal, wrong-tenant refusal, selector, readiness, server-side timeout ≤ 149 ms with 0 lingering); mutation matrix 28 / 28 caught directly, 0 false catches; cleanup verified.
    - **Recorded limits:** the writer may REMOVE a property it may SET (Neo4j semantics); the provisioner's SET on the binding node means rebind refusal rests on the operator code path; one spike container ran ~30 s with default usage reporting before telemetry was disabled (disclosed).
    - **Unchanged:** real development (stopped since the 2026-10-12 sleep; not started; no fresh DB read), V044 / V045 bytes, no live V045 / routing / AGE / Neo4j / credential / Vault change, resolver / API / IAM / frontend / Polling, Kafka, Odoo / BC not contacted, AuraDB not contacted, Docker / WSL not restarted by the agent. D-G3 UNRESOLVED; no retiering. `docs/02_BUILD_ORDER.md` unchanged.
105. *(Superseded by item 106: D-G3 Option B APPROVED; S12-G5A preflight run.)* **NEXT REQUIRED ACTION (proposed, NOT authorized): D-G3 decision + S12-G5 live-cutover planning.** Do NOT perform S12-G5 without separate authorization; do NOT retier development organizations; do NOT apply V045 live; S13-G BLOCKED; Step 14 not started.
106. **S12-G5A — ENTERPRISE NEO4J LIVE-CUTOVER PREFLIGHT — BLOCKED: LOCAL ENTERPRISE NEO4J CAPACITY NOT PROVEN** (2026-10-13; read-only / planning only; commit `docs: plan enterprise graph live cutover`; record in `docs/03_BACKEND_RULES.md` → "S12-G5A"). **D-G3 Option B APPROVED:** both development organizations stay Enterprise; dedicated local Neo4j per tenant; no retiering.
    - **Fresh inventory (operator-authorized PostgreSQL-only start, read-only, stopped again):** Flyway 044, no V045 row / routing table / AGE / graph role; Org A `…0001` Enterprise — Odoo polling (ACTIVE, last scheduled 2026-10-12 21:04 UTC) + Business Central enabled (no run); Org B `…0002` Enterprise — no connector (can be created via Add Connector). Serving set {A, B} (an unprovisioned-route event would stall its Kafka partition for both) → **2 dedicated Neo4j instances required; no sharing.**
    - **Capacity:** WSL VM cap 8.27 GB (no `.wslconfig`); host free 7.2 GB with the stack stopped; live stack never measured (estimated ~2.3–2.6 GB in the VM + ~0.9 GB host); 2 × ~1.14 GiB Neo4j → **~2.4 GB projected steady-state headroom, worst case near exhaustion** → not proven. Disk OK (C: 72 GB free).
    - **Also required before S12-G5B:** explicit persistent local non-production Enterprise licence approval (S12-G4's disposable approval does not cover it); **S12-G5P** source-only tooling (persistent launcher, Neo4j DPAPI credential tool + provider, guarded route-transition tool, restart runbook, capacity gate). Frozen 14-step S12-G5B order (API + resolver fence, restore-proven backup, V045, grants, instances, binding, routes ready, new resolver, drain, restore, infra-only smoke, ≥ 24 h stability); resolver downtime ≪ 72 h (validated retention 3 days); rollback is fix-forward after routes are ready; the pre-S12-G3 resolver is never redeployed.
    - **Unchanged:** V044 / V045 bytes, no V045 applied, no route / plan / credential / Vault change, no Neo4j or AGE started, resolver / API / IAM / frontend / Polling not started or changed, no Kafka publication, Odoo / BC not contacted, Docker / WSL not restarted by the agent. `docs/02_BUILD_ORDER.md` unchanged.
107. *(Superseded by item 108: the capacity measurement was authorized and done.)* **NEXT (proposed, NOT authorized):** operator capacity decisions (measurement window; `.wslconfig` reclaim / cap applied by the operator; tightened Kafka / Neo4j caps), then **S12-G5P — persistent Enterprise Neo4j operator tooling (source-only + disposable proof)**, then re-run the S12-G5A gate, then a separately authorized S12-G5B. Do NOT apply V045; do NOT start persistent Neo4j; S13-G BLOCKED; Step 14 not started.
108. **S12-G5M — LOCAL ENTERPRISE GRAPH CAPACITY MEASUREMENT + TUNING PLAN — DONE: OPTION B REQUIRES LOCAL RESOURCE TUNING** (2026-10-13; measurement + design only; commit `docs: measure enterprise graph local capacity`; record in `docs/03_BACKEND_RULES.md` → "S12-G5M").
    - **Operator-authorized window ("YES"):** existing stack started by `start-local-stack.ps1` (state-first `docker start`; ClickHouse healthcheck false negative — `localhost` → `::1` — found, not changed) + pipeline `docker start`; the operator unsealed Vault and started IAM / API / frontend; 11 minutes, 21 samples, no workload; then `stop-local-dev.ps1` + `docker stop` → back to stopped.
    - **Measured:** containers ~1.86 GB (ClickHouse 691→827 MB rising and uncapped; Kafka 580–668 MB on a fixed 1 GB heap; others ≤ 70 MB); host processes ~0.5 GB; `vmmem` up to 3.49 GB; **host available lowest 4 333 MB**; after stop `vmmem` stayed 3.42 GB (WSL retained ~2.1 GB). VM cap 7.7 GiB, swap 2 GiB, 8 CPUs, no `.wslconfig`, no container limits.
    - **Projection with 2 dedicated Neo4j:** current settings ~2.0 GB reserve (NO); conservative tuning (Neo4j 384 MB heap / 64 MB page cache, Kafka 512 MB heap, ClickHouse 1 GiB cap, `.wslconfig` memory=6GB + autoMemoryReclaim=gradual) ~3.6 GB — ~2.8 GB if reclaim recovers nothing → must be applied and re-measured; aggressive tuning not recommended.
    - **Unchanged:** V044 / V045, no V045, no Neo4j / AGE, no route / plan / credential / Vault secret handled, no Sync / Backfill / publication, no config change, Docker / WSL not restarted. `docs/02_BUILD_ORDER.md` unchanged.
109. **NEXT (proposed, NOT authorized): S12-G5T — local resource tuning application + measurement** (operator-approved `.wslconfig` + operator-performed WSL restart, reviewed local Kafka / ClickHouse caps + healthcheck fix, re-measurement, then a bounded measurement of two tuned disposable Neo4j instances). GO for S12-G5P only at a measured ≥ 3 GB (prefer 4 GB) steady-state reserve. Do NOT apply V045; no persistent Neo4j; S13-G BLOCKED; Step 14 not started.

**Build Order Step 13: IN PROGRESS** (design checkpoint). **Dependency-graph implementation: BLOCKED on the Step 12 graph
engine.** V043 live / frozen; **V044 CREATED IN SOURCE (S13-2), FROZEN, NOT APPLIED live** *(superseded: "V044 ABSENT")*. Untouched by the
design: E6 / F3 / F4 / F5 / the event-type barrier, V042, V043, Scheduler Identity, Polling, Add Connector, the Odoo and
Business Central adapters, and the Vault secret model.

**Still NOT STARTED:** the Step 13 graph slice S13-G (blocked on Step 12; S13-1 … S13-9 are DONE — S13-9 real-development cutover DONE + VERIFIED 2026-10-12) and the graph slice S13-G; connector suites beyond Odoo and Business
Central; the other downstream platform services. *(Superseded wording: "Connector Scheduler Identity (separate security
frontier); the Add Connector frontend workflow (not approved)". Both are DONE + VERIFIED, items 55 and 63.)*

**Carried Platform Pipeline Hardening debt (open):** generic `ues_mapping` interpretation; the runtime
`retry_policy` / `rate_limit_policy` engine; store residuals (backpressure, poison-row isolation, the
correlation/forecast tables and validation); classify rule-exception swallowing and `source_raw` logging;
`GlobalExceptionFilter` pass-through; `default(ConnectorDispatchResult)`; `HttpContext.TraceIdentifier`
request ids at three API sites; IAM mixed-case `organizationId` (fails closed). The S1b carried items A–E
remain recorded above.

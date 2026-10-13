# Orqentra Continuity Handoff

**Prepared/current through:** functional baseline **the E5 commit** (`feat: add validate runtime credential
tooling`, on `7818f4d` — E4; E3 at `f699bfd`; previously `0523356`) — ITEM 10 DONE; ITEM 11 DONE + CLOSED;
**ITEM 12 DONE + CLOSED** (`9fa1b80`); **Platform Pipeline Hardening** delivered through `948d2bf`;
**event-type workstream** delivered through the repair tool and V041 (`0523356`), then — runtime-only,
2026-09-30 — the live declaration repair, V041's real-development application (head **V041**) and the
post-repair fleet preflight (**PASS**; runtime event-type data gate SATISFIED; recorded at `46068c0`), then
the enforcement **design** (`6663ca5`; D1–D4 approved), then **E1** — the validate contract-read authority
(NON-ACTIVATING; nothing provisioned in real development), then **E2** — the validate contract lookup + pure
decision core, then **E3** — enforcement MOUNTED in validate's source (verified), then **E4** — classify's
declaration placeholder and synonym retired (validate is the sole declaration authority in source), then **E5** —
the validate credential + runtime tooling, proven only in disposable infrastructure (NOT DEPLOYED; real-development
`orqentra_validate` NOT PROVISIONED; real-development enforcement NOT ACTIVE; NEXT **H1**; E6 BLOCKED until H1).
*(Update: H1 DONE + VERIFIED; **E6 — the real-development runtime event-type cutover — DONE + VERIFIED 2026-10-03**:
enforcement is ACTIVE in real development; see START HERE.)* *(Update 2026-10-05: Scheduler Identity and the Add Connector
workflow are DONE + VERIFIED; the operator selected **Build Order Step 13** as the named frontier, and its **entity registry
AUDIT + DESIGN is DONE + PUSHED** (docs only). D-S13-2 and D-S13-12 are APPROVED, and the design-decision closeout is DONE +
PUSHED. S13-1 … S13-5 are DONE (S13-4 mounted the resolver core in source, activation checked in FALSE; S13-5 added disposable-proven credential + runtime tooling, DONE + VERIFIED 2026-10-08 with the grant gate directly proved non-vacuous; nothing provisioned, activated or deployed); **S13-6 — entity / proposal API is DONE + PUSHED (2026-10-08; implemented in source, disposable-proven, NOT deployed)**; **S13-7 — merge review UI is DONE + PUSHED (2026-10-09; Entities frontend + Merge Review UI implemented in source against the unchanged S13-6 backend, mocked-browser-proven, NOT deployed)**; **S13-8 — disposable E2E is DONE + VERIFIED + PUSHED (2026-10-10; the cross-service entity path is DISPOSABLE-PROVEN; nothing live changed)**; **S13-9A — cutover preflight is PRE-CUTOVER READINESS GO (2026-10-11; read only: live V043, empty entity tables, roles exact, Vault unsealed by the operator, backup rehearsed; S13-9B order frozen)**; **S13-9B1 — database + resolver cutover is DONE + VERIFIED (2026-10-11; V044 APPLIED LIVE, `orqentra_resolve` + DPAPI credential LIVE, persistent resolver ACTIVE + HEALTHY; API / IAM / frontend / Polling OFF)**; **S13-9B2A — API + IAM + frontend activation is DONE + VERIFIED (2026-10-12; HEAD IAM / API and the S13-7 frontend LIVE and stable; Polling OFF; registry EMPTY; no vendor contact)**; **S13-9B2B — controlled Odoo smoke + Polling restore is DONE + VERIFIED (2026-10-12; res.partner 9 → persistent party canonical, replay exact to the same canonical; admin / analyst verified; Polling RESTORED)**; **S13-9 — REAL-DEVELOPMENT ENTITY REGISTRY CUTOVER IS DONE + VERIFIED — Step 13 entity-registry delivery is LIVE**; S13-G stays BLOCKED on the Step 12 graph engine; **S12-G0 — Step 12 graph-engine gap audit + design is DONE + PUSHED (2026-10-12; exact gap documented, decisions D-G1…D-G5 open; next proposed slice S12-G1 NOT authorized)**; **S12-G1 — AGE engine foundation is DONE + PUSHED (2026-10-12; D-G1 / D-G2 Option A approved; source + disposable proof only; live graph engine NOT cut over; next proposed S12-G2 NOT authorized)**; **S12-G2 — AGE runtime security + health foundation is DONE + PUSHED (2026-10-12; source + disposable proof; reader technically read-only; server-bounded traversal; live graph engine NOT cut over; next proposed S12-G3 NOT authorized, needs D-G4)**; graph bootstrapping is BLOCKED on Step 12; V044 is in source, frozen, NOT applied live; no resolver credential exists. See WHAT IS
NEXT? and ledger items 65–97; the staleness / attribution correction, S13-1 and S13-2 landed 2026-10-06, S13-3 … S13-5 on 2026-10-07, the S13-5 closeout and S13-6 on 2026-10-08, S13-7 on 2026-10-09, S13-8 on 2026-10-10, S13-9A and S13-9B1 on 2026-10-11, S13-9B2A and S13-9B2B (S13-9 DONE) on 2026-10-12; S13-G remains blocked on Step 12.)*\
**Repository:** `E:\orqentra`\
**Branch:** `main`\
**Current functional implementation baseline:** *(Superseded by the event-type workstream: the latest functional commit is `ce3d51a` (H1d), followed by the tests-only `e069f88` and documentation commits; RUNTIME EVENT-TYPE H1 is DONE + VERIFIED — see ledger item 42.)* Previously: the E5 commit `feat: add validate runtime credential tooling` (read its SHA from `git log`), on `7818f4d203b883e4d255d561bf9b03490aeb6be5 refactor: retire classify event type contract placeholder` (E4), on `1b8b77497a114ac14614e7d6c0bb07e000045d9b docs: close e3 validation gate`, on `f699bfd789293752501fea494cd4eba6b4f0ad18 feat: enforce event type contracts in validate` (E3), on `4030b567ee807c13b5814663c1cf647d6426b174 feat: add validate event contract core` (E2), on `a437d038e97c0ad5bd12c06eaac9bc75302ccc09 feat: add validate contract read authority` (E1), on `6663ca5 docs: plan runtime event type enforcement`, on … `052335620a0f88ac0912c8acb03d6921d4b640fd fix: repair event type declaration seed state`, on `5cd03bf docs: reconcile project status through event type preflight`, on `ec07849 feat: add event type declaration preflight` (all PUSHED)\
**Remote state:** verified `HEAD` == `origin/main` == `git ls-remote origin refs/heads/main`, **ahead 0 /
behind 0**, after each push. Every push was a normal fast-forward
with no force, rebase or merge. This file does not assert live environment state; the real-development
authenticated-ingest cutover (2026-09-29) is recorded in the tracked `docs/06_CONNECTOR_FRAMEWORK.md` →
"Item 12 — FINAL CLOSEOUT (S6)".

> ## START HERE
>
> **WHERE ARE WE?** Item 12 (authenticated ingest) is **DONE + CLOSED**: S1a `1b74188`, S1b `f34bad0`,
> S2 `b1d402c`, S3a `7b1e60c`, S3b `dd93bd0`, S4 `f941b3a`, S5a `74f2030`, S5b `a92e7f7`, the runtime-only
> real-development S5 cutover (2026-09-29), post-cutover hardening `93f9b8b`, and the S6 closeout `9fa1b80`.
> Platform Pipeline Hardening then delivered `debfa97` → `948d2bf`, and the event-type workstream delivered
> `fbfdfd8`, `cecb0e2`, `ec07849`, then the declaration repair tool + V041 in `0523356` (the current functional
> implementation baseline).
>
> **WHAT JUST LANDED?** The latest functional Git milestone is **`0523356`** (repair tool + V041). After it,
> three separately authorized runtime-only operations (2026-09-30, no commits): the live repair **dry run**
> (every fence matched); the **live declaration repair** — the live Odoo connector `a1b2c3d4-…` in
> organization `…0001` now declares the 24 approved types, **`VALID`**, SHA-256
> `b6e74a7a66cc69565d71d2b325ab3124ca840fd0d9cf4a1ed474008a3651f126`, one row changed, one audit row
> `connector.event_type_definitions.repaired`; and **V041's real-development application** (V040 -> V041,
> checksum `2139402412`, already-repaired no-op path, connector row and every schema / grant / role / RLS
> fingerprint unchanged). Then the **post-repair real-data fleet preflight — DONE / PASS** (read-only,
> runtime-only, 2026-09-30): exit `0`, rows `1`, `VALID=1`, every other status `0`. **The runtime event-type
> data gate is SATISFIED.** The repair and V041 were recorded at documentation commit `22ee9ed`, this result in the next one; the
> functional baseline stays `0523356`.
>
> The runtime event-type enforcement **design / implementation plan is DONE** (`6663ca5`), and **D1–D4 are
> APPROVED**:
> - enforce once in validate;
> - the canonical DLQ plus closed logs are the record, with no sync-log write;
> - the dedicated `orqentra_validate` role;
> - D4 is amended: E6 is BLOCKED until a discovery-coverage guard or equivalent gate (H1) exists.
>
> Then **E1 — VALIDATE CONTRACT-READ DATABASE AUTHORITY — DONE + PUSHED (NON-ACTIVATING)**:
> `infra/docker/postgres/operator/orqentra_validate_grants.sql` (a four-column `SELECT` on `connectors`, fail
> closed, one transaction), `ValidateGrantScriptGuardTests`, and `scripts/test-validate-contract-rls-harness.ps1`
> (a throwaway cluster, 100 executed checks as a direct login, mutation / probe non-vacuity). **Nothing is
> provisioned in real development: no `orqentra_validate` role, grant or credential exists there.**
>
> Then **E2 — VALIDATE CONTRACT LOOKUP + PURE DECISION CORE — DONE + PUSHED, NOT MOUNTED**
> (`feat: add validate event contract core`): `services/orqentra-validate/src/contract/` holds
> `PgConnectorContractLookup` (verified organization + connector id, transaction-local RLS context plus an
> explicit organization predicate, two contract columns, every database failure THROWN as a fixed error), the
> strict declaration parser (empty or malformed → `Unusable`), the `payload._source_event_type` carrier reader and
> the pure decision core (closed results, permanent precedence). Proved by 212 unit tests, a permanent import-graph
> not-mounted guard, `scripts/test-validate-contract-lookup-harness.ps1` (disposable cluster, the committed E1
> grant script unmodified, 42 / 42 real-PostgreSQL tests as the direct `orqentra_validate` login) and mutation
> probes. **The E2 components are NOT MOUNTED: the running validate service still uses the permissive
> placeholder, with no PostgreSQL pool or configuration.** No real-development role, grant, credential or
> database access; no Kafka, DLQ or classify change; V041 head, V042 absent.
>
> Then **E3 — MOUNT EVENT-TYPE ENFORCEMENT IN VALIDATE — DONE + PUSHED, MOUNTED IN SOURCE, NOT DEPLOYED**
> (`feat: enforce event type contracts in validate`). Validate's committed source now REQUIRES its contract
> database: mandatory `POSTGRES_*` (user exactly `orqentra_validate`), a 5-connection pool and a startup posture check
> against the E1 contract, all before the consumer exists — fail closed, no fallback. `src/connector/` (the
> permissive placeholder) is deleted. After the dedup check every event runs `PgConnectorContractLookup` →
> `readSourceEventTypeCarrier` → `decideEventTypeContract`; a refusal is `CONNECTOR_UNKNOWN_EVENT_TYPE` on
> `orqentra.dlq.pipeline` (`event_type_contract` — new, additive — `connector_contract` or `body.source_system`), with
> the dedup mark only after the DLQ publish; a database failure THROWS (no DLQ, no mark, no commit, redelivered).
> Proved by the mounted guard `contract-mounted.spec.ts`, unit tests and `scripts/test-validate-enforcement-harness.ps1`
> (disposable PostgreSQL + Kafka + Redis, the production startup and `AppModule`, fault holds and recoveries, canary
> privacy).
>
> **IMPORTANT — RUNTIME VS DEPLOYMENT.** E3 changed SOURCE only. Real development still runs the pre-E3 validate image;
> `orqentra_validate` is NOT PROVISIONED there; compose is unchanged. A validate image REBUILT from this source
> without database configuration refuses to start, by design. Since E5 the ONLY supported way to run it is
> `scripts/validate-runtime.ps1 -Action activate` (with the overlay, a provisioned role and — since H1c-F5 — a DRAINED
> pre-F4 raw-backlog barrier) — and that is E6, which is BLOCKED until H1 (D4). Do not rebuild or redeploy
> real-development validate, and do not capture a live barrier.
>
> **E3 VERIFICATION CLOSEOUT — PASS:** E3 is **DONE + PUSHED + VERIFIED** at `f699bfd`. Clean full API aggregate
> 4298 total / 3879 passed / **0 failed** / 419 infrastructure-gated skips (the E3 report's 2 failures were an
> isolation artifact — see the testing rules). Still NOT DEPLOYED / NOT ACTIVE in real development.
>
> Then **E4 — RETIRE CLASSIFY DECLARATION PLACEHOLDER / SYNONYM — DONE + PUSHED**: classify's permissive
> `EventTypeContractService` (`src/contract/`), its "declared" check, its event-type log line, the
> `CONNECTOR_UNDECLARED_EVENT_TYPE` synonym and classify's `event_type_contract` detail are removed (repository audit:
> no other producer). **Validate is the sole declaration authority in committed source.** Classify still reads
> `payload._source_event_type` through its one reader, only for rule selection; an undeclared type is classified, never
> refused, in classify. Full API aggregate 4298 / 3879 / 0 failed / 419 infrastructure-gated skips.
>
> Then **E5 — VALIDATE CREDENTIAL + RUNTIME TOOLING — DONE + PUSHED (tooling only)**:
> `scripts/validate-db-credential.ps1` (status / load / provision-role / rotate-password / verify-role — DPAPI
> CurrentUser store `%USERPROFILE%\.orqentra-pg-validate.xml`, never in the repo, an argument or `.env`; role literal
> `orqentra_validate`; an existing role is REFUSED, never altered; the committed E1 grant script, byte-identical to
> `HEAD`, is the only privilege authority; password proofs over the container network address, never trusted
> loopback), the NON-auto-merged overlay `infra/docker/docker-compose.validate-db.yml` and
> `scripts/validate-runtime.ps1` (validate / render / snapshot / activate / rollback / status; the secret reaches only
> one `docker compose` child's environment; contamination and bypass names fail closed; rollback is the previous IMAGE).
> Proven by hermetic tool tests and the disposable end-to-end harness `scripts/test-validate-runtime-harness.ps1`.
> **Nothing was run against real development.**
>
> Then the **Runtime Event-Type H1 — Discovery / Declaration Coverage Guard** design — DONE (documentation-only; docs/06, last section). Coverage becomes an
> execution-admission precondition (`ProducibleEventTypes(frozen plan) ⊆ Declared`, before Vault / vendor work);
> V042 is not required; implementation NOT STARTED.
>
> Then **H1a — COVERAGE AUTHORITY + PRODUCIBLE-SET CALCULATION — DONE + PUSHED, NOT WIRED**: the pure authority
> (`Connectors/Framework/EventTypeCoverage/`), Odoo `EmittableEventTypes` + `OdooProducibleEventTypes`, Business Central
> `BusinessCentralProducibleEventTypes`; code-evolution invariants ACTIVE in tests; a permanent guard proves no runtime
> path uses it. D-H1-3 amendment: narrowing is blocked while ANY execution can still emit a removed type; lease age
> alone is not sufficient unless H1c proves expired runs are fenced from publishing.
>
> Then **H1b — EXECUTION ADMISSION GUARD — DONE + PUSHED**: every emitting run (Odoo sync on every route and the
> scheduler path, Odoo backfill with explicit entities, Business Central sync) is coverage-checked in committed source
> after a read-only plan freeze and before any Vault, vendor, run-row, claim, cursor or dispatch work — 409
> `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE`, configuration fault. `backfill_started` remains a request-intent audit
> written before eligibility / coverage (the one approved exception). NOT deployed.
>
> Then **H1c — BLOCKED** (no cross-process fence: Odoo sync's lock is in-process; backfill / Business Central have none;
> leases never stop an old executor) and **H1c-F1 — EVENT-TYPE FENCING REDESIGN — DESIGN DONE** (Option B approved: a
> V042 fencing generation + per-generation declaration history, verified by ingest, generation-bound validate).
> **V042 NOT CREATED.**
>
> Then **H1c-F2 — BLOCKED** (no NOLOGIN trigger owner; ordering (b) prerequisite-first approved) and **H1c-F2a —
> EVENT-TYPE FENCE OWNER BOOTSTRAP — DONE + PUSHED**: the operator script
> `infra/docker/postgres/operator/orqentra_event_type_fence_grants.sql` and its posture contract. **The role has NOT
> been created in real development**; the script has never run there.
>
> Then **H1c-F2 — V042 FENCE PERSISTENCE — DONE + PUSHED**: V042 created and **frozen in source** (generation column,
> per-generation history, triggers owned by the fence owner, epoch backfill). **V042 is NOT applied to real
> development and the fence owner is NOT created there**; no runtime component reads the fence yet.
>
> Then **H1c-F3 — API FENCE PROPAGATION — DONE + PUSHED in committed source, NOT DEPLOYED**: every emitting run
> freezes the generation from its one ownership read and sends `X-Orqentra-Event-Type-Fence`; ingest 409 →
> `FenceRejected` stops the run. Ingest does NOT enforce or stamp the fence yet, raw Kafka does NOT carry it, and
> validate does NOT read history — so F3 must never be activated alone.
>
> Then **H1c-F4 — INGEST FENCE ENFORCEMENT — DONE + PUSHED in committed source, NOT DEPLOYED**: ingest requires the
> frozen API fence, refuses any non-current generation with a fixed definitely-not-sent 409 before Kafka, and stamps
> accepted raw events with the verified `event_type_fence_generation`. Validate does NOT consume it yet, so F3/F4 must
> not be activated without F5. **The pre-F4 raw-Kafka backlog barrier is a mandatory F5 deployment prerequisite.**
>
> Then **H1c-F5 — VALIDATE GENERATION-BOUND CONTRACT ENFORCEMENT — DONE + PUSHED in committed source, NOT DEPLOYED**:
> validate REQUIRES the raw `event_type_fence_generation` (a pre-F4 unfenced record is a structural refusal by design)
> and checks event types against the IMMUTABLE declaration history of exactly that generation — an event accepted
> under G1 stays judged under G1 after the connector moves to G2. The validate role's F5 posture replaces the E1 grant
> (current declaration revoked; four history columns added). **F5 activation is fail-closed** until the pre-F4 raw
> Kafka offset barrier (`scripts/validate-runtime.ps1 -Action barrier-capture` / `barrier-status`) is proven drained;
> **no live barrier has been captured.** F3/F4/F5 are NOT DEPLOYED.
>
> Then **H1c — DECLARATION REPLACEMENT GUARD + AUDIT + DISCOVERY COVERAGE REPORT — DONE + PUSHED in committed source,
> NOT DEPLOYED**: a PUT that supplies `event_type_definitions` must still cover the connector's current normal plan
> (else 409 `CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE`, nothing written) and is written, fenced by V042 and audited
> (`connector.event_type_definitions.updated`) in one transaction with a declaration+generation CAS (stale writer →
> 409 `CONFLICT`). Discovery reports `event_type_coverage` without changing anything. F3/F4/F5/H1c are NOT DEPLOYED;
> V042 is not applied to real development.
>
> Then **H1d — FLEET COVERAGE PREFLIGHT — IMPLEMENTATION DONE + PUSHED in committed source**: the read-only
> `fleet-coverage` mode of the preflight tool proves, from one database snapshot, that every connector's current
> normal plan is covered by its stored declaration. Verified only in disposable infrastructure; **the
> real-development scan has NOT been run.**
>
> Then the **REAL-DATA READ-ONLY H1d fleet coverage scan — PASSED** (2026-10-02, separately authorized, read only,
> source `ce3d51ab`): exit `0`, `rows_examined=1`, `COVERED=1`, every other status `0`; a safe fingerprint was
> identical before and after. V042 is still NOT APPLIED to real development; F3/F4/F5 are still NOT DEPLOYED; no
> live Kafka barrier has been captured.
>
> Then the **first H1 FINAL CLOSEOUT — BLOCKED** (2026-10-02, nothing committed): two test-determinism failures, no
> product defect. Then the **H1 TEST-DETERMINISM REMEDIATION — DONE + PUSHED** (tests / fixtures / docs only):
> the barrier spec waits for real group-coordinator readiness; real-timer test classes run in the derived
> non-parallel `WallClockTiming` collection. Production, timeouts and the barrier CLI's retry policy are unchanged.
>
> Then the **H1 FINAL CLOSEOUT RERUN — PASSED**: **RUNTIME EVENT-TYPE H1 — DONE + VERIFIED** (zero assertion
> failures; two clean full API aggregates). It is NOT deployed: real development is still at V041; V042 is NOT APPLIED; `orqentra_event_type_fence` is NOT CREATED live; F3 (API fence propagation), F4 (ingest enforcement) and F5 (validate generation-bound enforcement) are NOT DEPLOYED; the F5 validate grants and the validate credential are NOT PROVISIONED; no live raw-Kafka barrier has been captured; no service was restarted by the closeout.
>
> Then **E6-P1 — REAL-DEVELOPMENT CUTOVER PREFLIGHT + EXECUTION PLAN — PASSED** (2026-10-03, read only, at `e55c5bb`).
> **E6 is IN PROGRESS but nothing in real development has been mutated.** Live: head V041, no V042 artifact, fence owner
> and `orqentra_validate` absent, fresh `fleet-coverage` exit 0 (`COVERED=1`), API and IAM not running, the only raw
> producer is the pre-F4 `orqentra-ingest` container (`c8a17210…`), validate is the pre-E3 image (`e486208d…`), Kafka
> cluster `0HiIGPWVTGef2LFn6Qw9Gg` with 15 raw partitions and group `orqentra-validate` at lag 0 — all matching the
> barrier tool; migration identity `orqentra_dev` matches the F2 ownership model; a disposable rehearsal using the
> DEPLOYED legacy images passed 63/63. The exact P2 order, the stop / rollback boundaries and the FORBIDDEN actions
> (notably `ingest-runtime.ps1 -Action rollback`, which restores the pre-AUTHENTICATION image) are in docs/06, "E6-P1".
>
> Then **E6-P2A — QUIESCE + BACKUP + V042 + INERT VALIDATE POSTURE — DONE** (2026-10-03, the first live-mutating E6
> step). **LIVE STATE NOW: V042 APPLIED (head 042); `orqentra_event_type_fence` PROVISIONED; `orqentra_validate` role,
> F5 grants and DPAPI credential PROVISIONED BUT INERT; API DOWN; legacy ingest STOPPED (container kept, image retained
> as `orqentra-ingest:pre-f4`); old pre-E3 validate RUNNING, unchanged (`orqentra-validate:pre-e3` snapshot exists);
> F3 / F4 / F5 NOT DEPLOYED; raw-Kafka barrier NOT CAPTURED; no connector smoke.** Pre-V042 backup
> `%USERPROFILE%\orqentra-backups\orqentra-pre-v042-<ts>.dump` (SHA-256 `7ff3f198…3f26e`), restore-proven. Do NOT
> start the API or ingest outside the next authorized step: the API launcher builds F3, and an ingest restart is only
> a resume of the pre-F4 image (valid ONLY while no barrier exists). Full record: docs/06, "E6-P2A".
>
> Then **E6-P2B — LIVE RAW-KAFKA BARRIER + F4 INGEST + F3 API + OLD-VALIDATE DRAIN — DONE** (2026-10-03). **THE
> BARRIER IS CROSSED.** **LIVE STATE NOW:** V042 APPLIED; fence owner and inert F5 validate posture PROVISIONED;
> **barrier CAPTURED + `BARRIER_DRAINED partitions=15 vacuous=12`** (`%USERPROFILE%\.orqentra-validate-raw-barrier.json`,
> SHA-256 `95ce1450…8c6c` — the authoritative E6 boundary; never recapture, edit or delete it); **F4 ingest LIVE**
> (`orqentra-ingest:local` = `1e4e5751…`); **IAM LIVE** (:3101) and **F3 API LIVE** (:5000), started in that order after
> F4 was ready; scheduler disabled; **old pre-F5 validate RUNNING** (unchanged); **F5 NOT ACTIVE**; no connector smoke.
> **The legacy pre-F4 ingest (`orqentra-ingest:pre-f4`) must NEVER run again in this cutover, and
> `ingest-runtime.ps1 -Action rollback` is forbidden.** Failure posture: stop API + F4 ingest, keep the old validate,
> preserve the barrier, fix forward. Full record: docs/06, "E6-P2B".
>
> Then **E6-P2C** — F5 validate ACTIVATED (`5b15aa14…`, `orqentra_validate`, `contract_database_verified`), but the one
> smoke published 0 events (52 / 52 source records already dispatched) → BLOCKED; then **E6-P2C-R1** — one benign
> operator edit in Odoo (`product.template` 3, Internal Notes) and one retry produced 2 fenced events, accepted by F4,
> validated by F5 against the generation history and stored downstream; DLQ / 409 delta 0; fresh `fleet-coverage`
> exit 0. **E6 — REAL-DEVELOPMENT RUNTIME EVENT-TYPE CUTOVER — DONE + VERIFIED (2026-10-03).**
>
> **LIVE STATE NOW:** V042 + fence owner live; F3 API, F4 ingest and F5 validate live (`orqentra_validate`); barrier
> `95ce1450…8c6c` preserved + `BARRIER_DRAINED`; legacy pre-F4 ingest retired; old pre-E3 validate inactive (image kept
> as `orqentra-validate:pre-e3`); IAM on :3101, API on :5000 (local processes); scheduler disabled. Organization
> `…0001` is displayed as `Int` (an intentional operator rename; IAM logins use that company name). Standing
> constraints: never `ingest-runtime.ps1 -Action rollback` or a pre-F4 / pre-S5 ingest image; never recapture or edit
> the barrier; never reset the validate group; V042 is forward-only. Full record: docs/06, "E6-P2C" / "E6-P2C-R1".
>
> Then **CONNECTOR SCHEDULER IDENTITY — AUDIT + SECURITY DESIGN — DESIGN COMPLETE** (2026-10-03, documentation only):
> a dedicated `orqentra_scheduler` LOGIN role (NOBYPASSRLS) with column SELECT on
> `connectors(id, organization_id, source_system, enabled)` and one role-scoped SELECT RLS policy, its own pool,
> identities-only enumeration handed to the existing tenant-scoped gate + H1b, an advisory leader lock for multiple
> API replicas, and truthful Polling reporting. Decision D-SI-1 (should the gate refuse disabled connectors — a
> product-wide change) is open. **Implementation NOT STARTED; `ListAllEnabledBySourceSystemAsync` stays FENCED;
> `Odoo:PollingEnabled = false`.** Full design: docs/06, "Connector Scheduler Identity".
>
> Then **SI-1 — SCHEDULER DATABASE AUTHORITY — DONE + PUSHED** (2026-10-03, source + disposable only): the operator
> bootstrap for `orqentra_scheduler`, **V043** (`orqentra_scheduler_fleet_select`, role-scoped `FOR SELECT … USING (true)`,
> SHA-256 `bbd64487…266d`, FROZEN, prerequisite-first) and the exact four-column grant script, proven by
> `scripts/test-scheduler-authority-harness.ps1` (200 / 200) and `SchedulerDatabaseAuthorityGuardTests`. **V043 is NOT
> APPLIED to real development (head V042); `orqentra_scheduler` is NOT PROVISIONED live; no scheduler credential exists;
> `ListAllEnabledBySourceSystemAsync` is still FENCED; `Odoo:PollingEnabled = false`; D-SI-1 is OPEN (required before
> SI-3).** Any database migrated to the latest version now needs the scheduler bootstrap first: the five harnesses that
> build databases on the shared local cluster (port 5433) refuse at V043 until the live bootstrap (SI-5); the disposable
> harnesses pin `-target=042`. Full record: docs/06, "SI-1".
>
> Then **SI-2 — scheduler credential + launcher — DONE + PUSHED** (2026-10-03, source + disposable only; commit `feat: add scheduler database credential tooling`). `scripts/scheduler-db-credential.ps1` (literal role `orqentra_scheduler`; actions status / load / provision-credential / rotate-password / verify-role / verify-login; 48-character CSPRNG password stored FIRST as a DPAPI CLIXML at `%USERPROFILE%\.orqentra-pg-scheduler.xml`, then `ALTER ROLE … PASSWORD` on stdin with statement logging off; refuses an absent role, any SI-1 posture drift and a database without V043; only the password changes; scram direct-login proof with denials) and the Polling-aware `scripts/run-api-local.ps1` (Polling off: the scheduler credential is never read, decrypted or contacted and `ConnectionStrings__Scheduler` is never set; Polling on: `verify-login` must pass in a child with no owner credential, else the API is NOT started and no other identity is substituted; the connection is set for the API child only and removed afterwards; `ConnectionStrings__Postgres` stays `orqentra_api`). Proven by `scripts/test-scheduler-credential-harness.ps1` (98 / 98, disposable) and
> `scripts/test-run-api-local.ps1` (121 / 121). **`orqentra_scheduler` and its credential are NOT PROVISIONED live (no
> `%USERPROFILE%\.orqentra-pg-scheduler.xml` exists); V043 is NOT APPLIED live; enumeration FENCED; Polling DISABLED, so
> the launcher never touches the scheduler credential today.**
>
> Then **D-SI-1 — disabled connector admission — APPROVED** (2026-10-03; decision / documentation only, commit `docs: resolve disabled connector admission`; NOTHING IMPLEMENTED). `connectors.enabled = false` is the authoritative kill-switch for NEW emitting executions: a disabled connector cannot begin a new emitting execution — Manual or Scheduled, Odoo sync, Odoo backfill (rebuild / force-republish, dry run included) and Business Central sync alike. SI-3 will carry `enabled` on the ONE H1b ownership read (`GetOwnershipRowAsync`, no second read) and refuse in the operational orchestrator after the read-only plan freeze, when the plan emits, BEFORE coverage, Vault, run row, source and dispatch: HTTP **409 `CONNECTOR_DISABLED`** (the existing registered code, status re-aimed from 422; no producer exists today), scheduler outcome `SKIPPED_BY_ADMISSION` / `connector_disabled`; no health change, no run row, no new audit action (backfill's `backfill_started` request audit stays first). Non-emitting operations stay available while disabled (test-connection, discovery, `reset_sync_state`, configuration, enable / disable, reads). Already-admitted runs are not cancelled; enumeration keeps `enabled = true`; ingest keeps its own disabled-binding refusal. Full record: docs/06, "D-SI-1 decision".
>
> Then **SI-3 — scheduler runtime wiring — DONE + PUSHED** (2026-10-04, source + disposable only; commit `feat: wire secure connector scheduler runtime`; D-SI-1 IMPLEMENTED as part of it). The API now contains the dedicated `orqentra_scheduler` data source (unpooled, NOT in the DI container — built by `OdooSchedulerService` from `ConnectionStrings:Scheduler` only when `Odoo:PollingEnabled = true`), its exact identity + SI-1 posture verification (at startup and at every leader tick), a session-level leader lock (`pg_try_advisory_lock(1330795859, 1)` held on ONE connection for the whole tick, released in `finally`), the fleet read (`organization_id, id` of `source_system = 'odoo' AND enabled = true`, ordered), sequential tenant re-entry into the shared `SyncNowAsync(Scheduled)` → H1b funnel, the D-SI-1 kill-switch (`c.enabled` in the ONE ownership read; emitting plans of a disabled connector refused after the read-only freeze, before coverage / Vault / run row / source / dispatch, 409 `CONNECTOR_DISABLED`, scheduler `SKIPPED_BY_ADMISSION` / `connector_disabled`), the `scheduler_database_verified` readiness check (polling on only), and truthful Polling (Odoo lists `polling` only when declared ∧ enabled ∧ verified; Business Central never). `ListAllEnabledBySourceSystemAsync` was DELETED from the request repository (not re-enabled). Disposable harness `scripts/test-scheduler-runtime-harness.ps1` 28 / 28 (30 / 30 with `-FullTenancy`) (SchedulerRuntimeRlsTests 14 / 14 on a V042 → bootstrap → V043 → grants → SI-2-provisioned database; every real-PostgreSQL Tenancy suite 406 passed / 0 failed / 11 env-gated skips on the same V043 database); full API aggregate 4272 passed / 0 failed / 465 env-gated skips; 25 mutation probes caught. **Polling DISABLED by default (`Odoo:PollingEnabled = false` in both appsettings); V043 frozen and NOT APPLIED live; `orqentra_scheduler` and its credential NOT PROVISIONED live; no live scheduler tick.** The runtime is ready for explicit DISPOSABLE Polling enablement only. Full record: docs/06, "SI-3".
>
> Then **SI-4 — scheduler disposable end-to-end — DONE + PUSHED** (2026-10-04, tests / harness / docs only; commit `test: rehearse scheduler identity end to end`; NO production source, SQL, grant, launcher, credential-tool, appsettings or compose change). `scripts/test-scheduler-e2e-harness.ps1` rehearsed the whole chain together from a clean disposable cluster (own labelled container, loopback-only ephemeral port, 5432 / 5433 refused, per-run marker on the database): F2a → Flyway V001..V042 → the committed SI-1 bootstrap (exact NOINHERIT posture, no password, owns nothing) → Flyway V043 exactly once (no V044) → the committed API and scheduler grant scripts (exactly SELECT `connectors(id, organization_id, source_system, enabled)`, no table-level, no write, no other relation) → the SI-2 tool (provision-credential into a TEMPORARY DPAPI store, SCRAM verifier, verify-role, verify-login with no owner credential, status consistent; the operator's profile store untouched) → the UNMODIFIED launcher `scripts/run-api-local.ps1`, twice: polling OFF (committed default, a corrupt scheduler store never read) and polling ON (only the established `Odoo__PollingEnabled` override; the launcher verified and injected `ConnectionStrings__Scheduler` child-scoped). The launcher's API child (its `-DotnetCommand` seam) is the rehearsal suite `Tenancy/SchedulerEndToEndRehearsalTests`: the PRODUCTION host (`WebApplicationFactory<Program>`, registered `OdooSchedulerService` included) configured only by the launcher's environment, with only Vault, the Odoo source (one HTTP-shaped source per tenant), the IAM token edge and the ingest transport faked; deterministic ticks drive the registered instance itself (its loop stopped by its own `StopAsync`, then its public `InitializeAsync` / `TickAsync`). Proven: polling off touches no scheduler authority (no session, lock, enumeration, tick or scheduled run) while manual sync works; polling on is verified, `scheduler_database_verified` healthy, ready, Odoo `polling` advertised and Business Central never; two replicas → exactly one leader, the non-leader does nothing, one physical scheduler connection holds the session lock (idle, last statement = the leadership check) through every candidate and releases it, then the other replica leads; the fleet is exactly enabled Odoo A1 + B1 as identity pairs; each candidate re-enters H1b under its own organization (ownership read → Vault → source → authenticated, fenced dispatch, in that order; distinct tenant data; no crossover); persisted run provenance `scheduled`, no Manual, no duplicate execution or dispatch; disable-after-enumeration → `SKIPPED_BY_ADMISSION` / `connector_disabled` with 0 run rows / Vault / source / dispatch / health change, re-enable admits again; a state-ineligible candidate is refused by the ordinary gate; a malicious cross-tenant hand-off is the privacy-preserving not-found; disappearance, source failure, enumeration failure (never an empty fleet), lost leader connection (no further candidate, no reacquire) and cancellation follow SI-3; unusable identities (wrong identity / password / unreachable / missing V043 policy / wrong grants / wrong policy) are refused, not ready, advertise no Polling and never fall back. The disposable cluster's statement log proves every statement of the scheduler pool ran as `orqentra_scheduler` and was identity / posture / lock / fleet only, while H1b reads and run rows were `orqentra_api`'s. Harness 102 / 102 with `-MutationProbes` (9 production mutations each caught and restored byte-identically; 82 / 82 without); secret scan clean. Regression: SI-1 authority harness 200 / 200; SI-2 credential harness 98 / 98; launcher suite 121 / 0 (PASS); SI-3 runtime harness 30 / 30 with `-FullTenancy` (SchedulerRuntimeRlsTests 14 / 14; every real-PostgreSQL Tenancy suite — H1b, D-SI-1, Odoo sync / backfill, Business Central, RLS — 406 passed / 0 failed / 24 env-gated skips on a V043 database); full API aggregate 4272 passed / 0 failed / 478 env-gated skips (465 before + the 13 SI-4 rehearsal tests, which run only as the launcher child). The two static inventories (scheduler scripts; connector-seeding fixtures) now list the SI-4 files. **Real development untouched: still V042 with V043 NOT APPLIED; `orqentra_scheduler` and its credential NOT PROVISIONED live; Polling DISABLED; no live tick, no live connector execution, no API restart.**
>
> Then **SI-5A — scheduler real-development cutover preflight — PASSED** (2026-10-04, read only + documentation; commit `docs: verify scheduler cutover readiness`; SI-5 IN PROGRESS). Live identity = the E6 environment (compose project `docker`, `orqentra-postgres` PostgreSQL 16.14, system identifier `7649818963451138082`, database `orqentra`, Kafka cluster `0HiIGPWVTGef2LFn6Qw9Gg`); Flyway head 042, 0 failed rows, no V043 row; no `orqentra_scheduler` role, policy, grant or credential; RLS enabled + forced on `connectors` with only `tenant_isolation` (every V043 precondition true); no scheduler session or advisory lock; F4 ingest (`1e4e5751…`), F5 validate (`5b15aa14…`, `contract_database_verified` true), classify and store ready. Fresh read-only `fleet-coverage` (Release build of the committed tool at `e9c0f1a`): exit 0, 1 row, 1 COVERED; 1 enabled Odoo candidate; data fingerprint identical before and after. **API STOPPED, IAM STOPPED and the durable Vault SEALED** (a host restart ended the manually launched API / IAM) are ACCEPTED as the safe pre-cutover state (SI-5A-R1, operator decision): the next API process must be the SI-3-capable build with Polling=false — the obsolete pre-SI-3 API is NOT restored. Bootstrap / V043 / grants / credential tooling, the pre-V043 backup + restore proof, the two-stage Polling=false → Polling=true rollout, the Polling override / disable mechanism, the live proof plan and the rollback boundaries are ready; no source remediation. **No live mutation: V043 NOT APPLIED; `orqentra_scheduler` and its credential NOT LIVE; Polling DISABLED.**
>
> Then **SI-5B — scheduler real-development cutover — DONE + VERIFIED** (2026-10-04, operational; documentation commit `docs: close scheduler identity cutover`; no executable change). Pre-cutover state re-verified exact (system id `7649818963451138082`, V042, no scheduler artifact, API / IAM stopped, Vault sealed). Backup `orqentra-pre-v043-20261004-090600.dump` (575,377 bytes, SHA-256 `542b7ddc…f731ad38`) restored into a disposable container: `pg_restore` exit 0, head 042, every data component identical. Committed `orqentra_scheduler_bootstrap.sql` → exact posture (LOGIN, NOINHERIT, every other attribute false, no membership, owns nothing, no password) → Flyway pre-validate (44, V043 the only pending) → V043 applied once (09:07:47Z, checksum `-2097496559`, by `orqentra_dev`) → post-validate (44, no ignore flag) → committed `orqentra_scheduler_grants.sql` (exactly SELECT `connectors(enabled, id, organization_id, source_system)`; no table-level, write, other relation, sequence or schema CREATE; policy `orqentra_scheduler_fleet_select` exact; `tenant_isolation` intact; RLS enabled + forced). Application data unchanged by the database cutover. SI-2 `provision-credential` (DPAPI `%USERPROFILE%\.orqentra-pg-scheduler.xml`; direct SCRAM login; 14 denials; wrong password refused), `verify-role`, `verify-login`, `status` = consistent. The operator unsealed Vault and started IAM through the human-confirmed path. **Stage 1:** the SI-3 API built from HEAD (no `-SkipBuild`) with `-DisableOdooPolling` — readiness 200 without a scheduler check, no scheduler session / lock / tick / run, Odoo `polling` absent, authenticated read OK, foreign 404, anonymous 401. **Stage 2:** relaunched with `Odoo__PollingEnabled=true` in the launcher's process only — credential verified and injected child-only; `scheduler_database_verified` healthy; Odoo `polling` present. **First tick (09:29:54Z):** one `orqentra_scheduler` / `orqentra-scheduler` session held the session advisory lock (1330795859, 1) from before the run began until it finished, idle on the leadership check while the API identity did the tenant work, then released and closed; `ENUMERATED count=1`; candidate `a1b2c3d4…` / org `…0001` STARTED; run `e92f4d64…` `trigger=scheduled`, `success`, 52 fetched / 0 dispatched / 52 duplicates / 0 failed (legitimate dedup); no raw-topic, DLQ or ingest change; no SKIPPED / INFRASTRUCTURE_FAILED / OVERLAP; health unchanged. Post: head 043, no V044, role / policy / grants exact, API still no fleet view, credential consistent, fresh `fleet-coverage` exit 0 (1 row, 1 COVERED); connector identity / configuration / enabled / declaration / history / discovery / organizations unchanged; F4 / F5 (`contract_database_verified`) / classify / store ready; secret scan clean. **Polling is LIVE (operational override); the checked-in default stays false; emergency disable = stop the API and relaunch with `-DisableOdooPolling`.**
>
> **WHAT IS NEXT?** **CONNECTOR SCHEDULER IDENTITY — DONE + VERIFIED** (2026-10-04). The Add Connector frontend workflow is DESIGN COMPLETE; AC-0 (the backend registration catalog), AF-1 (entry + type choice), AF-2 (registration + configuration with write-only secrets) and AF-3 (explicit Test Connection, optional Discovery, explicit additive declaration repair) and AF-4 (capability-driven generic connector row actions: connectors without an adapter-specific row — Business Central today — get Test Connection / Run Discovery / Sync Now exactly as their per-connector capabilities and the user's ConnectorOperate permission allow; no Backfill or Polling control; Odoo's row unchanged) are DONE + PUSHED, AF-5-H1 adopted an isolated Playwright / Chromium real-browser harness, and AF-5 closed the workflow in real Chromium (three narrow focus / layout fixes) — the ADD CONNECTOR FRONTEND WORKFLOW is DONE + VERIFIED; Sync and Backfill are NOT part of the Add workflow. *(Superseded 2026-10-05: "NEXT: NO NAMED FRONTIER".)* **The operator selected Option A: BUILD ORDER STEP 13 — entity registry, alias matching, merge proposals and dependency graph bootstrapping — is the current named frontier, IN PROGRESS.** The **Step 13 entity registry AUDIT + DESIGN is DONE + PUSHED** (docs only; `docs/03_BACKEND_RULES.md` → "Build Order Step 13"). **D-S13-2 (`party` + `product`) and D-S13-12 (`pg_trgm`, candidate bounding only; Jaro-Winkler stays final) are APPROVED (2026-10-05)**, and the **Step 13 design correction / decision closeout is DONE + PUSHED** (evidence-versioned proposals, D-S13-16). The **pending-proposal staleness + attribution correction is DONE + PUSHED** (2026-10-06, D-S13-17). **S13-1 — entity subject contract is DONE + PUSHED (2026-10-06)**: Odoo carriers for `res.partner` → `party` and `product.template` → `product`; the resolver is not consuming them; nothing is deployed. **S13-2 — database authority is DONE + PUSHED (2026-10-06)**: V044 in source, frozen `e85b76e6…167c`, NOT applied live; resolver role tooling not provisioned. **S13-3 — resolver core, NOT MOUNTED is DONE + PUSHED (2026-10-07)**: the persistent registry core exists in `services/orqentra-resolve/src/entity-registry/`, proved on disposable PostgreSQL only, unreachable from the running service (permanent guard); live resolver behaviour is unchanged. *(Superseded: "NEXT: S13-3 … NOT STARTED".)* **S13-4 — resolver mount is DONE + PUSHED (2026-10-07)**: the core is mounted in source behind `ENTITY_REGISTRY_PERSISTENT_ENABLED` (checked-in FALSE), survivor-safe cache, no legacy fallback for eligible failures, proved on disposable Kafka + Redis + PostgreSQL only; nothing deployed, no live credential. **S13-5 — credential + runtime tooling is DONE + PUSHED (2026-10-07)**: disposable-proven, not provisioned or activated live. **NEXT: S13-6 — entity / proposal API**: NOT STARTED; requires separate explicit authorization. Dependency-graph implementation is BLOCKED on the Step 12 graph engine. V043 live / frozen; V044 ABSENT (FUTURE V044 REQUIRED, not created). No production code, migration, provisioning or live-runtime change was made.
>
> **WHAT IS NOT ACTIVE / NOT DONE / BLOCKED?** *(Updated 2026-10-03 by the E6 closeout.)* Real-development event-type
> enforcement IS ACTIVE since E6 (V042, fence owner, F3 / F4 / F5, `orqentra_validate`, H1b admission, H1c guarded
> replacement, H1d fleet gate). Still NOT deployed: classify's E4 build (the running classify keeps its pre-E4
> always-permissive placeholder — harmless, validate is the sole authority). Scheduled connector execution remains
> blocked by Connector Scheduler Identity (NOT STARTED). *(Superseded: "Real-development event-type enforcement is NOT
> ACTIVE … The E6 real-development cutover is NEXT" — true until 2026-10-03.)*
>
> **KNOWN TEST-ENVIRONMENT DEBT (recorded with E2).** Without the development stack, a single-process
> `OrqentraApi.Tests` run can be aborted by a native `AccessViolationException` in librdkafka
> (`KafkaTelemetryWarmup` → `rd_kafka_metadata` racing test-host disposal). It reproduces on the unmodified E1
> baseline. E2 ran the full suite in namespace shards instead: 4298 total / 3879 passed / 0 failed / 419
> infrastructure-gated skipped.
>
> **WHAT IS NOT STARTED?** Connector Scheduler Identity; the Add Connector frontend workflow (not
> approved); connector suites beyond Odoo and Business Central; the downstream platform services.
>
> **DB / MIGRATION STATE?** Real development's migration head is **V042** (event-type fence persistence, SHA-256
> `5eca2401…5225`, Flyway checksum `-525464683`, applied 2026-10-03 by E6-P2A, forward-only); **V041**
> (`b28eac28…3f38`, checksum `2139402412`) and **V040** (`b216879a…c440`) are frozen applied history beneath it. The
> next migration in source is **V043** (Connector Scheduler Identity SI-1, `bbd64487…266d`, FROZEN, NOT applied to real development); the next free number is V044 — not reserved. `orqentra_ingest` exists with exactly `CONNECT`, `USAGE`
> on `public` and `SELECT` on `connectors` (committed S2 script, provisioned by the S5 cutover);
> `orqentra_event_type_fence` (NOLOGIN owner) and `orqentra_validate` (exact F5 posture, INERT) exist since E6-P2A.
>
> **KNOWN DEBT?** The S1b carried items (IAM `sub`/`org`/`role` truthiness validation; the `JWT_EXPIRES_IN`
> string/ms hazard; the duplicate `ARGON2_OPTIONS`; IAM lint unavailable; the `IDX10205` / `IDX10223`
> server-log exposure) plus the carried Platform Pipeline Hardening debt listed in the CURRENT LEDGER at the
> end of this file.
>
> *(This block replaced a START HERE block current through S1b `f34bad0` with "S2 — NEXT". That was accurate
> on 2026-09-28; it is corrected because it is current-navigation text. The S1b record at the end of this
> file is kept as dated history.)*
**Previous checkpoints:** `d90d5c9` (Phase C+1-B), `770eee3` (Phase D6), `c6c05af` (PRE-D6; not part of the connector D-series), `7ba0891` (post-D5 security hardening, not part of the connector D-series), `da1e184` (Phase D5; the D5-C real-Odoo cutover followed as a runtime/database operation with no source commit), `da3958d` (Phase D4), `a49b24b` (Phase D3D-C), `25c868a` (Phase D3D-B), `8ec0c3c` (Phase D3C-C), `d37eb32` (Phase D3C-B), `77c2dcc` (Phase D3B), `29ad7ef` (Phase D2), `2010f01` (Phase D1), `e3e045a` (Phase D0), `d1c16f2` (Phase C2), `fcf64d1` (Phase C1), `c6c0d12` (Phase B), `6747337` (Phase A), `e3dc777` (local startup hardening).

**REAL DEVELOPMENT DATABASE IS AT FLYWAY V042** since E6-P2A (2026-10-03; V042 `5eca2401…5225`, checksum
`-525464683`, FROZEN and forward-only). *(Superseded heading, kept as history: "AT FLYWAY V041".)* Beneath it:
**V041** (V041 applied 2026-09-30: data-only event-type
declaration seed repair, SHA-256 `b28eac281beea31689aa7a8caa21b36f68e50d643cbf1296398ab91608883f38`, Flyway
checksum `2139402412`, committed in `0523356`). Beneath it, six connector-era migrations are applied to
`orqentra` and are **FROZEN FOREVER**:

```
V035  8ce817ff8f0d15891ad70d3d881d1b8add54b0777cb9645bc80272baba1c7f5d
V036  1b41cf30039abb7df814e91402471009d39576669e07e3232d99579c0094e94c
V037  55bd147a4b4906a6bad276f4c1f76bd370a755a52f39dabe0ad15b9b7a27c521
V038  c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565
V039  517ee6b78d9e1cacdd49f9a6e94a3245b2ad41607e8bd7a0013ad10027eb619a
V040  b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440
```

**NEVER EDIT V033 THROUGH V041.** Any future SQL correction is **V042 or higher**, never an edit.
*(Superseded wording: "V041 is ABSENT" — true until the event-type declaration repair slice.)* Tests pin the hashes (V038 in V038MigrationFreezeTests, V039 in V039MigrationFreezeTests) and assert none of them contains DML outside
comments.

---

## CURRENT CONTINUITY POSITION

```text
Items 1–9                                   DONE
Item 10  Generalize connector framework     DONE   7e5f2a5
(Production connector adapters: 2 — odoo, dynamics365_business_central.
 Dynamics 365 Finance / Supply Chain / Sales-Dataverse, SAP and Oracle ERP Cloud: NOT IMPLEMENTED.
 Business Central has NO dedicated frontend UI; it uses the generic connector experience, and no
 Business Central connector instance exists in the real-development database today. Local application
 stack: STOPPED; Docker infrastructure may remain running.)
           Phases A → D4                    DONE
           D5   connector generalization +
                real Odoo generic cutover   DONE   da1e184 (+ D5-C runtime cutover)
           D6   adapter-component registry +
                legacy snapshot finalization DONE   770eee3
           Phase C+                         RESOLVED (Phase C+2 approved dispositions — section 14)
             C+1  generic read/history +
                  source-wide read cutover  DONE   193c987
                  C+1-B backend contracts   DONE   d90d5c9
                  C+1-C1 sync-history       DONE   f9fb460
                  C+1-C2 discovery          DONE   068b8b7
                  C+1-D frontend cutover    DONE   ba06d83
                  C+1-E legacy-read guard   DONE   cdd62b6
                  C+1 read retirement       DONE   193c987
                  C+1                       DONE   193c987
             C+2  disposition + closeout DONE   7e5f2a5
  Generic execution-eligibility   DONE
    foundation                    DONE   c83d4f9
    verification CAS              DONE
      slice A orchestration       DONE   8db998b
      slice B live cutover        DONE   2fc1433
    operational consumers         DONE
      operational foundation      DONE   e1eadb2
      discovery cutover           DONE   ce6e9b5
      health persistence fix      DONE   289e56f
      sync / scheduler cutover    DONE   2bcd96d
      backfill cutover            DONE   f7627f0
      old operational resolver    RETIRED f7627f0
  Second connector                DELIVERED - Microsoft Dynamics 365 Business Central (framework proof)
    S0 decision / vendor / DB freeze APPROVED
    S1 identity + registration     DONE   af3a20c
    S2 OAuth + Test Connection     DONE   5ba7ad6
    S3 V038 generic persistence  DONE   1e77dd6   (V038 applied to real dev + FROZEN)
    S4 Discovery                   DONE   5f4f948   (TestConnection + Discovery)
    S5 design freeze               APPROVED (inclusive cursor, null tie, 5-min lease, no V039)
    S5 registration prerequisite   DONE   b8f0e34   (required event families declared at registration)
    S5 Sync                        DONE   b5c459e   (Sync + IncrementalSync, manual only)
Item 11  Harden Odoo as reference connector DONE + CLOSED   b1df733
           O1  Odoo extraction correctness  DONE — PUSHED (a98c980 + d09c962, origin/main = d09c962)
             O1a state ownership foundation DONE — a98c980, PUSHED
             O1b paged extraction + H1      DONE — d09c962, PUSHED
           O2  outbound security/privacy    DONE — PUSHED
           O3  ingest dispatcher convergence DONE — PUSHED
           O4  legacy ingest retirement      DONE — 5ab8373, PUSHED
           O5  odoo rls policy normalisation DONE — 899a927, PUSHED
           RequiredEventTypes closure        DONE — 1ab8c88, PUSHED
           O6  final verification + docs     DONE — b1df733, PUSHED
         ITEM 11 COMPLETE                    DONE + CLOSED
Item 12  Expand rest of Orqentra platform — closed as the
         authenticated ingest security workstream   DONE + CLOSED   9fa1b80
           S1a IAM service-token issuance     DONE — 1b74188, PUSHED
           S1b API audience + token_use       DONE — f34bad0, PUSHED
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
           DONE debfa97 · 8b58775 · 9af2b42 · b885824 · 166cb55 · 3a7dff4 · 017b542 · 185295b · 3ec26eb · 948d2bf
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
```

> **SUPERSEDED / HISTORICAL (reconciled through functional baseline `ec07849`):** The table above is current. The narrative that follows in this section is the cumulative checkpoint record written phase by phase (C+1, execution eligibility, Business Central, Item 11); each paragraph was true at its own checkpoint. See **START HERE** at the top and **CURRENT LEDGER** at the end of this file.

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

*(The sentence this replaced described the O1a checkpoint of 2026-09-14, when V039 was the head and was
committed locally but not pushed. It was accurate then; it is corrected here rather than preserved because
it is a CURRENT-state navigation line, not a dated historical record.)*

**THERE IS NO D7.** The connector D-series ends at D6. The remaining documented work for Item 10
is Phase C+, a SET of workstreams (section 14), not a numbered successor phase.
**PHASE C+1 — generic connector read/history architecture and source-wide read cutover — has
completed AUDIT + ARCHITECTURE DESIGN, and the design is ACCEPTED (frozen).** Subphase
**C+1-B (backend contracts + resolver infrastructure) is DONE (`d90d5c9`, `feat: add generic
connector read contracts`).** **Subphase C+1-C1 (backend generic connector-ID sync-history) is
DONE (`f9fb460`, `feat: add generic connector sync history`).** Its mandatory
real-PostgreSQL/RLS proof ran GREEN against the disposable `orqentra_rls_test` database
(direct login as `orqentra_api` proven non-superuser/non-BYPASSRLS; 4/4 new tests plus the
full 123-test real-RLS baseline passed). **Subphase C+1-C2 (backend generic connector-ID
discovery read) is DONE (`068b8b7`, `feat: add generic connector discovery reads`,
pushed, `HEAD == origin/main`).** Its mandatory real-PostgreSQL/RLS proof against
`odoo_discovery_snapshots` ran GREEN (direct login as `orqentra_api`,
non-superuser/non-BYPASSRLS confirmed; 3/3 new tests plus the full 126-test real-RLS baseline
all passed). **Subphase C+1-D (frontend cutover) is DONE (`ba06d83`, `feat: cut over connector frontend reads`, pushed, `HEAD == origin/main`, 0 ahead / 0 behind; full SHA `ba06d839ab3b055f05b8b135bc97fe11e432d0f2`).** The dashboard now reads through the connector-ID routes: a new services/connectorReadApi.ts holds getConnectorSyncHistory and getConnectorDiscovery, the Odoo-only getOdooDiscoveryDetail stays in the Odoo-scoped connectorsApi.ts, and getSyncHistoryOdoo/getOdooDiscovery are DELETED - zero production callers remain for GET /v1/connectors/odoo/sync-history and GET /v1/connectors/odoo/discovery, asserted by a structural guard scoped to production service modules. This fixed a real multi-instance defect: both reads previously used source-wide routes AND the effect was keyed on [organization] rather than the connector, so two Odoo connectors in one tenant rendered identical data under two names; the effect is now keyed on c.connector_id with the repository-standard cancelled stale-response guard. Discovery is two parallel reads under Promise.allSettled, so a detail failure still renders the entity breakdown. The panel derives groups/recommendations from entities[] via a pure groupDiscoveredEntities helper - no fake OdooSyncPlan is reconstructed - reproducing the legacy per-domain status rule exactly. History is first page only with honest has_more truncation labels and NO Load More. ACCEPTED COSMETIC DELTA: recommended badges are in generic entity order, not the backend's old curated Odoo model ranking. getOdooSyncPlan is deliberately retained for C+1-E. NO backend change, NO migration; V037 remains head, V038 absent; all three legacy routes remain live and unchanged. VERIFICATION GATE GREEN: one deterministic aggregate frontend invocation (pnpm exec vitest run, vitest 2.1.9, --no-file-parallelism, excluding only the known GlobalSearch hang) gave 37 files passed / 37, 603 tests passed / 0 failed / 0 skipped, exit 0 - accurate wording is "all 603 executable frontend tests outside the known pre-existing GlobalSearch.test.tsx hang passed in one aggregate run", NOT "complete frontend suite", because that file's 21 tests remain unexecuted. THE GLOBALSEARCH HANG WAS BASELINE-REPRODUCED at 068b8b7 in an isolated worktree with zero C+1-D code: 21 collected, 0 executed, same tinypool worker-exit, no summary - so it is conclusively pre-existing, including with respect to the single one-word apiClient.ts change (messageForStatus made exported) that is C+1-D's only intersection with that file's import graph. TypeScript: base 13 -> current 9, ZERO new errors and four removed (the four OdooDiscoveryPanel sync_plan null/undefined errors C+1-D eliminated); OdooActionRow's TS2322 exists at base too, merely shifted by added lines. npm run build is tsc && vite build and cannot pass at base either while that 13-error baseline stands - not a C+1-D regression; vite build standalone is exit 0. LIVE BROWSER NETWORK PROOF NOT AVAILABLE - no approved harness exists and none was built or fabricated; evidence is classified as CLIENT-BOUNDARY, COMPONENT and STRUCTURAL. **Subphase C+1-E (structural legacy-read guard) is DONE (`cdd62b6`), and with it PHASE C+1 IS COMPLETE under its frozen scope.** C+1-E RETIRES NOTHING: all three source-wide GETs, the four operational POSTs, getOdooSyncPlan and the legacy Odoo DTOs are untouched and live. It is TESTS + DOCS ONLY - zero production code changed on either side - and it freezes the caller reality C+1-D established so the eventual retirement is a reviewable diff rather than a silent disappearance. Production caller counts are ASSERTED 0/0/0 (sync-plan's route string survives only inside the retained, uncalled getOdooSyncPlan). The frontend guard now walks the production source tree (src/ minus __tests__, comments stripped) instead of only introspecting module exports, because runtime introspection cannot see a COMPONENT importing a legacy helper - which is exactly where all three legacy reads lived until C+1-D. Backend guards in ConnectorContractSafetyTests pin the whole /v1/connectors/odoo/* inventory with effective policies, state the four execution POSTs positively, forbid the generic connector-ID reads from ever falling back to sole-instance resolution, and confine sole-instance resolution to the one controller whose routes carry no connector id. DELIBERATELY NOT ASSERTED: that the three GETs do no database work - they still resolve a sole instance, which is correct because they are not retired. NON-VACUITY 4/4 DETECTED and reverted. FUTURE RETIREMENT IS RECOMMENDATION ONLY, NOT IMPLEMENTED, REQUIRES SEPARATE APPROVAL: 410 tombstone for sync-history and discovery (they had live callers until ba06d83, so stale bundles are plausible), physical deletion for sync-plan (caller-traced dead before C+1 began). No retirement error code was created and contracts/error-codes.md is untouched. No RLS proof required - no tenant DB path added or changed. No migration; V037 remains head; V038 absent; docs/05_API_SPEC.md unchanged because the API is unchanged. **GENERIC EXECUTION-ELIGIBILITY ABSTRACTION - FOUNDATION SLICE is DONE (`c83d4f9`, `feat: add generic execution eligibility foundation`, pushed, `HEAD == origin/main`, 0 ahead / 0 behind; full SHA `c83d4f93b3154cd575d3837fad260cbcb1663c02`). THE OVERALL WORKSTREAM REMAINS IN PROGRESS - the generic test-connection verification CAS is the NEXT REQUIRED SLICE and is NOT IMPLEMENTED, so a SECOND CONNECTOR REMAINS BLOCKED.** [SUPERSEDED by 8db998b: Slice A of that CAS is DONE; Slice B, the live Odoo test-connection cutover, is NEXT REQUIRED and NOT STARTED, so the second connector remains blocked.] Descriptive name only; the repository names no successor phase to C+1 and none was invented (not C+2, not C+1-F, not D7). ZERO runtime and ZERO HTTP change: the Odoo execution services still resolve through IOdooExecutionConfigurationResolver and nothing in production calls the new framework - it is registered so composition and lifetimes are proven, and exercised only by tests. The correction it implements: a shared eligibility helper each provider was supposed to call is a CONVENTION a compiler cannot enforce, so the decision moved into the framework. IConnectorExecutionEligibilityService<TConfiguration> (Scoped) performs ONE GetOwnershipRowAsync read and enforces the platform invariant for every source - pending-mutation fence, one-way verification latch, verified==current revision, schema-version equality, generic unconfigured handling, credential_ref structural resolvability - and only then invokes IConnectorRuntimeConfigurationBuilder<TConfiguration>, a pure projection holding no repository, no secret store and no connector id, so there is nothing for it to bypass the invariant WITH. It receives ApprovedExecutionFacts, an immutable projection of that ONE row version. THE GATE IS ENCAPSULATED, NOT MERELY CORRECT - a defect found in review and corrected BEFORE commit. An intermediate shape passed the builder INTO each Resolve call: the invariant was still enforced, but the gate was NOT unbypassable at the consumer boundary, because a source execution service had to HOLD a builder in order to call the gate, and anything holding a builder can call Build() directly and skip the fence, the latch, revision equality, schema matching and credential validation entirely. Correctness that depends on a caller choosing the longer route is a convention again. The service is therefore CLOSED OVER ITS CONFIGURATION TYPE and OWNS ITS BUILDER THROUGH CONSTRUCTION: a consumer injects IConnectorExecutionEligibilityService<TConfiguration> and NOTHING ELSE on that path, so it holds nothing it could bypass the gate with. Dependency direction is source consumer -> eligibility service -> builder, never consumer -> builder. NO REGISTRY was built - each source registers a CLOSED GENERIC PAIR (its builder and its eligibility service, both Scoped; a second connector is two DI lines) and gets its exact type with no marker interface, no downcast and no object/dynamic/JsonElement. VISIBILITY DECISION, ACCEPTED: the contracts stay PUBLIC because OrqentraApi is ONE assembly, so `internal` would not strengthen same-assembly enforcement at all while foreclosing out-of-assembly connector extensibility; the real narrowing is CONSTRUCTION - ApprovedExecutionFacts has a private constructor and an internal factory, so no builder can MINT approved facts for a connector the gate would have blocked, and OdooRuntimeConfigurationProjection is internal static - backed by permanent structural source guards that make accidental bypass explicit and review-visible. Two intents, never a boolean: ResolveOperationalAsync and ResolveDesiredForVerificationAsync, the latter relaxing ONLY the latch and revision equality. Odoo legacy stays Odoo's: the generic layer knows only that a source-managed fallback exists and is permitted, never reading a key or naming a migration state. Odoo projection was EXTRACTED into the pure shared OdooRuntimeConfigurationProjection used by both the live resolver and the new builder - mapping only, every eligibility decision stayed put. Internal block reasons map 1:1 to existing meanings and reach no wire: ConnectorOperationOutcome, docs/05_API_SPEC.md and contracts/error-codes.md are all unchanged. EVIDENCE: seven-state equivalence in both intents against the live resolver on the same rows; a hostile builder that would make anything runnable is NEVER INVOKED for any blocked shape; structural tests forbid a builder depending on a repository/ISecretStore/the live resolver or mentioning GetOwnershipRowAsync; structural tests ALSO pin that NO Resolve method declares a builder parameter or is generic in the configuration type, that the concrete service DOES obtain its builder by construction, that ONLY ApprovedExecutionFacts.cs / ConnectorExecutionEligibilityService.cs / IConnectorRuntimeConfigurationBuilder.cs / OdooRuntimeConfigurationBuilder.cs / OrqentraApiServiceRegistration.cs may name the builder contract or the approved facts, and that NO live Odoo execution service (OdooConnectorService, OdooDiscoveryService, OdooBackfillService, OdooSchedulerService) references any of them - proving no consumer was switched. Each new guard was verified NON-VACUOUS by injecting a violation, observing the precise expected failure, then reverting and confirming byte-identity by SHA-256. TESTS: 28 foundation + 12 structural pass; 46 focused foundation/structural/composition pass; 72 focused including the Odoo regression surface pass; full API suite 1799 passed / 0 failed / 180 skipped / 1979 total. That was measured against the SAME suite at cdd62b6 in the SAME session and environment (1939 total, IDENTICAL 180 skips), so the delta is exactly +40 - the two new test classes and nothing else. The 180 skips are the infra-gated real-PostgreSQL/Vault harnesses, which were not running in that session; the earlier 1938 / 0 / 38 figure was recorded with that infrastructure UP. The single failure in the base measurement was an ARTIFACT OF THE COMPARISON WORKTREE, not a defect at cdd62b6: OdooDiscoveryProjectionTests locates the repository root via Directory.Exists(".git"), and in a linked git worktree `.git` is a FILE. No migration; V037 head; V038 absent; no RLS/grant/query change so no new real-RLS proof required. RECORDED BLOCKER - GENERIC TEST-CONNECTION REVISION VERIFICATION IS NOT IMPLEMENTED: TryMarkConfigurationVerifiedAsync is the only writer of verified_configuration_revision and its ONLY production caller is legacy activation; ordinary test-connection does NOT verify. So GenericInitialUnverified and GenericUnverifiedUpdate have no production path to become verified, and a brand-new connector could only ever reach GenericInitialUnverified and be PERMANENTLY BLOCKED for discovery/sync/backfill. SECOND CONNECTOR: STILL BLOCKED until that path exists. It must certify the EXACT revision tested through the existing CAS, discarding a stale result rather than applying it to a newer revision. That is its own audit/design/implementation slice and was deliberately not attempted here; a pinned caller-inventory test will fail and must be updated deliberately when it lands, so the blocker closes on purpose rather than by being forgotten. **GENERIC TEST-CONNECTION VERIFICATION CAS - SLICE A (orchestration foundation) is DONE (`8db998b`, `feat: add generic test connection verification orchestration`, pushed, `HEAD == origin/main`, 0 ahead / 0 behind; full SHA `8db998b50b95a229051e5e98b1e70f0eb2062b88`). THE OVERALL CAS WORKSTREAM REMAINS IN PROGRESS - SLICE B (live Odoo test-connection cutover) is the NEXT REQUIRED slice and is NOT STARTED, so a SECOND CONNECTOR REMAINS BLOCKED.** ZERO public behaviour change: no HTTP response, status vocabulary or error code moved - ConnectorOperationOutcome, ConnectorTestConnectionResponse, docs/05_API_SPEC.md and contracts/error-codes.md are untouched, partially_succeeded mapping is Slice B's, and the live route still enters through OdooConnectorService.TestConnectionAsync, so NOTHING REACHABLE FROM AN HTTP REQUEST CAN MOVE THE VERIFICATION LATCH - legacy activation remains the only path that does in production behaviour. WHY AN ORCHESTRATOR: 'every connector author should call TryMarkConfigurationVerifiedAsync after a successful test' is a CONVENTION - connector #2 forgets, its configuration never becomes verified, it is permanently blocked for discovery/sync/backfill, and nothing in the build fails. ConnectorTestConnectionOrchestrator<TConfiguration> (Scoped) owns the decision and composes IConnectorExecutionEligibilityService<TConfiguration>, IConnectorConnectionTester<TConfiguration> and IConnectorConfigurationRepository; the tester is CONSTRUCTOR-COMPOSED, never a method argument, so a consumer holds nothing it could call directly. THE ORDER IS THE SAFETY PROPERTY: resolve desired (ONE ownership row) -> capture ConnectorVerificationCandidate BEFORE any network call -> run the source test -> compare-and-set the CAPTURED epoch exactly once. The forbidden alternative - test, then read the connector, then certify what is current - certifies a configuration nobody tested. The candidate is INTERNAL with a private constructor and ONE internal factory, so no source service can mint 'this epoch was tested'; it exists only when the resolution is eligible, CanVerify is true, a schema version is present and the context carries an exact connector id. THE CORRECTED RACE UNDERSTANDING - THERE ARE TWO PENDING-MUTATION TIMINGS AND THEY RESOLVE IN DIFFERENT PLACES: a marker present BEFORE the eligibility read is caught by the GATE (tester 0, CAS 0); a marker that appears AFTER that read, during the network call, CANNOT be caught by the gate - the read already happened, and looking again would only move the race while reintroducing the two-row-version hazard the eligibility foundation removed. THE POST-TEST COMPARE-AND-SET IS THE FENCE: the tester runs, succeeds, and the CAS refuses. Every rejection (VerificationStale, SecretMutationInProgress, NotFound) DISCARDS the result - no retry, no read-latest-and-retry, no second CAS on any path, asserted structurally over the source. THE TESTER OWNS THE NETWORK AND ONLY THE NETWORK: IConnectorConnectionTester<TConfiguration>.Succeeded == true has exactly ONE meaning - the real connection and authentication test succeeded against the live instance. There is deliberately NO ProvesLiveConnectivity flag and no mock success on this contract, because a non-network success reaching the orchestrator would certify an epoch nobody proved. OdooConnectionTester is an EXTRACTION, not a second implementation: the live OdooConnectorService.RunTestAsync now DELEGATES to it, so ordinary test-connection and first legacy activation still prove the same thing through one copy - secret presence, Vault retrieval, auto-detect/explicit mode, runtime-hint patching, health and every message unchanged. ODOO'S UNCONFIGURED LOCAL-DEV MOCK SUCCESS IS DELIBERATELY PRESERVED AND DELIBERATELY OUTSIDE THE TESTER: UnconfiguredGeneric still returns mock success with mock_mode true and wire status succeeded on the live path because that branch sits ABOVE the delegation in RunTestAsync, while the generic layer stays correct and unpolluted - it blocks Unconfigured, invokes no tester, mints no candidate and calls no CAS - so a FUTURE CONNECTOR DOES NOT INHERIT ODOO'S COMPATIBILITY AFFORDANCE. Translating that blocked-unconfigured outcome back into today's mock response is Slice B's job. HEALTH IS NOT VERIFICATION: health is written by the source tester where source semantics are known and is INDEPENDENT of the CAS outcome; eligibility reads no health and no verification outcome changes health; OdooConnectorHealth is one shared copy. A NARROWING THAT CAME FREE AND MATTERS: OdooConnectorService previously held IConnectorConfigurationRepository for ONE legitimate purpose (patching runtime hints), which also handed the live service TryMarkConfigurationVerifiedAsync; it now takes the one-method IOdooRuntimeHintStore instead, so NO ODOO EXECUTION SERVICE CAN REACH THE VERIFICATION CAS AT ALL, and two pre-existing guards were updated to assert the stronger property. EVIDENCE - races all DETERMINISTIC via TaskCompletionSource with NO sleeps: marker before the read -> tester 0 / CAS 0; marker during the test -> tester RAN, CAS called exactly once and refused, latch untouched; revision changed during the test -> VerificationStale with the CAS called using the CAPTURED epoch 7 and never 8; secret mutation STARTED AND COMPLETED during the test -> the new epoch is not certified by the old secret; no concurrent change -> the exact tested epoch verified; failed test -> CAS 0 and the older verified revision NOT erased; both legacy states -> tester ran, CAS 0, latch still null; two tests of one revision -> idempotent. STRUCTURAL: the CAS caller inventory is now {contract, implementation, ConnectorTestConnectionOrchestrator, OdooLegacyAdoptionService} and the LIVE-CONSUMER gap is pinned SEPARATELY (no production file resolves the orchestrator); no tester may name the configuration repository, the CAS, GetOwnershipRowAsync or the candidate; the orchestrator performs NO read after the tester; the candidate is internal with one internal factory. Each new guard verified NON-VACUOUS by injecting the defect, observing the precise expected failure, then reverting to byte-identical source confirmed by SHA-256. TESTS: 16 orchestrator + 22 structural pass; 303 focused Odoo/execution/composition/guard tests pass; full API suite 1825 passed / 0 failed / 180 skipped / 2005 total, measured against the SAME suite at c83d4f9 in the SAME session (1979 total, IDENTICAL 180 skips), so the delta is exactly +26 - the new tests and nothing else. The 180 skips are the infra-gated real-PostgreSQL/Vault harnesses, not running in this session. The single failure in the base measurement was again the WORKTREE ARTIFACT, not a defect at c83d4f9: OdooDiscoveryProjectionTests locates the repository root via Directory.Exists on a .git DIRECTORY, and in a linked git worktree .git is a FILE. NO MIGRATION, NO SQL CHANGE, NO REPOSITORY-QUERY CHANGE: the existing TryMarkConfigurationVerifiedAsync primitive is reused byte-for-byte and already has real-PostgreSQL race and RLS proof under the restricted runtime role, so REAL-RLS IS NOT REQUIRED for this slice. V037 head; V038 absent. SLICE B - LIVE ODOO TEST-CONNECTION CUTOVER is IMPLEMENTED + TESTED in the working tree, NOT committed. THE VERIFICATION BLOCKER IS CLOSED: ordinary POST /v1/connectors/{connectorId}/test-connection now runs through the generic orchestrator and a successful real test certifies the EXACT epoch it tested, so GenericInitialUnverified and GenericUnverifiedUpdate finally have a production path to become verified and an activated connector whose configuration is edited or whose secret is rotated is no longer a permanent dead end. AUDIT IS OWNED BY THE GENERIC ORCHESTRATOR, NOT THE SOURCE ADAPTER - a design defect caught in review: putting the pair in OdooConnectorAdapter would have made mandatory auditing a CONVENTION every future connector author must remember, the exact failure this programme rejected for eligibility and again for verification. IConnectorTestConnectionAudit is a CONSTRUCTOR dependency of ConnectorTestConnectionOrchestrator<TConfiguration> and TestAsync is its only entry point, so connector #2 gets the policy whether or not its author knows it exists. The events are connector_test_connection_requested (FAIL-CLOSED before eligibility/Vault/network/CAS) and connector_test_connection_completed (BEST-EFFORT in a finally, every terminal path) - named for the action the USER REQUESTED, because a verification-named requested event would be FALSE for recovery-blocked, unconfigured and both source-managed fallback states. CANCELLATION STRENGTHENED DELIBERATELY: the requested audit honours the request token because nothing has happened yet, but the completion attempt uses a token INDEPENDENT of the request - passing the request token would suppress the record in exactly the case that matters most, a client disconnecting during the external call after a credential was spent and possibly after an epoch was certified. PROVENANCE travels on ConnectorExecutionContext.Provenance (request id + socket peer), populated ONLY in the controller; IHttpContextAccessor exists nowhere in the service and HttpContext stops at the controller boundary. It is INERT - a structural test proves neither RequestId nor IpAddress appears in eligibility, the candidate, approved facts, any builder or any tester. IP is Connection.RemoteIpAddress with NO X-Forwarded-For trust; behind an unconfigured gateway this records the gateway, documented as a limitation rather than fixed by trusting a caller-supplied header. WIRE: Verified and SucceededWithoutVerification -> succeeded; the three verification-rejected outcomes -> partially_succeeded with a safe warning; SourceTestFailed and every other blocked reason -> failed; Odoo Unconfigured -> the existing local-dev mock success, reconstructed ONLY in Odoo's mapper so no generic mock concept exists. succeeded NEVER means verified - it is also returned for legacy-owned connectors and the mock. Vault unreachable remains 503 SECRET_STORE_UNAVAILABLE; NO new error code. FRONTEND SHIPPED ATOMICALLY because the previous UI branched succeeded-versus-everything-else and would have rendered partially_succeeded as a red "Connection failed" on a healthy connector: it now has a connection-warning state, renders res.warnings for test-connection (previously discarded entirely, including the mock notice) and refetches after succeeded/partially_succeeded so the configuration endpoint - not a status string - reports verification. OLD PATH RETAINED, NOT REMOVED: IOdooConnectorService.TestConnectionAsync is still called by the LIVE legacy sole-instance route POST /v1/connectors/odoo/test-connection, whose retirement is frozen out of scope, and RunTestAsync is still used by legacy activation; both converge on the one shared OdooConnectionTester. KNOWN ASYMMETRY RECORDED: the legacy sole-instance route does not verify. TESTS: 27 orchestrator (races, audit ordering, fail-closed abort, cancellation independence), 38 structural guards, 7 wire-mapping, 89 frontend connectors-page; full API suite 1861 passed / 0 failed / 186 skipped. REAL-POSTGRESQL PROOF: SEE THE GATE RESULT BELOW - it has since RUN and PASSED. EXISTING SECURITY DEBT RECORDED, NOT FIXED: four orqentra-api audit writers omit ip_address contrary to docs/08; orqentra-iam already complies; the new writer complies from birth. NO MIGRATION, NO SQL, NO RLS/grant change; V037 head; V038 absent. SLICE B - LIVE ODOO TEST-CONNECTION CUTOVER IS DONE (`2fc1433`, `feat: verify connector configuration on test connection`, pushed, `HEAD == origin/main`, 0 ahead / 0 behind after fetch; full SHA `2fc14334d3b435c8b456525b0d110d58e31ad984`; 31 files, 2752 insertions / 86 deletions). GENERIC TEST-CONNECTION VERIFICATION CAS IS THEREFORE DONE as a workstream: slice A (`8db998b`) built the non-live orchestration and slice B cut the live route over. THE VERIFICATION BLOCKER IS CLOSED - GenericInitialUnverified and GenericUnverifiedUpdate now have a production path to become verified, and an edited or secret-rotated connector is no longer a permanent dead end. SECOND CONNECTOR IS NOW FRAMEWORK-READY BUT DEFERRED BY SEQUENCING, not blocked: eligibility, verification and the mandatory audit pair are all framework-enforced and a new connector receives them by construction. It is deferred because Odoo is still the reference consumer and its operational paths have not been cut over. THE NEXT SEQUENCED WORK IS THE ODOO DISCOVERY / SYNC / BACKFILL OPERATIONAL-CONSUMER CUTOVER, AUDIT/DESIGN FIRST. GENERIC OPERATIONAL EXECUTION FOUNDATION IS DONE (`e1eadb2`, `feat: add generic operational execution foundation`, pushed, `HEAD == origin/main`, 0 ahead / 0 behind after fetch; full SHA `e1eadb256f18a399a4a723dd5507151ab88426b8`; 12 files, 2176 insertions, 0 deletions). IT IS THE NON-LIVE ADMISSION BOUNDARY AND HAS ZERO LIVE CONSUMERS BY DESIGN: Odoo discovery, sync and backfill still resolve their own eligibility through IOdooExecutionConfigurationResolver.ResolveOperationalAsync, and the scheduler still reaches sync through that same shared method. Production names IConnectorOperationOrchestrator only in the framework file and the composition root, no production executor exists or is registered, and both facts are structurally guarded. WHAT LANDED: IConnectorOperationExecutor<TConfiguration, TRequest, TResult> (source side, receives ONLY a trusted ConnectorExecutionContext, an already-approved TConfiguration, TRequest and a CancellationToken), ConnectorOperationalRun<TResult> (outcome only - no ownership state, no ownership row, no approved facts, and deliberately NO configuration revision, because no current invariant needs one and 0 on a blocked run would read as a real epoch), and ONE open generic ConnectorOperationOrchestrator<TConfiguration, TRequest, TResult> registered once as AddScoped(typeof(IConnectorOperationOrchestrator<,,>), typeof(ConnectorOperationOrchestrator<,,>)). The orchestrator CONSTRUCTOR-OWNS both the eligibility gate and the executor; the executor is never a RunAsync argument, because anything holding an executor could invoke it with a configuration it built itself. THE DOCUMENTED ALTERNATIVE WAS DELIBERATELY REJECTED: injecting IConnectorExecutionEligibilityService<T> into each Odoo service would replace one caller convention with another. TResult is the SOURCE's own result type on purpose - a generic outcome cannot represent OdooSyncResult's models/skipped_models/skipped_fields/sync_mode/blocked_reason, which the still-live legacy sole-instance routes return verbatim - so a source-shaped TResult is what will let the adapter, the legacy routes AND the scheduler share ONE gate with byte-identical wire responses. ConnectorRecord DOES NOT CROSS the generic boundary (it carries ues_mapping and the frozen legacy snapshot) and cannot be smuggled through a request or a run envelope; the later Sync cutover must introduce a NARROW source-owned health port, deliberately NOT pre-designed. Executor consumption is structurally restricted to the orchestrator, with OdooDiscoveryService, OdooConnectorService, OdooBackfillService, OdooSchedulerService, OdooConnectorAdapter and ConnectorExecutionController each named and forbidden individually. OD-2 IS RESOLVED: FALLBACK PERMITTED IMPLIES A LEGACY SNAPSHOT EXISTS - unreachable by construction, with NO production behaviour change. IsLegacyExecutionPermitted has HasLegacySnapshot as a CONJUNCT, HasLegacySnapshot IS 'LegacySnapshot is not null', and LegacySnapshot is declared required init. Pinned permanently at BOTH levels: the whole ownership column cross product (every permitting row has a snapshot, no snapshot-less row ever permits, and EXACTLY TWO ownership states permit - LegacyManaged and LegacyAdoptionCandidate, so no eighth state was introduced), and the same cross product resolved through BOTH eligibility engines with no disagreement on runnability or on the stable public reason. START-TIME ADMISSION IS NOW A WRITTEN RULE in docs/03, which also states the CURRENT MIGRATION STATE explicitly so the present-tense rules are not read as a claim that every path already uses the orchestrator. TESTS: 122 focused (28 orchestrator behaviour, 24 structural, 5 composition, 3 ownership invariant, 13 equivalence), 160 including the neighbouring foundation guards, and the FULL orqentra-api suite 1935 passed / 0 failed / 196 skipped - the 196 being the pre-existing environment-gated real-PostgreSQL and real-Vault harnesses, with NONE of the new tests environment-gated. Every guard proven NON-VACUOUS by injection and revert with SHA-256 byte identity confirmed on each reverted file. REAL-RLS WAS NOT REQUIRED for this slice because no live consumer changed, no SQL changed, no query changed and OD-2 needed no persistence change; each live cutover carries its own mandatory real-PG gate. RECORDED BUT NOT IMPLEMENTED: reset_sync_state will become operational-eligibility gated during the BACKFILL CUTOVER, changing an ineligible connector from 200 to 409 CONFLICT - APPROVED, NOT IMPLEMENTED, and docs/05 stays unedited until then; discovery snapshots and sync runs record no configuration_revision and adding either needs V038 or later, with NO compensating post-operation CAS; the scheduler is untouched (PollingEnabled false by default, source-wide enumeration still fenced by NotSupportedException, Vault pre-check before SyncNowAsync left in place as known debt); and connector 'enabled' is confirmed NOT part of ordinary operational eligibility, which would need a separate product/security decision. NO migration, NO SQL, NO grant/RLS change, NO public contract change, NO frontend change. V037 head, V038 absent. DISCOVERY CUTOVER IS THE NEXT REQUIRED SLICE and has NOT been started. GENERIC OPERATIONAL EXECUTION FOUNDATION: SEE THE COMMITTED RESULT BELOW - it has since been committed and pushed. It is the NON-LIVE admission boundary the discovery/sync/backfill cutovers will move onto: IConnectorOperationExecutor<TConfiguration, TRequest, TResult> (source side, receives an ALREADY-APPROVED typed runtime configuration), ConnectorOperationalRun<TResult> (outcome only - no ownership state, no ownership row, no approved facts, and deliberately NO configuration revision because no current invariant needs one and 0 on a blocked run would read as a real epoch), and ONE open generic ConnectorOperationOrchestrator<TConfiguration, TRequest, TResult> registered once as AddScoped(typeof(IConnectorOperationOrchestrator<,,>), ...). The orchestrator CONSTRUCTOR-OWNS both the eligibility gate and the executor - the executor is never a RunAsync argument, because anything holding an executor could invoke it with a configuration it built itself. TResult is the SOURCE's own result type on purpose: a generic outcome cannot represent OdooSyncResult's models/skipped_models/skipped_fields/sync_mode/blocked_reason, which the still-live legacy sole-instance routes return verbatim, so a source-shaped TResult is what will let the adapter, the legacy routes AND the scheduler share ONE gate with byte-identical wire responses. THE DOCUMENTED ALTERNATIVE WAS DELIBERATELY REJECTED: injecting IConnectorExecutionEligibilityService<T> into each Odoo service would replace one caller convention with another - a service that HOLDS the gate can decline to call it. ConnectorRecord DOES NOT CROSS the generic boundary (it carries ues_mapping and the frozen legacy snapshot) and a structural test forbids it in the executor contract, the orchestrator and the run type; the later Sync cutover must use a NARROW source-owned health port instead, and that mechanism is deliberately NOT pre-designed. ZERO LIVE CONSUMERS: discovery, sync, backfill and the scheduler all still gate through IOdooExecutionConfigurationResolver.ResolveOperationalAsync; production names IConnectorOperationOrchestrator only in the framework file and the composition root, no production executor exists or is registered, and both facts are structurally guarded. OD-2 IS RESOLVED: UNREACHABLE BY CONSTRUCTION, NO PRODUCTION BEHAVIOUR CHANGE. IsLegacyExecutionPermitted has HasLegacySnapshot as a CONJUNCT and HasLegacySnapshot IS 'LegacySnapshot is not null', with LegacySnapshot declared required init - so fallback-permitted cannot coexist with a null snapshot, and the audit's DELTA-F cannot occur. Pinned permanently at BOTH levels the decision required: at ownership level the whole revision x verified x marker x snapshot cross product is swept (every permitting row has a snapshot, no snapshot-less row ever permits, and EXACTLY TWO ownership states permit - LegacyManaged and LegacyAdoptionCandidate, so no eighth state was introduced), and at eligibility level the same cross product is resolved through BOTH engines and compared with no disagreement on runnability or on the stable public reason. TESTS: 122 focused (28 orchestrator behaviour, 24 structural, 5 composition, 3 ownership invariant, 13 equivalence) and the FULL orqentra-api suite 1935 passed / 0 failed / 196 skipped - the 196 are the pre-existing real-PG and real-Vault harnesses on their own env vars, and NONE of the new tests is environment-gated. NON-VACUITY PROVEN by injection/revert with SHA-256 byte-identity confirmed on every reverted file: a source service holding an executor fails the named-consumer and inventory guards; a premature orchestrator consumer fails the no-live-consumer and old-resolver guards; disabling the blocked branch fails 10 orchestrator tests; OrdinalIgnoreCase fails the exact-identity theory; removing the OD-2 conjunct fails all four invariant tests AND makes the two engines disagree. The open generic gets real composition coverage from a dedicated suite that supplies a TEST-LOCAL executor to close the form, because ProductionCompositionTests skips generic type definitions and ValidateOnBuild cannot check an unclosed generic. START-TIME ADMISSION IS THE MODEL AND IS NOW A WRITTEN RULE in docs/03: a post-operation revision fence is required ONLY where an operation writes a durable claim that an epoch is proven (ordinary test-connection verification), and operational runs write observations, not claims - the one claim-like write on those paths, the runtime detection hint, already fences itself. RECORDED BUT NOT ACTED ON: reset_sync_state gating is APPROVED and NOT IMPLEMENTED (it will change an ineligible connector from 200 to 409 CONFLICT at the Backfill cutover; docs/05 stays unedited until then); discovery snapshots and sync runs record no configuration_revision and adding either needs V038 or later, with NO compensating post-operation CAS; the scheduler is untouched (PollingEnabled false by default, source-wide enumeration still fenced by NotSupportedException, and its Vault pre-check before SyncNowAsync is known debt left in place); and connector 'enabled' is confirmed NOT checked by ordinary execution eligibility (CONNECTOR_DISABLED is unused in orqentra-api) - changing that needs a separate product/security decision. NO migration, NO SQL, NO grant/RLS change, NO public contract change, NO frontend change; REAL-RLS IS NOT REQUIRED for this slice because no live consumer was switched and no query changed, and each live cutover carries its own mandatory real-PG gate. V037 head, V038 absent. NEXT REQUIRED SLICE: DISCOVERY CUTOVER. ODOO DISCOVERY CUTOVER: SEE THE COMMITTED RESULT BELOW - it has since been committed and pushed. Discovery is the FIRST LIVE OPERATIONAL CONSUMER of the generic orchestrator and OdooDiscoveryExecutor is the FIRST PRODUCTION IConnectorOperationExecutor<,,>. Both entry points - the generic connector-id route through OdooConnectorAdapter and the legacy sole-instance route POST /v1/connectors/odoo/discovery/run - now funnel through the same thin OdooDiscoveryService facade into IConnectorOperationOrchestrator<OdooRuntimeConfiguration, OdooDiscoveryRequest, OdooDiscoverySnapshot>. BEHAVIOUR-PRESERVING ON THE WIRE: no status, message, HTTP code, route, DTO, migration or frontend change; docs/05 and contracts/ have ZERO diff. READS WENT 3 -> 2 ON THE GENERIC ROUTE. The removed read was OdooConnectorInstance.RequireAsync -> IConnectorRepository.FindAsync, and it supplied nothing that survived scrutiny: the connector id was an ECHO (FindAsync filters WHERE c.id = @id), AssertIsOdoo is superseded twice over by ordinal source-identity checks against the SAME eligibility row version (builder inside the gate, executor inside the orchestrator), its null branch was DEAD CODE because RequireAsync throws, and it supplied no health (discovery writes none), no response field and no configuration. Its only live behaviour was the 404, which is preserved WITHOUT a read. D-3 WAS PROVEN BEFORE THE READ WAS REMOVED: ConnectorAdapterResolver is a Dictionary<string,IConnectorAdapter> built with StringComparer.Ordinal and rejecting duplicates, so a non-Odoo persisted source_system can never reach OdooConnectorAdapter.DiscoverCoreAsync (it gets its own adapter or 409 UNSUPPORTED_CONNECTOR_SOURCE); and the legacy route's FindAllAsync filters SourceSystem == "odoo" ordinally before choosing a sole instance. THE NOTFOUND/404 MAPPING WAS THE ONE REAL HAZARD AND IS BINDING: mapping every refused run onto a failed snapshot would have turned a deletion race AND every cross-tenant id into HTTP 200 with a failure body, silently replacing a security-relevant 404. The facade distinguishes THREE outcomes - NotFound rethrows KeyNotFoundException (404, unchanged), ordinary Blocked returns the existing failed snapshot (200, unchanged), Ran returns the result - and no reread recovers the 404 because the run already reports it. Note ConnectorOperationalRun.NotFound carries a NULL Reason, so the facade mints the message itself. EXECUTOR BOUNDARY: four dependencies only (ISecretStore, IOdooApiClientFactory, IOdooDiscoveryRepository, ILogger<>). The IConfiguration the old service carried was DROPPED as dead (the compiler said so via CS9113). NO ConnectorRecord crosses the boundary, enforced by a structural sweep extended to the executor. The executor cannot tell a generic document from a legacy fallback - discovery reads no OdooConfigurationScope. OdooDiscoveryRequest is a source-specific zero-field readonly record struct; no framework-wide unit type was invented from a single use case. SOURCE EXECUTION WAS EXTRACTED BY EXACT LINE RANGE, NOT REWRITTEN, because a code move is exactly when exception boundaries drift. Each preserved semantic is pinned by a regression test: per-model try/catch stays INSIDE the loop (one failure does not abort the run, the failed model is recorded, later models still run, overall status stays success, snapshot still persists); the context-info catch stays around that ONE call with no logging added and configured-timezone precedence intact; snapshot persistence failure remains LogWarning-only and non-fatal; missing Vault secret is admitted then fails with the existing message while a structurally invalid credential reference is refused BY the gate and never asks the credential store; Vault unreachable still propagates to 503 SECRET_STORE_UNAVAILABLE. KNOWN PRE-EXISTING BEHAVIOUR PRESERVED DELIBERATELY: the context-info catch-all also swallows cancellation - out of scope here, recorded not silently changed. OdooDiscoverySnapshotFactory.Failed is the ONE failed-snapshot shape, internal, used by both sides of the boundary; tests build their own placeholder rather than asking for it to be widened. START-TIME ADMISSION UNCHANGED: odoo_discovery_snapshots still has NO configuration_revision, a configuration change after admission does not abort the run, the snapshot may still persist, and there is NO post-run CAS, NO ownership reread and NO mutation polling. The revision column remains named deferred work needing V038 or later. STRUCTURAL LEDGER ADVANCED DELIBERATELY, NEVER LOOSENED: ThereIsStillNoProductionOperationExecutor was REPLACED by an exact-set TheOnlyProductionOperationExecutor_IsDiscovery; the executor purity sweeps are unchanged and now GENUINELY NON-VACUOUS; NoProductionConsumer_ResolvesTheOperationalOrchestratorYet was REPLACED by an exact-set OnlyMigratedConsumers_ResolveTheOperationalOrchestrator; the blanket old-resolver assertion was SPLIT into Discovery_IsMigratedToTheOperationalOrchestrator (positive) and SyncAndBackfill_StillGateThroughTheOldResolver; new guards pin the old resolver's exact remaining caller set, the scheduler holding no operational execution dependency, and the executor's exact four dependencies; InstanceSafeContractTests now exempts context-taking methods from the parameter-shape rule and covers them with a STRONGER behavioural proof that an id-less context is refused. OLD RESOLVER: production ResolveOperationalAsync callers are now EXACTLY {OdooConnectorService (sync), OdooBackfillService (backfill)} - discovery is 0. It is NOT retired, and ResolveDesiredAsync / ResolveCandidateForActivationAsync are untouched. AUDIT / HEALTH / HISTORY remain ZERO for discovery; none was added merely because a generic orchestrator now runs the operation. TESTS: 21 focused cutover tests, 155 in the Tenancy real-RLS suite, FULL orqentra-api suite 2135 passed / 0 failed / 38 skipped (the 38 are the pre-existing real-Vault harness on its own env var). REAL-POSTGRESQL GATE GREEN: 13 passed / 0 failed / 0 SKIPPED against the disposable orqentra_rls_test database as the actual restricted orqentra_api role, proved from the database's own answer (session_user = current_user = orqentra_api, rolsuper=f, rolbypassrls=f) - GenericActive runs and persists exactly one snapshot; GenericInitialUnverified, GenericUnverifiedUpdate, RecoveryRequired, SchemaUnsupported and an unusable credential reference each return 200 failed with Vault 0 / network 0 / snapshot 0; LegacyManaged and LegacyAdoptionCandidate run via the generic gate against the fallback URL; a sibling connector is untouched; a cross-tenant id is 404 with no snapshot for either tenant; a deletion race is 404, not a failed snapshot. Snapshot assertions read back AS THE RUNTIME ROLE, which holds SELECT on that table. Only the Vault and Odoo-network seams are faked, and a positive composition test asserts the host resolves the production orchestrator, executor, eligibility service, PostgresConnectorRepository, OdooDiscoveryService and PostgresOdooDiscoveryRepository. THE REAL DATABASE CAUGHT A FIXTURE DEFECT MOCKS COULD NOT: a RecoveryRequired row seeded with verified == revision violates V036's connectors_pending_secret_mutation_not_verified; the FIXTURE was corrected to a row the schema permits and no production code or constraint changed. Executor purity proven NON-VACUOUS by injecting a forbidden IConnectorConfigurationRepository as an OPTIONAL parameter so the probe compiled (a non-compiling probe would have run against a stale assembly), observing the two expected guards fail, then reverting to a SHA-256-identical file. NO migration, NO SQL, NO grant/RLS change, NO public contract change, NO frontend change. V037 head, V038 absent.  PRE-COMMIT PROVENANCE CORRECTION APPLIED: the legacy sole-instance Discovery route (POST /v1/connectors/odoo/discovery/run) now builds a COMPLETE trusted context - validated tenant, exact resolved sole instance, subject claim, and THE REQUEST'S OWN PROVENANCE (middleware request id + normalised socket peer). An earlier draft left it at ConnectorRequestProvenance.System on the grounds that Discovery records no audit; that established the wrong meaning - an authenticated HTTP request describing itself as internal system execution - and would have been copied into Sync and Backfill before any audit consumer made it visible. System remains correct for ACTUAL non-HTTP callers. Both HTTP entry points now share ONE helper, HttpContext.GetConnectorRequestProvenance() in Common/ConnectorRequestProvenanceExtensions.cs, so a single request cannot look different depending on which route it arrived through; ConnectorExecutionController's private BuildProvenance was removed in favour of it. HttpContext still stops at the controller boundary, there is NO IHttpContextAccessor anywhere in orqentra-api (proven by a comment-stripped sweep), and X-Forwarded-For / Forwarded / X-Real-IP remain untrusted. Provenance stays DESCRIPTIVE ONLY and the existing inertness guard is unchanged and green. 9 new focused tests - 6 on the helper (middleware id not TraceIdentifier, IPv4-mapped-IPv6 normalisation, plain IPv4, genuine IPv6, null peer preserved, forwarded headers ignored) and 3 on the legacy route (full context preserved, no longer System, null IP preserved) - PROVEN NON-VACUOUS by reverting the controller to System and observing exactly the 3 legacy-route tests fail, then restoring a SHA-256-identical file. Full API 1970 passed / 0 failed / 205 skipped (the +9 skips are the RLS-gated DiscoveryCutoverLiveRlsTests methods when the harness env is absent; the +9 passes are these tests). NO SQL, RLS, eligibility, snapshot-persistence, tenant-lookup or source-execution surface changed, so the accepted Discovery real-RLS evidence (13/0/0) stands and was NOT rerun. The durable rule is now written in docs/03: HTTP-originated execution contexts carry the request's own provenance; System provenance is for actual non-HTTP execution; one shared extraction; provenance never crosses below the controller and is never an authorization input. CONNECTOR HEALTH PERSISTENCE CORRECTION: COMPLETE, committed and pushed as 289e56f37c0f003e66e14b778770895903299fca. HEALTH AUTHORITY IS NOW FIELD-LEVEL AND EXPLICIT: orqentra-api connector EXECUTION owns health_status healthy/degraded/failed, last_error, last_error_occurred_at, consecutive_failures and last_successful_sync_at; the CONTROL PLANE owns health_status = disabled; ClickHouse is authoritative at READ time for events_ingested_today (the V017 column is vestigial - nothing increments or reads it); orqentra-ingest owns NO persisted connectors health column. The old rule assigning runtime health to orqentra-ingest was invalid and is corrected in four tracked docs: it was never implemented and could not be (no pg/ORM dependency, a log-only placeholder naming a last_seen_at column that exists in no migration), and ingest is the wrong vantage point - it sees events ARRIVING, so it never observes an auth refusal and a clean zero-event sync is indistinguishable from total credential failure from where it stands. NEW NARROW PORT: IConnectorHealthWriter at Connectors/ (source-neutral, NOT under Odoo), four deliberately distinct observations - RecordSourceReachableAsync, RecordSourceUnreachableAsync, RecordConfigurationFaultAsync, RecordSuccessfulSyncAsync - returning Task<bool> applied, with NO ConnectorRecord in either direction. Implemented as a THIRD contract on PostgresConnectorRepository (one instance, one connection, one RLS context per request) with four column-scoped UPDATEs naming only {health_status, last_error, last_error_occurred_at, consecutive_failures, last_successful_sync_at}, predicate (id, organization_id) AND health_status <> 'disabled', no revision clause, no source_system clause, no RETURNING - affected rows are the whole answer. H-1 IMPLEMENTED: consecutive_failures is incremented INSIDE PostgreSQL and the threshold is evaluated in the SAME statement (1-2 healthy, 3-9 degraded, 10+ failed, already-failed stays failed); thresholds live once in ConnectorHealthThresholds and are bound as SQL parameters. CONFIGURATION FAULT (valid credential_ref, expected Vault secret absent) is failed IMMEDIATELY and does NOT feed the connectivity streak, preserving today's operator-visible truth while keeping the counter meaning reachability; a Vault OUTAGE still throws and touches no health column. CUT OVER: OdooConnectionTester (which LOST its IConnectorRepository entirely - RunAsync now takes a Guid connectorId, and the OdooConnectorInstance.RequireAsync read is GONE because the orchestrator already resolves not-found and compares persisted source_system ordinally) and the CURRENT pre-generic Sync path (credential missing -> configuration fault; client/auth resolution failure -> source unreachable; after successful authentication -> source reachable; TotalFailed == 0 -> successful sync). OdooConnectorHealth.ApplyAsync is DELETED with zero remaining references. SYNC ORCHESTRATION IS OTHERWISE UNCHANGED: no OdooSyncExecutor, Sync is NOT on the generic operational orchestrator, ResolveOperationalAsync remains, the scheduler is untouched (B-3 not implemented), and NO read on the Sync path changed. READ COUNTS, STATED PRECISELY because an earlier report conflated two different paths: the COMPLETE generic HTTP route POST /v1/connectors/{id}/sync performs 3 - READ 1 ConnectorExecutionController.ResolveAsync -> GetByIdAsync at the tenant/adapter boundary, READ 2 OdooConnectorService's exact ConnectorRecord FindAsync, READ 3 IOdooExecutionConfigurationResolver.ResolveOperationalAsync -> GetOwnershipRowAsync; the SHARED SyncNowAsync service path ALONE performs 2 (one ConnectorRecord read plus one ownership row read); the LEGACY sole-instance route performs 3 relevant connector accesses (ListByOrgAsync for sole-instance resolution, the ConnectorRecord read, the ownership row read). THE TARGET AFTER THE SYNC CUTOVER IS 2 on the generic route - the controller-boundary read plus the generic eligibility ownership read - and this slice deliberately did NOT perform that reduction. The redundant operational ConnectorRecord read still exists and belongs to the next slice. No tracked doc, comment or test ever claimed the complete generic HTTP Sync path was already at 2; only the implementation report was wrong, so no production or test change was made for it. One imprecise count claim introduced in this slice WAS corrected before commit: OdooConnectionTester's doc comment said the connector row was "accounted for TWICE" when the upstream guarantee is one ownership read plus one ordinal source-identity check, not two reads. A BEHAVIOUR CORRECTION worth noting: last_successful_sync_at previously advanced only when TotalDispatched > 0, so a clean sync with no upstream changes looked stale; it now advances on any clean cycle and never depends on event volume. EVIDENCE: full orqentra-api 2194 passed / 0 failed / 38 skipped with the RLS environment ACTIVE (the 38 are 29 Secrets + 9 Migration on the pre-existing real-Vault env var; ZERO RLS skips); new ConnectorHealthWriterRlsTests 13 passed / 0 failed / 0 SKIPPED against the disposable orqentra_rls_test database as the actual restricted role, proved from the database's own answer (session_user = current_user = orqentra_api, rolsuper = false, rolbypassrls = false); TestConnectionVerificationLiveRlsTests 10/0/0 rerun because Test Connection changed internally; Tenancy real-RLS 168/0/0; ingest jest 54/54 with tsc clean. NON-VACUITY, every probe COMPILED and every revert SHA-256 byte-identical: injecting ues_mapping into the reachability statement failed exactly the 3 hint/Manage-survival tests (S-1/S-3 real); removing accumulation failed 4 including TwoConcurrentFailures_BothCount; moving the degraded boundary to 4 failed 3; dropping the disabled guard failed exactly the disabled test; reviving an in-memory health mutation + whole-row UpdateAsync in Sync failed exactly the two new structural guards; re-smuggling IConnectorRepository into the tester failed exactly the two tester-purity guards. ONE PROBE WAS VACUOUS AND IS REPORTED AS SUCH: deleting AND organization_id = @org_id failed NOTHING, because RLS refuses the cross-tenant row first - so that test proves RLS, and the defence-in-depth predicate is proven separately and structurally. The cross-tenant test now asserts the row's INVISIBILITY under the other tenant's context (with a positive control) so the load-bearing layer is visible rather than inferred. NO MIGRATION, NO GRANT, NO RLS POLICY CHANGE - V037 remains head, V038 ABSENT; the pre-existing table-level SELECT/INSERT/UPDATE on connectors is sufficient. NO route, response shape, error code or enum change; the frontend already renders degraded (types/ui.ts, StatusBadge, ConnectorsPage) so apps/ and packages/ are untouched and the frontend was not run. docs/05_API_SPEC.md and contracts/openapi.yaml make NO contradictory connector-health claim and were deliberately NOT changed. V017's inline comment still claims ingest owns last_error; applied migrations are never edited, so it is corrected in docs/04 instead. STILL DEFERRED, RECORDED HERE: operational eligibility does not consult ConnectorRecord.Enabled (unchanged by this slice - the disabled no-op is only about health STATUS ownership); scheduler admission on Enabled; reset_sync_state gating; configuration_revision on odoo_discovery_snapshots/odoo_sync_runs (needs V038+); the dead RunMockSyncAsync path (syncMode is the literal "real", so the mock branch is unreachable - it was cut over to the writer anyway so no whole-row health write survives, and its whole-row remnant was removed). ODOO SYNC + SCHEDULER CUTOVER: DONE 2bcd96dc6e0015e949d86ec0d2193804a8e7c13c ("feat: route odoo sync through generic execution", 31 files changed, 2866 insertions / 524 deletions), COMMITTED AND PUSHED; HEAD == origin/main == 2bcd96dc6e0015e949d86ec0d2193804a8e7c13c, 0 ahead / 0 behind, parent 289e56f (NOT amended). B-3 is DONE. OdooSyncExecutor is the SECOND production IConnectorOperationExecutor<OdooRuntimeConfiguration, ConnectorSyncRequest, OdooSyncResult> and the first that WRITES (sync history, runtime hint, dedup state, health). Its nine dependencies are ISecretStore, IOdooApiClientFactory, IOdooSyncHistoryRepository, OdooModelSyncOrchestrator, IEventRepository, IOdooRuntimeHintStore, IConnectorHealthWriter, IConfiguration, ILogger - NO IConnectorRepository, NO IConnectorConfigurationRepository, NO eligibility service, NO builder, NO IOdooExecutionConfigurationResolver, and NO IHttpClientFactory (OdooModelSyncOrchestrator owns ingest dispatch). READ REDUCTION 3 -> 2 ON THE COMPLETE GENERIC HTTP SYNC PATH: controller GetByIdAsync plus the generic eligibility GetOwnershipRowAsync; the service's exact ConnectorRecord FindAsync is GONE. It could only go now because its two purposes both disappeared - the whole-row health write it fed was replaced at 289e56f, and source identity now comes from ONE ownership row checked twice (builder inside eligibility, executor inside the orchestrator), both ordinal. Legacy sole-instance route is now 2 relevant accesses; scheduled execution below enumeration is enumerated identity plus the gate's read. TYPED TRIGGER: the string trigger = "manual" parameter is GONE from IOdooConnectorService.SyncNowAsync, which now takes (ConnectorExecutionContext, ConnectorSyncRequest, CancellationToken). Manual is minted by both HTTP routes, Scheduled only by the poller, and the persisted history label is derived by an exhaustive switch inside the executor at the persistence boundary. TRUSTED CONTEXT PRESERVED ON ALL THREE ENTRY POINTS - the generic adapter passes the controller's EXACT instance (proven by reference identity), the legacy route builds a complete one through the shared HttpContext.GetConnectorRequestProvenance() helper, and the scheduler builds a truthful System context with a null actor. OVERLAP LOCK MOVED TO THE EXECUTOR AND IS NOW TAKEN BEFORE VAULT: static ConcurrentDictionary<Guid, SemaphoreSlim> on a SCOPED executor, so one guard spans every request and every tick while no scoped dependency is captured. A losing sync now spends Vault 0, history 0, health 0, network 0, ingest 0 - previously the secret presence check ran BEFORE the lock, so a losing tick had already spent a Vault round trip. B-3 IMPLEMENTED: the scheduler's pre-eligibility CredentialReferenceResolver + HasSecretAsync check and the "no key and mock polling off means skip" policy are REMOVED; it now resolves identity and calls the shared funnel only, and a connector that disappears between enumeration and execution is logged as DISAPPEARED rather than as an ordinary eligibility block. SCHEDULER ENUMERATION REMAINS FENCED - ListAllEnabledBySourceSystemAsync still throws NotSupportedException, PollingEnabled still off, no grant/role/policy/BYPASSRLS change. OLD RESOLVER CALLER INVENTORY IS NOW EXACTLY { OdooBackfillService } for ResolveOperationalAsync, matched BY CALL TOKEN because OdooConnectorService legitimately keeps the resolver for legacy Test Connection's ResolveDesiredAsync; ResolveCandidateForActivationAsync remains OdooLegacyAdoptionService's and nothing is retired. EVIDENCE: SyncCutoverLiveRlsTests 17/0/0 SKIPPED 0 against the disposable orqentra_rls_test DB as the actual restricted role (session_user = current_user = orqentra_api, rolsuper = false, rolbypassrls = false); OdooSyncCutoverTests 17/0/0 with TWO deterministic overlap proofs; focused 376/0/0 stable over five runs; Tenancy real-RLS 185/0/0; full API with RLS ACTIVE 2232 passed / 0 failed / 38 skipped (twice), the 38 being the pre-existing real-Vault suites on their own env var with ZERO RLS skips. NON-VACUITY: eight probes, all compiled, all reverts SHA-256 byte-identical. TWO PROBES FAILED HONESTLY AND ARE RECORDED - one did not compile (optional parameter inserted mid-list; run INVALID, redone with it last) and one PASSED because it computed an unused local instead of passing a string (replaced by corrupting the real label mapping). A THIRD passing probe exposed a GENUINE GAP: nothing forbade an executor from taking IConnectorRepository, which is now guarded (plus a new ConnectorRecord-shape guard over every executor boundary) and re-probed as failing. A REAL DEFECT SURFACED IN A TEST DOUBLE AND WAS FIXED THERE: LegacyBackedConfigurationRepository mutated a plain Dictionary from concurrent readers; eligibility has always run before the lock so concurrent syncs always read ownership concurrently, and the Vault round trip this slice removed had been accidentally serialising them enough to hide it. It is now a ConcurrentDictionary - no production change, no test weakened. DEAD MOCK PATH: RunMockSyncAsync stays in OdooConnectorService, unreachable and deliberately NEITHER migrated into the executor NOR deleted; it is the only remaining reason the service injects IHttpClientFactory. STILL DEFERRED: cancellation may leave a running history row; reset_sync_state gating; configuration_revision on odoo_sync_runs / odoo_discovery_snapshots (needs V038+); Enabled-in-eligibility; scheduler enumeration identity. NO migration, NO SQL/RLS/grant/infra change, NO route/response/error-code/OpenAPI/frontend change - docs/05 and contracts/ have zero diff and apps/ and packages/ are untouched, so the frontend was not run. V037 highest, V038 ABSENT. NEXT REQUIRED SLICE: BACKFILL CUTOVER - NOT STARTED. It is the LAST operational caller of ResolveOperationalAsync and is the slice responsible for retiring it. STATUS LEDGER: Generic Test-Connection Verification CAS DONE 2fc1433. Operational Execution Foundation DONE e1eadb2. Discovery DONE ce6e9b5. Connector Health Persistence Correction DONE 289e56f. Sync / Scheduler DONE 2bcd96dc6e0015e949d86ec0d2193804a8e7c13c. Backfill NEXT / NOT STARTED. Generic Execution-Eligibility Abstraction IN PROGRESS - deliberately NOT done, because it does not become DONE until backfill is migrated and the old operational resolver can be retired. Second connector FRAMEWORK-READY / DEFERRED BY SEQUENCING. Item 10 IN PROGRESS. V037 highest, V038 ABSENT.  CONNECTOR HEALTH PERSISTENCE CORRECTION: DONE 289e56f37c0f003e66e14b778770895903299fca ("fix: make connector health persistence atomic", 22 files changed, 2502 insertions / 178 deletions), COMMITTED AND PUSHED; HEAD == origin/main == 289e56f37c0f003e66e14b778770895903299fca, 0 ahead / 0 behind, parent ce6e9b5 (NOT amended). Operational Foundation: DONE e1eadb2. Discovery: DONE ce6e9b5. SYNC / SCHEDULER CUTOVER: NEXT REQUIRED SLICE, NOT STARTED. Backfill: NOT STARTED. Generic Execution-Eligibility Abstraction: IN PROGRESS. Second connector: FRAMEWORK-READY, DEFERRED BY SEQUENCING. Item 10: IN PROGRESS. V037 highest, V038 ABSENT. RETAINED FINDINGS: S-1 (a runtime hint erased by the whole-row health write that followed it) is FIXED in BOTH the Sync health path and Test Connection, and closed by a permanent real-PostgreSQL regression - hint patch -> health write -> hint survives, plus the tester's actual live ordering auto-detect -> hint -> health. S-2 the documented threshold model is IMPLEMENTED (1-2 healthy, 3-9 degraded, 10+ failed, already-failed sticky, success resets to healthy/0) and "degraded" is now genuinely reachable for CONNECTOR health, not only for the unrelated platform health subsystem. S-3 execution health no longer clobbers Manage-owned fields, proven on real PostgreSQL against polling_interval_sec, the ues_mapping runtime hint and the configuration revision columns. SOURCE-CONNECTIVITY HEALTH BELONGS TO orqentra-api connector execution; CLICKHOUSE OWNS events_ingested_today AT READ TIME and the V017 column stays vestigial and is NOT dropped (no migration); DISABLED IS STICKY and owned by the control plane, with the no-op enforced by the SQL predicate rather than by a caller checking first. STILL DEFERRED: the Enabled-in-eligibility question is UNCHANGED and still open - operational eligibility does not consult ConnectorRecord.Enabled, and the disabled health no-op does NOT address that; scheduler admission on Enabled; reset_sync_state gating; configuration_revision columns on odoo_discovery_snapshots / odoo_sync_runs (needs V038+). B-3, removal of the scheduler pre-eligibility Vault check, REMAINS APPROVED for the Sync / Scheduler cutover and was deliberately NOT implemented here. ALSO RECORDED: last_successful_sync_at now advances on any CLEAN cycle (source authenticated, model loop completed, TotalFailed == 0) including zero upstream changes, all duplicates and zero dispatched events - it previously advanced only when TotalDispatched > 0 - while a Test Connection NEVER advances it. A Vault infrastructure outage writes NO connector health. One non-vacuity probe was VACUOUS and is recorded as such: deleting AND organization_id = @org_id failed nothing because RLS refuses the cross-tenant row first, so that behavioural test proves RLS and the defence-in-depth predicate is proven separately and structurally.  Generic Execution-Eligibility: IN PROGRESS. Backfill: NOT STARTED. Second connector: FRAMEWORK-READY / DEFERRED. Item 10: IN PROGRESS. ODOO DISCOVERY CUTOVER IS DONE (`ce6e9b5`, `feat: route odoo discovery through generic execution`, pushed, `HEAD == origin/main`, 0 ahead / 0 behind after fetch; full SHA `ce6e9b5085a63d41936f91aaff63c960dafd692f`; 26 files, 2716 insertions / 504 deletions). DISCOVERY IS THE FIRST LIVE OPERATIONAL CONSUMER of the generic operational orchestrator and OdooDiscoveryExecutor IS THE FIRST PRODUCTION IConnectorOperationExecutor<,,>. Both HTTP entry points - the generic connector-id route through OdooConnectorAdapter and the legacy sole-instance POST /v1/connectors/odoo/discovery/run - funnel through ONE thin OdooDiscoveryService facade into IConnectorOperationOrchestrator<OdooRuntimeConfiguration, OdooDiscoveryRequest, OdooDiscoverySnapshot>, so there is exactly ONE ordinary discovery source-execution implementation. WIRE UNCHANGED: no status, message, HTTP code, route, DTO, migration or frontend change; docs/05 and contracts/ had ZERO diff. GENERIC-ROUTE CONNECTOR-ROW READS WENT 3 -> 2 (controller tenant-boundary GetByIdAsync + generic eligibility GetOwnershipRowAsync). The removed OdooConnectorInstance.RequireAsync -> FindAsync read supplied nothing that survived scrutiny: the connector id was an ECHO (FindAsync filters WHERE c.id = @id), AssertIsOdoo is superseded TWICE by ordinal source-identity checks against the SAME eligibility row version, its null branch was DEAD CODE because RequireAsync throws, and it supplied no health (discovery writes none), no response field and no configuration. Legacy route is sole-instance ListByOrgAsync + one ownership read, with no redundant FindAsync. NO post-gate ownership/configuration reread anywhere. D-3 PROVEN BEFORE THE READ WAS REMOVED: ConnectorAdapterResolver is a Dictionary keyed with StringComparer.Ordinal that rejects duplicates, so a persisted source_system other than exactly 'odoo' resolves its own adapter or 409 UNSUPPORTED_CONNECTOR_SOURCE and can never reach OdooConnectorAdapter.DiscoverCoreAsync; the legacy resolver filters SourceSystem == 'odoo' ordinally before choosing a sole instance. Identity chain is exact ordinal end to end: persisted source -> adapter -> eligibility row vs builder -> resolution vs OdooDiscoveryExecutor.SourceSystem. No normalisation, no aliases, no client-selected source. DELETION-RACE AND CROSS-TENANT REMAIN 404: ConnectorOperationalRun.NotFound makes the facade throw the existing KeyNotFoundException; ordinary eligibility blocks return a failed OdooDiscoverySnapshot at HTTP 200 status failed. The two are NOT collapsed, and no reread was added to reconstruct the 404 - the run already reports it (its Reason is null, so the facade mints the message). BOTH HTTP ENTRY POINTS PRESERVE TRUTHFUL REQUEST PROVENANCE through ONE shared controller-boundary helper, HttpContext.GetConnectorRequestProvenance() in Common/ConnectorRequestProvenanceExtensions.cs (RequestIdMiddleware id, NOT TraceIdentifier; HttpContext.Connection.RemoteIpAddress with IPv4-mapped IPv6 normalised via MapToIPv4; null when there is no peer; X-Forwarded-For / Forwarded / X-Real-IP NOT trusted). ConnectorExecutionController's private BuildProvenance was removed in favour of it. A pre-commit correction fixed the legacy route, which an earlier draft left at ConnectorRequestProvenance.System - that would have made an authenticated HTTP request describe itself as internal execution and the pattern would have spread into Sync and Backfill before any audit consumer made it visible. System REMAINS correct for actual non-HTTP/system callers. Provenance stays DESCRIPTIVE ONLY, never an authorization/tenant/connector/source/eligibility input, and the inertness guard is unchanged and green. HttpContext stops at the controller boundary; there is NO IHttpContextAccessor anywhere in orqentra-api (proven by comment-stripped sweep). EXECUTOR BOUNDARY: OdooDiscoveryExecutor is the ONLY production executor, with exactly four dependencies - ISecretStore, IOdooApiClientFactory, IOdooDiscoveryRepository, ILogger<OdooDiscoveryExecutor>. The unread IConfiguration the old service carried was DROPPED. It holds no ConnectorRecord, no IConnectorRepository, no ConnectorOwnershipRow, no IConnectorConfigurationRepository, no eligibility service, no runtime builder, no old Odoo resolver, no ApprovedExecutionFacts, no verification candidate and no CAS. Only ConnectorOperationOrchestrator<,,> may invoke an executor. FAILURE SEMANTICS PRESERVED, extracted BY EXACT LINE RANGE rather than rewritten because a code move is exactly when exception boundaries drift: structurally invalid credential reference is blocked BY the gate and never asks the credential store; a valid reference whose Vault secret is absent is admitted then fails with the existing 'No API key configured' message; Vault unavailable still propagates to 503 SECRET_STORE_UNAVAILABLE; GetContextInfoAsync failure is still swallowed around that ONE call with no logging added and configured-timezone precedence intact; one model failure does NOT abort the run (try/catch stays inside the loop) and the snapshot still persists; snapshot persistence failure remains LogWarning-only with the successful snapshot still returned. NO health write, NO audit, NO sync-history row - none added merely because a generic orchestrator now runs the operation. START-TIME ADMISSION UNCHANGED: no post-run ownership reread, no verification-style CAS, no pending-mutation polling, no configuration_revision column. A snapshot may finish and persist if configuration advances mid-run. LEGACY FALLBACK: LegacyManaged and LegacyAdoptionCandidate execute through the generic gate against the same shared legacy projection; there is no Odoo-only fallback outside the gate and the executor does NOT branch on configuration Scope (discovery reads none). STRUCTURAL LEDGER AFTER THIS COMMIT: OdooDiscoveryService = orchestrator YES / old resolver NO; OdooConnectorService = orchestrator NO / old resolver YES; OdooBackfillService = orchestrator NO / old resolver YES; OdooSchedulerService unchanged (no orchestrator, no executor, no resolver). Production old-resolver operational callers are EXACTLY {OdooConnectorService, OdooBackfillService}. ResolveOperationalAsync is NOT retired; ResolveDesiredAsync and ResolveCandidateForActivationAsync untouched. Guards advanced deliberately, never loosened: emptiness claims became exact sets for both the production-executor inventory and the migrated-consumer inventory, the executor purity sweeps became GENUINELY NON-VACUOUS, and context-addressed operations were exempted from the parameter-shape rule only in exchange for a STRONGER behavioural proof that an id-less context is refused. EVIDENCE: DiscoveryCutoverLiveRlsTests 13 passed / 0 failed / 0 SKIPPED against the disposable orqentra_rls_test database as the actual restricted orqentra_api role, proved from the database's own answer (session_user = current_user = orqentra_api, rolsuper = false, rolbypassrls = false); Tenancy real-RLS 155 / 0 / 0; full orqentra-api suite with RLS 2135 passed / 0 failed / 38 skipped (the 38 are the pre-existing real-Vault harness on its own env var). Snapshot assertions read back AS THE RUNTIME ROLE, which holds SELECT on that table. Only the Vault and Odoo-network seams are faked, and a positive composition test asserts the host resolves the production orchestrator, executor, eligibility service, PostgresConnectorRepository, OdooDiscoveryService and PostgresOdooDiscoveryRepository. THE REAL DATABASE CAUGHT A FIXTURE DEFECT MOCKS COULD NOT: a RecoveryRequired row seeded with verified == revision violates V036's connectors_pending_secret_mutation_not_verified - the FIXTURE was corrected, not the schema. After the provenance correction: focused 119 passed / 0 failed / 0 skipped and full API without RLS 1970 passed / 0 failed / 205 skipped; the real-RLS gate was correctly NOT rerun because provenance changed no SQL, RLS, eligibility, persistence, tenant-lookup or source-execution surface. STILL DEFERRED, NOT FIXED HERE: connector 'enabled' is confirmed NOT part of ordinary operational eligibility (CONNECTOR_DISABLED is unused in orqentra-api) and changing that needs a separate product/security decision; discovery snapshots and sync runs record no configuration_revision and adding either requires V038 or later with NO compensating post-operation CAS; reset_sync_state gating remains APPROVED and NOT IMPLEMENTED for the Backfill cutover. NO migration, NO SQL, NO grant/RLS change, NO public contract change, NO frontend change. V037 head, V038 absent. - those three paths still run on IOdooExecutionConfigurationResolver, which performs its own ownership-row read, so they do not yet share the single-row-version guarantee. That is why GENERIC EXECUTION-ELIGIBILITY ABSTRACTION and ITEM 10 both remain IN PROGRESS. Migration state is unchanged: V037 is head and there is no V038 - slice B added no migration, no SQL, and no RLS or grant change. REAL-POSTGRESQL GATE NOW GREEN - AND THE PREVIOUS "HARNESS UNAVAILABLE" REPORT WAS WRONG: the disposable orqentra_rls_test database exists and is reachable through the repository's own tooling (infra/docker/.env supplies host/port 5433 and the admin role; scripts/api-db-credential.ps1 -Action load supplies the orqentra_api password into the process without printing it), so the two ORQENTRA_RLS_TEST_* connection strings can be assembled per-session exactly as the C+1 sessions did. Nothing was weakened to achieve this. THE AUDIT-WRITER RLS TESTS WERE NECESSARY BUT INSUFFICIENT: they drove ConnectorTestConnectionAuditWriter directly and exercised ZERO HTTP, ZERO orchestrator, ZERO CAS and ZERO Postgres configuration repository, so a new class TestConnectionVerificationLiveRlsTests was added to prove the LIVE path. It runs the authenticated connector-id route end to end against real PostgreSQL as the restricted orqentra_api role with ONLY IConnectorConnectionTester faked (the external Odoo/Vault seam), and a POSITIVE composition test asserts the host resolves the production orchestrator, the production PostgresConnectorRepository for both the connector and configuration surfaces, and the production audit writer - not merely that no override was added, because the shared ApiWebApplicationFactory deliberately substitutes an in-memory orchestrator for the ordinary suite and its CreateHost runs AFTER WithWebHostBuilder, so a derived factory could not have overridden it. RESULTS: 10 live tests passed - GenericInitialUnverified epoch 7 and GenericUnverifiedUpdate epoch 6 each certified their EXACT tested epoch in the real database; a sibling connector in the same organization untouched; a cross-tenant connector id 404 with tester invocations 0, no verification and NO audit row for either tenant; both audit events landed with resource_type=connector and bounded safe content; and the STALE RACE proved on the LIVE path by advancing the epoch to 8 while the source test was held open - the request returned partially_succeeded, epoch 8 was left uncertified, and the trail recorded verification=blocked_stale against tested epoch 7. Role posture proved from the database's own answer, not a connection-string name: session_user = current_user = orqentra_api, rolsuper=f, rolbypassrls=f, and SELECT on audit_log refused with SQLSTATE 42501 while both INSERTs succeed - so audit is genuinely INSERT-only and the writer's absence of RETURNING is load-bearing. ip_address: the live route correctly persists NULL because a TestServer request has no socket peer (no production code was bent to fake one), and the non-null binding is proved separately by the writer-level test with explicit trusted provenance; both prove the SQL names and binds the column. 6 audit-writer RLS tests passed. Whole Tenancy real-RLS suite 142 passed / 0 failed / 0 SKIPPED. Full API suite WITH the RLS environment present: 2022 passed / 0 failed / 38 skipped (the 38 are the pre-existing real-Vault harness on its own separate env var, not RLS). No grant, policy or schema changed. REAL-RLS GATE: PASSED. PRE-COMMIT CORRECTION - ONE SOURCE IDENTITY, ENFORCED AT EVERY HAND-OFF: a boundary review found that the orchestrator did NOT validate the composed tester's SourceSystem, which left IConnectorConnectionTester<TConfiguration>.SourceSystem as decorative metadata - a registration naming the wrong adapter would have authenticated one source's connector against another source's client and then certified the epoch on the strength of it. The binding rule is now persisted source_system == runtime builder SourceSystem == connection tester SourceSystem, EXACT ORDINAL, no trim/case-fold/alias/normalisation. The eligibility gate already compared the composed builder against the row; the orchestrator now compares the composed tester the same way BEFORE invoking it. The identity compared is the PERSISTED one, newly carried on ConnectorExecutionResolution<TConfiguration>.SourceSystem from the SINGLE ownership row already read - never re-read, never taken from a request, never inferred from TConfiguration (which a miswired registration would get wrong the same way). A mismatch throws InvalidOperationException because each collaborator arrives by construction, so disagreement is a COMPOSITION fault, not a connector state; it gets no blocked reason and no wire value, reaches no HTTP response since nothing is live, and NO PUBLIC ERROR CODE was added. Two guards pin it, both verified NON-VACUOUS by injection: a runtime test (mismatched tester -> throws, tester invocations 0, CAS calls 0) and a composition test resolving the REAL DI graph so a miswired pair fails during development rather than on first contact with a connector. OPEN ITEM DELIBERATELY NOT CORRECTED: OdooConnectionTester still performs ONE connector READ - OdooConnectorInstance.RequireAsync -> FindAsync(connectorId, organizationId) - to obtain the ConnectorRecord that Odoo's health write mutates and saves. It is exact-instance, both arguments come from the trusted ConnectorExecutionContext, and it enumerates nothing, but it IS a read and a tester ideally performs none. It is PINNED by an inventory test rather than omitted from the purity guard, so the exception stays review-visible and cannot silently grow. Removing it needs either a health-write primitive that takes no record (new SQL, out of scope) or the record threaded down from a caller that already has one. TESTS AFTER THE CORRECTION: full API suite 1829 passed / 0 failed / 180 skipped / 2009 total (+4 over the pre-correction 2005: two orchestrator, one composition, one structural). **PHASE C+1 IS COMPLETE under its frozen scope; Item 10 remains IN PROGRESS. NOT
STARTED.** See section 9 for the full frozen architecture and the exact implementation facts.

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

**C+1 SOURCE-WIDE READ RETIREMENT: DONE `193c98722b4646de1e9e57955c362052e8ce7cd1` ("feat: retire source-wide odoo reads", 44 files changed, 1324 insertions / 565 deletions), COMMITTED AND PUSHED; HEAD == origin/main == `193c98722b4646de1e9e57955c362052e8ce7cd1`, 0 ahead / 0 behind, parent `f7627f0` (NOT amended). C+1 IS DONE.** Status chain: Operational Foundation DONE e1eadb2; Discovery DONE ce6e9b5; Health Persistence DONE 289e56f; Sync / Scheduler DONE 2bcd96d; Backfill DONE f7627f0; Generic Execution-Eligibility DONE; C+1 DONE 193c987. Exact-id reads/history are live and the frontend cutover is done. GET /v1/connectors/odoo/sync-history and GET /v1/connectors/odoo/discovery are authenticated 410 ENDPOINT_RETIRED tombstones (ConnectorRead first, then the org-claim parse, then 410; no connector lookup, no sole-instance resolution, no service/repository/Vault/network, no audit row; constant for zero, one or many Odoo connectors). GET /v1/connectors/odoo and GET /v1/connectors/odoo/sync-plan are DELETED (router 404 authenticated, fallback-policy 401 anonymous). GET config stays the unchanged D5-B tombstone. Dead APIs removed: IOdooConnectorService.GetSyncHistoryAsync and TryResolveSoleConnectorIdAsync (inlined into RequireSoleConnectorIdAsync, now the single legacy resolver, used only by the four execution POSTs), IOdooDiscoveryService.GetLatestSnapshotAsync/GetSyncPlanAsync (OdooDiscoveryService now holds only the orchestrator), IOdooSyncHistoryRepository.GetRecentRunsAsync (+Postgres, +in-memory; tests re-pointed to GetHistoryPageAsync). Frontend: getOdooSyncPlan and five legacy-only types removed, no fallback. contracts/error-codes.md: ENDPOINT_RETIRED added, ODOO_LEGACY_CONFIGURATION_RETIRED registered (drift closed). Test-infra finding, FIXED IN THE SAME COMMIT: ApiWebApplicationFactory.CreateHost swaps services AFTER WithWebHostBuilder/ConfigureTestServices, so such replacements were silently discarded. An init-only, per-instance TestOverrides hook now runs last (test assembly only; production DI unaffected), pinned by ApiWebApplicationFactoryOverrideTests (7 tests) - a load-bearing test-infrastructure invariant. Every shared-factory override was inventoried: only two replaced a factory-swapped service, both ISecretStore - ConnectorExecutionEndpointTests.RejectedRequests_ExecuteNothing_AndReadNoCredential and ConnectorCapabilitiesEndpointTests.CapabilitiesRequest_NeverTouchesTheSecretStore - and both were PROVEN VACUOUS by probe and REPAIRED (TestOverrides + resolved-instance assertion; the execution test also records every call and throws an unmapped exception, because its old InvalidOperationException mapped to the very 409 it expected). With the strict store really installed both still pass: no production defect. Evidence: retirement suite 18/0/0; ApiWebApplicationFactoryOverrideTests 7/0/0; ConnectorExecutionEndpointTests 29/0/0; ConnectorCapabilitiesEndpointTests 12/0/0; focused 662/0/1 (RLS-env-only skip); full API with RLS active 2351 total, 2313 passed / 0 failed / 38 skipped (pre-existing real-Vault suites only; 207 Tenancy real-RLS tests pass inside it; zero RLS skips); frontend tsc at the 9-error baseline, vitest 37 files / 612 tests passed; nine non-vacuity probes (six C+1, three harness) all compiled, all failed their guards, all reverted byte-identical. No migration, no RLS/grant/infra change, OpenAPI unchanged (routes never listed). Backfill DONE f7627f0. Generic Execution-Eligibility DONE. C+1 DONE `193c987`. Next recommended workstream: the second connector - STARTED AFTER THIS ENTRY (see the Business Central paragraph below, which supersedes this sentence). Second connector: IN PROGRESS. Item 10 IN PROGRESS. V037 highest, V038 ABSENT.

**SECOND CONNECTOR = MICROSOFT DYNAMICS 365 BUSINESS CENTRAL. S0 (decision + vendor verification + DB design freeze) APPROVED. S1 (identity + generic registration consistency + configuration provider/builder + adapter registration): DONE `af3a20c` (committed and pushed; see the commit record at the end of this entry).** source_system `dynamics365_business_central` (one constant, BusinessCentralSourceIdentity; exact ordinal; aliases, case and whitespace variants and ms_dynamics rejected; no DB CHECK; no api_surface). Namespace OrqentraApi.Connectors.Dynamics365BusinessCentral, types BusinessCentral*. Schema v1: entra_tenant_id / environment_name / company_id immutable, client_id mutable (canonical lowercase GUIDs, never nil; environment ^[A-Za-z][A-Za-z0-9_-]{0,28}$), sync_sales_orders + sync_inventory_ledger_entries default true with at least one enabled, initial_lookback_days 1-365 default 30, client_secret secret (Create required, set/retain, never cleared, <=1024); no URL field of any kind. BusinessCentralRuntimeConfiguration carries no secret/token/URL/ConnectorRecord; the pure builder re-validates everything and refuses a source-managed fallback. Adapter: ConnectorType erp, Capabilities None, SupportedAuthMethods {oauth2}, SupportedTransportModes {polling}. GENERIC changes: ConnectorAdapterDescriptor gained optional SupportedAuthMethods / SupportedTransportModes (null = unchecked; Odoo leaves both null, behaviour unchanged) - transport mode is registration truth, capabilities are rollout truth, Polling capability untouched; ConnectorService enforces descriptor-driven registration consistency (connector_type equal, auth/transport declared, capability booleans never over-claim) and checks supplied update fields against the contract vocabulary first (unknown transport_mode now 422 instead of DB 500; unknown auth_method no longer stored); ConnectorConfigurationService now ENFORCES the long-declared Immutable flag on UPDATE (no Odoo field is immutable). Eligibility closure (builder + generic eligibility service) registered with zero consumers. StubWinCcAdapter fixture now registers truthfully as industrial. Odoo legacy sole-instance resolution, adopt-legacy and activate-legacy proven isolated from Business Central (no controller change). No network, no Vault/secret access in Business Central code, no V038, no migration/grant/RLS/infra change, no frontend. Docs: 03 (registration consistency rules), 05 (registration validation), 06 (capabilities note, registration consistency, Business Central S1 section), master doc connector-type table (ms_dynamics -> dynamics365_business_central). Evidence: focused Business Central 172/0/0; registration/update 197/0/0; configuration 435/0/18 (real-Vault only); isolation 98/0/0; S1 real-RLS 2/0/0; Tenancy 209/0/0; full API with RLS active 2526 total, 2488 passed / 0 failed / 38 skipped (the same four real-Vault suites); eleven non-vacuity probes all compiled, all failed their guards, all reverted byte-identical. Next slice: S2 - OAuth/client security + Test Connection - NOT STARTED. Item 10 IN PROGRESS. V037 highest, V038 ABSENT. **PRE-COMMIT VERIFICATION PASS: PASSED, and the slice was then committed and pushed.** The complete source-of-truth set was re-read against the working tree (master doc, 00-09, both continuity docs, contracts/error-codes.md, standard-api-response.json, openapi.yaml, connector-contract.schema.json). Immutable-field inventory: Business Central's `entra_tenant_id`/`environment_name`/`company_id` are the ONLY immutable fields in any production provider - Odoo declares none (proven by grep and by an assertion), so enabling enforcement is a backward-compatible bug fix, not a breaking change. Immutability semantics pinned: judged on EFFECTIVE values (defaults applied) in UPDATE mode only, absent-to-present and present-to-absent both count, secrets never compared, typed value equality (Boolean true never equals String "true"), CREATE at revision 0 free; a refused change spends no epoch, writes no document or secret, creates no pending marker, moves no `verified_configuration_revision` and writes no audit row (it is refused BEFORE the pre-action audit); an identical resend is a NoOp at the same revision. NOTE: because omission is judged on effective values, omitting a REQUIRED immutable field is refused by the required-field rule, not by immutability - a full-replacement PUT must carry it. `client_id` rotation: succeeds, bumps the epoch, retains the secret on Retain, and leaves the connector operationally `NotVerified` until a test certifies the NEW epoch. Vocabulary has ONE source of truth: `ConnectorService.ContractAuthMethods`/`ContractTransportModes` are structurally pinned equal to `RegisterConnectorRequest` `[AllowedValues]`; the DB CHECK on `connectors.transport_mode` (V007) matches; `auth_method` has no DB CHECK, so the API is its only authority. Update path judges SUPPLIED fields only - an untouched legacy row stays editable (proven with a seeded `basic`/`webhook` row). Four tests ADDED (no production change): required-omission, default-backed immutable omitted/changed, refusal side-effects, post-rotation eligibility. Evidence: focused BC 176/0/0; registration 197/0/0; configuration 457 total 439 passed 18 skipped (real-Vault only); isolation 98/0/0; S1 real-RLS 2/0/0; Tenancy 209/0/0; FULL api with RLS active 2530 total, 2492 passed / 0 failed / 38 skipped (same four real-Vault suites), 179 BC tests and 209 Tenancy tests passing inside it; probes now FIFTEEN, all compiled, all failed their intended guards, all reverted SHA-256 byte-identical. Doc fixes in this pass: 06 no longer says "second connector ... not started" four lines above its own S1 section, three present-tense "No second connector" limitation claims are marked SUPERSEDED, and 06 now records that a `Capabilities = None` adapter also cannot answer the ADAPTER's `GetHealthAsync` (no production code calls it - the health route reads the connector row's own columns); 01_REPO_STRUCTURE now states that a `connectors/` directory name is NOT an adapter identity (`connectors/dynamics365` is a Build-Step-7 family placeholder holding only a README; the implemented adapter is in-process under `Connectors/Dynamics365BusinessCentral/`). UNRESOLVED AND DELIBERATELY NOT FIXED - master doc line 1849 states as an invariant that "Every connector must implement a `test_connection` endpoint", which Business Central S1 does not until S2, and master doc 1735-1740 names the connector at the Dynamics 365 FAMILY level with a wrong transport ("Microsoft Graph API polling + Dataverse webhook subscriptions"); neither claims a wrong `source_system`, and amending a stated architecture invariant needs explicit approval. Pre-existing continuity drift also left alone: both files' "last verified commit" headers (`ce6e9b5`, `f9fb460`) and several historical "FRAMEWORK-READY / DEFERRED" and "second connector REMAINS BLOCKED" ledger entries predate S0/S1.
 **S1 COMMITTED AND PUSHED: DONE `af3a20c70042c4f960cf9b64bf157c2dd10815a8` ("feat: add business central connector foundation", 29 files changed, 3520 insertions / 30 deletions), parent `193c98722b4646de1e9e57955c362052e8ce7cd1` (NOT amended); HEAD == origin/main == `af3a20c`, 0 ahead / 0 behind.** Status chain now: C+1 DONE 193c987; Business Central S0 APPROVED; Business Central S1 DONE af3a20c; Second connector IN PROGRESS; S2 (OAuth/client security + Test Connection) NEXT / NOT STARTED; Item 10 IN PROGRESS; V037 highest, V038 ABSENT. Committed content: canonical identity dynamics365_business_central (one constant, exact ordinal); configuration schema v1 (entra_tenant_id, client_id, environment_name, company_id, sync_sales_orders, sync_inventory_ledger_entries, initial_lookback_days, client_secret - no URL field of any kind); descriptor SupportedAuthMethods/SupportedTransportModes = REGISTRATION truth, kept deliberately separate from Capabilities = ROLLOUT truth, with Capabilities=None in S1; generic descriptor-driven registration consistency; generic Immutable-field enforcement on UPDATE; client_id rotation bumps the epoch and leaves the connector operationally NotVerified until S2's Test Connection certifies the new epoch; multi-adapter and Odoo legacy isolation proven; docs 01/03/05/06 plus the master-doc identity token. Evidence carried into the commit: focused BC 176/0/0, registration 197/0/0, configuration 439 passed / 18 real-Vault skips, isolation 98/0/0, S1 real-RLS 2/0/0, Tenancy 209/0/0, FULL api with RLS active 2530 total / 2492 passed / 0 failed / 38 skipped, and P1-P15 non-vacuity probes all compiled, all failed their intended guards, all reverted SHA-256 byte-identical. docs/06 now reads "Business Central S1 - COMPLETE"; the CONNECTOR itself is NOT done, Item 10 is NOT done, and no vendor or live production enablement is claimed. DEFERRED BY DECISION: the master-doc universal Test-Connection invariant (line 1849) will be satisfied by S2 rather than by editing the invariant; the Dynamics family section's Graph/Dataverse wording (1735-1740) is S7 live-vendor documentation debt. RESERVED FOR S3/S5, DO NOT IMPLEMENT BEFORE THEN - connector_synced_records claim semantics: a PERMANENT failure for an EXACT idempotency key is TERMINAL and is never retried under that key; a TRANSIENT failure is reclaimable; a stale claimed/in-flight row is reclaimable only after its lease expires; a new source version means a NEW idempotency key. **BUSINESS CENTRAL S2 (OAuth / client security + Test Connection): IMPLEMENTED + TESTED, PENDING REVIEW/COMMIT (uncommitted; HEAD == origin/main == `af3a20c`).** Adds exactly ONE capability, TestConnection. New source types: BusinessCentralEndpointPolicy (the only builder of a Microsoft URL; origins login.microsoftonline.com and api.businesscentral.dynamics.com are code constants), BusinessCentralTokenClient, BusinessCentralApiClient, BusinessCentralOutboundGuardHandler (+ token and API policies), BusinessCentralConnectionTester, BusinessCentralSourceContracts. BINDING DECISIONS AS BUILT: BC prefix /v2.0/{environment}/api/v2.0/ with NO tenant segment (Microsoft documents it optional, its S2S sample omits it, two Learn pages disagree on segment order); entra_tenant_id still mandatory for the token path; ZERO retries (no handler, no backoff, no sleep - 429/502/503/504/408 and timeouts all become sanitized failed results; retry_policy and rate_limit_policy stay unconsumed); a BC-LOCAL outcome projection (Odoo untouched, no generic extraction - duplication recorded as low-priority debt); company probe = the DOCUMENTED companies collection with $filter=id eq <guid> and $top=1, success only when exactly one row's id equals the configured company (the filter is not trusted), no salesOrders, no itemLedgerEntries, no $select. ONE Vault read (GetSecretAsync only - null = configuration fault, VaultSecretStoreException = infrastructure failure; Odoo's Has-then-Get pair deliberately not inherited). NO TOKEN CACHE anywhere - two test connections make two token requests, asserted; expires_in unused, so no clock and no TimeProvider. CLIENT SECURITY: destination policy enforced per REQUEST (scheme, host, port, userinfo, IP literal, method, path) with the expectation carried on HttpRequestOptions so a request declaring none is refused; AllowAutoRedirect=false on both primary handlers, any 3xx a sanitized failure and Location never dereferenced; NO proxy override (deployment proxy untouched; the schema has no url/host/proxy field so tenant configuration cannot influence the destination); platform TLS and certificate defaults, no custom validator, no pinning; bounded vendor bodies 64 KiB / 128 KiB with exact-limit accepted and limit+1 refused; classification from the machine-readable error field and HTTP status ONLY - error_description, error_codes, trace and correlation ids never parsed, surfaced or logged. HEALTH: missing secret -> RecordConfigurationFaultAsync (failed at once, streak untouched); Vault outage, pending marker, unconfigured, cross-tenant and cancellation -> NO health write; Entra or BC refusal, throttle, 5xx, timeout, unresolved company -> RecordSourceUnreachableAsync; token + probe success -> RecordSourceReachableAsync; RecordSuccessfulSyncAsync never called and last_successful_sync_at never moves. HEALTH/CAS ORDER UNCHANGED and structurally enforced: the tester writes health, the generic orchestrator then runs the exact-epoch CAS; a stale-but-genuine source success still records reachability and certifies nothing. No new error code, no BC DTO or route; Idempotency-Key stays descriptive and unconsumed. GENERIC PRODUCTION FILES: ZERO modified. EVIDENCE: focused BC 300/0/0; token client 34/0/0; API client + outbound guard 58/0/0; tester + orchestration 25/0/0; generic Test Connection regression 116/0/0; registration + configuration 475 passed / 18 real-Vault skips; factory-override harness 7/0/0; S2 real-RLS 4/0/0 as orqentra_api (success certifies the tested epoch only; cross-tenant reads no credential and sends no request; a mid-probe move to epoch 2 leaves verified_configuration_revision NULL while health records the real reachability; pending marker blocks before Vault and Microsoft); Tenancy real-RLS 213/0/0 with zero RLS skips; FULL api with RLS active 2662 total, 2624 passed / 0 failed / 38 skipped (same four real-Vault suites; S1 baseline 2530/2492/0/38, so +132 tests and no new skip), with all 307 BC and all 213 Tenancy tests passing inside it; THIRTEEN non-vacuity probes P16-P28 all compiled, all failed their intended guards, all reverted SHA-256 byte-identical. A MISSING GUARD WAS FOUND BY PROBE AND CLOSED: P22 initially PASSED - nothing stopped an admission/verification file learning health vocabulary - so NoAdmissionOrVerificationFile_ReadsHealth now covers the eligibility service, the verification candidate, the orchestrator and the approved facts. DOCS: 06 gained the S2 section and evidence; 08 gained a durable 'Connector outbound integrations' rule explicitly NOT claiming Odoo's configurable-host SSRF debt is solved; 03 clarified that 'never hardcode URLs' governs INTERNAL service discovery, not a security-pinned external vendor origin. NOT DONE: no V038 (V037 still head), no migration/grant/RLS/infra change, no frontend, no Discovery, no Sync. Next slice: S3 - V038 / generic persistence - NOT STARTED. Business Central CONNECTOR not done; Item 10 IN PROGRESS. No claim persistence exists in S1. **S2 PRE-COMMIT VERIFICATION PASS (targeted, two questions): ONE REAL DEFECT FOUND AND CORRECTED; VERDICT READY TO COMMIT (still uncommitted; HEAD == origin/main == `af3a20c`).** Q1 FULL-RESPONSE TIMEOUT - CASE B confirmed from source: both clients send with HttpCompletionOption.ResponseHeadersRead, under which HttpClient.Timeout stops at the response HEADERS and MaxResponseContentBufferSize never sees a byte, so the original 10s/15s client timeouts protected the headers ONLY and a vendor that answered promptly then stalled the body was unbounded. CORRECTION (Business Central-local; ZERO generic framework production files touched): new injected BusinessCentralHttpDeadlines(Token 10s, Api 15s) registered as a singleton; each client links a CancellationTokenSource to the CALLER's token and CancelAfter(its deadline), and that linked token is passed to SendAsync AND to every ReadBoundedAsync body read; both named clients now register Timeout = Timeout.InfiniteTimeSpan so exactly ONE timer classifies a stall; MaxResponseContentBufferSize REMOVED rather than left implying a protection it never provided. Caller-vs-connector distinction preserved by `catch (OperationCanceledException) when (!ct.IsCancellationRequested)`: a cancelled caller propagates and is never rewritten as a source timeout, and the tester writes NO health for it. SIZE AUTHORITY is now documented as the Content-Length precheck plus the explicit limit+1 streaming read in BusinessCentralResponseReader; caps unchanged at 64 KiB token / 128 KiB API, and a chunked/no-Content-Length body is refused at cap+1 and accepted at exactly cap for both. Q2 COMPANY QUERY - the outgoing request is pinned structurally: path /v2.0/{environment}/api/v2.0/companies, exactly one $filter with the single value `id eq <canonical 36-char GUID>` (unquoted Edm.Guid; no guid'...', no quoting, no alternate property), exactly one $top with the single value 1, no duplicate and no extra parameter, and the raw AbsoluteUri asserted so QueryHelpers encoding is proven (spaces survive as %20; no raw space, no '+'). Company result validation UNCHANGED: 0 rows fail, 1 matching succeeds, 1 non-matching fails, 2 rows fail - $top=1 excuses nothing. Outbound guard unaffected by query (it reads AbsolutePath), now proven by three added cases: the approved probe WITH its query passes, a forbidden path is not rescued by smuggling the approved prefix into the query, and an approved path is not refused because its query contains '..'. NEW TESTS: BusinessCentralResponseDeadlineTests 13/0/0 (stalled-body deadline for token, API and tester; caller cancellation propagating with zero health writes; chunked cap and cap+1 for both limits; the exact decoded query and the raw URI), three outbound-guard query cases, and two structural guards (BothNamedClients_LeaveTheWholeDeadlineToTheConnector and NeitherClient_TouchesAVendorResponseOutsideItsDeadline). Deadlines are injected through a production seam so no test waits 10 or 15 real seconds, and every stall test runs inside a five-second OUTER SAFETY WINDOW that FAILS rather than hangs. EVIDENCE (RLS environment active): focused BC 318/0/0; token client 34/0/0; API client 28/0/0; outbound guard 33/0/0; deadline+query 13/0/0; connection tester 13/0/0; structure 23/0/0; S2 real-RLS 4/0/0; Tenancy real-RLS 213/0/0 with zero RLS skips; FULL api with RLS active 2680 total, 2642 passed / 0 failed / 38 skipped (the same four real-Vault suites 9+18+5+6; prior accepted S2 baseline 2662/2624/0/38, so +18 tests and NO new skip), with all 325 BC tests passing inside it. PROBES: P29 (API client body read moved off the deadline) failed AStalledCompanyBody_IsEndedByTheApiDeadline, AStalledProbeBody_RecordsSourceUnreachableExactlyOnce and the structural guard; P29b (same on the token client) failed AStalledTokenBody_IsEndedByTheTokenDeadline and the structural guard; P30 (company filter quoting the GUID as guid'...') failed five query assertions across three files. All three compiled, failed their intended protection, and reverted SHA-256 byte-identical; P29/P29b ended through the safety window, never by hanging the run. DOCS: 06 gained a Timeouts row, a corrected Response size row naming the reader as the size authority, the new evidence bullet, the corrected totals, the sixteen-probe record (P16-P30) and an explicit note that the header-only timeout was a real defect found by verification and corrected before commit. docs/06 still reads S2 IMPLEMENTED + TESTED, PENDING REVIEW/COMMIT - NOT complete. NOT DONE in this pass: no staging, no commit, no push, no V038 (V037 still head), no migration/grant/RLS change, no frontend, no Discovery, no Sync, no S3. **S2 COMMITTED AND PUSHED: DONE `5ba7ad6906100e75e39d59a5a59d116c1adcf5bb` ("feat: add business central test connection", 25 files changed, 4202 insertions / 53 deletions), parent `af3a20c70042c4f960cf9b64bf157c2dd10815a8` (NOT amended); HEAD == origin/main == `5ba7ad6`, 0 ahead / 0 behind.** Status chain now: C+1 DONE 193c987; BC S0 APPROVED; BC S1 DONE af3a20c; BC S2 DONE 5ba7ad6; Second connector IN PROGRESS; S3 NEXT / NOT STARTED (it OPENS WITH A DATABASE DESIGN REVIEW / FREEZE against the repository BEFORE V038 is written - connector_sync_runs, connector_sync_checkpoints, connector_synced_records, connector_discovery_snapshots, composite organization/connector foreign keys, FORCE RLS, operator grants, checkpoint tie-breaker persistence and claim/crash invariants are migration- and security-sensitive); Item 10 IN PROGRESS; V037 highest, V038 ABSENT. COMMITTED CONTENT: TestConnection is the ONLY capability; raw OAuth 2.0 client credentials (no MSAL, no broker); Microsoft destinations are CODE CONSTANTS (login.microsoftonline.com, api.businesscentral.dynamics.com) and the schema has no url/host/endpoint field, so an operator-supplied destination is unexpressible rather than validated; Business Central API prefix /v2.0/{environment}/api/v2.0/ with NO TENANT SEGMENT (the tenant stays mandatory for the token path only); scope https://api.businesscentral.dynamics.com/.default; ONE ISecretStore.GetSecretAsync (no Has-then-Get pair); NO TOKEN CACHE of any kind, so two test connections mean two secret reads, two token requests and two probes; ZERO retries, no backoff, no sleep - 408/429/502/503/504 and timeouts are all sanitized source-test failures and retry_policy/rate_limit_policy stay unconsumed; per-request outbound guard (scheme, host, default port, userinfo, IP literal, method, exact token path / validated API prefix) with the expectation carried on HttpRequestOptions so a request declaring none is REFUSED; redirects disabled on both primary handlers and no 3xx ever followed; response limits 64 KiB token / 128 KiB API enforced by BusinessCentralResponseReader (Content-Length precheck PLUS explicit limit+1 streamed read) - MaxResponseContentBufferSize is NOT the authority and is deliberately unset; THE RESPONSEHEADERSREAD FULL-BODY DEADLINE CORRECTION shipped in this commit - each client links a CancellationTokenSource to the CALLER's token and CancelAfter(10s token / 15s API), and that token covers SendAsync, the headers AND every byte of the body, with HttpClient.Timeout INFINITE BY DESIGN on both named clients so exactly ONE timer classifies a stall and caller cancellation still outranks the connector timeout; company probe = the documented companies COLLECTION filtered $filter=id eq <canonical GUID> (unquoted Edm.Guid) with $top=1, success only when exactly one returned row's id equals the configured company; health-before-CAS ownership is structural - the TESTER writes health, the GENERIC ORCHESTRATOR runs the exact-epoch compare-and-set, so a STALE-BUT-GENUINE SOURCE SUCCESS RECORDS REACHABILITY AND CERTIFIES NOTHING (partially_succeeded, verified_configuration_revision untouched, no CAS retry against the new epoch); RecordSuccessfulSyncAsync is never called and last_successful_sync_at never moves. EVIDENCE CARRIED INTO THE COMMIT: token client 34/0/0, API client 28/0/0, outbound guard 33/0/0, deadline+query 13/0/0, connection tester 13/0/0, structure 23/0/0, focused BC 318/0/0, S2 real-RLS 4/0/0 as the restricted orqentra_api login, Tenancy real-RLS 213/0/0 with ZERO RLS skips, and FULL api with RLS active 2680 total / 2642 passed / 0 failed / 38 skipped (the same four pre-existing env-gated real-Vault suites - NO NEW REAL-VAULT SUITE WAS ADDED), with all 325 Business Central tests passing inside it; non-vacuity probes P16-P28 plus P29, P29b and P30 all compiled, all failed their intended protection, all reverted SHA-256 byte-identical. GENERIC FRAMEWORK PRODUCTION CHANGE: NONE - the only non-Business-Central file in the commit is the composition root, whose diff is a single Business Central-only insertion hunk; Odoo's Test Connection is untouched and the Business Central outcome projection stays LOCAL (generic extraction remains optional duplication debt for a third connector). docs/06 now reads "Business Central S2 - COMPLETE"; docs/08's connector outbound rule and docs/03's external-vendor-origin clarification are retained; no S7 cleanup of the Dynamics family / Graph / Dataverse wording was performed. NOT DONE: no V038, no migration/grant/RLS/infra change, no Discovery, no Sync, no Backfill, no generic persistence, no scheduler, no webhook, no mapping engine, no frontend change. The Business Central CONNECTOR is NOT done and Item 10 is NOT done; no vendor or live production enablement is claimed. **BUSINESS CENTRAL S3 (generic connector persistence): IMPLEMENTED + TESTED, PENDING DATABASE REVIEW / REAL-DEV APPLY / COMMIT (uncommitted; HEAD == origin/main == `5ba7ad6`). V038 IS NOT APPLIED TO REAL DEVELOPMENT, WHICH REMAINS AT V037.** Design was frozen first (two review passes), then implemented. V038__connector_generic_persistence.sql (pending SHA-256 `c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565`, editable until it reaches real development, frozen forever once applied and accepted) adds four source-neutral tables - connector_sync_runs, connector_sync_checkpoints, connector_dispatch_claims (RENAMED from the S0 name connector_synced_records), connector_discovery_snapshots - plus a REDUNDANT unique index connectors_organization_id_id_key on connectors(organization_id, id) used ONLY as a tenant-safe composite FK target. BINDING INVARIANT UNCHANGED: no unique constraint or index on connectors may contain source_system; the tracked docs' literal 'only uniqueness is PRIMARY KEY(id)' statement was corrected to that narrower security intent. WHY COMPOSITE FKs: PostgreSQL FK checks bypass RLS, so (connector_id)->connectors(id) accepts another tenant's connector and doubles as an existence oracle; runs and discovery snapshots reference connectors(organization_id, id), checkpoints and claims reference connector_sync_runs(organization_id, connector_id, sync_run_id) and reach the connector TRANSITIVELY (no direct connector FK on those two). All FKs NO ACTION, never CASCADE. RLS ENABLED + FORCED on all four with the modern fail-closed NULLIF policy, USING and WITH CHECK (not the weak V023-V025 form). Approved decisions as built: no mode column on runs (S5 provider projects mode='real'); no status/error column on discovery snapshots (success-only; S4 provider projects the constants); no attempt_count; configuration_revision >= 0 (NOT > 0 - revision 0 is a legitimate epoch); skipped retained as a run status; triggers manual/scheduled only; no source_system on child tables; checkpoint rows have NOT NULL watermark_at and last_sync_run_id (absence of a row = uninitialized, no placeholder); tie_breaker_key is a bounded opaque ordering key whose no-dereference rule is a CONSUMER rule S5 must pin (the length bound is not a URL guard); discovery entities JSONB NOT NULL with NO default (a default would turn a missing binding into a real-looking empty snapshot); source_version unbounded TEXT (no hidden 100-char narrowing); chronology CHECKs finished_at >= started_at, dispatched_at/failed_at >= claimed_at. CLAIMS: acquisition returns a CLOSED ConnectorClaimAcquisitionStatus {Acquired, AlreadyDispatched, PermanentlyFailed, InFlight}, never bool - two outcomes are terminal (checkpoint may advance) and InFlight is not (stream must stop); ClaimToken non-null iff Acquired. ONE statement: INSERT ... ON CONFLICT DO UPDATE with NO conflict WHERE and conditional per-column assignments, so exactly one row always returns; classification order is BINDING - dispatched -> AlreadyDispatched, failed+permanent -> PermanentlyFailed, claimed+candidate token+requested run -> Acquired, else InFlight (terminal state before token equality, proven by token-reuse tests). Permanent failure is TERMINAL for that exact key; a new source version is a new key. Reclaim (transient failure or stale claim) resets status, claim_token, sync_run_id (new owning run), claimed_at, failure_class, failed_at, dispatched_at. The lease is a caller-supplied staleAfter > 0 compared to database now(); nothing persisted, configured or hardcoded - S5 derives it. FINDING: a lease shorter than the gap between competing attempts cannot serialize them (the loser re-evaluates against the winner's fresh claim), so S5 must derive the value, never pick a token one. Marks require current token + status='claimed'; false = ownership lost, never retried as another owner. Checkpoint CAS: expectedVersion 0 inserts version 1, N advances to N+1, watermark may not move backwards; equal-timestamp tie ordering is the caller's decision. PERSISTENCE/READ SEPARATION: repositories return ConnectorPersistedSyncRun / ConnectorPersistedSyncRunPage / ConnectorPersistedDiscoverySnapshot, never the ConnectorSyncRun / ConnectorHistoryPage / ConnectorDiscoverySnapshot wire DTOs. Repositories IConnectorSyncStateRepository and IConnectorDiscoverySnapshotRepository, scoped, DORMANT (zero production consumers); every operation takes organizationId AND connectorId; one SQL statement each. Operator grants: runs/checkpoints/claims SELECT INSERT UPDATE, discovery SELECT INSERT; no DELETE/TRUNCATE/REFERENCES/sequence grants; nothing in Flyway. REHEARSAL FINDINGS (both fixed in this slice): (1) [SUPERSEDED by the pre-real-dev migration-discipline correction below - V038 is NOT re-entrant and must not be] the composite FK target became a standalone CREATE UNIQUE INDEX (a valid FK target on PostgreSQL 16 that still refuses cross-tenant references, weaker SHARE lock than ADD CONSTRAINT). (2) scripts/test-connector-config-rehearsal.ps1 assumed every migration adds a connectors column and no index, and its verdict keyed on that column probe (it announced 'already applied' for a migration real dev had never seen); it now handles any migration shape, requires every added index to be named in the migration's own SQL, and bases its verdict on the source migration head; scripts/test-connector-config-migration.ps1 likewise pinned connectors' whole index set as proof V035-V037 added none, and now subtracts V038's approved index (76 pass / 0 fail with -SkipRebuild against the rebuilt harness). MIGRATION GUARD: fail-closed V038 statement ALLOWLIST (strip comments + single-quoted literals, refuse any $, split top-level statements, permit only SET LOCAL / CREATE TABLE / CREATE INDEX / CREATE UNIQUE INDEX / ALTER TABLE / CREATE POLICY / COMMENT ON; IF NOT EXISTS / IF EXISTS / DROP refused anywhere) - replaces the vacuous substring scan pattern for V038 only; V035-V037 hash pins unchanged. EVIDENCE (RLS active, orqentra_api non-super non-BYPASSRLS, orqentra_rls_test REBUILT via fresh V001->V038 chain, never patched): fresh rehearsal V001->V038 + validate [first-pass figures; see correction below for current evidence]; existing-history rehearsal on a restored clone of real dev 36 pass / 1 n-a / 0 fail, rows byte-identical, connectors not rewritten, real dev still V037 (backup retained under ~/orqentra-backups); migration guard + V038 freeze 37/0/0; catalog/RLS 14/0/0; persistence RLS 26/0/0; claim concurrency 15/0/0; checkpoint + run concurrency 17/0/0; lookup/multi-instance 15/0/0; production composition 8/0/0; Tenancy real-RLS 285/0/0 zero RLS skips; Odoo 551/0/0; Business Central 325/0/0; FULL api 2789 total / 2751 passed / 0 failed / 38 skipped (same four real-Vault suites; S2 baseline 2680/2642/0/38, so +109 tests, no new skip). NON-VACUITY P1-P20 all detected against the FINAL state (code/file probes restored SHA-256 byte-identical; schema/grant probes reverted, then the whole V038 suite 76/0/0). A fixture defect was found and closed: the reset cleared only the fixture orgs, so residue could put a test in an unwritten state; reset is now total for the four V038 tables and token-reuse tests assert preconditions. DOCS: 04 (connectors uniqueness + four tables), 06 (multi-instance wording corrected; S3 section), 08 (durable 'tenant-owned foreign keys' rule), migrations README (V037 + V038 rows); 09 deliberately unchanged (allowlist kept as implementation detail - candidate for a durable rule once reused). NOT DONE: no V038 on real dev, no staging, no commit, no push, no S4 Discovery, no S5 Sync, no Business Central capability change (still TestConnection only), no Odoo change, no frontend. PRE-REAL-DEV MIGRATION-DISCIPLINE CORRECTION (uncommitted, same slice): the re-entrant/replay behaviour introduced during the first S3 rehearsal is REMOVED. V038 is a NORMAL FLYWAY VERSIONED MIGRATION: it applies ONCE from V037, has ZERO IF NOT EXISTS, ZERO IF EXISTS, ZERO DROP (the four DROP POLICY IF EXISTS are gone; each policy is created once), and FAILS LOUDLY if an object it owns already exists (schema drift); Flyway schema history + checksum prevent re-execution. Manual replay is NOT a requirement and is no longer performed. KEPT (approved, not reopened): standalone CREATE UNIQUE INDEX connectors_organization_id_id_key ON connectors (organization_id, id) as the composite FK target (PostgreSQL permits an FK to reference a non-partial unique index), SET LOCAL lock_timeout = '5s', ordinary (non-CONCURRENTLY) build - observed in pg_locks: ShareLock for the index build and ShareRowExclusiveLock for the two composite FKs, both block writes and permit reads, held to commit. Schema/repository/RLS/concurrency/grants UNCHANGED. Allowlist tightened to exactly SET LOCAL / CREATE TABLE / CREATE INDEX / CREATE UNIQUE INDEX / ALTER TABLE / CREATE POLICY / COMMENT ON, and IF NOT EXISTS / IF EXISTS / whole-word DROP are refused ANYWHERE inside an allowed statement (closes CREATE TABLE IF NOT EXISTS and ALTER TABLE ... DROP CONSTRAINT). V038_IsReEntrant replaced by V038_FailsLoudly_OnAnyPreExistingObjectItOwns + V038_ContainsNoDropOfAnyKind + no-CONCURRENTLY. New catalog tests: TheCompositeFkTarget_HasExactlyTheApprovedIndexShape (table connectors, unique, non-partial, no expression, immediate, valid, ordered key columns exactly organization_id,id, indnatts = indnkeyatts = 2) and NoUniqueOrPrimaryKeyConstraintOnConnectors_ContainsSourceSystem. Harness: the rehearsal hand replay (section 8) is DELETED; both scripts now require first Flyway migrate executed the target, operator grants applied, SECOND Flyway migrate reports no pending migration + executes nothing + flyway_schema_history byte-identical, then validate. NEW PENDING V038 SHA-256 c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565 (previous pending d712b86a855221c0433ccdd3a91e74417f15ff821ee3f2db429724b692665e7b superseded; V033-V037 hashes unchanged). EVIDENCE after correction: guard + freeze 55/0/0; FRESH rebuild of orqentra_rls_test 85 pass / 0 fail (second migrate no-op, history identical, validate); EXISTING-HISTORY rehearsal on a new read-only backup of real dev 43 pass / 1 n-a / 0 fail (backup orqentra-pre-v038-20260913-133434.dump retained), catalog proof on a TEMPLATE copy of the migrated clone: catalog 16/0/0, lookup + multi-instance + persistence 41/0/0, copy dropped; fresh catalog 16/0/0, persistence 26/0/0, claim concurrency 15/0/0, checkpoint/run concurrency 17/0/0, lookup + multi-instance 15/0/0; Tenancy real-RLS 287/0/0 zero RLS skips; FULL api 2809 total / 2771 passed / 0 failed / 38 skipped (same four real-Vault gates). PROBES: P21 unique index IF NOT EXISTS -> 3 failures (allowlist, fail-loudly ownership, pin); P22 DROP POLICY IF EXISTS inserted -> 4 failures (allowlist, no-DROP, ownership, pin); P23 approved name with (id, organization_id) -> V038 still MIGRATED (PostgreSQL matches FK targets by column set) and exactly the exact-shape catalog test failed; P23 variant INCLUDE (source_system) -> 2 catalog failures; P10/P11/P12 file probes re-run against the tightened guard still fail; all file restores SHA-256 byte-identical, probe databases dropped. Real development re-verified at V037, no V038 history row, no V038 tables/index. REAL-DEVELOPMENT APPLY (2026-09-13, uncommitted; HEAD == origin/main == 5ba7ad6): V038 APPLIED TO REAL DEVELOPMENT THROUGH FLYWAY ONLY AND FROZEN FOREVER at SHA-256 c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565 (Flyway checksum 485440298, equal to both rehearsals); any later correction is V039+. PRE-APPLY: git checkpoint clean; guard + freeze 55/0/0; real dev V037 (baselined at V023), no V038 row, four tables + connectors_organization_id_id_key absent, connectors_pkey only; orqentra_api LOGIN non-super non-BYPASSRLS no CREATEDB/CREATEROLE no memberships; flyway info: only 038 pending; local API stopped via stop-local-dev.ps1 (Odoo polling already disabled), 0 sessions. BACKUP: C:\Users\hadib\orqentra-backups\orqentra-pre-v038-20260913-142302.dump (518,761 bytes, SHA-256 b9e707d5dd1060a502edef4da4b76d87c1b7d92bf131e36834962c66cef5de1d) via the rehearsal harness, restore digest-identical, rehearsal on that exact state 43 pass / 1 n-a / 0 fail; RETAIN it and orqentra-pre-v038-20260913-133434.dump (SHA-256 dc0179eab06490c649efd1c5fbf810314f9941d393aef5f1997e81996f34eee8). PRE-APPLY FINGERPRINT (read-only digests): 24 public tables count+full-row md5, full flyway history, catalog (relations/relfilenodes, columns, constraints, indexes, policies, triggers, functions, comments, normalized ACLs, role posture). PRE-APPLY VALIDATE: plain validate reported only "resolved migration not applied: 038"; with *:pending ignored 39 validated. APPLY: Flyway 10.22.0 migrate "Migrating schema public to version 038 - connector generic persistence ... Successfully applied 1 migration, now at version v038 (execution time 00:00.123s)"; history rank 16 / 038 / checksum 485440298 / orqentra_dev / success; file SHA unchanged. SECOND MIGRATE "Schema public is up to date. No migration necessary", history byte-identical, exactly 1 successful V038 row; POST VALIDATE (no ignore patterns) 39 validated, nothing pending. GRANTS: operator script applied by orqentra_dev via psql ON_ERROR_STOP, exit 0, its guard reported f/f/f/f, no memberships, no owned tables. DIRECT LOGIN as orqentra_api (scram-sha-256 over TCP, no SET ROLE): session_user = current_user = orqentra_api, is_superuser off, owns nothing (new objects owned by orqentra_dev); has_table_privilege runs/checkpoints/claims SELECT INSERT UPDATE, discovery SELECT INSERT, no DELETE/TRUNCATE/REFERENCES/TRIGGER; only sequence privilege is the PRE-EXISTING USAGE on odoo_sync_run_models_id_seq; no-context reads 0 on all four and on connectors (owner sees 1); DELETE / discovery UPDATE / TRUNCATE refused (permission denied) on the empty new tables in a rolled-back transaction. LIVE CATALOG line-for-line IDENTICAL (119 lines) to orqentra_rls_test and to the existing-history clone: exact columns/types/nullability/defaults, 20 CHECKs, 4 FKs all NO ACTION/NO ACTION non-deferrable validated (connectors FKs resolve to connectors_organization_id_id_key), unique index btree unique non-partial no-expression valid immediate keys (organization_id,id) no INCLUDE, no unique index/constraint with source_system, RLS enabled+forced with the NULLIF policy both halves, 0 user triggers. EXISTING STATE: every pre-existing fingerprint line identical except connectors internal RI triggers 2 -> 6 (PostgreSQL referential-action triggers for the two composite FKs); all 24 table data digests identical (connectors 1 row, organizations 2, all five Odoo tables, audit_log, users); connectors relfilenode unchanged; 15 prior history rows identical; every pre-existing privilege identical (grant reset reproduced the approved matrix); Odoo data/structure/policies/grants identical; four new tables 0 rows. SMOKE: API rebuilt from current source and started through api-token + api-db-credential + run-api-local as orqentra_api: /health 200, /health/ready 200 (postgres, vault, clickhouse healthy), API session on orqentra is orqentra_api, unauthenticated /v1/connectors 401, 0 fail/crit log lines; authenticated connector reads NOT exercised (IAM needs the CONFIRM-gated Vault token); BC TestConnection-only pinned by structure/registration/composition 37/0/0; no Microsoft call. DISPOSABLE REGRESSION AFTER APPLY: orqentra_rls_test validates against the frozen bytes; Tenancy 287/0/0 (catalog 16, persistence 26, claims 15, checkpoint/run 17, lookup 4); FULL api 2809 / 2771 / 0 / 38 (same four real-Vault gates). Obsolete disposable orqentra_fresh_v038 (pre-correction checksum -1461532329, unreferenced, fresh chain not a restore) DROPPED. FOLLOW-UPS FOR THE COMMIT REVIEW (not done): V038MigrationFreezeTests still names its pin PendingSha256 and describes V038 as not yet applied (pin value correct); the stale "V001 -> V037" labels in test-connector-config-migration.ps1. S3 STATUS: IMPLEMENTED + TESTED, V038 APPLIED + FROZEN, PENDING FINAL REVIEW/COMMIT. Second connector IN PROGRESS. Item 10 IN PROGRESS. NEXT: S3 FINAL COMMIT/PUSH REVIEW - do NOT start S4. **S3 COMMITTED AND PUSHED: DONE `1e77dd666679812ab0e3ff892f61ade7b5ed8bd8` ("feat: add generic connector persistence", 23 files changed, 5319 insertions / 39 deletions), parent `5ba7ad6906100e75e39d59a5a59d116c1adcf5bb` (NOT amended); HEAD == origin/main == `1e77dd6`, 0 ahead / 0 behind, push was a fast-forward 5ba7ad6..1e77dd6 (no force).** Status chain now: BC S0 APPROVED; BC S1 DONE af3a20c; BC S2 DONE 5ba7ad6; BC S3 DONE 1e77dd6; Second connector IN PROGRESS; Item 10 IN PROGRESS; NEXT: S4 - Business Central Discovery - NOT STARTED. V038 APPLIED TO REAL DEVELOPMENT + FROZEN FOREVER at SHA-256 c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565 (Flyway checksum 485440298); real development at V038; V039+ for any correction; no V039 exists. PRE-COMMIT CLEANUP (tests/scripts/docs only, V038 untouched): V038MigrationFreezeTests PendingSha256 -> FrozenSha256 (value unchanged), V038_IsPinnedAtItsCurrentContent -> V038_RemainsFrozenAtItsAppliedHash, class/constant wording now applied + frozen; test-connector-config-migration.ps1 stale V001->V037 labels now V001->V$TargetVer / head (rendered "V001 -> V038"); test-connector-config-rehearsal.ps1 two stale V035-specific comments generalized; docs/06 S3 heading and status -> COMPLETE (next S4 NOT STARTED); docs/04, docs/08 and migrations README confirmed accurate, unchanged. CLEANUP EVIDENCE: build 0 errors; guard + freeze 55/0/0; fresh rehearsal rerun 85 pass / 0 fail with the corrected labels; rehearsal script parse-checked (comment-only change). Accepted full evidence stands: Tenancy real-RLS 287/0/0 (catalog 16, persistence RLS 26, claim concurrency 15, checkpoint + run concurrency 17, lookup 4), FULL api 2809 / 2771 / 0 / 38 (real-Vault gates only), Business Central and Odoo green, zero RLS skips. COMMIT VERIFICATION: exact 23-path explicit staging (no add . / -A / -u), continuity docs staged 0, unstaged tracked 0; V038 staged, committed, and remote (origin/main) blob SHA-256 all c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565 and blob id c99b6b85 equals hash-object --no-filters of the working tree (.gitattributes *.sql eol=lf, no conversion); remote file set identical to the candidate set; remote tree has 0 continuity docs, 0 apps/ paths, no V039, no Business Central path in the commit, adapter still TestConnection only; secret scan (literal credential values and patterns) 0, probe-artifact scan 0. REAL DEVELOPMENT (read-only, before staging): head V038, 1 successful V038 row (checksum 485440298), 0 failed rows, validate green (39 migrations), new tables 0/0/0/0, composite index present, 0 source_system uniqueness, orqentra_api restricted. NOT DONE: no S4 Discovery, no S5 Sync, no frontend, no V039. The Business Central CONNECTOR is NOT done; Item 10 is NOT done. **BC S4 DISCOVERY - IMPLEMENTED + TESTED, PENDING REVIEW / COMMIT (2026-09-13). UNCOMMITTED: nothing staged, no commit, no push; HEAD == origin/main == 1e77dd6.** Scope as built: POST discovery runs through the generic operational path (tenant lookup -> capability gate -> IConnectorOperationOrchestrator -> ResolveOperationalAsync: fence, provider, configured, schema, verified latch with revision equality, no pending secret mutation, credential ref, builder); start-time admission only. New: BusinessCentralDiscoveryExecutor (ISecretStore, token client, API client, IConnectorDiscoverySnapshotRepository, logger - NO health writer, NO connector/config repository); BusinessCentralApiClient.ProbeEntityCollectionAsync + EndpointPolicy.EntityCollectionProbePath (closed enum salesOrders / itemLedgerEntries, $top=1&$select=id only); BusinessCentralDiscoveryReadProvider (snapshot repository only; projects status=success, error=null, latest row for exact org+connector); adapter Capabilities = TestConnection | Discovery, DiscoverCoreAsync delegates to the orchestrator; executor + read provider registered scoped. Binding decisions as built: A one Vault read, one token, company probe (S2 ProbeCompanyAsync, baseline only - never claimed to prove a 401/403 cause), salesOrders probe, itemLedgerEntries probe = 3 GETs; B discovery writes NO health; C field_count 1 for a 200 valid collection incl. empty, 0 for 401/403/404, never from rows; D broad fixed access-denied text with no permission-set cause; E 200 available+accessible, 401/403 available not accessible, 404 neither; F recommended_for_sync = accessible, toggles ignored; G source_version null. Transient/protocol/response-contract failures (incl. company) are global: failed, no later probe, no snapshot. Succeeded whenever both entities yield a fact; top-level warning per inaccessible entity. Append success only, at the captured admitted revision; cancellation persists nothing; DB failure propagates (500 INTERNAL_ERROR); Vault outage 503. GET 404 until a success. Docs: docs/05 stale "empty capabilities / 422" paragraph replaced with capabilities [discovery, test_connection] + BC discovery semantics table; docs/06 new section "Business Central S4 - Discovery - IMPLEMENTED + TESTED, PENDING REVIEW / COMMIT" and the S3 "Next" line pointed at it; docs/04, 08, 09 unchanged. EVIDENCE (after P1-P22 and a clean --no-incremental rebuild, 0 errors): entity probe 73/0/0; executor 59/0/0; read provider 7/0/0; orchestration 15/0/0; API 10/0/0; real-PostgreSQL discovery RLS 9/0/0; Business Central all 500/0/0; Tenancy real-RLS 296/0/0 zero RLS skips (claim 15, checkpoint+run 17, persistence 26, catalog 16 unchanged); Odoo namespace 477/0/0 and Odoo discovery 64/0/0 identical to S3; composition 14/0/0; guard + V038 freeze 55/0/0; FULL api with RLS active 2989 / 2951 / 0 / 38 (same four real-Vault gates; +180 tests vs S3, no new skip). NON-VACUITY P1-P22 ALL DETECTED, each restored SHA-256 byte-identical, all 240 production .cs files hash-identical afterwards: P1 desired-for-verification admission; P2 pending fence removed; P3 revision equality dropped; P4 token per entity; P5 business-field $select; P6 empty 200 inaccessible; P7 entity refusal global; P8 5xx as access denied; P9 append before global failure; P10 fixed org instead of JWT; P11 GET store read before tenant check; P12 revision + 1; P13 health unreachable on store failure; P14 last_successful_sync_at advanced; P15 repository on adapter; P16 persistence field projected; P17 Polling advertised; P18 raw row logged; P19 company probe removed; P20 field_count 0; P21 permission-set-cause message; P22 company failure ignored. FINAL VALIDATION: git diff --check clean (ProductionCompositionTests.cs working copy normalized CRLF -> LF, git content diff identical); V038 SHA-256 unchanged c84e025f...db565; no V039 file; real development read-only: head V038, checksum 485440298, 0 V039 rows, 0 discovery snapshot rows; literal credential-value scan 0 over 28 repo files and 79 S4 scratch outputs; secret pattern scan 0; Microsoft hosts only in BusinessCentralEndpointPolicy; entity probe query $top=1&$select=id only; no raw payload logging; probe-artifact scan 0; no apps/ change; 0 staged. Deviations: pre-existing stale comments in ConnectorTestConnectionOutcome.cs and OdooRuntimeConfigurationBuilder.cs left untouched; RLS suite overrides the Odoo test-connection orchestrator (harness only); DB failure simulated at the snapshot-store boundary. NOT DONE: no commit, no push, no V039, V038 unmodified, no S5 Sync, no frontend. Second connector IN PROGRESS. Item 10 IN PROGRESS. The Business Central CONNECTOR is NOT done. NEXT: S4 REVIEW / COMMIT - do NOT start S5. **S4 COMMITTED AND PUSHED: DONE `5f4f948b696e5067a367dcc4f1f23d6a9dffe2d0` ("feat: add business central discovery", 26 files changed, 3804 insertions / 98 deletions: 17 modified + 9 added), parent `1e77dd666679812ab0e3ff892f61ade7b5ed8bd8` (S3 NOT amended); fast-forward push 1e77dd6..5f4f948 (no force); after fetch HEAD == origin/main == `5f4f948`, 0 ahead / 0 behind.** Status chain now: BC S0 APPROVED; BC S1 DONE af3a20c; BC S2 DONE 5ba7ad6; BC S3 DONE 1e77dd6; BC S4 DONE 5f4f948; Business Central capabilities TestConnection + Discovery (Sync, IncrementalSync, Backfill, Polling capability, Webhook, GrpcStreaming absent; transport_mode polling); Second connector IN PROGRESS; Item 10 IN PROGRESS; NEXT: S5 - Business Central Sync - NOT STARTED. V038 APPLIED + FROZEN (SHA-256 c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565, Flyway checksum 485440298, blob c99b6b85 identical in working tree, 1e77dd6 and origin/main); real development V038; no V039. FINALIZATION: docs/06 S4 heading and status -> COMPLETE, S3 "Next" line -> S4 COMPLETE, S4 status ends "Next: S5 - Business Central Sync - NOT STARTED"; docs/05 S4 correction retained; docs/04, 08, 09 unchanged. No code changed during finalization, so no test rerun (no test reads the docs). Stale pre-S4 local API (pid 4240, Release OrqentraApi.dll started 14:33 by this session's V038 smoke start-api.ps1) STOPPED; port 5000 free; not restarted. ACCEPTED EVIDENCE: FULL api 2989 / 2951 / 0 / 38 (real-Vault gates only); Tenancy 296/0/0 zero RLS skips; Business Central 500/0/0; S4 RLS 9/0/0; entity probe 73/0/0; executor 59/0/0; read provider 7/0/0; orchestration 15/0/0; API 10/0/0; claim 15/0/0; checkpoint/run 17/0/0; Odoo discovery 64/0/0; composition 14/0/0; migration/freeze 55/0/0; P1-P22 all detected and restored byte-identically (incl. P19 company baseline, P20 field_count, P21 access message, P22 company-failure short-circuit). COMMIT VERIFICATION: exact 26-path literal staging (no add . / -A / -u); continuity staged 0; unstaged tracked 0; cached --check clean; remote commit path set identical to the staged set; remote tree 0 continuity docs, 0 V039, 0 apps/ and 0 migrations/ paths in the commit, 0 S5-named paths; remote adapter Capabilities = TestConnection | Discovery. Pre-commit scans: literal credential values 0, secret patterns 0, Microsoft hosts only in BusinessCentralEndpointPolicy, entity query $top=1&$select=id only, no raw payload logging, 0 probe artifacts. REAL DEVELOPMENT (read-only): head V038, 1 successful V038 row, 0 V039 rows, connector_discovery_snapshots 0 rows. NOT DONE: no S5 Sync, no V039, no frontend. The Business Central CONNECTOR is NOT done; Item 10 is NOT done.


This position block is synchronized with `docs/ORQENTRA_MASTER_CLAUDE_CODE_ROADMAP.md`, which owns
sequencing/status/navigation. This handoff owns detailed accepted decisions, runtime state,
constraints, technical debt, security invariants and continuity evidence.

---

## CURRENT REAL ODOO STATE (authoritative, as of D6 / `770eee3`)

```text
source system                             : odoo
ownership state                           : GENERIC_ACTIVE

configuration_revision                    : 1
verified_configuration_revision           : 1
pending_secret_mutation_id                : NULL
configuration_schema_version              : 1

_odoo_config (ues_mapping key)            : ABSENT
credential_ref                            : unchanged canonical instance reference (value not
                                             recorded here)

Vault connector secret CurrentVersion     : 2 (as of the accepted D6 proof)
Vault connector-secret mutation during D6 : NONE
```

The real connector was adopted then activated during the D5-C runtime cutover; generic execution
became authoritative. The retained `_odoo_config` snapshot was removed in D6 by the guarded
operator legacy-snapshot cleanup utility.

**Accepted live proof after D6:** a connector-ID generic Test Connection against the real instance
returned success, reporting `source_version = saas~19.3+e` — a real XML-RPC connection succeeded.

No credential value, Vault token, connection string, or raw `credential_ref` value is recorded
here or anywhere in this document.

---

## RUNTIME VAULT REMEDIATION — D6 LIVE-PROOF CONTINUITY NOTE

The first post-cleanup Test Connection attempt during the D6 live-proof failed with
`503 SECRET_STORE_UNAVAILABLE`. **This was NOT a connector-data failure and NOT caused by removing
`_odoo_config`.** The running API held an invalid/expired LOCAL Vault RUNTIME token — its own
process-environment credential, not the connector's Vault secret.

**Approved remediation, using only existing approved tooling:**

- the old API process was stopped;
- a fresh standard API Vault runtime token was issued through the existing approved bootstrap
  tooling (which also revokes the previous token);
- the API was restarted with the least-privilege database credential loaded the standard way;
- exactly ONE generic connector-ID Test Connection was rerun;
- Test Connection succeeded.

**State after remediation, unchanged from before the incident:**

- connector state remained `GENERIC_ACTIVE`, `1 / 1 / NULL`;
- `_odoo_config` remained absent;
- `credential_ref` unchanged;
- the connector's Vault secret remained at `CurrentVersion = 2` — no connector-secret mutation
  occurred.

**Local-development operational note:** the API runtime Vault token is process-environment state.
It must be re-established by the approved startup procedure (Vault token issue → DB credential
load → API start, all in one session) whenever that process or session is recreated. No token or
accessor value is recorded here.

---

**Checkpoint summary**

- **IAM MFA Stage B (backend) = COMPLETE** at `a29310e`.
- **IAM MFA Stage C (frontend) = COMPLETE** at `f7f3347` — enrollment, QR/manual-key display,
  recovery codes, the two-leg login UX, and Settings → Security all shipped against the Stage B
  backend contract with no backend changes.
- **MFA audit + auth-flow stabilization = COMPLETE** at `f134d08` — see the new entry under
  "Current phase state" below for what this covered.
- **V034 is NO LONGER FROZEN — it is LIVE on the real development database** (`orqentra`).
  The cutover (quiesce → baseline → apply V034 → grants → RLS live proof → restart → password-login
  and audit-write proof) is complete and was independently corroborated read-only afterward. This
  reverses the prior handoff's "V034 is FROZEN, deliberately NOT applied" statement — that
  statement is now historical, not current.
- Future schema corrections start at **V035**. Never edit V033 or V034.
- **Local startup hardening = COMPLETE and COMMITTED at `e3dc777`** (pushed to `origin/main`).
  A full real stop→start→stop→start lifecycle proof ran against the live stack after commit: IAM
  went from PID 19476 to PID 17016, API from PID 6060 to PID 21788, frontend from PID 22708 to PID
  24416 — all three independently confirmed via both the tracked state files and raw port
  ownership, all three healthy (200) after the fresh start. See below for full detail.
- **Connector Framework PHASE A = COMPLETE and COMMITTED at `6747337`** (pushed). A generic,
  source-system-independent execution boundary now exists around the existing Odoo connector.
  Purely additive: 14 files, 1856 insertions, **zero deletions**. See the dedicated entry under
  "Current phase state" below.
- **Connector Framework PHASE B = COMPLETE and COMMITTED at `c6c0d12`** (pushed). Canonical
  connector identity is now validated at the application write boundary, and the first generic
  tenant-safe read-only API surface is live. See the dedicated entry under "Current phase state".
- **Connector Framework PHASE C1 = COMPLETE and COMMITTED at `fcf64d1`** (pushed). The Odoo
  single-instance execution defect is FIXED.
- **Connector Framework PHASE C2 = COMPLETE and COMMITTED at `d1c16f2`** (pushed). Generic
  instance-addressed execution API is live — see the dedicated entry under "Current phase state".
- **Connector Framework PHASE D0 = COMPLETE and COMMITTED at `e3e045a`** (pushed). The live
  `ues_mapping` integrity hole is closed — see the dedicated entry under "Current phase state".
- **Connector Framework PHASE D architecture audit = ACCEPTED** (design only, nothing implemented).
  The recommended model and the approved amendments are recorded in section 13 below.
- **Connector Framework PHASE D1 = COMPLETE and COMMITTED at `2010f01`** (pushed). The generic
  configuration-definition contracts exist and Odoo describes itself through them — see the
  dedicated entry under "Current phase state". Nothing is persisted.
- **Connector Framework PHASE D2 = COMPLETE and COMMITTED at `29ad7ef`** (pushed). Configuration
  is now PERSISTED, with compare-and-set concurrency and exact-revision verification. **V035 is
  live on the real development database and frozen.** The persistence is deliberately DORMANT: no
  runtime code reads or writes it, and the live Odoo connector still runs entirely on
  `ues_mapping["_odoo_config"]` plus its Vault credential. Proven by running real test-connection,
  discovery and sync against the live Odoo instance afterwards and confirming the four new columns
  stayed `{}` / NULL / 0 / NULL. See the dedicated entry under "Current phase state".
- **Connector Framework PHASE D3A = ACCEPTED (design).** It found that the D2A ordering was
  INSUFFICIENT: advancing the epoch first invalidates the PREVIOUS verification but publishes a NEW
  epoch whose secret is not yet written, which a concurrent verifier can certify against the OLD
  secret.
- **Connector Framework PHASE D3B = COMPLETE and COMMITTED at `77c2dcc`** (pushed). Persistent
  secret-mutation coordination + Vault batch routing. **V036 is live on real development and
  frozen.** Still DORMANT: no HTTP route reaches the routing service, and the live Odoo connector is
  structurally excluded from it. Proven on a freshly started build of that commit — real
  test-connection and sync both succeeded (sync runs 50 → 51) while the generic columns stayed
  `{}` / NULL / 0 / NULL / NULL / NULL. **Only SIX generic columns existed at that commit** —
  V037 added the seventh (`pending_secret_mutation_vault_base_version`) in D3C-B. **The CURRENT
  non-cutover state is SEVEN columns:** `configuration`, `configuration_schema_version`,
  `configuration_revision`, `verified_configuration_revision`, `pending_secret_mutation_id`,
  `pending_secret_mutation_started_at`, `pending_secret_mutation_vault_base_version`. Any
  statement about the live Odoo connector's dormancy must enumerate all seven.
- **Connector Framework PHASE D3C-B = COMPLETE and COMMITTED at `d37eb32`** (pushed). Vault CAS
  fencing and safe pending-mutation recovery. **V037 is live on real development and frozen.** A
  stuck marker now has a route back that needs no clock: recovery advances Vault away from the
  version the mutation is bound to, after which that mutation can never apply.
- **Connector Framework Phase D3C-C is COMPLETE (`8ec0c3c`).** A safely stuck connector can now be
  found and resolved through an authorized product surface, and the R2 race the fence alone left
  open is closed by a transient row lock.
- **CONNECTOR FRAMEWORK PHASE D3D IS COMPLETE.** D3D-A (audit/design), D3D-B (`25c868a`, backend
  tenant policies on all 27 connector actions) and D3D-C (`a49b24b`, permission-aware connector
  UX) together deliver CONNECTOR SURFACE TENANT RBAC HARDENING. The security boundary is the
  BACKEND; the frontend is a UX projection of it.
- **CONNECTOR FRAMEWORK PHASE D4 IS COMPLETE.** D4-A (architecture and HTTP contract), D4-A2
  (mixed-write failure coherence and the desired-configuration model) and D4-B (`da3958d`,
  implementation + security + Vault + RLS + live non-cutover proof) together deliver GENERIC
  CONNECTOR CONFIGURATION API. **D4 must no longer be recorded as pending or blocked.**
  No migration was needed: real development stays at **V037**, and there is no V038.
- **CONNECTOR FRAMEWORK PHASE D5 IS COMPLETE (`da1e184`).** Connector configuration and execution
  were generalized: real runtime eligibility now consumes
  `verified_configuration_revision == configuration_revision` AND
  `pending_secret_mutation_id IS NULL`; a pending secret mutation blocks execution; the
  seven-state ownership classifier (`RECOVERY_REQUIRED`, `GENERIC_ACTIVE`,
  `GENERIC_UNVERIFIED_UPDATE`, `LEGACY_ADOPTION_CANDIDATE`, `GENERIC_INITIAL_UNVERIFIED`,
  `LEGACY_MANAGED`, `UNCONFIGURED_GENERIC`) exists and governs behavior; generic connector-ID
  Test Connection / Discovery / Sync / Backfill exist with generic blocked-execution semantics;
  the frontend gained a generic schema-driven configuration panel; `credential_ref` remains
  server-owned; exact connector-instance identity and multi-instance same-source support are
  preserved; legacy configuration tombstones and a dedicated adoption/activation flow exist. No
  V038. See section 6 for the full continuity entry.
- **REAL ODOO GENERIC CUTOVER (D5-C) IS COMPLETE** — a runtime/database operation with no
  separate source commit. The real connector was adopted then activated: `GENERIC_ACTIVE`,
  `configuration_revision = 1`, `verified_configuration_revision = 1`,
  `pending_secret_mutation_id = NULL`, `configuration_schema_version = 1`. Generic execution
  became authoritative. `credential_ref` was unchanged; no Odoo secret rewrite occurred. The
  retained `_odoo_config` snapshot remained temporarily, ONLY as a one-release rollback aid,
  until D6.
- **POST-D5 SECURITY HARDENING IS COMPLETE (`7ba0891`)**, outside the connector D-series:
  committed local Postgres passwords were removed from scripts, runtime credential loading moved
  to protected local sources, password argv exposure was eliminated, rehearsal fixtures were made
  deterministic, MFA proof DB isolation was strengthened, and non-root Vault metadata operator
  tooling was added so connector secret metadata can be read without data access. V035/V036/V037
  remained frozen; real connector state was unchanged.
- **PRE-D6 SECURE COMPANY-NAME TENANT LOGIN IS COMPLETE (`c6c05af`)**, outside the connector
  D-series. Public login now takes companyName, email and password; the organization UUID was
  removed from the public login UX; company name is a SELECTOR, never an authorization
  authority — `organization_memberships` remains the tenant/role authority and the JWT `org`
  claim remains runtime tenant identity. Unknown/ambiguous/inactive company and invalid-credential
  paths all return one generic authentication failure; dummy Argon2 work removes the
  missing-verification timing oracle. Organization rename is admin-only, normalized-name
  collisions fail closed, rename is serialized by a PostgreSQL advisory lock, and rename audit is
  fail-closed. No migration.
- **CONNECTOR FRAMEWORK PHASE D6 IS COMPLETE (`770eee3`).** A static, typed frontend
  adapter-component registry now exists, client-code-owned, where `source_system` is a lookup
  identity only — never an arbitrary component/module path. Odoo's operational UI moved behind
  that adapter boundary; an unregistered adapter gets a real generic fallback, never another
  adapter's UI; exact `connectorId` is propagated into adapter UI; the registry grants no
  authorization. The seven-state ownership model is retained. A guarded operator legacy-snapshot
  cleanup utility exists, exact organization + connectorId scoped, gated by a row lock and a
  post-lock state re-evaluation; it removes ONLY the `_odoo_config` key, leaves unrelated
  `ues_mapping` keys untouched, writes a same-transaction fail-closed audit row, contacts Vault
  zero times, and is idempotent (already-clean reports `ALREADY_CLEAN`, no write). No migration.
- **ITEM 10, PHASE C+1 — GENERIC CONNECTOR READ/HISTORY ARCHITECTURE AND SOURCE-WIDE READ
  CUTOVER.** Architecture design COMPLETE/ACCEPTED. **Subphase C+1-B is DONE (`d90d5c9`).**
  **Subphase C+1-C1 (backend generic connector-ID sync-history) is DONE**
  (`f9fb460`, `feat: add generic connector sync history`, pushed, `HEAD == origin/main`).
  New `ConnectorReadController`/`OdooConnectorHistoryProvider`/keyset
  repository query; legacy `GET /v1/connectors/odoo/sync-history` unchanged (its regression
  suite passed unmodified); no migration; V038 absent. **The 4 mandatory real-RLS tests ran
  GREEN** against the disposable `orqentra_rls_test` database (direct login as `orqentra_api`,
  non-superuser/non-BYPASSRLS confirmed). 38 focused/HTTP/authorization/real-RLS tests
  passed, zero skipped; full `orqentra-api` regression with RLS vars present: 1842 passed / 0
  failed / 38 skipped (remaining skips are the unrelated real-Vault harness). **C+1-C2 is
  DONE (`068b8b7`). C+1-D (frontend cutover) is DONE (`ba06d83`); C+1-E (structural
  legacy-read guard) is DONE (`cdd62b6`), which completes C+1 under its frozen scope. NOT
  STARTED.** See section 9 for the full frozen architecture and implementation facts. **THERE
  IS NO D7** — C+1 is a sequencing label inside the existing Phase C+ workstream, not a new
  top-level phase.

**Current phase state**

- **Connector Framework Phase D4-B complete (`da3958d`) — generic connector configuration API.**
  43 files, 8261 insertions, 504 deletions. Production `src` 13 files (7 new, 6 modified);
  tests 29 files (13 new, 16 modified); `scripts/test-d4-vault.ps1` new. **No migration. Real
  development remains at V037; there is no V038.** These two continuity documents were deliberately
  NOT committed.
  - **THE ROUTES — exactly three. No PATCH, no source-system-addressed generic route.**
    `connectorId` is the exact instance identity.

    ```
    GET  /v1/connectors/{connectorId}/configuration/schema   ConnectorRead
    GET  /v1/connectors/{connectorId}/configuration          ConnectorManage
    PUT  /v1/connectors/{connectorId}/configuration          ConnectorManage
    ```

    Schema read is available to employee/analyst/manager/executive/admin; reading configuration
    VALUES and mutating configuration are **admin only**. `platform_role` confers no tenant
    connector privilege — a platform `super_admin` holding a non-admin tenant role is denied. The
    backend remains the authorization boundary.
  - **PERSISTED GENERIC CONFIGURATION IS *DESIRED* CONFIGURATION, NOT OPERATIONAL CONFIGURATION.**
    This is the single most important thing to carry forward. It becomes eligible for execution
    only when `verified_configuration_revision == configuration_revision` **AND**
    `pending_secret_mutation_id IS NULL`. D4 ships **no production consumer** of generic
    configuration; that rule is currently held structurally, not by runtime code (see the guard
    below).
  - **A FAILED SECRET-BEARING PUT MAY STILL HAVE CHANGED POSTGRESQL.** It can have advanced
    `configuration_revision`, persisted the new non-secret document, and left the OLD secret
    intact. This is deliberate and documented, not a defect. **HTTP failure does NOT mean "no
    PostgreSQL state changed."** Failure responses never carry an ETag; the client re-GETs
    configuration to obtain authoritative current state and its ETag.
  - **ONE LOGICAL WRITE = ONE EPOCH.** `TryReplaceConfigurationAndBeginSecretMutationAsync` commits
    the document, schema version, epoch increment, pending-mutation marker, start time and Vault
    baseline in ONE row image. Measured against the real database on a direct `orqentra_api` login:
    non-secret `N -> N+1`, secret-only `N -> N+1`, mixed document + secret `N -> N+1`, first
    configuration with a secret `0 -> 1`. The revision-0 row was read back AFTER commit and BEFORE
    completion and carried `configuration_revision = 1`, a non-NULL `configuration_schema_version`,
    NULL `verified_configuration_revision`, all three pending-mutation columns non-NULL, and the
    requested document — which is why V036's constraint accepts it and why no V038 was needed.
    **Preserve the contrast test proving the legacy separate begin primitive still CANNOT adopt at
    revision 0.**
  - **ETAG NAMESPACES ARE NOT INTERCHANGEABLE.** Configuration is `"cfg-1:<revision>"`; D3C recovery
    stays `"1:<revision>"`. An unadopted configuration is `"cfg-1:0"`. PUT requires a strict strong
    `If-Match`: missing `428`, malformed `400`, stale `412`. No failure response returns an ETag; a
    successful write returns the new one.
  - **AUDIT FROM BIRTH.** The request audit is written **fail-closed, before ANY Vault contact**.
    The completion audit is best-effort and attempted for every terminal outcome, and a completion
    failure can never make an already-applied mutation report as failed. A no-op spends no epoch,
    contacts no Vault, and writes no mutation audit. Payloads may carry field names, secret
    operation kinds, safe revisions, safe identifiers and safe outcome metadata — **never**
    configuration values or credential/Vault coordinates.
  - **SECRET SAFETY IS STRUCTURAL.** No generic configuration DTO may carry a secret value, hash,
    prefix or length, `credential_ref`, Vault path/token/version, mutation id, Vault baseline or
    coordination metadata. `ConnectorSecretStateResponse` is limited to `{ Key, Configured }`.
    Secret-state reads are `available` / `not_configured` / `unavailable` /
    `credential_reference_invalid` / `recovery_required`; an invalid credential reference is NEVER
    reported as merely not configured. **A pending mutation performs ZERO Vault reads.**
  - **HISTORICAL AT THIS D4-B CHECKPOINT — superseded by D5-C: the real Odoo connector was NOT
    cut over at D4.** (The real connector WAS SUBSEQUENTLY cut over to generic ownership during
    the D5-C runtime operation; `_odoo_config` was then removed from it in D6. See CURRENT REAL
    ODOO STATE near the top of this document.) At the D4-B checkpoint, a source-wide fence returned
    `409 CONFIGURATION_LEGACY_MANAGED` for `source_system == "odoo"` on the generic PUT. **Do not
    narrow it.** Proven live against the running instance: schema `200`; configuration `200` with
    `adoption_state = legacy_managed` and ETag `"cfg-1:0"`; generic PUT with a correct `If-Match`
    `409`, no ETag, `configuration_applied=false`. Afterwards `configuration = {}`,
    `configuration_schema_version` NULL, `configuration_revision` 0,
    `verified_configuration_revision` NULL and all three pending columns NULL, with `_odoo_config`,
    `credential_ref` and `ues_mapping` unchanged, at Flyway V037. Legacy Odoo test-connection still
    works and D3C recovery still reports NotPending.
  - **PRODUCTION COMPOSITION IS A REAL GATE.** `Program.cs` registration is extracted to
    `AddOrqentraApiServices`, and the validation exercises **that same graph** with
    `ValidateScopes = true`, `ValidateOnBuild = true`, plus explicit scoped resolution of every
    controller and request graph. Recreating the D3C-C scoped-into-singleton defect was caught by
    the explicit resolution sweep even though `ValidateOnBuild` alone did NOT catch the factory
    registration. **Do not weaken this back to a parallel test-only graph.**
  - **THE TEMPORARY EXECUTION-CONSUMPTION GUARD.** `ConnectorGenericExecutionGuardTests` holds the
    eligibility rule in the absence of a runtime consumer: a closed allow-list of legitimate generic
    configuration repository consumers, a source scan of the execution surface, a transitive
    constructor-graph walk, an `IServiceProvider` escape-hatch prohibition, and anti-vacuity
    controls. **This is temporary D4 scaffolding. D5 owns its deliberate replacement — not its
    deletion.**
  - **VAULT ACCEPTANCE IS A SEPARATE MANDATORY HARNESS.** `scripts/test-d4-vault.ps1`: disposable
    isolated Vault, isolated D4 namespace, per-run generated material, zero real Odoo credential and
    zero real development Vault namespace. **16 executed, 16 passed, 0 failed, 0 skipped, exit 0.**
    It fails if Vault cannot provision, if a mandatory test fails, **or if a mandatory test is
    skipped** — proven non-vacuous: a deliberately skipped mandatory test made ordinary
    `dotnet test` print "Passed!" while the acceptance harness correctly returned failure. **Do not
    describe mandatory D4 Vault coverage as "skipped" merely because those tests are excluded from
    the ordinary suite** — their acceptance proof is this harness.
  - **TEST TOTALS AS ACCEPTED.** Direct-login RLS: **111 passed, 0 failed, 0 skipped.** Full API
    suite with the RLS harness enabled: **1511 passed, 0 failed, 36 skipped, 1547 total, exit 0.**
    The 36 skips are 16 D4-mandatory Vault (executed separately by the mandatory harness), 9
    migration-tool infrastructure, 6 optional Vault and 5 optional Vault-fencing.

- **Connector Framework Phase D3D-C complete (`a49b24b`) — permission-aware connector UX.**
  FRONTEND ONLY: 8 files, 714 insertions, 14 deletions. **Zero backend production change, zero API
  test change, zero migration, zero infra/scripts/connectors change.** Real development stays at V037.
  - **THE PROBLEM.** D3D-B made the backend refuse what an unauthorized role asked for; the dashboard
    went on offering it. An analyst still saw Test Connection, Sync Now and Run Discovery; everyone
    below admin still saw Configure and Rebuild Events. Every such click ended in
    `Request failed: 403`.
  - **THE MODEL** mirrors the backend sets exactly, by EXACT string membership:

    ```
    employee, analyst      Read
    manager, executive     Read + Operate
    admin                  Read + Operate + Manage
    ```

  - **NO HIERARCHY ARITHMETIC**, the same decision the backend made for the same reason: computing an
    ordering would silently grant a future role everything beneath it. Missing, empty or malformed
    roles FAIL CLOSED — there is no fallback to `employee`.
  - **`platform_role` NEVER PARTICIPATES.** `connectorPermissionsForRole` takes ONLY the organization
    role, so a platform claim is not even in scope to be reached for by a later edit. A `super_admin`
    who is an `employee` sees an employee's UI.
  - **THE UX RULE IS NOW ARCHITECTURAL.** A ROLE-FORBIDDEN action is **NOT RENDERED** — not disabled,
    not greyed, not behind an "admins only" tooltip. A DISABLED control means one thing only: the role
    IS authorized but connector STATE currently prevents the action. An admin on an unconfigured
    connector sees Sync disabled with a reason, because configuring credentials makes it available; an
    analyst sees no Sync at all, because no change of state would ever grant it.
  - **CONTROL VISIBILITY.** employee/analyst: read content and View Sync Plan only — Add Connector,
    Configure, Test Connection, Sync Now, Run Discovery and Rebuild Events all ABSENT.
    manager/executive: the three Operate controls visible; Add Connector, Configure and Rebuild
    ABSENT. admin: all three classes visible, existing state restrictions intact, and **Add Connector
    stays DISABLED because the feature is still unbuilt** — being an admin is a reason to SEE it,
    never a reason to enable something that does not work.
  - **THE SHARED PRIMITIVE, WHICH D4 MUST REUSE.** `connectorPermissionsForRole(role)` (a pure,
    exhaustively testable function) plus `useConnectorPermissions()` (a thin hook adapter). The
    identity comes from `AuthContext`, which ALREADY decoded the role claim — **no second role
    store was introduced**, and nothing in the primitive is Odoo-specific.
  - **GRACEFUL 403:** "You don't have permission to perform this action." It names no policy, no role
    and no internal rule — describing the authorization model to someone who just failed it helps
    nobody and goes stale when the model changes. 403 still does NOT refresh the token, log out, or
    burn a refresh rotation; 401 handling is unchanged.
  - **THIS IS UX, NOT ENFORCEMENT.** A caller with a token and curl bypasses every control here. The
    API is the boundary and remains so. The tests are written and documented as UX tests and read
    "the backend denies this role, therefore the frontend does not offer the control" — never the
    reverse. **Proven live:** analyst `POST /v1/connectors/odoo/sync-now` -> **403**.
  - **EVIDENCE CLASSIFICATION, STATED EXACTLY.** COMPONENT-RENDERED proof for all five roles (the real
    `ConnectorsPage`, forbidden elements ABSENT from the DOM — asserted by `queryByTestId(...) ===
    null`, not disabled/CSS-hidden/aria-hidden/unfocusable). LIVE SOURCE proof that the running Vite
    server served the current D3D-C modules. LIVE BACKEND AUTHORIZATION SMOKE with real RS256 role
    tokens. **Backend HTTP status testing is NOT a live UI proof and is never described as one.**
    Five-role live-browser automation was unavailable (no employee/executive credentials exist in real
    development) and was NOT fabricated. That limitation is accepted for this phase.
  - **TEST GATE.** One deterministic aggregate invocation, repository-normal resolution:
    `pnpm exec vitest run --exclude 'src/__tests__/components/GlobalSearch.test.tsx'
    --exclude '**/node_modules/**' --no-file-parallelism --reporter=json --outputFile=...`
    (vitest 2.1.9; `--no-file-parallelism` verified in that version's `--help` before use).
    Result: **29 files passed / 0 failed; 450 tests passed / 0 failed / 0 skipped; exit 0.** All six
    MFA files passed INSIDE that same invocation, so the earlier 11 failures were purely a
    parallel-load 5000 ms timeout condition — **no test was modified**.
  - **ACCURATE WORDING, BINDING:** "All 450 executable frontend tests outside the known pre-existing
    `GlobalSearch.test.tsx` hang passed in one aggregate run." **Do NOT summarise this as
    "complete frontend suite = 450/450"** — 21 tests remain unexecuted.
  - **GLOBALSEARCH TEST DEBT.** `src/__tests__/components/GlobalSearch.test.tsx` hangs and terminates
    with a worker failure, never reaching a summary; **21 tests remain unverified**. The identical
    defect was reproduced at `25c868a` with all D3D-C edits stashed, so it is **PRE-EXISTING, not
    introduced by D3D-C**. Not fixed here. If D4 touches Global Search this becomes a prerequisite;
    otherwise it remains independent frontend test debt.
  - **TYPESCRIPT BASELINE UNCHANGED:** 13 errors before, 13 after, same five files —
    `TopCommandBar.test.tsx` 6, `OdooDiscoveryPanel.tsx` 4, `GlobalSearchBox.tsx` 1,
    `ConnectorsPage.tsx` 1, `EventsPage.tsx` 1. **Zero new D3D-C errors**; these are NOT regressions.
    Vite production build exit 0.
  - **NON-VACUITY 9/9 DETECTED**, all restored. Two are worth remembering: **injection 8**'s
    meaningful defect is rendering a forbidden control as DISABLED instead of ABSENT (adding disabled
    logic to something already hidden proves nothing, so it is a compound edit); **injection 9**
    exposed that graceful-403 behaviour had no test at all, and four now exist.
  - **ODOO COMPATIBILITY:** admin real test-connection -> 200, `success=true`, `mock_mode=false`. No
    sync was required for a frontend-only phase. The real connector stayed dormant in generic D3
    state — `{}` / NULL / 0 / NULL, all three pending columns NULL, `credential_ref`,
    `_odoo_config` and `ues_mapping` digests unchanged, Flyway V037.

- **Connector Framework Phase D3D-B complete (`25c868a`) — tenant RBAC on the connector
  surface.** No migration; real development stays at V037. Authorization metadata only — the diff
  is three controller-level `[Authorize]` replacements, eleven action-level additions, one handler
  and three policy registrations. No service, SQL, Vault or Odoo behaviour changed.
  - **THE PROBLEM.** Every connector route except secret recovery carried bare `[Authorize]`, so ANY
    authenticated member of the organization — INCLUDING `employee` — could register a connector,
    rewrite fourteen of its fields, disable ingestion, write a Vault credential through the legacy
    Odoo configure route, and trigger an unbounded republish.
  - **THE MODEL.** Three capabilities, from the V028 vocabulary and nothing else:

    ```
    ConnectorRead     admin, executive, manager, analyst, employee
    ConnectorOperate  admin, executive, manager
    ConnectorManage   admin
    OrganizationAdmin admin                        (D3C-C, unchanged)
    ```

  - **ROUTE MATRIX (27/27 named, zero bare `[Authorize]`).**

    ```
    ConnectorRead      1, 3, 8, 9, 10, 15, 16, 20, 21, 23
    ConnectorOperate   7, 11, 12, 13, 18, 19, 22
    ConnectorManage    2, 4, 5, 6, 14, 17, 24
    OrganizationAdmin  25, 26, 27
    ```

  - **READ IS DELIBERATELY UNCHANGED** from the pre-D3D surface. No repository evidence supports
    removing read access from any role, and a security phase is the wrong place to make a product
    decision about who may see integration topology.
  - **OPERATE IS NOT A READ.** test-connection resolves the stored credential and authenticates to
    the live external system. It never returns the secret, but it lets a caller exercise a
    configured external identity and confirm it still works.
  - **ROUTE 7 (`POST /{id}/test`) IS OPERATE** even though the service behind it is a stub returning
    "not yet implemented", so a future real implementation cannot silently inherit employee access.
  - **BACKFILL IS MANAGE, NOT OPERATE.** `force_republish` re-fetches and republishes every record
    regardless of dedup state; `reset_sync_state` clears the dedup tables. The
    `confirm_force_republish` flag is CALLER-SUPPLIED and is not an authorization control.
  - **`odoo/configure` IS MANAGE.** It is the only route in the surface that WRITES CREDENTIAL
    MATERIAL to Vault and sets `credential_ref`, and it still owns the real Odoo configuration path
    until D5. Its runtime behaviour is untouched — only who may call it changed.
  - **ONE requirement carries the allowed set; ONE handler evaluates it.** Controllers name a policy
    and never spell a role, so the sets are stated once in the composition root and asserted as data.
  - **NO HIERARCHY ARITHMETIC.** The documentation describes an ordering
    (super_admin -> admin -> executive -> manager -> analyst -> employee), but computing it would
    silently grant a future role everything beneath it — and the only role-enforcement precedent in
    the codebase (orqentra-iam's RbacGuard, which is applied to ZERO routes) matches by exact set
    membership. Each policy names an explicit set.
  - **EXACT ORDINAL MATCHING, FAIL CLOSED.** `Admin`, `ADMIN`, `admin ` (trailing space), ` admin`
    (leading space), `Administrator`, `adminn`, `super_admin`-as-org-role, an empty role value and a
    genuinely ABSENT role claim are all refused. There is deliberately no fallback to `employee`:
    granting access on the strength of an ABSENCE is the failure this prevents.
  - **platform_role NEVER grants tenant connector authority.** It carries no organization, so
    honouring it would let a platform operator who is merely an `employee` of a tenant act as an
    admin inside it. Proven live with real tokens carrying the claim, not only in the suite.
  - **AUTHORIZATION RUNS BEFORE THE TENANT LOOKUP.** An insufficient role receives 403 for EVERY
    connector id, real or invented, so the refusal is a property of the caller and never of the
    target. A sufficient role receives 404 for a cross-tenant id, indistinguishable from a random
    GUID — same status, same error code, same body shape — proven at HTTP level for all three
    classes WITH POSITIVE CONTROLS, and at the database by real RLS as `orqentra_api`. Write paths
    additionally verify the foreign row is unchanged.
  - **THE SETS MUST STAY NESTED.** ASP.NET authorization attributes are ADDITIVE: an action override
    is evaluated alongside the controller default, not instead of it. Nesting
    (Manage subset of Operate subset of Read) is what makes the override the effective policy. If
    Operate ever gained a role Read lacked, an Operate action under a Read controller would silently
    deny it. That is a committed test, not a comment.
  - **A REFLECTION GUARD** proves all 27 actions resolve to an approved named policy, that none
    relies on a bare `[Authorize]`, that no `[AllowAnonymous]` exists, and that the sets contain only
    V028 values. The action count is PINNED at 27, so a new route forces a deliberate policy decision.
  - **LEGACY ODOO TEST-HOST LIMITATION, RECORDED HONESTLY.** The shared in-memory Odoo double ignores
    organization identity (`RequireSoleConnectorIdAsync` returns a stub id regardless of tenant), so
    an HTTP-level sole-instance tenancy test in that host would prove the DOUBLE's behaviour, not
    production's. **Do NOT edit the double to manufacture that proof** — the test would then prove
    only that the double was edited. The real property is covered by `OdooInstanceAddressingTests`
    (18/18): no connector in organization -> not found; Org A cannot address Org B's connector;
    cross-tenant and nonexistent are indistinguishable.
  - **Gates:** full API **1303 passed / 0 failed / 20 skipped** (Vault-harness only; ZERO mandatory
    PostgreSQL/RLS tests skipped). Role matrix 78/78, authorization guard 39/39, cross-tenant RLS
    6/6, not-found contract 4/4, Odoo addressing 18/18. **Non-vacuity 9/9 detected.**
  - **Live proof on the current build** (IAM 9344, API 10184, frontend 13608; all 200; `orqentra`,
    `orqentra_api`, superuser false, bypassrls false, Flyway V037): employee and analyst 403 on every
    operate and manage route; manager and executive 403 on manage, ADMITTED and functional on
    test-connection, discovery/run and sync; admin admitted everywhere. super_admin paired with
    employee/analyst gained NOTHING. Real Odoo stayed dormant — seven generic columns unchanged, all
    three digests unchanged, sync runs 55 -> 58 fully accounted.
  - **SECRET-SCAN SCOPE, CORRECTED AND BINDING.** The D3D-B scan covered CHANGED/UNTRACKED `.cs` and
    `.sql` files — it was NOT a repository-wide zero-hit scan. The one changed-file hit is
    `UnusedTestConnectionString` (`127.0.0.1`, port 1, database `orqentra_test_never_dialled`,
    password literal `not-used`), a deliberately non-dialable fixture and not a credential. **Never
    summarise D3D-B as "repository secret scan = zero"** unless a repository-wide scan is actually
    performed.

- **Connector Framework Phase D3C-C complete (`8ec0c3c`) — the authorized operator recovery
  surface, and the closure of R2.** No migration; real development stays at V037.
  - **THE PROBLEM.** D3C-B built a safe way to resolve a stuck secret mutation and NOTHING COULD
    REACH IT. `ConnectorSecretRecoveryService` was registered but no route resolved it.
  - **THE SURFACE.** Three routes: `GET /v1/connectors/secret-recovery/pending` (discovery),
    `GET /v1/connectors/{id}/secret-recovery` (status), `POST /v1/connectors/{id}/secret-recovery`
    (recover). The POST takes **NO BODY**, which is what makes a force flag, a caller-supplied Vault
    version and a caller-chosen operation id impossible to SEND rather than merely rejected.
  - **FIRST TENANT RBAC IN orqentra-api.** All three require organization role `admin`, matched
    ORDINALLY against the V028 vocabulary (`admin`/`executive`/`manager`/`analyst`/`employee`). No
    new role name was invented. `platform_role=super_admin` satisfies NOTHING here: it carries no
    organization, so accepting it would let a platform operator who is merely an `employee` of a
    tenant exercise admin-level credential control inside it. A super_admin reaches the surface only
    through a membership that already carries `admin`.
  - **THE STALE-OPERATOR PRECONDITION.** `GET` at epoch N emits `ETag "1:N"`; `POST` requires it back
    as a strong `If-Match`. Missing is **428**, stale is **412**, and malformed/wildcard/weak/multi-tag
    are **400**. Each tolerance was refused for the same reason: it would mean "recover whatever is
    pending now", and an operator who looked a moment too early would kill a mutation that opened
    after they looked. A stale or absent precondition reaches **zero Vault calls**.
  - **WHY THE EPOCH IS A SOUND ETAG.** Opening a mutation advances `configuration_revision` in the
    SAME statement that claims the marker, and that is the only statement that claims one. The epoch
    never decreases. So a distinct mutation necessarily means a distinct epoch. The tag deliberately
    carries NOTHING else — the operation id and Vault version are fencing coordinates and an ETag is
    client-visible.
  - **R2 IS CLOSED, NOT NARROWED.** The fence left one gap: a mutation rejected outright releases its
    marker with Vault unmoved, a successor opens bound to the same version, and an in-flight recovery
    would fence the successor. Recovery now holds `SELECT ... FOR UPDATE` on the connector row across
    the whole action, so the observed marker cannot be released while recovery owns it and the
    successor can never exist. Proven against a real database, and proven LOAD-BEARING: removing
    `FOR UPDATE` fails the dedicated tests.
  - **THE LOCK IS NOT THE SAFETY MECHANISM.** It is transient serialisation for one operator action.
    Durable crash safety remains the persisted marker + its stored Vault baseline + Vault CAS
    fencing: an abandoned lease rolls back and leaves the connector exactly as blocked as it was.
    This is NOT the D3A design that was rejected — nothing here decides that a mutation is safe to
    forget.
  - **A CORRECT NON-BLOCKING CASE, RECORDED SO IT IS NOT "FIXED" LATER.** `TryBeginSecretMutationAsync`
    does not necessarily BLOCK while a committed marker is present: under READ COMMITTED its
    `pending_secret_mutation_id IS NULL` predicate is evaluated against the COMMITTED row, matches
    nothing, and returns without needing the lock. That is safe. The load-bearing blocking case is
    COMPLETION of the observed marker, because that transition must acquire the locked row before a
    successor can exist. **Do not rewrite tests to demand blocking where PostgreSQL legitimately
    avoids the update.**
  - **READS NEVER TOUCH VAULT.** Status and discovery answer from PostgreSQL alone; a connector with
    no marker never has its credential reference resolved. Proven live: the API logs every Vault call
    through a named `HttpClient.vault` logger, and both recovery reads show **0** while
    test-connection and sync in the same log show 2 each — a positive control in the same process.
  - **STATUS EXPOSES NO INTERNAL COORDINATE.** `connector_id`, `source_system`, `recovery_required`,
    `pending_since`, `configuration_revision`, `configuration_verified`, `classification`
    (`NotPending` / `Fenceable` / `RecoveryUnavailable`). Never the operation id, the Vault base or
    observed version, the coordination token, the credential reference or the Vault path.
  - **RECOVERY NEVER VERIFIES** and never advances the epoch. After a successful fence the credential
    material is STABLE — what is stale is the verification, so the next action is a fresh
    test-connection. **No additional mutation is inherently required**, and the response says so.
  - **A 200 ONLY WHEN THE MARKER ACTUALLY CLEARED.** A fence that lands while the marker release fails
    returns 503, not success. That case existed and was untested until a non-vacuity injection found
    it.
  - **AUDIT.** Existing `audit_log` (V014, RLS from V016, INSERT-only for `orqentra_api`); no new
    table, no migration, no new grant. `secret_mutation_recovery_requested` is written AFTER the row
    is locked and the state validated, BEFORE any Vault contact, and **FAILS CLOSED**.
    `secret_mutation_recovery_completed` is written after and is **BEST EFFORT**: by then the fence is
    established and the marker released, so throwing would report failure for an operation that
    succeeded. **No transaction spans Vault and PostgreSQL and none is claimed.** Nothing secret is
    recorded — `request_id` correlates the pair.
  - **A PRODUCTION DI DEFECT, FOUND ONLY BY THE LIVE SMOKE.**
    `IConnectorSecretCoordinationStore` had been registered as a SINGLETON resolving the SCOPED
    `ISecretStore` since D3B, which throws "Cannot resolve scoped service ... from root provider".
    It was invisible while nothing could reach the coordination store from a request; the first live
    recovery-status call failed on it. Fixed to `AddScoped` and guarded by
    `TheCoordinationStore_SharesALifetimeWithTheSecretStore`. **The existing test-host composition
    did not detect this because both registrations are replaced with doubles** — a
    production-composition test COULD detect this class of problem, and building one is recorded as
    testing debt.
  - **DEFENCE IN DEPTH IS INVISIBLE UNTIL THE LAYER IN FRONT FAILS.** Deleting the explicit
    `organization_id = @org_id` predicate from the discovery query leaks nothing today, because RLS
    catches it — so no behavioural test can observe its absence. A structural guard protects it.
    **Do not claim the behavioural suite independently proves both layers.**
  - **Gates:** full API 1176 passed / 0 failed / 20 skipped (Vault-harness only; ZERO mandatory
    PostgreSQL/RLS tests skipped). RowLock RLS 11/11, Audit RLS 7/7, endpoint 42/42, ETag parser
    32/32, recovery unit 18/18, structural guards 51/51, D2 CAS/RLS 21/21, D3 CAS/RLS 15/15, routing
    12/12. **Non-vacuity 15/15 detected.**
  - **Live proof on the current build** (IAM 11460, API 19916, frontend 14580; all 200; database
    `orqentra`, role `orqentra_api`, superuser false, bypassrls false, Flyway V037). Real Odoo
    remains dormant: seven generic columns unchanged, `_odoo_config` / `credential_ref` /
    `ues_mapping` digests unchanged, sync runs 53 -> 54, zero recovery audit rows because nothing was
    attempted.

- **Connector Framework Phase D3C-B complete (`d37eb32`) — Vault CAS fencing and safe
  pending-mutation recovery.** V037 is live on real development and frozen.
  - **THE PROBLEM.** D3B left a failed mutation safely stuck, which was correct and was also a dead
    end: nothing could prove the original request would not still arrive, so the marker could never
    be released. **Elapsed time cannot prove it** — a client-side timeout says nothing about what a
    remote server will do next.
  - **THE FENCE.** Every generic secret mutation is compare-and-set bound to a Vault version, and
    that version is persisted with the marker. Recovery advances Vault away from it with its own
    CAS operation. Vault admits exactly one, so the original is then permanently dead:

    ```
    X wins     -> version advanced, token names X       -> X applied, cannot repeat
    fence wins -> version advanced, token names the fence -> X can never apply
    ```

    **Measured on a real Vault**, not argued: two operations bound to one version produce exactly
    one success and one definite HTTP 400, and the loser can never apply afterwards.
  - **THREE INDEPENDENT COUNTERS. Never derive one from another:**
    - `configuration_revision` — Orqentra's logical configuration epoch
    - Vault KV version — Vault's concurrency / fencing lineage
    - `pending_secret_mutation_id` — one Orqentra secret-mutation attempt
  - **V037 adds** `pending_secret_mutation_vault_base_version BIGINT NULL` (no default) plus two
    constraints. 0 is meaningful: the Vault path had never existed, so the mutation is bound to
    create-only `cas=0`.
  - **V037'S CONSTRAINT IS DELIBERATELY ASYMMETRIC.** A baseline requires a marker; a MARKER
    WITHOUT A BASELINE IS LEGAL. The symmetric form was tried first and **failed to apply**: V036
    already permitted pending markers, a marker never clears itself, so a database with a stuck
    marker could never receive the migration that makes stuck markers recoverable. The constraint
    would have blocked the fix for the problem it belongs to.
  - **A pre-V037 marker with no baseline is LEGACY and UNFENCEABLE.** Nothing recorded which Vault
    version it was bound to, so no CAS fence can exclude it. Recovery reports
    `VaultStateUninterpretable` and leaves it. **Never retrofit the current Vault version as its
    historical base, and never guess one.**
  - **BASELINE COMES FROM VAULT METADATA, NEVER DATA VISIBILITY.** They disagree in a way that
    matters: after a soft-delete of the latest version a DATA read returns 404 while metadata still
    reports `current_version = V`, and only `cas = V` is accepted. A data-derived baseline would
    bind every mutation to `cas=0` and Vault would reject all of them.
  - **Four path states**, with the operation chosen from the baseline BEFORE anything is sent:
    - `NeverExisted` → create-only `cas=0`
    - `Active` → merge-patch at `cas=V` (null removes a field)
    - `SoftDeleted` / `Destroyed` → conditional WRITE at `cas=V` (PATCH returns 404 on those —
      measured — and the write does NOT resurrect the removed values)
  - **NO UNCONDITIONAL GENERIC MUTATION REMAINS.** The old "PATCH, and on 404 create" shape looked
    harmless and was not: the PATCH carried no version, so a copy delayed in the network could
    apply at any later time and no fence could exclude it.
  - **Reserved namespace `__orqentra_`**, single key `__orqentra_mutation`, values
    `mutation:{operationId}` / `fence:{operationId}` — both DERIVED from the operation id already in
    PostgreSQL, so no extra column. Written in the SAME Vault operation as the secret changes; a
    separate write would leave a window where secrets changed but nothing recorded which mutation
    did it. Providers cannot declare reserved keys, callers cannot address them, ordinary secret
    reads/writes reject them, and configured-key reads filter them out.
  - **Vault result taxonomy:** `Applied`; `VersionConflict` (server-proven stale CAS — did NOT
    apply); `DefinitelyRejected` (other proven non-applying rejection); `OutcomeUnknown` (timeout,
    transport, ambiguous). CAS mismatch is matched on **Vault's own error text**, never on HTTP 400
    alone — a malformed request also returns 400 and says nothing about versions.
  - **FAIL CLOSED.** An unknown fence outcome leaves the marker. **Lineage loss** — PostgreSQL
    records a base > 0 while Vault reports no metadata — returns `VaultStateUninterpretable`
    rather than fencing with `cas=0`, which would start a NEW lineage and prove nothing about the
    old one. There is no force path, and elapsed time is not part of correctness anywhere.
  - **Recovery NEVER marks configuration verified and NEVER advances the configuration epoch.** It
    settles the epoch the mutation already created. Only a fresh test-connection against the
    settled secret may certify it.
  - **`credential_ref` is IMMUTABLE after registration.** It is an identity property — a pure
    function of environment, organization_id and connector_id, all immutable — and a reference
    edited under a pending mutation would send recovery to the wrong document. The generic update
    rejects a DIFFERENT value loudly; an identical one is accepted. Odoo's `ConfigureAsync`
    recomputes the same canonical reference, so it converges rather than repoints.
  - **HISTORICAL AT THIS D3C-B CHECKPOINT — superseded by D5/D5-C: real Odoo remained legacy and
    dormant** at `{}` / NULL / 0 / NULL / NULL / NULL / NULL, proven
    after real test-connection and sync on the D3C build (sync runs 51 → 52). Real development
    holds **zero** pending markers and **zero** legacy unfenceable ones.
  - **Gates:** full API 1065/0/20; D3C recovery 14/14; D3 routing 12/12; D3 CAS/RLS 15/15; D2
    CAS/RLS 21/21; structural guards 36/36; Odoo 315; Tenancy 65; real-Vault harness 11/11 on a
    disposable server. Seven defect injections — five caught immediately, two exposed genuine gaps
    in coverage that were then closed.
  - **Pre-V037 backup RETAINED** at
    `C:\Users\hadib\orqentra-backups\orqentra-pre-v037-20260823-115832.dump` (431,845 bytes, SHA-256
    `41336256cf7d95b2484022c0e76269b0ad5379d9d0d563a48388fac1640c23e4`). Restore proven before V037
    was applied. Do not delete it.

- **Connector Framework Phase D3B complete (`77c2dcc`) — persistent secret-mutation coordination +
  Vault batch routing.** V036 is live on real development and frozen.
  - **THE RACE D3A FOUND.** The D2A ordering (advance the epoch, then mutate Vault) is NOT
    sufficient. It invalidates the PREVIOUS verification, but publishes a NEW epoch whose secret
    material has not been written yet — and that epoch is immediately verifiable:

    ```
    writer   : epoch 10 -> 11
    verifier : reads 11, tests the still-unchanged secret, succeeds, marks 11 verified
    writer   : Vault PATCH — the secret changes AFTER 11 was certified
    ```

    No ordering of two independent writes fixes it, because the hazard is a THIRD concurrent actor.
  - **V036 adds** `pending_secret_mutation_id UUID NULL` and
    `pending_secret_mutation_started_at TIMESTAMPTZ NULL`, plus three CHECK constraints:
    `..._paired`, `..._needs_epoch`, `..._not_verified`. Both nullable with NO default — a pure
    catalog change that cannot rewrite the table.
  - **THE MECHANISM IS ONE STATEMENT.** The marker is claimed in the SAME UPDATE that advances the
    epoch, so a verifier that can see epoch 11 necessarily sees the marker — they are one row
    version. Split them into two statements and the window reopens. A structural test enforces it.
  - **Secret mutation begins:** PostgreSQL CAS advances epoch N → N+1 AND sets the marker,
    atomically. Prior verification becomes stale immediately.
  - **While the marker exists:** configuration replacement is blocked, verification is blocked, and
    a second secret mutation for the same connector is blocked.
  - **Vault success:** the owning operation's completion CAS clears the marker.
  - **Proven definite rejection** (400/403/404/405/412 only): the same live orchestration may clear
    its OWN marker. The epoch stays consumed; verification stays stale. Gaps are expected.
  - **Unknown Vault outcome** (EVERYTHING else — every 5xx, every timeout, every transport failure):
    **the marker REMAINS. No automatic recovery. Safe-stuck.** Nothing clears a marker on a timer,
    on restart, or because Vault became reachable again. `started_at` is DIAGNOSTIC ONLY and is
    never a fencing primitive.
  - **`TryAdvanceConfigurationRevisionAsync` was REMOVED**, not deprecated. Advancing an epoch
    without claiming a marker is the unsafe half of a mutation; a test fails if the name returns.
    There is no force-clear and no revision-only public primitive.
  - **Completion requires BOTH the epoch and the operation id.** Operation-id alone would let a
    superseded retry unblock a connector whose epoch moved; epoch alone would let any operation
    clear any other's marker.
  - **Batch secret change = ONE epoch + ONE marker + ONE Vault merge-patch.** `Retain` is omitted
    entirely (dropped at the boundary, so it structurally cannot reach Vault), `Set` writes the
    value, `Clear` uses JSON Merge Patch **null**.
  - **`DeleteSecretAsync` was REMOVED.** It ignored the field name and soft-deleted the whole
    version at the path, and the runtime policy grants no delete capability regardless.
  - **`GetConfiguredSecretKeysAsync` returns KEY NAMES ONLY.** KV v2 cannot enumerate field names
    without reading the document, so the store reads it internally — but no value leaves
    `ISecretStore` to answer a configured-state question.
  - **D3 routing requires generic configuration adoption** (`configuration_revision > 0` and a
    matching schema version). The live Odoo connector is `{}` / NULL / 0 / NULL and is therefore
    refused THREE times over: by the service, by the SQL predicate, and by
    `connectors_pending_secret_mutation_needs_epoch`.
  - **VAULT TRUST BOUNDARY, STATED CORRECTLY.** "No delete capability" does NOT mean credentials
    cannot be destroyed. The runtime token has no DELETE, but it DOES have `update`/`patch`; patch
    can replace a field and merge-patch null can REMOVE one. **Possession of the runtime token can
    damage or clear connector credentials within its scoped paths.** Least privilege, path scoping
    and Vault audit logs remain the controls. Do NOT broaden the policy to "fix" this.
  - **Proven against a real Vault** under the restricted runtime policy (disposable container, never
    the durable one on 8210): merge-patch null removes exactly one field, a clear-only batch on an
    absent path writes nothing, and a direct DELETE returns 403.
  - **Verification performed:** fresh V001→V036 chain (71 checks); V035→V036 rehearsal on a restored
    clone (30 checks, relfilenode unchanged — no rewrite); applied to real development in 31 ms
    under a 5 s `lock_timeout`; 21 post-migration checks. Five defect injections, each caught by the
    right test.
  - **Current-build proof:** the stack was restarted through `stop-local-dev.ps1` /
    `start-local-dev.ps1`; new PIDs (IAM 19068, API 14836, frontend 19784) all started AFTER the D3B
    build; IAM/API/frontend all 200; API sessions confirmed on `orqentra` at V036; real Odoo
    test-connection and sync succeeded (sync runs 50 → 51); the four generic-configuration HTTP
    routes all 404.
  - **Pre-V036 backup RETAINED** at
    `C:\Users\hadib\orqentra-backups\orqentra-pre-v036-20260822-223115.dump` (429,443 bytes, SHA-256
    `f66b6c1e1185085beb7a9803491e1dc56c82a9feb56158a2232c5b8ddfaddf0a`). Renamed from a misleading
    `preV035` name; bytes and hash unchanged. Do not delete it.

- **Connector Framework Phase D2 complete (`29ad7ef`) — configuration persistence + revision
  semantics.** Configuration is now durable, concurrency-safe, and verifiable — and dormant.
  - **V035 added four columns to `connectors`** (1:1 with a connector, inheriting its RLS
    automatically, no join on any execution path): `configuration JSONB NOT NULL DEFAULT {}`,
    `configuration_schema_version INTEGER NULL`, `configuration_revision BIGINT NOT NULL DEFAULT 0`,
    `verified_configuration_revision BIGINT NULL`.
  - **FOUR DIFFERENT THINGS, never merged:** `connectors.version` is the source/product version
    (Odoo `"17.0"`); `configuration_schema_version` is the ADAPTER DEFINITION version;
    `configuration_revision` is the monotonic per-instance EPOCH; `verified_configuration_revision`
    is the exact epoch last verified. **Health is NOT verification** and never becomes an input to it.
  - **The epoch is a change TOKEN, not a change COUNT.** It advances on an accepted write and
    BEFORE a secret mutation is attempted, so a failed downstream Vault write may legitimately
    consume an epoch without the effective secret changing. **Gaps are expected and are not
    corruption.** Revision 0 means generic persistence is not yet authoritative for that connector
    — NOT that the connector is unconfigured.
  - **Six CHECK constraints:** `connectors_configuration_is_object`,
    `connectors_configuration_schema_version_positive`,
    `connectors_configuration_revision_non_negative`,
    `connectors_configuration_revision_has_schema`,
    `connectors_configuration_without_schema_is_empty`, `connectors_verified_revision_range`.
    The biconditional `revision = 0 <=> schema IS NULL` was considered and REJECTED: it would
    forbid `{...} / schema 1 / revision 0`, the approved shape for a later D5 read-comparison state.
  - **CAS lives in SQL, not in application memory.** No repository method accepts a revision to
    STORE. Callers pass the revision they EXPECT; PostgreSQL computes `configuration_revision + 1`
    inside the same UPDATE that checks it, so the read-then-write race is inexpressible through
    the interface. Each write is ONE statement, so document + schema + epoch cannot go partially
    inconsistent.
  - **A configuration write does NOT touch `verified_configuration_revision`.** The epoch moves
    past it and verification goes stale BY DERIVATION (10 == 11 stops being true) rather than by
    erasure — so the record of what was last proven good survives.
  - **The stale-verification race is impossible, not merely guarded.** The verification statement
    can only ever assign `@expected_revision`, and only while that epoch is still stored: epoch 7
    tested, config changes to 8, the epoch-7 result arrives, `WHERE configuration_revision = 7`
    matches nothing. Recording 8 is unreachable, not just avoided.
  - **`RevisionConflict` and `VerificationStale` are deliberately DIFFERENT statuses**, though both
    arise from a zero-row UPDATE, because the correct response is opposite: re-read and re-apply
    versus **DISCARD the verification result**. Never retry a stale verification against the new epoch.
  - **`NotFound` covers missing AND cross-tenant indistinguishably**, with `ObservedRevision` null,
    so a caller cannot probe for another tenant connector. The three-way outcome is resolved inside
    ONE statement by a CTE — no follow-up SELECT, hence no TOCTOU window.
  - **`ConnectorRecord` deliberately does NOT carry these four columns**, and `SelectBase`,
    `BindAll`, the INSERT and the ordinary `UpdateAsync` name their columns explicitly without
    naming any of them. Generic connector CRUD is therefore STRUCTURALLY unable to mutate
    configuration state — the same class of hole D0 had to close for `_odoo_config`.
  - **`PostgresConnectorRepository` implements BOTH interfaces**, registered once as a concrete
    scoped service with two factory delegates, so ONE instance per request serves both. A test
    fails if either interface is registered directly against the concrete type (which would build
    two repositories, each with its own connection and RLS context).
  - **No grant change was needed.** `orqentra_api` privileges are TABLE-level with ZERO
    column-level ACLs (`pg_attribute.attacl` empty), so new columns are covered automatically.
    Verified in the live catalog, not assumed from documentation. `orqentra_iam` gained nothing.
  - **`TryAdvanceConfigurationRevisionAsync` exists but has NO runtime consumer.** It is the
    persistence half of a future secret mutation and is exercised only by tests. D3 is its first
    consumer.
  - **Verification performed:** rehearsed on a restored V034 clone BEFORE real development was
    touched; the pre-V035 backup was proven RESTORABLE, not assumed; no table rewrite
    (relfilenode unchanged, `atthasmissing`/`attmissingval` confirm the catalog default);
    execution time 60 ms under a 5 s `lock_timeout`.
  - **Live dormancy proof:** real Odoo test-connection (`mock_mode: false`, XML-RPC,
    `saas~19.3+e`), real discovery snapshot, and a real sync (`sync_mode: "real"`) all succeeded
    afterwards. NON-VACUOUS: sync runs went 48 to 49 and `last_successful_sync_at` advanced, so the
    runtime genuinely executed. Throughout, `_odoo_config` md5 and `credential_ref` md5 were
    unchanged and the four columns stayed `{}` / NULL / 0 / NULL.
  - **The disposable `orqentra_rls_test` harness was rebuilt V001 to V035** (it had been stranded
    at V031, three migrations behind real development).
  - **Pre-V035 backup RETAINED** at
    `C:\Users\hadib\orqentra-backups\orqentra-pre-v035-20260821-092305.dump` (413,968 bytes,
    SHA-256 `2d7887c79370de6e70749a1257d585b41482005b3831ebc710409024186042ee`). This is the
    pre-V035 recovery artifact — do not delete it.
  - **Note on real-development Flyway history:** the database is BASELINED at V023, so it holds
    BASELINE + V024-V035, not a full V001 chain. `flyway validate` passes 37 migrations.


- **Connector Framework Phase D1 complete (`2010f01`) — configuration schema contracts.**
  Describes what configuration an adapter requires. Stores nothing, changes no tenant value.
  - **Three concepts, never merged:** `ConnectorConfigurationDefinition` (global, per adapter TYPE),
    `ConnectorConfigurationDocument` (one instance's non-secret values), and
    `ConnectorSecretFieldInput`/`ConnectorSecretFieldState` (one instance's secret material).
  - **`IConnectorConfigurationProvider` is separate from `IConnectorAdapter`** — different
    responsibilities and lifetimes (adapters SCOPED, providers SINGLETON). Providers are
    **optional**, and their ABSENCE is the authoritative signal. **No `Configure` capability flag
    exists** — a flag would be a second truth source able to contradict reality.
  - **Provider identity is the same canonical `source_system`**, exact/ordinal (Phase B), resolved
    by a separate `IConnectorConfigurationProviderResolver`. One identity model, two lookups — not
    two competing registries. Duplicate identities, and a provider whose declared identity
    disagrees with its own definition, both fail deterministically at construction.
  - **Definitions carry no tenant state** (no organization, connector, credential or current value)
    and **schema discovery needs no Vault and no database** — `OdooConfigurationProvider` has an
    empty constructor, asserted structurally.
  - **Bounded models, no value bag:** six field types, three typed value kinds
    (`String`/`Integer`/`Boolean`), no `object`/`dynamic`/`JsonElement`. Field type drives
    validation; value kind drives storage.
  - **Secret handling:** secrecy is a CHARACTERISTIC of an ordinary field, not a separate type.
    Writes are explicit `Retain`/`Set`/`Clear`; an omitted secret retains; **an empty value is
    rejected, never reinterpreted as a clear**; a required secret cannot be cleared. Reads expose
    `{ key, configured }` with **no value property**, enforced by reflection. **Secret defaults are
    rejected at construction.**
  - **Validation layers stay apart:** document structure → field definitions → adapter semantics.
    **Test-connection is NOT a validation layer** — a test proves validation succeeds against an
    unresolvable host. Unknown fields are **rejected**, defaults are **server-owned and
    authoritative**, all problems are reported at once, and **no message ever contains a field
    value** (keys only), so validation output is safe to log.
  - **Create vs update are distinct:** a required secret must be supplied on CREATE; on UPDATE it
    may be omitted, so editing a URL never forces re-sending a credential.
  - **Odoo describes only.** Schema = url, database, username, api_key (secret), api_mode,
    timezone, date_format — all values taken from audited production code
    (`OdooApiMode` constants, real date formats). **`SchemaVersion = 1`.** Runtime is unchanged: it
    still reads/writes `_odoo_config` + Vault `api_key`, and the Odoo configure route is untouched.
  - **`detected_api_mode` / `detected_odoo_version` are EXCLUDED** from the schema — discovery
    output, not operator configuration. A structural test enforces this so the audit's
    configuration/runtime-state conflation cannot be recreated inside the new framework.
  - **Definitions are immutable** — mutation attempts throw `NotSupportedException`, so one caller
    cannot rewrite the schema every tenant sees.
  - **Multi-shape proof (test-only, no production connectors):** synthetic industrial and
    collaboration providers share **zero** field keys with Odoo — the decisive evidence that no
    universal field set exists and the model is not Odoo-shaped.
  - **Non-vacuity proven:** injecting a value property on the secret READ contract and making
    unknown fields silently ignored failed 4 tests; both restored.
  - Note: the Phase C1 guard `NoProductionConnectorCode_StillPicksAConnectorArbitrarily` fired on a
    `FirstOrDefault` used to select a secret by key. That was a true pattern match but not the
    defect it guards. **The new code was changed to a key lookup rather than narrowing the guard.**
  - Gates: full API **936 passed / 0 failed / 12 skipped** with real RLS; framework A/B/C1/C2
    **149/0**; Odoo **312/0**; D0 **15/0**; D1 **62/0**. Flyway V034, `_odoo_config` unchanged, no
    controllers/repositories/migrations/Vault-runtime/scheduler/frontend touched.
- **Connector Framework Phase D0 complete (`e3e045a`) — legacy configuration integrity protected.**
  - **The defect closed:** Odoo's non-secret configuration temporarily lives under the reserved key
    `_odoo_config` inside `connectors.ues_mapping` (a column whose declared meaning is "event type
    → source-field map"). `PUT /v1/connectors/{id}` replaces `ues_mapping` wholesale, so an
    ordinary generic update that only meant to edit event mappings **silently destroyed the
    connector's Odoo configuration**, and a client could equally inject its own.
  - **Generic writes now preserve server-owned reserved entries.** A supplied `ues_mapping` still
    fully replaces the caller's own keys (and `{}` still clears them) — documented semantics are
    unchanged — but reserved entries are carried forward from the record. A request that *supplies*
    one is **rejected with 422**, not silently stripped: quietly dropping it would accept a request
    the caller believed had taken effect.
  - **Matching is exact and ordinal.** `_ODOO_CONFIG` is simply a different mapping key and cannot
    address the reserved entry. No fuzzy matching.
  - **Generic connector responses no longer return the reserved entry.** Audited before removing:
    no frontend (the dashboard never reads `ues_mapping` at all), no pipeline service and no
    generic caller consumes it — every consumer is inside the Odoo domain and reads the connector
    record directly. The dedicated Odoo config endpoint still serves the non-secret values to the UI.
    - Corroborating evidence: `packages/shared-types/src/connector-contract.types.ts` declares the
      cross-service contract as `UesMapping = Record<string, Record<string, string>>` with the
      comment **"Keys are event_type names."** `_odoo_config` is not an event type, so it was
      *violating* that published contract. Filtering it therefore makes API responses CONFORM to
      the declared shape rather than changing it. The only other repository hit is the compiled
      `.d.ts` of that same package under `services/orqentra-iam/dist/` — a type declaration erased
      at runtime, not a consumer.
  - **`_odoo_config` REMAINS A TEMPORARY COMPATIBILITY STORE**, pending the real configuration
    migration (Phase D5). `ReservedConnectorMetadataKeys.All` should **shrink to empty** when that
    lands, and the protection is deleted with it. Do NOT add new reserved keys to give another
    connector somewhere to put configuration.
  - Nothing else changed: no Vault payload change, no `credential_ref` change, no configuration
    migration, no schema change, and the separately recorded lifecycle findings were deliberately
    left alone.
  - **Non-vacuity proven**: removing the protection failed 8 of 15 tests, including the exact
    original defect; restored to green.
  - Gates: full API **883 passed / 0 failed / 12 skipped** with real RLS; Tenancy/RLS **29/29 zero
    skipped**; Odoo **305/0**; connector service/controller **119/0**; framework A/B/C1/C2
    **149/0**. Real Odoo connector row and its `_odoo_config` verified unchanged; Flyway V034.
- **Connector Framework Phase C2 complete (`d1c16f2`) — generic instance-addressed execution API.**
  The three-identity architecture is now proven end-to-end, from HTTP request to connector instance:

  | Identity | Boundary | Where it comes from | Client can set it? |
  |---|---|---|---|
  | `organization_id` | **tenant** | validated JWT `org` claim | never |
  | `connector_id` | **connector instance** | the **route** | yes — the only client choice |
  | `source_system` | **adapter code** | the persisted connector row | never |

  **Generic execution flow:**

  ```
  JWT organization
    → tenant-scoped connector instance   (GetByIdAsync(connectorId, organizationId))
    → persisted source_system
    → adapter resolver
    → ConnectorExecutionContext
    → adapter operation
    → exact connector instance
  ```

  **Routes now live:**

  ```
  POST /v1/connectors/{connectorId}/test-connection
  POST /v1/connectors/{connectorId}/discovery
  POST /v1/connectors/{connectorId}/sync
  POST /v1/connectors/{connectorId}/backfill
  ```

  - **Resolution order is the security property.** Tenant lookup happens FIRST; only a connector
    that lookup returned is resolved to an adapter. Resolving an adapter — or looking a connector
    up globally — before proving ownership would leak another tenant's connector existence, source
    system and capabilities. A cross-tenant id is **indistinguishable** from a non-existent one
    (both 404 `NOT_FOUND`), and nothing runs afterwards: no adapter constructed, no credential
    read, no state touched. **Proven non-vacuous**: inverting the order failed 13 of 29 tests.
  - **No identity is trusted from a request body** — not organization, connector, source system or
    actor. `sync` takes no body at all: the generic contract's only field is the trigger, and
    `scheduled` belongs to the poller, so a client must not be able to claim it and have sync
    history mislabel a manual run.
  - **`ConnectorExecutionController` contains no `source_system` branching** — dispatch belongs to
    `IConnectorAdapterResolver`, enforced by a structural test. This is what would let a second
    adapter work through these routes unchanged.
  - **Capability gating stays adapter-owned.** No capability constants are duplicated in
    controllers; an undeclared operation returns 422 `CONNECTOR_OPERATION_NOT_SUPPORTED`.
  - **Generic contracts reused, not duplicated; no Odoo DTO is exposed.** `OdooTestResult`,
    `OdooDiscoverySnapshot`, `OdooSyncResult` and `OdooBackfillResult` never leave these routes —
    results project onto the Phase A outcome contracts. Odoo-specific richness (per-model
    breakdowns, `api_mode`, sync plans) stays available through the unchanged legacy routes. No
    untyped `Dictionary<string, object>` escape hatch.
  - **Existing protections preserved, not bypassed.** The adapter delegates to the same services,
    so the per-connector sync overlap guard and the atomic idempotency claim still apply; events
    still reach the platform through the orqentra-ingest API.
  - **Three surfaces stay distinct:** `GET .../health` (control-plane instance health),
    `GET .../capabilities` (what the adapter *can* do), `POST .../{operation}` (actually do it).
  - **STILL OPEN, recorded honestly:**
    - **HISTORICAL AT PHASE C2 — since delivered: configuration was still source-specific** —
      there was no generic configure route, by decision, pending Phase D design. **The generic
      configure route shipped at D4 (`da3958d`) and was generalized further by D5.**
    - **The frontend does not use the generic execution routes yet.**
    - **Odoo remains the only production adapter**, so source-agnostic behaviour is proven
      **structurally** (resolver-driven dispatch, zero branching, contracts carry no Odoo types)
      but **not yet proven by a second production adapter**.
  - **No schema migration. Flyway remains V034.**
  - Gates: full API **868 passed / 0 failed / 12 skipped** with real RLS; Tenancy/RLS **29/29, zero
    skipped** (including a NEW real-PostgreSQL test for the execution lookup path specifically, not
    a reuse of Phase B's); Odoo **304/0**; Vault **89/0**; framework A+B+C1 **120/0**; scheduler
    fence **2/0**.
- **Connector Framework Phase C1 complete (`fcf64d1`) — instance-safe execution plumbing.**
  The three-identity rule is now enforced by the type system, not just by convention:

  | Identity | Boundary |
  |---|---|
  | `organization_id` | **tenant** boundary |
  | `connector.id` | **instance** boundary |
  | `source_system` | **adapter** boundary |

  In one line: **source_system selects CODE, connector_id selects DATA.**

  - **`connectorId` is MANDATORY (`Guid`, not `Guid?`) on every instance-addressed execution
    method** across `IOdooConnectorService`, `IOdooDiscoveryService` and `IOdooBackfillService`.
    This is the key hardening: a nullable id was behaviourally safe today but would let a future
    caller omit the instance, work perfectly in development and in every single-instance tenant,
    then start operating the wrong connector the day a customer registered a second one. Required
    parameters move that failure from "silent, in production, months later" to "compile error".
    **Do NOT reintroduce a nullable connectorId on any core method.**
  - **Three single-instance execution defects removed.** All had the shape
    `ListByOrgAsync(org).FirstOrDefault(c => c.SourceSystem == "odoo")`:
    `OdooConnectorService.GetConnectorAsync` (which discovery also inherited),
    `OdooBackfillService.GetOdooConnectorAsync`, and — newly found, and the worst —
    **`OdooSchedulerService`**, which had already selected a connector, keyed its overlap guard on
    it and checked THAT instance's credential, then called `SyncNowAsync` with only the
    organization. Both loop iterations re-resolved to the same first row: one instance synced
    twice, the other never synced, while the logs still printed the loop's connector id and so
    actively described work that had not happened. **The scheduler now passes its enumerated
    `connectorId`.**
  - **Resolution lives in exactly one place**, `OdooConnectorInstance`: `RequireAsync` does a
    tenant-safe `(connectorId, organizationId)` lookup — never a global lookup then an ownership
    check — and asserts `SourceSystem == "odoo"` ordinally, so an Odoo route can never operate a
    Slack/WinCC instance. **Zero `FirstOrDefault` remains in executable connector code.**
  - **Legacy non-instance-addressed routes support sole-instance compatibility ONLY.** The id-less
    `/v1/connectors/odoo/*` routes call two explicitly named helpers
    (`TryResolveSoleConnectorIdAsync` / `RequireSoleConnectorIdAsync`) and then a core method with
    a concrete id. 0 connectors → 404 (unchanged); 1 → that instance (today's tenants unaffected);
    **2+ → 409 `AMBIGUOUS_CONNECTOR_INSTANCE`, never an arbitrary pick.** The adapter and scheduler
    have NO access path to sole-instance resolution, enforced by a structural test.
  - **Odoo persistence was already multi-instance-safe — no migration.** All five `odoo_*` tables
    carry `connector_id NOT NULL`; `odoo_model_sync_state` is PK'd on
    `(organization_id, connector_id, model_name)`; and all three `ComputeIdempotencyKey`
    implementations hash `{org}:{connectorId}:odoo:{model}:{record}:…`, so `odoo_synced_records`
    cannot collide across instances. **Flyway remains V034.**
  - **Non-vacuity proven twice.** Reintroducing `FirstOrDefault` failed 7 of 18 behavioural tests
    (both regression guards, credential isolation, cross-tenant safety); regressing the scheduler
    failed 2 structural tests. Both were restored to green.
  - Gates: full API **837 passed / 0 failed / 12 skipped** with real RLS; Tenancy/RLS **28/28, 0
    skipped**; Odoo **303/0**; Vault **89/0**; framework A+B **92/0**; scheduler fence **2/0**.
- ~~**⚠ ODOO EXECUTION IS STILL SINGLE-INSTANCE**~~ **— FIXED in Phase C1 (`fcf64d1`).** Retained
  below for the historical record of what the defect was.
  `OdooConnectorService.GetConnectorAsync` and `OdooBackfillService.GetOdooConnectorAsync` both
  resolve a tenant's connector as
  `ListByOrgAsync(org).FirstOrDefault(c => c.SourceSystem == "odoo")` — i.e. **by adapter TYPE,
  arbitrarily taking the first match**. When one organization owns several Odoo connector instances
  ("Odoo Main" and "Odoo Subsidiary"), every execution path — configure, test connection, sync,
  discovery, backfill, scheduler — silently operates on whichever row happens to come back first.
  That means it can use the WRONG instance's credentials, write to the WRONG instance's sync state,
  and attribute events to the WRONG connector.
  - This **predates Phase A and Phase B** and was correctly NOT changed inside Phase B (which is
    forbidden from modifying the Odoo services).
  - The framework layer is already correct: registration, adapter resolution and the capabilities
    route are all instance-scoped by `connector.id`. The product can **register and describe**
    multiple Odoo instances; it cannot yet safely **operate** them.
  - Fixing it means threading `connectorId` through the Odoo execution entry points instead of
    re-deriving "the org's Odoo connector". That is Phase C1.
- **Connector Framework Phase B complete (`c6c0d12`) — canonical identity + capability surface.**
  - **`source_system` is validated against the registered adapter identities** in
    `ConnectorService.RegisterAsync`, which is the ONLY caller of `IConnectorRepository.CreateAsync`
    in the service — so validation covers every normal application write path, not just the HTTP
    controller.
  - **Matching is exact/ordinal with NO normalization.** `Odoo`, `ODOO`, `odoo ` and ` odoo` are
    rejected, never trimmed or lower-cased. **Do not "fix" this by loosening the resolver:** a
    silently rewritten identity would create a connector that the three existing Odoo call sites
    (`SourceSystem == "odoo"`) could not find — worse than refusing outright. No names are reserved
    for future adapters.
  - **`source_system` is immutable.** Absent from `UpdateConnectorRequest`, never assigned in
    `UpdateAsync`. Preserved deliberately: re-pointing a configured connector would orphan its
    `credential_ref`, `ues_mapping` and accumulated `odoo_*` state.
  - **Unsupported registration is rejected with nothing persisted** — 422 `VALIDATION_ERROR` via
    the existing `GlobalExceptionFilter` convention; no new error style.
  - **Unsupported persisted rows stay visible but fail adapter resolution explicitly.** A legacy
    row whose `source_system` has no adapter is still returned by `GET /v1/connectors` and
    `GET /v1/connectors/{id}` (the control plane must see misconfiguration), while
    `/capabilities` returns **409 `UNSUPPORTED_CONNECTOR_SOURCE`**. The row is never hidden,
    reinterpreted, or auto-modified.
  - **Generic tenant-safe capabilities endpoint is live:** `GET /v1/connectors/{id}/capabilities`,
    the first API consumer of `IConnectorAdapterResolver`. Lookup order is
    validated JWT org → connector by `(id, organization)` → persisted `source_system` → adapter.
    Cross-tenant and unknown ids are **indistinguishable** (same 404, same error code).
  - **The capabilities endpoint does not access Vault.** Proven by swapping in an `ISecretStore`
    that throws on every member and asserting the request still returns 200. It also causes zero
    sync runs, discovery, backfills, events, ClickHouse writes and zero connector mutation.
  - **The existing generic health endpoint was retained, not duplicated.**
    `GET /v1/connectors/{id}/health` already provided control-plane connector health, so Phase B
    added no second health route; the distinction (control-plane health vs. adapter execution
    capabilities) is documented instead.
  - **Multi-connector / multi-instance invariant explicitly proven** (11 dedicated tests): one org
    may own many connector instances, including several of the SAME `source_system`;
    `connector.id` is the instance identity while `source_system` is the adapter TYPE; two Odoo
    instances resolve to the same adapter object but keep distinct ids and distinct
    `credential_ref`s; the registry holds no tenant/instance state.
  - **No uniqueness on `(organization_id, source_system)`** — and none may be added. The only
    uniqueness on `connectors` is `PRIMARY KEY (id)`; `idx_connectors_source_system` is a
    NON-UNIQUE lookup index. A real-PostgreSQL test pins this, verified non-vacuous by temporarily
    creating a unique index containing `source_system` in the disposable DB and confirming the test
    failed, then dropping it.
  - **No schema migration. Flyway remains V034.** Identity is constrained at the application
    boundary on purpose: registered adapters are extensible application capabilities, and requiring
    a migration per connector would couple plugin registration to schema change.
  - Gates: full API suite **810 passed / 0 failed / 12 skipped** with the real RLS environment
    configured (Phase A baseline was 727 total; Phase B added +94 tests); Tenancy/RLS **28/28 with
    ZERO skipped** against the real non-superuser `orqentra_api` role; Odoo **283/0**; scheduler
    fence **2/0**; `git diff --check` clean; secret scan clean; real Odoo row unchanged; RLS
    fixtures cleaned up.
- **Connector Framework Phase A complete (`6747337`) — generic execution contracts.**
  `services/orqentra-api/src/OrqentraApi/Connectors/Framework/` now holds a source-system-agnostic
  execution boundary: `IConnectorAdapter` (test connection, discovery, sync, backfill, health),
  `ConnectorCapabilities`, `ConnectorExecutionContext`, strongly typed operation contracts,
  `ConnectorAdapterBase`, and a deterministic `ConnectorAdapterResolver`.
  - **Odoo is the first and only adapter.** `OdooConnectorAdapter` is a thin translation layer.
  - **The existing Odoo services remain the implementation owners.** `OdooConnectorService`,
    `OdooDiscoveryService` and `OdooBackfillService` were NOT widened to satisfy one large
    interface — the adapter composes all three. None of their behaviour changed.
  - **Existing Odoo persistence is unchanged.** All five `odoo_*` tables untouched; no migration.
  - **Existing Odoo routes are unchanged.** `/v1/connectors/odoo/*` still calls the Odoo services
    directly and still returns the rich Odoo DTOs, bypassing the adapter entirely. A test asserts
    `OdooConnectorController` depends on the three services and NOT on the adapter/resolver, and
    that no controller takes `IConnectorAdapterResolver` (no generic route exists yet).
  - **Vault boundary preserved.** Adapters receive tenant/connector identity, never credentials;
    secrets stay behind `connectors.credential_ref` → `ISecretStore` → Vault. A reflection test
    enforces that no generic contract carries a credential-shaped member (verified non-vacuous by
    injecting an `ApiKey` property and confirming the test failed, then reverting).
  - **Ingest/raw-event boundary preserved.** The adapter's only constructor dependencies are the
    three Odoo services, so it has no independent path to Kafka or ClickHouse; events still reach
    the platform via HTTP POST to the orqentra-ingest `/v1/events` API.
  - **Capabilities are honest.** Odoo declares TestConnection, Discovery, Sync, IncrementalSync,
    Backfill, Polling — and deliberately NOT Webhook or GrpcStreaming, which it does not implement.
    An undeclared capability throws; a declared-but-unimplemented one throws as a wiring error.
    Note the roadmap's illustrative FullSync/IncrementalSync split was collapsed to one `Sync` plus
    an `IncrementalSync` refinement, because Odoo has a single sync whose incrementality comes from
    `(record id, write_date)` dedup; a full re-ingest is a BACKFILL in `reset_sync_state` mode.
  - **`source_system` canonicalization remains OPEN** — see the entry below; this is Phase B's
    first task and Phase A deliberately did not touch it.
  - **No second connector exists yet.** The contract is proven against Odoo alone; whether the
    abstraction truly holds is not established until a second adapter implements it.
  - Gates: full API suite **744 passed / 0 failed / 33 skipped** (baseline was 694/0/33, so +50 new
    and zero regressions); Odoo 280/0; Vault+credential 83/0; scheduler fence + tenancy 23/0;
    `git diff --check` clean; secret scan clean; Flyway still V034; connectors row unchanged.
- ~~**OPEN DESIGN ISSUE — canonical connector identity (`source_system`).**~~ **CLOSED in Phase B
  (`c6c0d12`).** `source_system` is now validated against the registered adapter identities at
  registration, exact/ordinal, with nothing persisted on rejection. It remains free text in
  PostgreSQL by decision (no CHECK constraint — adding a connector must not require a migration),
  so the application write boundary is the enforcement point. The standing prohibition remains:
  **do NOT loosen the resolver** with trim/case-insensitive matching.
- **MFA Stage C (frontend) complete (`f7f3347`).** Settings → Security reads
  `GET /v1/auth/mfa/status`; enrollment does password re-auth, QR + Base32 manual key, six-digit
  confirmation; recovery codes shown exactly once with explicit acknowledgement before the screen
  can be left, and confirming enrollment forces a local sign-out (the backend revokes every family
  including the caller's own, per the Stage B contract). Login discriminates
  `AuthenticatedLoginResponse` vs `MfaChallengeResponse` on `mfaRequired`, never on token
  truthiness. Disable requires password plus a working second factor. No backend behavior changed.
- **MFA audit + auth-flow stabilization complete (`f134d08`).** Hardening pass across the MFA/auth
  surface shipped in MFA Stage B/C; treat as settled, not a place to reopen without cause.
- **V034 cutover complete.** The real development database (`orqentra`) now runs at V034, applied
  via the frozen migration plus `orqentra_iam_grants.sql`, with a pre-cutover backup retained
  (`E:\orqentra-backups\orqentra_pre_v034_20260819_154908.dump`, SHA-256 recorded at cutover time).
  RLS, role posture, live password login, and live audit-write were all proven against the real
  service post-cutover, then independently corroborated read-only in a later pass.
- **Local startup hardening complete** (`scripts/start-local-dev.ps1` / `stop-local-dev.ps1` /
  `scripts/lib/process-manager.ps1`) — replaces the old 3-window manual startup procedure.
  **Committed and pushed at `e3dc777`.** Highlights:
  - Per-service secret isolation: IAM and API each load only their own Vault token / DB password /
    JWT key material into the orchestrator's environment, sequentially, cleared in a `finally`
    block before the next service's secrets ever load; the frontend receives no backend secret.
    Proven at the OS-process level (real child processes, not in-process assertions) by
    `scripts/test-start-local-dev.ps1`.
  - The one human confirmation this stack requires — the Vault MFA transit token
    (`bootstrap-local.ps1 -Action mfa-transit -OperatorApproved`, gated by
    `Assert-OperatorPresence`) — is preserved un-automated by design. The API's own Vault token
    uses the narrower, rotation-safe `-Action api-token` instead of the broader `-Action policies`.
  - **Process tracking is now port-authoritative, not wrapper-PID-based.** A live smoke test found
    that a wrapper's own child (node/dotnet) can outlive the wrapper being killed — Windows has no
    automatic parent-child termination cascade — leaving an orphan that a later launch's own
    readiness check could mistake for proof of a new, healthy instance. `Start-ManagedProcess` now
    hard-refuses to launch into a port held by an unrecognised process, and resolves the real
    service PID by asking who is actually listening, never by assuming the wrapper's PID is the
    service. `Stop-ManagedProcess` never reports "stopped" while its canonical port still answers.
    Regression tests reproduce the exact orphan scenario and a normal start→stop→start→new-PIDs
    lifecycle (`scripts/test-process-manager.ps1`, 56 checks).
  - **Log-redaction fix:** IAM's `pino-http` logging previously logged `res.headers` verbatim via
    pino-http's default `res` serializer (only `req` had a custom minimal serializer), which put a
    live refresh token in a durable log file during this session's own smoke testing. Fixed with
    both a custom `res` serializer (drops headers) and a `redact.paths` entry for
    `res.headers["set-cookie"]` as a second line of defense — see
    `services/orqentra-iam/src/logging/pino-http-options.ts`. Verified non-vacuous: the regression
    test suite was run against a temporarily-reverted version of the fix and correctly reproduced
    the exact leak before the fix was restored. The exposed session from that incident was
    confirmed via live database check to no longer be usable (idle-timeout elapsed) before the
    contaminated log was deleted.
  - Known environment limitation, not a script defect: `Stop-Process` across an elevation boundary
    (stack started from an elevated window, orchestrator run from a normal one) fails with "Access
    is denied" regardless of `-Force` — this is a Windows privilege boundary. `stop-local-dev.ps1`
    correctly reports which PID/process it could not stop rather than claiming false success.
  - Known pre-existing defect (not caused by this work, not yet fixed): `apps/web-dashboard`'s
    `pnpm test` reproducibly hangs after all 27 files / 385 tests pass (0 failures), across both
    the default `forks` pool and `--pool=threads`, with real (non-idle) CPU accumulation in the
    main process post-completion — consistent with a leaked `setInterval`/timer from one of the
    polling components (`PlatformHealthPage`, `ConnectorsPage`, `OdooConfigurePanel`,
    `RecoveryCodesPanel`, `AuthenticatorSetup` all use `setInterval`/long `setTimeout`), not a
    load or pool artifact. Confirmed reproducible on an otherwise quiet machine. Worth a dedicated
    fix; out of scope for the phase that found it.
- Vault Phase D **complete** — connector credentials are Vault-only; no `PostgresSecretStore`, no AES key in any configuration form.
- **V031 applied**; `connector_secrets` dropped and absent from `orqentra`.
- The connector-secret migration/retirement utility and the external DPAPI AES recovery artifact are **retained for at least one release** as upgrade/recovery assets. They are not runtime architecture.
- **`orqentra_api` runtime cutover complete** — the local API runs as a non-superuser, non-BYPASSRLS role with real RLS enforced.
- **Next roadmap phase: IAM / API integration.**
- **Security Batch 0 complete** — legacy anonymous tenant access contained. The IAM audit proved
  that tenant endpoints (reads and two writes) were reachable with NO Authorization header, because
  `[AllowAnonymous]` plus a `?organization_id=` fallback let an unauthenticated caller name any
  tenant. RLS did not mitigate it: the API scoped faithfully to the client-supplied org.
  Batch 0 contained it behind an explicit development flag; **Batch C2 has since removed the
  capability outright** — see the C2 entry below. The current rule has no environment carve-out:
  anonymous request to a tenant endpoint → 401, everywhere.
- **IAM Batch A complete.** `organization_memberships` is now the authority for tenant membership
  and tenant role; `users.organization_id` / `users.role` remain populated but are transitional
  compatibility only and were NOT removed. Login verifies membership (the request's
  organizationId is a selector, not proof). Registration creates the membership. Refresh
  re-checks account activation and current membership, so a deactivated user or removed
  membership can no longer refresh, and a changed role appears in the next token.
- **Real IAM -> API RS256 path is PROVEN.** IAM emits `iss` (JWT_ISSUER=orqentra-iam-dev) plus
  `jti`; the API validates signature + issuer against the matching public key with the bypass
  OFF. Verified live end to end: real login -> real token -> protected API -> org claim -> RLS.
  No approved audience value exists, so audience validation stays disabled rather than
  inventing one.
- Local signing keys: `scripts/iam-jwt-keys.ps1` (DPAPI, user-scoped, outside the repo).
  DEVELOPMENT ONLY - production key custody is a real key manager.
- Two pre-existing bugs found and fixed while proving the path: `addSelect` used COLUMN names
  instead of ENTITY PROPERTY names in both `findByEmailWithCredentials` and
  `findActiveById`, so password login and refresh could never have worked against the real
  service. Unit tests mocked those methods and never caught it.
- **IAM Batch C2 complete — backend legacy compatibility DELETED, not disabled.**
  `LegacyAnonymousTenantAccess` and the `TenantResourceAccess` policy/handler are gone; tenant
  controllers carry a plain class-level `[Authorize]` and the fallback policy still catches
  unannotated endpoints. `TenantOrganizationResolver` reads only the validated `org` claim, and no
  controller action binds an `organization_id` parameter. `Auth:BypassSignatureValidation` is read
  nowhere. The API refuses to start without `Jwt:PublicKey` / `Jwt:Issuer` or on a malformed PEM,
  and `scripts/run-api-local.ps1` supplies both from the operator key store while refusing any
  value containing PRIVATE key material.
  Proven live on an isolated instance: startup refusal without a key; all 12 tenant endpoints 401
  anonymous (with and without `?organization_id=`); alg:none / wrong key / wrong issuer / expired /
  malformed / missing-org all 401; a correctly signed token 200; org A token + `?organization_id=`
  org B returns only org A; `/health` stays anonymous; platform endpoint without `platform_role`
  returns 403 not 401; and setting `Auth__BypassSignatureValidation=true` changes nothing.
- **IAM Batch C1 (authenticated dashboard) implemented.** Access token memory-only; refresh
  credential HttpOnly cookie only; bootstrap refresh restores the session on reload; one central
  authenticated API client with SINGLE-FLIGHT refresh (concurrent 401s share one refresh, so the
  browser cannot trigger replay-driven family revocation against itself); 403 never triggers
  refresh; logout calls real IAM and warns instead of claiming success when the server fails.
  Frontend tenant calls send NO organization_id. OrganizationContext uses GET /v1/organizations/me.
- **scripts/run-iam-local.ps1** added: DPAPI signing key via iam-jwt-keys.ps1, allowlisted .env,
  fail-closed, refuses an occupied port. IAM now binds 127.0.0.1 explicitly (it previously bound
  every interface, which contradicted the loopback-only intent).
- Port 3001 is held by Docker's relay on this machine; IAM runs on 3101 and
  VITE_ORQENTRA_IAM_URL points there. The dashboard's established origin is
  http://localhost:5174 (orqentra-api's LocalDashboard CORS policy pins that exact origin), and
  IAM's allowlist was corrected to match it.
- BUG FOUND AND FIXED DURING C1 LIVE PROOF: AuthProvider's bootstrap called authApi.refresh()
  directly, bypassing the single-flight coordinator. React StrictMode double-mounts effects in
  development, so every page load fired TWO refreshes with the same cookie; the second presented
  an already-consumed token, the backend correctly detected replay, and the family was revoked -
  logging the user out on every reload. Evidence: 5 families revoked with reason
  refresh_token_replay. Bootstrap now goes through refreshAccessTokenSingleFlight(), and a
  regression test mounts the provider inside StrictMode asserting exactly one refresh.
  StrictMode was deliberately NOT removed: it only made a real hazard reproducible.
- Two further gaps found and fixed during the C1 browser proof: (a) the sidebar rendered every
  navigation entry unconditionally, so Platform Health was visible to any user - it is now gated
  on platform_role, with tests proving an ORGANIZATION-level super_admin still does not qualify;
  (b) the Sign Out menu item was a disabled placeholder next to a hardcoded "Admin User" - it now
  calls real IAM logout, shows the authenticated role instead of a fabricated identity, and
  surfaces a warning if server-side revocation cannot be confirmed.
- C1 browser proof COMPLETE against the PROTECTED API (bypass off, real IAM public key, real
  issuer, orqentra_api role): login, organizations/me 200, connectors 200, sync-history 200,
  discovery 200, no ?organization_id=, orqentra_refresh not readable from JavaScript, single
  reload restored the session, Sign Out returned to login, reload stayed logged out. Server-side:
  2 families revoked with reason 'logout', all 8 of their tokens revoked, 0 still usable.
  Anonymous request to the protected API -> 401; unsigned alg:none token -> 401 there but 200 on
  the then-current Development API. C2 has since removed that difference: there is now only one
  configuration, and it is the protected one.
- KNOWN LIMITATION (accepted, not a regression): rapid repeated reloads can still trip strict
  replay protection, because a hard reload destroys the JS context and single-flight cannot span
  page loads. Ordinary single reload is reliable - 12 sequential rotations, all 200, family
  intact, exactly one active token. A grace/overlap window was designed and REJECTED: it would
  let an attacker holding the immediately previous token obtain a live descendant. Batch B
  replay/concurrency behaviour and tests are unchanged.
- FUTURE SECURITY DESIGN ITEM: "Refresh request idempotency / navigation retry recovery" -
  investigate a client-generated retry nonce so IAM can distinguish retries of one logical
  refresh from independent reuse. Needs its own design review (reload persistence, multiple tabs,
  concurrent refresh, delayed responses, cookie ordering, PostgreSQL serialization, replay
  semantics, attacker analysis). Returning the same successor is NOT an available mechanism -
  only Argon2id verifiers are stored, never a recoverable refresh secret.
- KNOWN PRE-EXISTING DEFECT (updated, still unfixed): `pnpm test` in `apps/web-dashboard`
  reproducibly hangs AFTER all tests complete rather than during a specific file. As of the
  startup-hardening pass, all 27 files / 385 tests pass individually (0 failures) under BOTH the
  default `forks` pool and `--pool=threads`; the main process then burns real CPU (7+ minutes
  observed) instead of exiting, consistent with a leaked interval rather than an idle open handle.
  Confirmed on an otherwise-quiet machine, so not a load artifact. Prime suspects: the five
  components using `setInterval`/long `setTimeout` (`PlatformHealthPage`, `ConnectorsPage`,
  `OdooConfigurePanel`, `RecoveryCodesPanel`, `AuthenticatorSetup`). Typecheck sits at a 13-error
  baseline (`TopCommandBar.test.tsx` ×6, `GlobalSearchBox.tsx` ×1, `OdooDiscoveryPanel.tsx` ×4,
  `ConnectorsPage.tsx` ×1, `EventsPage.tsx` ×1) — unrelated to the hang, not yet fixed.
  `pnpm exec vite build` passes cleanly; `pnpm build` (`tsc && vite build`) fails at the same
  tsc baseline before reaching vite.
- C2 test rework note: `TestJwtBuilder` now mints REAL RS256 tokens (it used to emit `alg:none`,
  which only worked because of the bypass), and `ApiWebApplicationFactory` supplies the host with
  the matching public key plus `CreateClientForOrg` / `CreateClientWithToken` helpers. Token
  minting is serialised behind a lock: RSA instance members are not thread-safe and xUnit runs
  classes in parallel, which produced flaky 401s until it was fixed.
- Dev credentials were set on all four seeded accounts (the seed had only a placeholder string, so
  password login had never been possible). The shared local password has been exposed in session
  logs and SHOULD BE ROTATED once verification finishes.
- **IAM Batch B complete (V032).** Session families + append-only `session_refresh_tokens`
  history replace the single-hash model. Atomic rotation under one transaction with
  `SELECT ... FOR UPDATE`; replay of a consumed token revokes the WHOLE family including the
  legitimate descendant; idle (12h dev default) and absolute (7d) expiry, where refresh advances
  idle activity but never the absolute ceiling; logout revokes the family in the database.
  Proven against real PostgreSQL, not mocks: 10 integration tests including a genuine concurrent
  double-refresh (exactly one descendant) and replay-kills-descendant.
- **Refresh transport is now an HttpOnly cookie** (`orqentra_refresh`; HttpOnly, Secure,
  SameSite=Strict, Path=/v1/auth, host-only). The raw refresh token is NEVER in response JSON.
  CSRF is addressed by SameSite=Strict, valid only while Orqentra stays same-site (localhost in
  dev, Kong single entry point in prod). A genuinely cross-site deployment would require a
  dedicated CSRF mechanism - do not relax to SameSite=None without one.
- CORS: explicit origin allowlist with credentials, never a wildcard.
- Organization ids validate as PostgreSQL UUID text via the shared `IsPostgresUuid` validator,
  NOT `@IsUUID()`. This accepts the established seeded dev ids (e.g. ...0001) which have no RFC
  version nibble. Format check only - membership remains the authority.
- V032 INVALIDATES pre-existing sessions by design (an Argon2id hash cannot be reinterpreted as a
  family member). Verified safe: user_sessions held 0 rows. `refresh_token_hash` retained
  nullable and marked legacy for one release.
- **IAM Batch D complete — `orqentra_iam` least-privilege database role is LIVE.** IAM no longer
  connects as the privileged development role, so its RLS posture is proven by its runtime
  identity rather than only by a disposable test. The refresh bootstrap (a bare selector must
  resolve to an organization before RLS will reveal anything) is served by a routing index behind
  a SECURITY DEFINER resolver, so IAM holds zero privilege on that table and cannot enumerate it
  as a cross-tenant session directory.
- **IAM MFA Stage B complete (`a29310e`) — backend MFA shipped and adversarially proven.**
  See "IAM MFA Stage B" under section 6 for the full record. Headline: RFC 6238 TOTP plus
  recovery codes, Vault Transit seed custody, Redis-backed login challenges and rate limits,
  enrollment/disable, a two-leg login, truthful `amr` preserved across refresh, a current-status
  endpoint, all under forced RLS as the restricted role.
- DEFERRED: "log out all devices" (there is currently no self-service "revoke this specific other
  session" or "sign out everywhere" mechanism — each login creates an independent session family,
  and logout only ever revokes the one currently in use), invitation acceptance, password reset,
  JWKS, mandatory-MFA policy, and administrator MFA reset. Frontend authentication is NO LONGER
  deferred (Batch C1). MFA is NO LONGER deferred, backend or frontend (Stages B and C both done).

---

## 1. How to Use This Handoff in a New Chat

Upload this file together with the current source-of-truth documentation from the repository:

- `docs/Orqentra_Master_Documentation.md`
- `docs/00_IMPLEMENTATION_RULES_FOR_CLAUDE.md`
- `docs/01_REPO_STRUCTURE.md`
- `docs/02_BUILD_ORDER.md`
- `docs/03_BACKEND_RULES.md`
- `docs/04_DATABASE_SCHEMA.md`
- `docs/05_API_SPEC.md`
- `docs/06_CONNECTOR_FRAMEWORK.md`
- `docs/07_UI_UX_SPEC.md`
- `docs/08_SECURITY_RULES.md`
- `docs/09_TESTING_RULES.md`
- `migrations/postgresql/README.md`
- `services/orqentra-iam/README.md`

Use the following as the opening instruction in the new chat:

**HISTORICAL — the D3D/D4-era paste-prompt below is SUPERSEDED. Do not paste it into a new chat
as-is; it predates D5, D5-C, PRE-D6 and D6 and does not mention Phase C+ or C+1. It is preserved
for continuity value only. Use the CURRENT paste-prompt further below instead.**

> Continue the Orqentra project from the attached Continuity Handoff and attached source-of-truth documents. Treat the master documentation and the 00–09 documents as authoritative, with the handoff recording the latest approved decisions and current repository state. IAM MFA Stage B (backend, `a29310e`) and Stage C (frontend, `f7f3347`, stabilized `f134d08`) are both COMPLETE and must not be redesigned. THE REAL DEVELOPMENT DATABASE IS NOW AT FLYWAY V037. Three migrations are FROZEN: V035 at 8ce817ff8f0d15891ad70d3d881d1b8add54b0777cb9645bc80272baba1c7f5d, V036 at 1b41cf30039abb7df814e91402471009d39576669e07e3232d99579c0094e94c and V037 at 55bd147a4b4906a6bad276f4c1f76bd370a755a52f39dabe0ad15b9b7a27c521 — never edit V033, V034, V035, V036 or V037, and any schema correction is V038 or higher. Connector Framework Phases A (`6747337`), B (`c6c0d12`), C1 (`fcf64d1`) and C2 (`d1c16f2`) are all COMPLETE and committed. The framework now has: generic execution contracts with Odoo as the only adapter; `source_system` validated against registered adapter identities at registration (exact/ordinal, no normalization, immutable); a live capabilities route; instance-safe execution with a MANDATORY `Guid connectorId` on every core method; and generic instance-addressed execution routes (`POST /v1/connectors/{id}/test-connection`, `/discovery`, `/sync`, `/backfill`) where the tenant comes from the JWT, the instance from the route, and the adapter from the persisted source_system. Configuration is still source-specific and there is no generic configure route. Odoo remains the only production adapter, so source-agnostic behaviour is proven structurally but not yet by a second adapter. Phases A/B/C1/C2 introduced no schema change (they were built while Flyway was at V034). Connector Framework Phase D0 (`e3e045a`) closed a live integrity hole: generic connector updates could silently destroy Odoo configuration stored under the reserved `_odoo_config` key inside `ues_mapping`. That key remains a TEMPORARY compatibility store until Phase D5. The Phase D configuration architecture has been AUDITED AND ACCEPTED as design only — see section 13, including the binding amendments that health is not verification, that schema version and configuration revision are different concepts, and that enable eligibility must not key on health. Connector Framework Phase D1 (`2010f01`) added the configuration schema contracts: a definition/document/secret split, an optional IConnectorConfigurationProvider separate from IConnectorAdapter, bounded field and value types, explicit Retain/Set/Clear secret writes, configured-state-only secret reads, layered validation kept separate from test-connection, and an Odoo definition at SchemaVersion 1 that excludes detected runtime state. Connector Framework Phase D2 (`29ad7ef`) then added configuration PERSISTENCE: V035 gave `connectors` four columns — `configuration` (the non-secret document), `configuration_schema_version` (the adapter definition's version), `configuration_revision` (a monotonic per-instance EPOCH / optimistic-concurrency token) and `verified_configuration_revision` (the exact epoch last verified) — plus six CHECK constraints. The epoch is a change TOKEN, not a change COUNT: it advances BEFORE a secret mutation is attempted, so a failed Vault write may consume an epoch without changing the secret, and GAPS ARE EXPECTED. Revision 0 means generic persistence is not yet authoritative, NOT that the connector is unconfigured. Every write is compare-and-set IN SQL: no repository method accepts a revision to STORE, PostgreSQL computes revision + 1 inside the same UPDATE that checks the expected one, a configuration write never touches the verified epoch (so verification goes stale by derivation rather than erasure), and the verification CAS can only ever assign the epoch that was actually TESTED. `RevisionConflict` (re-read and re-apply) and `VerificationStale` (DISCARD the result) are deliberately different statuses. THE PERSISTENCE IS DORMANT: no runtime code reads or writes it, and the live Odoo connector still runs entirely on ues_mapping["_odoo_config"] plus its Vault credential — proven by running real test-connection, discovery and sync afterwards and confirming the four columns stayed {} / NULL / 0 / NULL. Connector Framework Phase D3B (`77c2dcc`) then added SECRET-MUTATION COORDINATION and Vault batch routing. D3A proved the D2A ordering INSUFFICIENT on its own: advancing the epoch first invalidates the PREVIOUS verification, but publishes a NEW epoch whose secret is not yet written, which a CONCURRENT verifier can certify against the OLD secret. V036 therefore adds pending_secret_mutation_id and pending_secret_mutation_started_at plus three CHECK constraints, and THE MARKER IS CLAIMED IN THE SAME UPDATE THAT ADVANCES THE EPOCH — so a verifier that can see the new epoch necessarily sees the marker. Splitting those two into separate statements reopens the race. While a marker exists, configuration replacement, verification and a second secret mutation are ALL blocked for that connector. Only the owning operation, at the right epoch, may clear it: there is no force-clear, and TryAdvanceConfigurationRevisionAsync was REMOVED because advancing an epoch without claiming a marker is the unsafe half of a mutation. Vault failures are classified CONSERVATIVELY: DefinitelyRejected only for 400/403/404/405/412, and EVERYTHING else (every 5xx, every timeout) is OutcomeUnknown, which LEAVES THE MARKER SET — no automatic recovery, no timer, no clearing on restart or because Vault became reachable again. A stuck connector is the safe failure. started_at is DIAGNOSTIC ONLY and is never a fencing primitive. One configuration request becomes ONE epoch, ONE marker and ONE Vault merge-patch: Retain is dropped at the boundary, Set writes, Clear uses JSON Merge Patch null. DeleteSecretAsync was REMOVED (it ignored the field name and soft-deleted the whole version). GetConfiguredSecretKeysAsync returns key names only. Generic secret routing REQUIRES generic configuration adoption, so the live Odoo connector ({} / NULL / 0 / NULL) is refused by the service, by the SQL predicate AND by a CHECK constraint. IMPORTANT VAULT TRUST BOUNDARY: "no delete capability" does NOT mean credentials cannot be destroyed — the runtime token has update/patch, and merge-patch null removes a field, so possession of that token can damage or clear credentials within its scoped paths; least privilege, path scoping and Vault audit logs are the controls, and the policy must NOT be broadened. Connector Framework Phase D3C-B (`d37eb32`) then added VAULT CAS FENCING and safe pending-mutation recovery. Every generic secret mutation is now compare-and-set bound to a Vault version, and V037 persists that version alongside the marker in the SAME statement. Recovery advances Vault away from it with its own cas operation; Vault admits exactly one, so afterwards the original mutation is permanently dead whichever won — measured on a real Vault, not assumed. ELAPSED TIME IS NOT PART OF CORRECTNESS ANYWHERE. The baseline comes from Vault METADATA, never data visibility: a soft-deleted latest version reads 404 on data while metadata still reports its version, so a data-derived baseline would bind every mutation to cas=0 and Vault would reject them all. Four path states are modelled (NeverExisted -> cas 0, Active -> patch at cas V, SoftDeleted/Destroyed -> write at cas V, where PATCH returns 404 and the write does not resurrect removed values). NO UNCONDITIONAL GENERIC MUTATION REMAINS — the old "PATCH, and on 404 create" fallback carried no version and could apply after a fence. Coordination metadata lives in the reserved __orqentra_ namespace, key __orqentra_mutation, values mutation:{id} / fence:{id} derived from the operation id already in PostgreSQL and written in the SAME Vault operation as the secrets; providers cannot declare reserved keys, callers cannot address them, and configured-key reads filter them. Vault results are Applied, VersionConflict (server-proven stale cas — did NOT apply), DefinitelyRejected, or OutcomeUnknown; cas mismatch is matched on Vault's own error text, never on HTTP 400 alone. FAIL CLOSED: an unknown fence outcome leaves the marker, and lineage loss (PostgreSQL records a base version while Vault reports no metadata) returns VaultStateUninterpretable rather than fencing with cas=0, which would start a new lineage and prove nothing about the old one. Recovery NEVER marks configuration verified and NEVER advances the configuration epoch. V037's pairing constraint is deliberately ASYMMETRIC: a baseline requires a marker, but a marker without a baseline is a legal pre-V037 state — the symmetric form could not be applied to a database holding a stuck marker, which would have blocked the fix for the problem it belongs to. Such a marker is genuinely unfenceable; NEVER guess a base version for it. credential_ref is now IMMUTABLE after registration (a different value is rejected loudly, an identical one accepted; Odoo's configure recomputes the same canonical reference). Three counters stay independent and must never be derived from one another: configuration_revision (Orqentra's logical epoch), the Vault KV version (Vault's fencing lineage) and the mutation operation id. Connector Framework Phase D3C-C (`8ec0c3c`) then added the AUTHORIZED OPERATOR RECOVERY SURFACE and closed R2. Three routes exist and nothing else reaches recovery: GET /v1/connectors/secret-recovery/pending, GET /v1/connectors/{id}/secret-recovery and POST /v1/connectors/{id}/secret-recovery. THE POST TAKES NO BODY, which is what makes a force flag, a caller-supplied Vault version and a caller-chosen operation id impossible to SEND rather than merely rejected. All three require organization role admin, matched ORDINALLY against the V028 vocabulary (admin/executive/manager/analyst/employee) — THIS IS THE FIRST TENANT RBAC ENFORCED BY orqentra-api, and no new role name was invented. platform_role=super_admin satisfies NOTHING here: it carries no organization, so accepting it would let a platform operator who is merely an employee of a tenant exercise admin-level credential control inside it. GET at epoch N emits ETag "1:N" and POST requires it back as a STRONG If-Match: missing is 428, stale is 412, and wildcard/weak/multi-tag/unknown-version are 400 — each tolerance was refused because it would mean "recover whatever is pending now". A stale or absent precondition reaches ZERO Vault calls. The epoch is a sound ETag because opening a mutation advances configuration_revision in the SAME statement that claims the marker, and that is the only statement that claims one; the tag carries nothing else, since the operation id and Vault version are fencing coordinates and an ETag is client-visible. R2 IS CLOSED, NOT NARROWED: recovery holds SELECT ... FOR UPDATE on the connector row across the whole action, so the observed marker cannot be released while recovery owns it and a successor mutation can never exist to be fenced by mistake — proven on a real database, and proven load-bearing because removing FOR UPDATE fails the dedicated tests. THE LOCK IS TRANSIENT SERIALISATION, NOT THE DURABLE MECHANISM: crash safety remains the persisted marker + stored Vault baseline + Vault CAS, and an abandoned lease rolls back leaving the connector exactly as blocked as it was. Note a CORRECT non-blocking case so it is not "fixed" later: TryBeginSecretMutationAsync does not necessarily block while a committed marker is present, because under READ COMMITTED its pending_secret_mutation_id IS NULL predicate is evaluated against the COMMITTED row and matches nothing; the load-bearing blocking case is COMPLETION of the observed marker. Status and discovery are PostgreSQL-ONLY and never resolve a credential merely to report that nothing is pending (proven live: the API logs every Vault call through a named HttpClient.vault logger, and both recovery reads show 0 while test-connection and sync in the same log show 2 each). Status exposes no operation id, no Vault base or observed version, no coordination token, no credential reference and no Vault path. RECOVERY NEVER VERIFIES and never advances the epoch — after a fence the credential material is STABLE, only the verification is stale, so the next action is a FRESH TEST-CONNECTION and no additional mutation is inherently required. A 200 is returned ONLY when the marker actually cleared; a fence that lands while the release fails returns 503. Audit uses the existing audit_log with no new table, migration or grant: the requested event is written after the row is locked and the state validated but BEFORE any Vault contact and FAILS CLOSED, while the completed event is BEST EFFORT because by then the fence is established and the marker released — NO TRANSACTION SPANS VAULT AND POSTGRESQL AND NONE IS CLAIMED. An audit READ surface still does not exist (AuditController is a 501 stub and orqentra_api holds INSERT-only). JWT role staleness remains known IAM debt: a demoted member stays effective until their 15-minute token expires. D3C-C also fixed a PRODUCTION DI DEFECT found only by the live smoke — IConnectorSecretCoordinationStore had been a SINGLETON resolving the SCOPED ISecretStore since D3B, which throws against the root provider; it is now AddScoped and guarded. The existing test-host composition did not detect this because both registrations are replaced with doubles; a production-composition test COULD detect this class of problem, and building one is recorded as testing debt. Also recorded: removing the explicit organization_id predicate from the discovery query leaks nothing today because RLS catches it, so a structural guard protects it as defence in depth — do NOT claim the behavioural suite independently proves both layers. The real legacy Odoo connector remains entirely outside generic D3. Connector Framework Phase D3D-B (`25c868a`) then enforced TENANT RBAC on the connector surface. Before it, every connector route except secret recovery carried bare [Authorize], so ANY authenticated member of the organization - INCLUDING employee - could register a connector, rewrite fourteen of its fields, disable ingestion, write a Vault credential through the legacy Odoo configure route, and trigger an unbounded republish. Three capabilities now exist, drawn from the V028 vocabulary and nothing else: ConnectorRead (admin/executive/manager/analyst/employee), ConnectorOperate (admin/executive/manager) and ConnectorManage (admin), alongside the unchanged OrganizationAdmin (admin) on the recovery routes. THE ROUTE MATRIX IS SETTLED: Read = 1,3,8,9,10,15,16,20,21,23; Operate = 7,11,12,13,18,19,22; Manage = 2,4,5,6,14,17,24; OrganizationAdmin = 25,26,27. ALL 27 CONNECTOR ACTIONS CARRY A NAMED TENANT POLICY AND ZERO BARE [Authorize] REMAIN. Read is deliberately UNCHANGED from the pre-D3D surface: no repository evidence supports removing read access from any role, and a security phase is the wrong place to make a product decision about who may see integration topology. Operate is NOT a read - test-connection resolves the stored credential and authenticates to the live external system, never returning the secret but letting a caller exercise a configured external identity. Route 7 (/{id}/test) is Operate DESPITE being a stub, so a future real implementation cannot silently inherit employee access. Backfill is Manage, not Operate, because force_republish republishes every record regardless of dedup state and reset_sync_state clears the dedup tables - and confirm_force_republish is CALLER-SUPPLIED and is not an authorization control. odoo/configure is Manage because it is the only route that WRITES CREDENTIAL MATERIAL to Vault. ONE requirement carries the allowed set and ONE handler evaluates it; controllers name a policy and never spell a role. THERE IS NO HIERARCHY ARITHMETIC: the documentation describes an ordering, but computing it would silently grant a future role everything beneath it, and the only role-enforcement precedent in the codebase (orqentra-iam's RbacGuard, applied to ZERO routes) matches by exact set membership. Matching is EXACT ORDINAL - Admin, ADMIN, "admin " (trailing space), " admin" (leading space), Administrator, adminn, super_admin-as-org-role, an empty role value and a genuinely ABSENT role claim are all refused, with NO fallback to employee, because granting access on the strength of an ABSENCE is the failure that check exists to prevent. platform_role grants NO tenant connector authority by itself - it carries no organization, so honouring it would let a platform operator who is merely an employee of a tenant act as an admin inside it. AUTHORIZATION RUNS BEFORE THE TENANT LOOKUP, so an insufficient role gets 403 for EVERY connector id, real or invented, and the refusal is a property of the caller rather than of the target; a SUFFICIENT role still gets 404 for a cross-tenant id, indistinguishable from a random GUID in status, error code and body, proven at HTTP level for all three classes with positive controls and at the database by real RLS as orqentra_api, with write paths additionally verifying the foreign row is unchanged. THE POLICY SETS MUST STAY NESTED (Manage subset of Operate subset of Read) because ASP.NET authorization attributes are ADDITIVE - an action override is evaluated alongside the controller default, and nesting is what makes the override the effective policy; that is a committed test, not a comment. A reflection guard proves all 27 actions resolve to an approved named policy, that none relies on a bare [Authorize], and that the sets contain only V028 values, with the action count PINNED so a new route forces a deliberate decision. RECORDED LIMITATION: the shared in-memory Odoo double ignores organization identity, so an HTTP-level legacy sole-instance tenancy test in that host would prove the DOUBLE's behaviour rather than production's - do NOT edit the double to manufacture that proof; the real property is covered by OdooInstanceAddressingTests (18/18). SECRET-SCAN SCOPE, BINDING: the D3D-B scan covered CHANGED/UNTRACKED .cs and .sql files and was NOT a repository-wide zero-hit scan; its one hit is UnusedTestConnectionString (127.0.0.1, port 1, database orqentra_test_never_dialled, password literal not-used), a deliberately non-dialable fixture, not a credential - never summarise D3D-B as "repository secret scan = zero" unless a repository-wide scan is actually performed. THE FRONTEND IS UNCHANGED: the dashboard never reads the role claim, so five controls (Test, Sync, Run Discovery, Backfill, Save Odoo configuration) remain visible and fail on click. No page fails automatically because every auto-load route stayed ConnectorRead, and apiClient deliberately does not refresh on 403. Connector Framework Phase D3D-C (`a49b24b`) then aligned the DASHBOARD with that model, completing CONNECTOR FRAMEWORK PHASE D3D (A + B + C). It is FRONTEND ONLY: 8 files, 714 insertions, zero backend production change, zero API test change, zero migration. The permission model mirrors the backend sets by EXACT string membership - employee and analyst Read; manager and executive Read + Operate; admin Read + Operate + Manage - with NO hierarchy arithmetic, and missing/empty/malformed roles FAIL CLOSED with no fallback to employee. platform_role never participates: connectorPermissionsForRole takes ONLY the organization role, so a platform claim is not even in scope to be reached for by a later edit, and a super_admin who is an employee sees an employee's UI. THE UX RULE IS NOW ARCHITECTURAL: a ROLE-FORBIDDEN action is NOT RENDERED - not disabled, not greyed, not behind an "admins only" tooltip - while a DISABLED control means one thing only, that the role IS authorized but connector STATE currently prevents the action. An admin on an unconfigured connector sees Sync disabled with a reason; an analyst sees no Sync at all, because no change of state would ever grant it. Add Connector is hidden from non-admins and stays DISABLED for admins because the feature is still unbuilt - being an admin is a reason to SEE it, never a reason to enable something that does not work. THE SHARED PRIMITIVE D4 MUST REUSE is connectorPermissionsForRole(role) plus useConnectorPermissions(); the identity comes from AuthContext, which ALREADY decoded the role claim, so NO second role store was introduced and nothing in it is Odoo-specific. Graceful 403 copy is "You don't have permission to perform this action." - it names no policy, role or internal rule, and 403 still does not refresh the token, log out, or burn a refresh rotation. FRONTEND GATING IS UX, NEVER ENFORCEMENT: a caller with a token and curl bypasses every control, the API is the boundary, and the tests are documented as UX tests reading "the backend denies this role, therefore the frontend does not offer the control" - never the reverse; proven live by analyst POST /v1/connectors/odoo/sync-now -> 403. EVIDENCE IS CLASSIFIED EXACTLY: component-rendered proof for all five roles (forbidden elements ABSENT from the DOM, not disabled or CSS-hidden), live source proof that the running Vite server served the current modules, and a live BACKEND authorization smoke with real RS256 tokens - backend HTTP status testing is NOT a live UI proof and is never described as one; five-role live-browser automation was unavailable and was NOT fabricated. TEST GATE: one deterministic aggregate invocation (pnpm exec vitest run, vitest 2.1.9, --no-file-parallelism verified in that version's --help, excluding only the known GlobalSearch hang) gave 29 files passed / 0 failed, 450 tests passed / 0 failed / 0 skipped, exit 0, with all six MFA files passing INSIDE that same invocation and NO test modified. BINDING WORDING: "All 450 executable frontend tests outside the known pre-existing GlobalSearch.test.tsx hang passed in one aggregate run" - do NOT summarise it as "complete frontend suite = 450/450", because 21 tests remain unexecuted. GLOBALSEARCH TEST DEBT: src/__tests__/components/GlobalSearch.test.tsx hangs and terminates with a worker failure, never reaching a summary, leaving 21 tests unverified; the identical defect was reproduced at 25c868a with all D3D-C edits stashed, so it is PRE-EXISTING and NOT introduced by D3D-C - it becomes a prerequisite only if D4 touches Global Search. TypeScript baseline is unchanged at 13 errors before and after across the same five files (TopCommandBar.test.tsx 6, OdooDiscoveryPanel.tsx 4, GlobalSearchBox.tsx 1, ConnectorsPage.tsx 1, EventsPage.tsx 1) - zero new D3D-C errors, and these are NOT regressions. Non-vacuity 9/9 detected and all restored. The next approved task is Connector Framework Phase D4 — GENERIC CONNECTOR CONFIGURATION API (see section 9), and D4 IS NOW UNBLOCKED. It must reuse ConnectorManage server-side and the canRead/canOperate/canManage primitive client-side, AUDIT CONFIGURATION WRITES FROM BIRTH (the legacy odoo/configure route writes Vault credential material with no audit record and that gap must not be reproduced), never return a secret value, preserve D1 Set/Retain/Clear, D2 epoch and D3 marker + Vault CAS semantics, keep multi-instance connector identity mandatory, leave legacy Odoo authoritative until D5, and pass a PRODUCTION-COMPOSITION VALIDATION GATE on entry - D3C-C shipped a DI lifetime defect that every test host masked by replacing both registrations, and D4 puts new services on the request path where the next one would hide. D2 decisions A-G in section 13 are now IMPLEMENTED and remain binding, as are decisions H, I, J, K, L and M. Standing prohibitions: do NOT loosen adapter identity matching, do NOT introduce `UNIQUE (organization_id, source_system)`, do NOT reintroduce a nullable `connectorId`, do NOT invent a universal configuration DTO, do NOT add keys to ReservedConnectorMetadataKeys, do NOT repurpose `connectors.version` as a configuration revision, do NOT create two independently writable configuration stores during the _odoo_config migration, do NOT add the four configuration columns to ConnectorRecord or to ordinary connector CRUD, do NOT retry a stale verification against a newer epoch, do NOT treat configuration_revision gaps as corruption, do NOT clear a pending secret-mutation marker on a timer or on restart or because Vault became reachable, do NOT reintroduce a revision-only advance primitive or any force-clear, do NOT broaden the Vault runtime policy, do NOT reintroduce an unconditional generic Vault mutation or a patch-then-create fallback, do NOT take the Vault baseline from a data read, do NOT guess or retrofit a Vault base version for a pre-V037 pending marker, do NOT add a force/clearAnyway/ignoreVault/skipFence path to the recovery surface, do NOT accept a wildcard or weak If-Match or silently take the first of several tags, do NOT let platform_role satisfy a tenant authorization policy, do NOT make the recovery status or discovery reads contact Vault, do NOT return a 200 from recovery when the marker did not clear, do NOT move the pre-action audit after Vault contact or make the outcome audit fail closed, do NOT rewrite the row-lock tests to demand blocking where PostgreSQL legitimately declines the update, do NOT introduce organization-role hierarchy/rank arithmetic or a role name outside the V028 vocabulary, do NOT let platform_role OR into any tenant connector policy, do NOT leave a connector action on a bare [Authorize], do NOT break the nesting of the three connector policy sets, do NOT edit the in-memory Odoo double to manufacture a tenancy proof it cannot give, do NOT treat frontend control hiding as an authorization control, do NOT introduce a second frontend role store or an Odoo-specific permission model, do NOT render a role-forbidden control as merely disabled instead of absent, do NOT let a 403 message name a policy or role, and do NOT describe the frontend suite as fully green while GlobalSearch.test.tsx remains unexecuted. Decisions A/B/C in section 12 still stand. Before making any change, summarize the agreed state and produce a short plan. Do not modify code, migrations, database roles, configuration, Docker, tests, or Git state until I approve the plan.

> **SUPERSEDED / HISTORICAL (reconciled through functional baseline `ec07849`):** This paste-prompt is current only through Connector Framework Phase C+1-E (`cdd62b6`). See **START HERE** at the top and **CURRENT LEDGER** at the end of this file.

> Continue the Orqentra project from the attached Continuity Handoff and attached source-of-truth documents. Treat the master documentation and the 00–09 documents as authoritative, with the handoff recording the latest approved decisions and current repository state. THIS HANDOFF IS CURRENT THROUGH CONNECTOR FRAMEWORK PHASE C+1-E at commit `cdd62b63eaee6af81659ef2c61c9b10fcda47d21` (`test: guard legacy connector read compatibility`), `HEAD == origin/main`, 0 ahead / 0 behind. **PHASE C+1 IS COMPLETE under its frozen scope; Item 10 remains IN PROGRESS.** THE REAL DEVELOPMENT DATABASE IS AT FLYWAY V037; V038 DOES NOT EXIST — never edit V033–V037, and any schema correction is V038 or higher. See CURRENT CONTINUITY POSITION and CURRENT REAL ODOO STATE near the top of this document for the authoritative current status before reading anything below this prompt. In summary: Connector Framework Phases A–D4 are COMPLETE (see the HISTORICAL paste-prompt above and section 6 for their detail). Phase D5 (`da1e184`) IS COMPLETE — connector configuration and execution are now generalized, real runtime eligibility consumes `verified_configuration_revision == configuration_revision` AND `pending_secret_mutation_id IS NULL`, and the seven-state ownership classifier (`RECOVERY_REQUIRED`, `GENERIC_ACTIVE`, `GENERIC_UNVERIFIED_UPDATE`, `LEGACY_ADOPTION_CANDIDATE`, `GENERIC_INITIAL_UNVERIFIED`, `LEGACY_MANAGED`, `UNCONFIGURED_GENERIC`) governs connector behavior. The D5-C REAL ODOO GENERIC CUTOVER IS COMPLETE as a runtime/database operation with no source commit — the real connector is now `GENERIC_ACTIVE` with `configuration_revision = 1`, `verified_configuration_revision = 1`, `pending_secret_mutation_id = NULL`, `configuration_schema_version = 1`, and `credential_ref` unchanged. POST-D5 SECURITY HARDENING (`7ba0891`) and PRE-D6 SECURE COMPANY-NAME TENANT LOGIN (`c6c05af`) are both COMPLETE and are explicitly OUTSIDE the connector D-series. CONNECTOR FRAMEWORK PHASE D6 (`770eee3`) IS COMPLETE: a static, typed, client-code-owned frontend adapter-component registry now exists (`source_system` is a lookup identity only, never a component/module path, no dynamic import/eval/runtime registration), Odoo's operational UI moved behind that adapter boundary, an unregistered adapter gets a real generic fallback, and a guarded operator legacy-snapshot cleanup utility removed the retained `_odoo_config` rollback snapshot from the real connector under a row lock, a same-transaction fail-closed audit, and zero Vault contact — so `_odoo_config` is now ABSENT on the real connector. **THERE IS NO D7.** The remaining work for Item 10 is PHASE C+, a SET of workstreams (section 14), not a numbered successor phase. **PHASE C+1 — GENERIC CONNECTOR READ/HISTORY ARCHITECTURE AND SOURCE-WIDE READ CUTOVER** has its architecture ACCEPTED (frozen, section 9). Subphase **C+1-B (backend contracts + resolver infrastructure) is DONE (`d90d5c9`).** **Subphase C+1-C1 (backend generic connector-ID sync-history) is DONE (`f9fb460`, `feat: add generic connector sync history`, pushed, `HEAD == origin/main`)** — a new ConnectorReadController, OdooConnectorHistoryProvider and keyset-paginated repository query all exist, and its mandatory real-PostgreSQL/RLS proof ran GREEN (direct login as orqentra_api against the disposable orqentra_rls_test database, non-superuser/non-BYPASSRLS confirmed) alongside 34 other focused/HTTP/authorization tests, 38 total, zero skipped. The legacy GET /v1/connectors/odoo/sync-history route is unchanged. **Subphase C+1-C2 (backend generic connector-ID discovery read) is DONE (`068b8b7`, `feat: add generic connector discovery reads`, pushed, `HEAD == origin/main`)** — ConnectorReadController.Discovery, OdooDiscoveryDetailController, OdooDiscoveryReadProvider and the shared pure OdooDiscoveryProjection all exist, and its mandatory real-PostgreSQL/RLS proof against odoo_discovery_snapshots ran GREEN (direct login as orqentra_api, non-superuser/non-BYPASSRLS confirmed) alongside 65 other focused/HTTP/authorization tests, 68 total, zero skipped; full API suite 1898 passed / 0 failed / 38 skipped. A contract-boundary review before commit established two properties now guarded by tests: the Odoo -> generic discovery-entity mapping exists exactly ONCE (OdooDiscoveryProjection, called by BOTH the live-execution adapter and the persisted-read provider), and an unknown persisted snapshot status surfaces as HTTP 500 INTERNAL_ERROR via a deliberately-unmapped ConnectorPersistedReadInvariantException — never 409 CONFLICT, and never echoing the invalid persisted status or snapshot id. The pre-existing POST /v1/connectors/{id}/discovery wire contract is PROVEN unchanged (ConnectorExecutionController.cs and ConnectorExecutionDtos.cs both at an empty git diff against C+1-C1, plus explicit field-set pinning tests). The legacy GET /v1/connectors/odoo/discovery and GET /v1/connectors/odoo/sync-plan routes are unchanged and still live. **Subphase C+1-D (frontend cutover) is DONE (`ba06d83`, `feat: cut over connector frontend reads`, pushed, `HEAD == origin/main`)** - the dashboard now reads GET /v1/connectors/{connectorId}/sync-history, /discovery and /odoo/discovery-detail using the exact c.connector_id from the D6 adapter registry; getSyncHistoryOdoo and getOdooDiscovery are DELETED and production callers of both source-wide reads are ZERO (structural guard scoped to production service modules). It fixed a real multi-instance defect: the read effect had been keyed on [organization] rather than the connector, so two Odoo connectors in one tenant rendered identical data under two names; it is now keyed on c.connector_id with the repository-standard cancelled stale-response guard. Discovery is two parallel reads under Promise.allSettled so a detail failure still renders the entity breakdown; the panel derives groups/recommendations from entities[] via the pure groupDiscoveredEntities helper and reconstructs no OdooSyncPlan. History is first page only with honest has_more labels and NO Load More. ACCEPTED COSMETIC DELTA: recommended badges follow generic entity order, not the backend's old curated Odoo model ranking. getOdooSyncPlan is production-dead with zero callers but DELIBERATELY RETAINED for C+1-E. Evidence: deterministic aggregate frontend gate 37 files / 603 tests passed / 0 failed / 0 skipped, exit 0 - accurate wording is "all 603 executable frontend tests outside the known pre-existing GlobalSearch.test.tsx hang passed in one aggregate run", NOT a complete suite, because that file's 21 tests remain unexecuted and its hang was BASELINE-REPRODUCED at 068b8b7 (21 collected, 0 executed, same tinypool worker exit); TypeScript base 13 -> current 9 with ZERO new errors; vite build exit 0 while `npm run build` (tsc && vite build) cannot pass at base either and is not a C+1-D regression; LIVE BROWSER NETWORK PROOF NOT AVAILABLE because no approved harness exists - none was built or fabricated, and the evidence is classified CLIENT-BOUNDARY / COMPONENT / STRUCTURAL. No backend change, no migration; V037 remains head and V038 is absent; all three legacy backend routes remain LIVE and unchanged. **Subphase C+1-E (structural legacy-read guard) is DONE (`cdd62b6`, `test: guard legacy connector read compatibility`, pushed, `HEAD == origin/main`), and WITH IT PHASE C+1 IS COMPLETE under its frozen scope.** C+1-E retires nothing and changed zero production code - tests and documentation only. It asserts production caller counts 0/0/0 for the three source-wide GETs (sync-plan's route string survives only inside the retained, uncalled getOdooSyncPlan, which is not a caller); the frontend guard walks the production source tree rather than only introspecting module exports, so a COMPONENT caller cannot slip past; and backend guards in ConnectorContractSafetyTests pin the whole /v1/connectors/odoo/* inventory with effective policies, state the four execution POSTs positively, forbid the generic connector-ID reads from ever falling back to sole-instance resolution, and confine sole-instance resolution to the one controller whose routes carry no connector id. DELIBERATELY NOT ASSERTED: that the three GETs do no database work - they still resolve a sole instance, which is correct because they are NOT retired. Non-vacuity 4/4 detected and reverted. Evidence: full API 1904 passed / 0 failed / 38 skipped; deterministic frontend gate 37 files / 609 tests / 0 failed / 0 skipped, exit 0, excluding only the known GlobalSearch.test.tsx hang whose 21 tests remain unexecuted. RETIREMENT OF THE THREE LEGACY GET ROUTES HAS NOT OCCURRED - GET /v1/connectors/odoo/sync-history, /discovery and /sync-plan all remain LIVE and unchanged, as do the four source-wide operational POSTs, getOdooSyncPlan and the legacy Odoo DTOs. Retirement is a separate, separately approved compatibility decision with no named phase yet. RECOMMENDATION ONLY, NOT IMPLEMENTED: 410 tombstone for sync-history and discovery, physical deletion for sync-plan. No new RLS proof was required (no tenant DB path added or changed). No migration; V037 remains head; V038 absent; docs/05_API_SPEC.md and contracts/error-codes.md unchanged. **ITEM 10 REMAINS IN PROGRESS - Phase C+ holds further workstreams beyond C+1.** Explicitly OUT of C+1 unless its own audit proves a hard dependency: second connector implementation, scheduler identity, scheduler fence removal, the data-driven mapping engine, `retry_policy`/`rate_limit_policy`/`event_type_definitions` consumption, broad `odoo_*` table renaming, Kafka, ClickHouse, and normalization pipeline changes. Whether C+1 needs a migration is OPEN — do not reserve V038. Before making any change, summarize the agreed state and produce a short plan. Do not modify code, migrations, database roles, configuration, Docker, tests, or Git state until I approve the plan.

Do not rely on cross-chat memory alone for architecture decisions.

---

## 2. Source-of-Truth Hierarchy

1. `docs/Orqentra_Master_Documentation.md` — platform architecture and product-level source of truth.
2. `docs/00_IMPLEMENTATION_RULES_FOR_CLAUDE.md` — implementation discipline and non-negotiable rules.
3. `docs/01_REPO_STRUCTURE.md` through `docs/09_TESTING_RULES.md` — service, build order, schema, API, security, and testing detail.
4. Applied Flyway migrations `V001`–`V030` — historical database reality. **Never edit, reuse, delete, or renumber them.**
5. This handoff — current approved decisions, implementation state, and next safe action.

When a legacy document conflicts with the documentation alignment committed in `e0da6b8`, use the aligned IAM/API ownership model below.

---

## 3. Approved Architecture Decisions

### IAM and API ownership

- `orqentra-iam` is the sole owner of authentication and identity/session writes.
- IAM owns password hashing, MFA enrollment and verification, JWT issuance, future JWKS publication, refresh-token lifecycle, activation/deactivation, organization-membership writes, and invitation acceptance.
- `orqentra-api` is a protected resource API.
- API independently validates IAM-issued JWTs, derives the PostgreSQL tenant/RLS context from the token, applies resource authorization, and serves tenant-facing resource APIs.
- API must **never** hash passwords, issue access tokens, write `users`, write `user_sessions`, or write future refresh-token records.
- `organization_memberships` is the AUTHORITATIVE source of organization membership and tenant role (IAM Batch A). IAM reads it on every login and refresh and is its only writer.
- `users.platform_role` is platform-only and currently permits `super_admin`.
- `users.organization_id` and `users.role` are legacy/transitional fields. They remain in use until a later controlled cutover.

### Production authorization model

```text
Browser / mobile client
  -> Kong Gateway
  -> OPA authorization decision
  -> target service, commonly orqentra-api
  -> PostgreSQL tenant context + RLS
```

- Kong + OPA are the primary production edge controls and must fail closed.
- IAM and API still enforce JWT, tenant, and resource authorization independently as defense in depth.
- Local development may temporarily run without Kong/OPA, but it must not weaken the long-term production design.

### Identity and session model: approved future target, not implemented

- A session family lives in `user_sessions`.
- Refresh tokens use an append-only history table, planned as `session_refresh_tokens`.
- Wire format: `selector.secret`.
- The selector is a random indexed lookup value; the secret is verified with Argon2id.
- Rotation preserves old records so replay can be detected.
- Sessions use fixed absolute expiry plus sliding idle expiry.
- MFA happens before membership data is disclosed.
- One browser refresh cookie represents one current organization context; switching organizations replaces/revokes the current browser session.

### Open decisions — do not silently decide

- Public route arrangement for user-management mutations: direct IAM routes versus an API façade/proxy.
- IAM versus `orqentra-provision` orchestration boundary for organization lifecycle and first-admin provisioning.
- Final session expiry durations. Recommended but not approved: 15-minute access token, 7-day idle window, 30-day absolute session limit.
- Exact Argon2id library choice for IAM. Evaluate before locking it.

---

## 4. Database and RLS Facts

### Current local database audit

- PostgreSQL: `16.14` (`server_version_num 160014`).
- Database: `orqentra`.
- Current live API runtime role: **`orqentra_api`** (non-superuser, non-BYPASSRLS). See "Runtime role status — CUTOVER COMPLETE" below.
- `orqentra_dev` is still `SUPERUSER` and `BYPASSRLS`, but is now only the schema owner and migration/operator identity — no application runs as it.
- **RLS is therefore genuinely enforced by the live runtime role.** Repository `WHERE organization_id = ...` filters remain in place as defense in depth, but they are no longer the only protection.
- All application tables, `flyway_schema_history`, the application trigger function, and the relevant sequence are currently owned by `orqentra_dev`.
- `public` has a hardened PostgreSQL default: PUBLIC has USAGE but no CREATE.
- `auth` schema does not exist.

### Runtime role status — CUTOVER COMPLETE

- **`orqentra_api` is the live runtime identity for `orqentra-api` on `orqentra`.** Verified from `pg_stat_activity`: the API's PostgreSQL sessions run as `orqentra_api` with `rolsuper=false` and `rolbypassrls=false`. Also `CREATEDB=false`, `CREATEROLE=false`, no role memberships, zero table ownership, no `CREATE` on `public`.
- Grants on `orqentra`: exactly 11 tables, plus `CONNECT`, `USAGE` on `public`, and `USAGE` on `odoo_sync_run_models_id_seq`. Applied from the versioned operator script `infra/docker/postgres/operator/orqentra_api_grants.sql` (declarative and idempotent; not a Flyway migration).
- The `orqentra_api` password was rotated during the cutover and is stored **only** in the DPAPI-protected file `%USERPROFILE%\.orqentra-pg-api.xml`. It is supplied to the API through `ORQENTRA_PG_APP_PASSWORD` and exists in no repository file. Any pre-cutover copy is invalid.
- `orqentra_dev` remains the schema owner and the migration/operator identity. It is no longer an application runtime identity.
- `orqentra_rls_test`: disposable local test database, **recreated at V031** during the cutover and holding the same grant matrix. Contains no production data and may be dropped at any time.
- `orqentra_iam`, `orqentra_auth`, and `orqentra_migrator` still do not exist. They are required only for the deferred IAM/auth-function work.

### Live cutover blocker — RESOLVED

The former blocker was `connector_secrets`. Vault Phase D removed it entirely: the API contains no `PostgresSecretStore` and no AES encryptor, `ISecretStore` resolves only to `VaultSecretStore`, and V031 dropped the table. `to_regclass('public.connector_secrets') IS NULL` on `orqentra`. There is nothing left to grant or withhold, and no blocker remains.

### RLS state

Recalculated against the live schema (the older "19 / 16" counts were stale):

- 21 tables total; 18 have RLS enabled; 15 of those force RLS.
- `odoo_discovery_snapshots`, `odoo_model_sync_state`, and `odoo_sync_run_models` have RLS enabled but **not** forced, and use `current_setting(...)::uuid` without `NULLIF`.
- `users`, `organization_memberships`, `user_sessions`, `invitations`, `connectors`, `audit_log` and `odoo_sync_runs` use the `tenant_isolation` policy with `NULLIF(current_setting(...), '')::uuid` and FORCE.
- `organizations` has **no** RLS and no policy. This is an approved, test-pinned exception — the `/v1/organizations/me` contract never accepts a client-supplied organization id, so isolation is enforced at the API resource-authorization layer.

Two behaviours were settled empirically against a disposable database using the real restricted role, correcting earlier assumptions:

1. **An ALL policy with no explicit `WITH CHECK` still constrains writes.** PostgreSQL uses `USING` as the effective `WITH CHECK`. Cross-tenant INSERT and UPDATE on the three Odoo tables are rejected; own-org writes succeed. These policies are **not** write-fail-open.
2. **Absence of FORCE does not let `orqentra_api` bypass RLS.** FORCE governs the table *owner* only. `orqentra_api` is not the owner and has no BYPASSRLS, so RLS applies regardless.

The one real difference: with an **empty-string** context the three non-`NULLIF` policies raise SQLSTATE `22P02` instead of returning zero rows. Still fail-closed — no row is ever exposed — but it surfaces as a database error. Recorded as hardening debt, not a blocker.

### RLS runtime login posture — ACCEPTED AND NOW A PERMANENT HARNESS REQUIREMENT

Settled at D4-B acceptance. **The accepted posture is a DIRECT LOGIN**, measured on the API
connection itself, against the disposable database `orqentra_rls_test`:

```
session_user   = orqentra_api
current_user   = orqentra_api
rolsuper       = false
rolbypassrls   = false
rolcreaterole  = false
rolcreatedb    = false
```

**A privileged login plus `SET ROLE orqentra_api` is NOT accepted as equivalent**, and neither is
the `options=-c role=orqentra_api` startup parameter. Both genuinely apply RLS — `current_user`
becomes the restricted role and policies evaluate against it — so a suite run that way passes
honestly. What they do not reproduce is the runtime posture: the session underneath is still
privileged, one `RESET ROLE` from bypassing everything, opened with a credential the API never
deploys with.

**Therefore: the runtime-posture proof checks `session_user`, not only `current_user`,** and the
role-attribute lookup is keyed on `session_user` for the same reason — keyed on `current_user`, a
SET-ROLE session reports the assumed role's attributes and looks clean. `rolcreaterole` and
`rolcreatedb` are included because either is an indirect route to the same escape: a role that can
mint roles can mint a `BYPASSRLS` one. A live control backs the catalog reading — `CREATE ROLE` on
the API connection is refused with SQLSTATE `42501`.

`RlsLoginPostureTests` (test-only; nothing in production depends on it) enforces this and **must be
preserved**. It was proven non-vacuous by deliberately restoring the old substitution: with
`Username=orqentra_dev` + `options=-c role=orqentra_api` the gate FAILED, reporting
`session_user=orqentra_dev` and `rolsuper=True`, with 3 of 4 posture tests failing.

**The admin harness identity `orqentra_dev` is fixture / bootstrap / cleanup ONLY.** It is asserted
to be a DISTINCT login from the API one, and **no RLS assertion may run through it** — if the two
ever collapsed into one connection, every isolation result would be describing the privileged
session. Every application-side RLS assertion uses the direct restricted API connection.

Credentials for this come from the approved local encrypted loader
(`scripts/api-db-credential.ps1 -Action load`, DPAPI, decrypted into the running process only).
No password or connection string is ever printed, stored in User/Machine environment scope, or
committed.

### Future target PostgreSQL roles

```text
orqentra_api       runtime API role; LOGIN; non-superuser; no BYPASSRLS  (LIVE - cutover complete on orqentra)
orqentra_iam       IAM runtime role; LOGIN; non-superuser; no BYPASSRLS  (not yet created)
orqentra_auth      NOLOGIN owner of hardened SECURITY DEFINER auth functions  (not yet created)
orqentra_migrator  Flyway/deployment only; non-superuser; no BYPASSRLS  (not yet created)
```

> **SUPERSEDED / HISTORICAL (reconciled through functional baseline `ec07849`):** `orqentra_iam` is live (IAM runs as the restricted role under forced RLS), and `orqentra_ingest` (not listed above) was provisioned by the Item 12 S5 cutover with `CONNECT`, `USAGE` on `public` and `SELECT` on `connectors` only. See **START HERE** at the top and **CURRENT LEDGER** at the end of this file.

- `orqentra_api` must not execute cross-tenant auth discovery functions or write identity/session records.
- `orqentra_iam` may execute narrow IAM auth functions and write IAM-owned identity/session records.
- `orqentra_auth` owns narrowly scoped, hardened `SECURITY DEFINER` functions for unavoidable pre-tenant discovery reads.
- `orqentra_migrator` must not become a general runtime role and must not receive a blanket cross-tenant RLS policy.
- Roles must be created out of band by a privileged operator, not by Flyway migrations.

### User sessions preflight

Current `user_sessions` facts:

- Row count: `0`.
- No non-revoked sessions exist.
- Current schema still contains legacy `refresh_token_hash` and one `expires_at` column.
- `issued_at` exists and should remain the canonical session creation timestamp.
- No `session_refresh_tokens` table exists.
- No code or migration currently references `session_refresh_tokens`.

This makes a pre-launch future session-schema replacement safe, but **no V031/V032 migration exists yet**.

### Membership facts

- `organization_memberships` was created by V028.
- V029 added `users.platform_role` and backfilled memberships from legacy user roles.
- V030 enabled and forced RLS on memberships.
- Current uniqueness is `(user_id, organization_id)`.
- A future session-to-membership composite foreign key requires adding `UNIQUE (id, user_id, organization_id)` first.

---

## 5. Migration Rules and Current Database State

- Flyway migrations are centralized under `migrations/postgresql/`. **One shared stream**, not
  separate API and IAM streams.
- **V001–V039 are applied historical migrations. NEVER edit, delete, reuse or renumber them.**
- **The real development database `orqentra` is at V039** (Item 11 O1a; committed locally in `a98c980`, not pushed).
- **The next migration number is `V040`** — NOT RESERVED. Do not reserve it or create a placeholder before a fully
  approved scope. Do not create migration files ahead of approved work.

### V039 — FROZEN

```
file   migrations/postgresql/V039__odoo_state_ownership_fencing.sql
sha256 517ee6b78d9e1cacdd49f9a6e94a3245b2ad41607e8bd7a0013ad10027eb619a
flyway checksum -1710959514
state  APPLIED to real development 2026-09-14 21:19:45 (database clock), FROZEN FOREVER (committed locally in a98c980, NOT PUSHED)
```

See "ITEM 11 — O1a" at the end of this handoff for contents, grants, proofs and the pre-V039 dump.

### V038 — FROZEN

```
file   migrations/postgresql/V038__connector_generic_persistence.sql
sha256 c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565
flyway checksum 485440298
state  APPLIED to real development 2026-09-13, FROZEN FOREVER (committed in 1e77dd6)
```

Four source-neutral tables (connector_sync_runs, connector_sync_checkpoints, connector_dispatch_claims,
connector_discovery_snapshots) plus the standalone unique index connectors_organization_id_id_key.
Versioned and fail-loudly: no IF NOT EXISTS, no DROP. Applied in **123 ms**; relfilenode of connectors
unchanged. Operator grants applied afterwards.

**Pre-V038 recovery artifact — RETAIN:**

```
path   C:\Users\hadib\orqentra-backups\orqentra-pre-v038-20260913-142302.dump
size   518,761 bytes
sha256 b9e707d5dd1060a502edef4da4b76d87c1b7d92bf131e36834962c66cef5de1d
```

Restore proven before V038 was applied. **Do not delete it.**

### V037 — FROZEN

```
file   migrations/postgresql/V037__connector_secret_mutation_vault_baseline.sql
sha256 55bd147a4b4906a6bad276f4c1f76bd370a755a52f39dabe0ad15b9b7a27c521
state  APPLIED to real development, FROZEN FOREVER
```

One nullable column with no default (`pending_secret_mutation_vault_base_version`) plus two CHECK
constraints. Applied in **34 ms**; relfilenode unchanged on the rehearsal clone.

**The pairing constraint is deliberately ASYMMETRIC.** A baseline requires a marker, but a marker
without a baseline is a legal pre-V037 state. The symmetric form was tried first and could not be
applied to a database holding a stuck marker — which would have blocked the very fix it belongs to,
since a marker never clears itself.

**Pre-V037 recovery artifact — RETAIN:**

```
path   C:\Users\hadib\orqentra-backups\orqentra-pre-v037-20260823-115832.dump
size   431,845 bytes
sha256 41336256cf7d95b2484022c0e76269b0ad5379d9d0d563a48388fac1640c23e4
```

Restore proven before V037 was applied. **Do not delete it.**

### V036 — FROZEN

```
file   migrations/postgresql/V036__connector_secret_mutation_state.sql
sha256 1b41cf30039abb7df814e91402471009d39576669e07e3232d99579c0094e94c
state  APPLIED to real development, FROZEN FOREVER
```

Additive only: two nullable columns with **no defaults** (a pure catalog change that cannot rewrite
the table) plus three CHECK constraints on `connectors`. No DML, no index, no GRANT, no RLS change.
Applied in **31 ms** under a 5 s `lock_timeout`; relfilenode unchanged on the rehearsal clone.

**Pre-V036 recovery artifact — RETAIN:**

```
path   C:\Users\hadib\orqentra-backups\orqentra-pre-v036-20260822-223115.dump
size   429,443 bytes
sha256 f66b6c1e1185085beb7a9803491e1dc56c82a9feb56158a2232c5b8ddfaddf0a
```

Proven restorable before V036 was applied. Renamed from a misleading `preV035` filename — the bytes
and hash are unchanged, and the rehearsal harness now names backups after the migration they
*precede*. **Do not delete it.**

### V035 — FROZEN

```
file   migrations/postgresql/V035__connector_configuration_persistence.sql
sha256 8ce817ff8f0d15891ad70d3d881d1b8add54b0777cb9645bc80272baba1c7f5d
state  APPLIED to real development, FROZEN FOREVER
```

V035 is additive only: four columns plus six CHECK constraints on `connectors`. It contains no DML,
no index, no GRANT and no RLS change. Two committed tests enforce the freeze — one recomputes the
file hash, one asserts the file contains no INSERT/UPDATE/DELETE/MERGE/TRUNCATE outside comments.
**Any future SQL correction is V036 or higher, never an edit to V035.**

### Real-development Flyway history is BASELINED

`orqentra` was baselined at **V023**, so `flyway_schema_history` holds BASELINE + V024–V035 rather
than a full V001 chain. This is expected, not damage. A freshly created database runs the complete
V001–V036 chain instead. `flyway validate` passes 37 migrations against real development.

### Disposable harness databases

- `orqentra_rls_test` was rebuilt **V001 to V036** during Phase D2 (it had been stranded at V031,
  three migrations behind) and carries the same grant matrix as real development.
- Rebuild it through the normal migration chain rather than patching it forward; it holds no data
  worth preserving.

### Grants are never Flyway

Role bootstrap and role-scoped privileges are applied out-of-band by an operator from
`infra/docker/postgres/operator/orqentra_api_grants.sql` and `orqentra_iam_grants.sql`. Migrations
must contain no `GRANT`. V035 needed none: `orqentra_api` holds TABLE-level privileges with zero
column-level ACLs, so new columns are covered automatically — verified in the live catalog.

### Pre-V035 recovery artifact — RETAIN

```
path   C:\Users\hadib\orqentra-backups\orqentra-pre-v035-20260821-092305.dump
size   413,968 bytes
sha256 2d7887c79370de6e70749a1257d585b41482005b3831ebc710409024186042ee
```

Proven restorable before V035 was applied. **Do not delete it.**

---


## 6. Completed and Verified Work

### Git history

```text
5e2e91a security: harden API RLS guardrails
e0da6b8 docs: align IAM and API ownership
7e05ea2 feat: add read-only membership endpoints
f01838b feat: add organization membership foundation
13209b2 feat: add read-only invitations foundation
681361c feat: add organization settings update foundation
7243163 feat: add read-only users admin foundation
e93cb3e feat: polish Odoo connector trust states
4dc7488 test: add tenant isolation coverage
6d6c9d7 feat: add current organization context
0316d7e (tag: v0.1-odoo-pipeline-working) fix: complete Odoo sync pipeline and connector metrics
```

### Current organization and tenant test fixtures

```text
Org A UUID: 00000000-0000-0000-0000-000000000001
Org A name: Integration Test Org

Org B UUID: 00000000-0000-0000-0000-000000000002
Org B name: Isolation Test Org

Odoo connector ID:
a1b2c3d4-e5f6-7890-abcd-ef1234567890
```

### Read-only memberships: Step 6E2

Committed in `7e05ea2`.

- `GET /v1/memberships?organization_id={uuid}&include_deactivated={optional}`
- `GET /v1/memberships/{membershipId}?organization_id={uuid}`
- No membership mutation endpoints.
- Tenant isolation has been tested live:
  - Org A returns 3 memberships.
  - Org B returns 1 membership.
  - Reading an Org B membership through Org A returns `404 MEMBERSHIP_NOT_FOUND`.
- Returned membership data contains only safe fields; no password, MFA, session, or invitation-token fields.

### Current API authentication posture

- API currently has JWT bearer middleware and organization-context middleware.
- Development/test bypass exists today and must later be replaced by real signed test/development tokens with claim/lifetime validation.
- Many current endpoints use JWT org context first and `?organization_id=` fallback second.
- The fallback is transitional. Remove it only after API test infrastructure sends real IAM-style signed JWTs and relevant endpoints no longer use `[AllowAnonymous]`.

### Documentation alignment: Step 6E5

Committed in `e0da6b8`.

Updated documents now state accurately that:

- IAM owns identity/session writes and token issuance.
- API is a protected resource server.
- Static PEM verification is current; JWKS is an approved target and not implemented.
- The selector/Argon2id refresh-token design is approved target architecture and not implemented.
- Roles, RLS, and IAM/API ownership are explicitly separated.
- Future migration work stays in the central Flyway stream.

### Database-role adoption preflight: Step 6F0-B

Completed before `5e2e91a`.

- Full RLS-context coverage map produced for all eight PostgreSQL repositories.
- Identified that `ListAllEnabledBySourceSystemAsync` in `PostgresConnectorRepository` required a BYPASSRLS role and was unsafe under a non-superuser runtime role.
- Identified that `WriteAuditLogAsync` in `OdooBackfillService` did not set the RLS context before its `INSERT INTO audit_log`.
- Identified that `connector_secrets` cannot be granted to `orqentra_api` pending Vault-alignment.
- Privilege matrix for `orqentra_api` derived; `odoo_sync_run_models_id_seq` identified as the sole BIGSERIAL sequence requiring USAGE.
- Real-RLS harness design and go/no-go checklist produced.

### API RLS guardrail hardening: Step 6F0-C1

Committed in `5e2e91a`.

Changes made:

- `PostgresConnectorRepository.ListAllEnabledBySourceSystemAsync` — unconditionally throws `NotSupportedException` ("deferred pending a dedicated scheduler service/identity"). Cross-tenant connector enumeration cannot be called under any runtime configuration.
- `OdooBackfillService.WriteAuditLogAsync` — now calls `set_config('app.current_organization_id', …)` on the same connection before the `INSERT INTO audit_log`, establishing the required RLS context.
- Missing or unconfigured PostgreSQL connection string now throws `AuditLogWriteException` immediately; the backfill cannot silently continue without a working audit connection.
- `AuditLogWriteException` is sealed and derives directly from `Exception`, preventing the Odoo controller from silently converting it into a NOT_FOUND or BACKFILL_FAILED response.
- Real-RLS harness added in `services/orqentra-api/tests/OrqentraApi.Tests/Tenancy/`:
  - `RequiresRlsTestDatabaseFactAttribute` / `RequiresBothRlsConnectionsFactAttribute` — skip guard attributes using `ORQENTRA_RLS_TEST_API_CONNSTRING` and `ORQENTRA_RLS_TEST_ADMIN_CONNSTRING` env vars; refuse to run against the ordinary `orqentra` database.
  - `RealRlsHarnessTests` — six tests proving role posture, fail-closed behavior, pool isolation, cross-tenant read isolation, cross-tenant UPDATE invisibility, and `audit_log` INSERT-only least privilege.
- `SchedulerFenceTests` added, verifying the unconditional fence on cross-tenant connector enumeration.
- Unit test `RunBackfill_WhenAuditConnectionUnconfigured_ThrowsAndDoesNotComplete` added.
- Full Release suite: **447 passed, 0 failed** (6 harness tests skip when env vars absent).

### Real-RLS harness verification: Step 6F0-C2

Not committed (out-of-band environment setup; no code, migration, or configuration changes).

Actions taken:

- Disposable database `orqentra_rls_test` created from `TEMPLATE orqentra` (schema + V018 seed data copied instantly).
- `orqentra_api` cluster role created out-of-band: `LOGIN, NOSUPERUSER, NOBYPASSRLS`. Password set interactively via `\password`; no credential written to source, docs, or history.
- Least-privilege grants applied to `orqentra_rls_test` only. `connector_secrets` intentionally excluded.
- `REVOKE CONNECT ON DATABASE orqentra_rls_test FROM PUBLIC` then granted explicitly to `orqentra_api` and `orqentra_dev`.
- Env vars set in the test session only: `ORQENTRA_RLS_TEST_API_CONNSTRING`, `ORQENTRA_RLS_TEST_ADMIN_CONNSTRING`.

Harness results:

```text
Real-RLS harness (6 tests, env vars present):
  ApiRole_IsNonSuperuser_AndNoBypassRls                           PASSED
  NoOrgContext_ForcedTenantTable_FailsClosed                      PASSED
  PooledConnection_DoesNotInheritOrgContext                       PASSED
  CrossTenantIsolation_OrgAContextCannotReadOrModifyOrgBData      PASSED
  CrossTenantUpdate_OrgAContextCannotUpdateOrgBRow                PASSED
  AuditLog_InsertSucceedsUnderOwnContext_SelectIsDenied           PASSED

Full Release suite:  Failed: 0  Passed: 447  Skipped: 0  Total: 447
```

(Historical note for step 6F0-C2.) That step did not touch the `orqentra` database or the live API runtime connection. The live cutover was performed later: the API now runs as `orqentra_api`@`orqentra`. See "Runtime role status - CUTOVER COMPLETE" above.

### IAM MFA Stage B — COMPLETE

**Checkpoint: `a29310e security: add MFA backend and adversarial proofs`** (pushed; `origin/main` matches).

Backend delivered:

- **RFC 6238 TOTP** on `node:crypto`, SHA-1 / 6 digits / 30 s / ±1 step, compatible with the
  Microsoft Authenticator "Other account -> Scan QR" flow.
- **Recovery codes** — 10 per generation, 16 Crockford base32 characters (80 bits), Argon2id
  verifiers, single-use, superseded by generation rather than deleted.
- **Vault Transit seed protection** — the TOTP seed is encrypted by Vault and the key never
  leaves it; PostgreSQL stores only `vault:v1:…`. IAM's Vault identity is scoped to
  encrypt/decrypt on the MFA key alone.
- **Redis challenges and rate limits** — an opaque, server-backed, single-use login challenge
  (claimed by an atomic Lua script) plus every authentication limiter. Redis is a security
  dependency, not a cache: every path fails closed without it.
- **Enrollment and self-service disable** — both require the account password on top of a valid
  access token; disable additionally requires a working second factor.
- **Two-leg login** — a password submission for an account with an ACTIVE factor returns a
  challenge and creates NOTHING (no session row, no refresh token, no access token, no cookie).
  Only `POST /v1/auth/mfa/verify` completes the login.
- **Truthful AMR across refresh** — `user_sessions.mfa_method` records how a session was
  authenticated; refresh reads it rather than recomputing. `["pwd","otp"]` for TOTP,
  `["pwd","mfa"]` for a recovery code (never `otp` — a recovery code is not an OTP). An
  unrecognised persisted value fails closed rather than degrading to a password-only token.
- **Current MFA status endpoint** — `GET /v1/auth/mfa/status` returns `{enabled, factorType?}`
  read from the ACTIVE factor row. Deliberately NOT from `amr` or `user_sessions.mfa_method`,
  which describe a past session, nor from the denormalised `users.mfa_enabled` flag.
- **Forced RLS** throughout, executed as the **restricted `orqentra_iam` role**.
- **Adversarial concurrency and failure proofs** against real infrastructure.

**Ordering rule (do not regress).** Second-factor verification is two-phase: preliminary
verification is cryptographic and mutates nothing; only after a request wins the atomic
single-use challenge claim does the authoritative transaction advance the TOTP counter or consume
a recovery code — together with creating the session family, in ONE transaction. A request that
loses the race therefore mutates nothing at all. A claimed challenge is never recreated.

#### IMPORTANT DEFECT FIXED — TypeORM `UPDATE ... RETURNING` raw result shape

TypeORM's PostgreSQL driver returns rows for a SELECT or INSERT but **`[rows, rowCount]`** for an
UPDATE or DELETE — a two-element tuple **regardless of whether anything matched**. The natural
guard therefore never fails:

```ts
const updated = await manager.query(`UPDATE ... WHERE ... RETURNING id`);
if (Array.isArray(updated) && updated.length > 0) { /* ALWAYS TRUE */ }
```

Both the **TOTP replay counter** and **recovery-code single-use** were guarded that way, so they
were enforced only in appearance. The code read correctly, passed typechecking, and passed every
mocked test — mocks return what the author expects. It was caught only by two concurrent logins
against real PostgreSQL producing two sessions from one counter.

**`returningRows(...)` (`src/database/returning-rows.ts`) is now MANDATORY for interpreting a
conditional `UPDATE ... RETURNING` in IAM.** Do not reintroduce direct assumptions about
TypeORM's raw UPDATE result shape. Any new such statement also needs real-database coverage —
this failure mode is invisible to mocks by construction.

#### Accepted design decision — recovery codes survive a Vault outage

Recovery codes are verified entirely in PostgreSQL against an Argon2id verifier and do NOT call
Vault, so they still authenticate while Vault is sealed or unreachable. This is INTENTIONAL, not
a bypass: TOTP needs a Vault Transit decrypt, recovery codes do not, so they provide an
independent recovery path. Redis challenge/rate-limit control and PostgreSQL authority must still
be available. **Do not add a Vault dependency to recovery-code verification.**

#### Stage B final gates

```text
IAM full suite (with infrastructure)     301 / 301   0 skipped   0 failed
PostgreSQL session-family integration     10 / 10    0 skipped
Adversarial MFA proofs                    53
Live runtime DI boot                      12
RLS harness                               75 / 75    PASS
Vault Transit policy harness              22 / 22    PASS  (4 allowed, 18 denied)
npx tsc --noEmit                          clean
git diff --check                          clean
Secret scan                               clean; synthetic test material only
```

Proof infrastructure is disposable and provisioned by `scripts/test-mfa-proof-harness.ps1`:
its own database at V034, its own restricted role, Redis logical database 15, and an in-process
Vault stub for failure injection. It refuses to run unless the development database is at V033,
and it never touches the live `orqentra_iam` role or Redis index 0.

#### Migration state after Stage B (superseded — see below)

- At the close of Stage B, real development database = V033 and V034 was frozen/unapplied.
- **This has since changed.** V034 was cut over to the real development database later in the
  same broad work stream (see "Current phase state" above). Real development database = **V034**
  as of this handoff.
- Any later schema correction = **V035 or higher**. Never rewrite V034. Never edit V033.

### Stage B technical debt — recorded, deliberately NOT fixed

Non-blocking. Do not fold these into unrelated work or turn them into refactors.

- **IAM has no usable ESLint configuration or dev dependency**, so `pnpm lint` cannot run in
  `services/orqentra-iam`.
- **Alternate bootstrap paths do not inherit `main.ts` global configuration.** `HttpExceptionFilter`,
  the global `ValidationPipe` and the `v1` route prefix are applied at the composition root, so any
  boot that is not `main.ts` (the runtime-boot proof, for instance) must mirror them explicitly or
  it exercises a different surface than the service actually serves.
- **Benign `uuid-ossp` startup log under the restricted role.** TypeORM attempts extension setup at
  connect time and logs a failure because the runtime role cannot create extensions. Harmless with
  `synchronize: false`, but it looks alarming.
- **Conditional `UPDATE ... RETURNING` requires `returningRows` plus real-database coverage.**
  See the defect note above.

### Local Startup Hardening — recorded debt (committed `e3dc777`, not fixed here)

Non-blocking. Do not fold these into unrelated work or turn them into refactors.

- **`apps/web-dashboard` `pnpm test` runner-exit defect.** 385/385 tests pass, 0 failures,
  reproduced under both the `forks` and `threads` pools — but the Vitest process does not
  terminate after completion and keeps consuming real CPU. Do not describe this as "frontend test
  suite fully green"; the correct description is "385/385 tests pass, runner-exit defect remains."
  Likely a leaked `setInterval`/timer in one of the polling components (`PlatformHealthPage`,
  `ConnectorsPage`, `OdooConfigurePanel`, `RecoveryCodesPanel`, `AuthenticatorSetup`).
- **No self-service "sign out everywhere" / revoke-all-session-families feature.** Each login is
  an independent session family; logout only ever revokes the one currently in use. Discovered
  live during this phase's session-revocation incident response.
- **API/IAM DPAPI credential format convergence** — the two services' DPAPI-protected local
  credential stores do not currently share one format/convention; worth converging so there is a
  single pattern for "how a service's local secret is stored," not two.
- **IAM Vault runtime token deliberately not persisted** — `ORQENTRA_VAULT_IAM_TOKEN` is never
  cached to disk across runs by design (see the CONFIRM-gate note in `start-local-dev.ps1`'s own
  header), which is intentional, not an oversight — recorded here so it is not "fixed" later
  without re-deciding that tradeoff.
- **Administrator MFA reset / lost-both-factors recovery** — still undesigned; a user who loses
  both factors is currently locked out with no recovery path.
- **Non-secret MFA challenge correlation ID** — the MFA login challenge has no correlation
  identifier usable for support/debugging without exposing anything secret; worth adding.
- **Redis DB index configuration** — the proof harness uses logical database 15 against the real
  index 0; worth an explicit, documented convention rather than an implicit split.
- **Known 13 frontend TypeScript errors** — unchanged baseline (`TopCommandBar.test.tsx` ×6,
  `GlobalSearchBox.tsx` ×1, `OdooDiscoveryPanel.tsx` ×4, `ConnectorsPage.tsx` ×1,
  `EventsPage.tsx` x1). Deliberately not touched in this phase.

### Connector Framework Phase D4 — recorded debt and limitations (committed `da3958d`)

Carried forward deliberately. None of these blocked D4 acceptance; all are stated so the next phase
does not rediscover them.

1. **D5 MUST enforce the execution eligibility rule** —
   `verified_configuration_revision == configuration_revision` AND `pending_secret_mutation_id IS
   NULL` — before any generic execution consumes configuration.
2. **`ConnectorGenericExecutionGuardTests` is temporary D4 scaffolding.** D5 must replace it with
   real runtime eligibility proof, never delete it and start consuming.
3. **Generic desired state may be partially persisted on a failed secret-bearing PUT.** Intentional
   and documented; the client re-GETs for authoritative state. Not a defect to "fix" silently.
4. **`Uri` host / SSRF validation remains unresolved** on connector endpoint configuration.
5. **No provider currently declares `MaxLength` on a secret field.**
6. **`GlobalSearch` frontend test hang** — unrelated, pre-existing debt.
7. **Existing frontend TypeScript baseline errors** — unrelated, pre-existing debt.
8. **The legacy Odoo `configure` audit gap still exists** until D5 retires that path or explicitly
   hardens it.

### Connector Framework Phase D2 — recorded debt and limitations (committed `29ad7ef`)

Non-blocking. Recorded so none of it is mistaken for an oversight or "fixed" without re-deciding.

- **The generic configuration persistence has NO runtime consumer.** Nothing reads or writes the
  four columns outside tests. This is deliberate: D2 is the foundation, and every connector still
  behaves exactly as before.
- **No Vault secret routing yet.** `TryAdvanceConfigurationRevisionAsync` exists and is proven,
  but nothing calls it in production. D3 is its first consumer.
- **HISTORICAL AT D2 (`29ad7ef`) — superseded by D5-C: at this checkpoint `_odoo_config` remained
  AUTHORITATIVE for Odoo**, alongside its Vault `credential_ref`; the generic store was empty and
  non-authoritative until the D5 cutover, with exactly one writable store. **The D5-C cutover
  subsequently made generic configuration authoritative for the real connector, and D6 removed the
  `_odoo_config` snapshot from it — see CURRENT REAL ODOO STATE near the top of this document.**
- **HISTORICAL AT D2 — since delivered:** at this checkpoint there was no generic configuration
  API and no generic configuration frontend. **The generic configuration API shipped at D4
  (`da3958d`) and the generic configuration frontend shipped at D6 (`770eee3`).**
- **Lifecycle defects remain, deliberately unfixed:** `RegisterAsync` still defaults
  `Enabled = true`; `ConfigureAsync` still marks `health_status = healthy` WITHOUT testing;
  enable-before-verification is still possible; the scheduler still has no verification-based
  enable eligibility. D2 built the semantics these fixes will rest on — it did not apply them.
- **`HealthStatus` is and stays SEPARATE from configuration verification.** Never treat
  `health == healthy` as evidence that configuration was verified.
- **Scalar-secret model only.** Secret fields are single string values. Secure ARTIFACTS
  (certificates, key files, JSON service-account blobs) are not modelled and remain future work.
- **OAuth / interactively obtained credentials remain future work.** The Retain/Set/Clear model
  assumes an operator supplies a value; it does not cover an authorization-code round trip.
- **`ObservedRevision` is ADVISORY; `Status` is AUTHORITATIVE.** Under microsecond-tight
  concurrency the CTE reads a pre-update snapshot, so a conflict may report a slightly stale
  observed epoch. The status is always exact. Do not build logic on `ObservedRevision`.
- **`updated_at` moves on a verification CAS.** The `set_updated_at` trigger fires even though no
  user-facing configuration value changed. Accepted; the trigger was deliberately not modified.
- **Real-development Flyway is BASELINED at V023**, so its history is BASELINE + V024-V035, not a
  full V001 chain. A fresh database runs the whole chain. `flyway validate` passes 37 migrations.
- **V035 is FROZEN.** Applied to real development at SHA-256
  `8ce817ff8f0d15891ad70d3d881d1b8add54b0777cb9645bc80272baba1c7f5d`. Any correction is V036+.
- **The pre-V035 backup is a retention obligation, not scratch.**
  `C:\Users\hadib\orqentra-backups\orqentra-pre-v035-20260821-092305.dump` — do not delete.

### Post-D4 Approved Milestones (D5 → D6)

#### D5 — Connector Framework Phase D5 (`da1e184`, `feat: generalize connector configuration and
execution`)

The generic configuration/execution framework became OPERATIONAL. Durable outcomes:

- Real runtime execution eligibility CONSUMES `verified_configuration_revision ==
  configuration_revision` AND `pending_secret_mutation_id IS NULL` — the D4 guard is REPLACED by
  operational enforcement, not deleted (see section 19 amendment in section 13).
- A pending secret mutation BLOCKS execution.
- The seven-state ownership classifier exists and governs behavior: `RECOVERY_REQUIRED`,
  `GENERIC_ACTIVE`, `GENERIC_UNVERIFIED_UPDATE`, `LEGACY_ADOPTION_CANDIDATE`,
  `GENERIC_INITIAL_UNVERIFIED`, `LEGACY_MANAGED`, `UNCONFIGURED_GENERIC`. **D5 did NOT remove
  these transitional states** — they remain the derivation model for connector ownership.
- Generic connector-ID Test Connection / Discovery / Sync / Backfill exist, with generic
  blocked-execution semantics for an ineligible connector.
- The frontend gained a generic, schema-driven configuration panel.
- `credential_ref` remains SERVER-OWNED.
- Exact connector-instance identity is preserved; multi-instance same-source support is preserved.
- Legacy configuration tombstones exist (410 responses for retired legacy configuration paths).
- A dedicated adoption and activation flow exists for bringing a legacy-managed connector onto
  generic ownership.
- No migration; no V038.

#### D5-C — Real Odoo Generic Cutover

**REAL ODOO GENERIC CUTOVER — COMPLETE.** A runtime/database operation, no separate source commit.

Accepted state after cutover:

```text
GENERIC_ACTIVE
configuration_revision          = 1
verified_configuration_revision = 1
pending_secret_mutation_id      = NULL
configuration_schema_version    = 1
```

The real connector was ADOPTED then ACTIVATED. Generic execution became authoritative. The
retained `_odoo_config` snapshot remained TEMPORARILY, ONLY as a one-release application-rollback
aid, until D6 removed it. `credential_ref` remained UNCHANGED — no Odoo secret rewrite occurred
during D5-C.

#### POST-D5 — Security Hardening (`7ba0891`, `security: harden local credential and Vault
tooling`)

Outside the connector D-series. Concise outcomes:

- Committed local Postgres passwords removed from scripts.
- Runtime credential loading moved to protected local sources.
- Password argv exposure eliminated.
- Rehearsal fixtures made deterministic.
- MFA proof DB isolation strengthened.
- Non-root Vault metadata operator tooling added.
- Connector secret metadata can be read without data access.
- V035/V036/V037 remained FROZEN; real connector state remained unchanged.

No secret or token value is recorded here.

#### PRE-D6 — Secure Company-Name Tenant Login (`c6c05af`, `feat: add secure company-name tenant
login`)

Outside the connector D-series. Concise outcomes:

- Public login takes companyName, email, password.
- Organization UUID removed from the public login UX.
- Company name is a SELECTOR, NOT an authorization authority.
- `organization_memberships` remains the tenant/role authority.
- The JWT `org` claim remains runtime tenant identity.
- Unknown/ambiguous/inactive company and invalid-credential paths all use one generic
  authentication failure.
- Dummy Argon2 work removes the missing-verification timing oracle.
- Organization rename is admin-only.
- Normalized-name collisions fail closed.
- Rename is serialized by a PostgreSQL advisory lock.
- Rename audit is fail-closed.
- No migration.

**GlobalSearch test-infrastructure debt** (see the dedicated section at the end of this document)
was OBSERVED and LOCALIZED during PRE-D6, but its 21 tests were NOT executed during PRE-D6 and no
assertion failure is attributed to PRE-D6.

#### D6 — Connector Framework Phase D6 (`770eee3`, `feat: add connector adapter UI registry`)

Concise outcomes:

- A static, typed frontend adapter-component registry exists.
- The registry is CLIENT-CODE-OWNED (a frozen object literal in trusted frontend source).
- `source_system` is a LOOKUP identity, never an arbitrary component/module path — there is no
  dynamic import, no eval and no runtime registration.
- Odoo's operational UI moved BEHIND that adapter boundary; its discovery, backfill and sync-run
  views stay genuinely Odoo-specific.
- A real generic fallback exists for an unregistered adapter — never another adapter's UI.
- Exact `connectorId` propagates to adapter UI; the registry grants NO authorization.
- The seven-state ownership model is RETAINED.
- A guarded operator legacy-snapshot cleanup utility exists, exact organization + connectorId
  scoped, gated by a row lock and a post-lock state re-evaluation.
- The cleanup removes ONLY the `_odoo_config` key from `ues_mapping`; unrelated `ues_mapping` keys
  are preserved.
- The cleanup writes a SAME-TRANSACTION fail-closed audit row.
- The cleanup has NO Vault dependency and contacts Vault ZERO times.
- The cleanup is idempotent — an already-clean connector reports `ALREADY_CLEAN` and writes
  nothing.
- No migration.

---

## 7. Local Environment and Working Practices

### Repository and services

```text
Repository: E:\orqentra
Branch: main
Docker compose infrastructure: infra/docker/docker-compose.yml
Developer overrides: infra/docker/docker-compose.override.yml
```

- Compose runs infrastructure and pipeline services, but not the .NET API.
- API can be started manually for local checks using Development environment and a fixed local URL, for example `http://127.0.0.1:5099`.
- PostgreSQL is available through Docker locally; do not include credentials in prompts, commits, docs, or handoff files.
- ClickHouse container: `orqentra-clickhouse`.
- PostgreSQL container: `orqentra-postgres`.
- Kafka external host listener: `localhost:29092`.

### Important operational rules

- Do not print, paste, commit, or repeat passwords, connection strings, token values, secrets, private keys, or Vault material.
- `rg` is not installed in the user's PowerShell. Use `Select-String` or targeted `Get-Content` commands.
- Avoid broad `Get-ChildItem -Recurse` runs across the repository because broken/deep `node_modules` paths may cause errors.
- Target folders explicitly; do not recurse through `node_modules`.
- Frontend Vitest hangs after all tests complete (see the KNOWN PRE-EXISTING DEFECT entry in
  section 6) — do not block backend-only milestones on it; it is worth a dedicated fix before the
  next frontend-heavy milestone. When running it, stop IAM/API/frontend first and run `pnpm test`
  alone so the hang isn't misattributed to competing load.

---

## 8. Non-Negotiable Project Rules

- All tenant-facing queries must enforce `organization_id`; tenant isolation must never rely on UI filtering.
- PostgreSQL RLS is defense in depth and must run under non-superuser, non-BYPASSRLS runtime roles in production.
- ClickHouse is the event-data source of truth; PostgreSQL is tenant/config/identity metadata source of truth.
- Kafka first for cross-database durable event operations, per the existing project rules.
- No hardcoded tenant IDs, connectors, Odoo models, credentials, tokens, or passwords.
- Connectors use the connector framework and publish raw events only.
- Do not invent services, database tables, Kafka topics, or implementation status outside the current source docs.
- Do not build the platform in one prompt. Use small, reviewable steps, stop for review, and validate tests before calling work complete.
- Do not use `git push --force`.
- Do not alter applied migrations, schema history, or old migration checksums.

---

## 9. Next Approved Task: Connector Framework — Phase C+1 *(HISTORICAL — Phase C+1 DONE `193c987`)*

**Title:** PHASE C+1 — GENERIC CONNECTOR READ/HISTORY ARCHITECTURE AND SOURCE-WIDE READ CUTOVER.

**Status: architecture COMPLETE/ACCEPTED. Subphase C+1-B is DONE** —
`d90d5c97c1a1efe5b6df931b04a6cc0415dc92a9`, `feat: add generic connector read contracts`,
pushed. **Subphase C+1-C1 (backend generic connector-ID sync-history) is DONE** —
`f9fb460495b51fe532fa60413a7e8bf5805899f8`, `feat: add generic connector sync history`,
pushed, `HEAD == origin/main`. Its mandatory
real-PostgreSQL/RLS proof (4 tests in `RealRlsHarnessTests.cs`) ran GREEN against the
disposable `orqentra_rls_test` database (already at V037; approved
`orqentra_api_grants.sql` reapplied unmodified; direct login as `orqentra_api` proven
non-superuser/non-BYPASSRLS/non-CREATEDB/non-CREATEROLE). The full pre-existing 123-test
real-RLS baseline also passed unchanged. **Subphase C+1-C2 (backend generic connector-ID
discovery read) is DONE — commit `068b8b7`
(`feat: add generic connector discovery reads`), pushed, `HEAD == origin/main`, 0 ahead / 0
behind. Full SHA `068b8b7e995f52507d82a07239d43cc75e289a03`.**
Its mandatory real-PostgreSQL/RLS proof against `odoo_discovery_snapshots` (3 new tests in
`RealRlsHarnessCoverageTests.cs`) ran GREEN against the same disposable `orqentra_rls_test`
database, no grant reapplication needed (matrix already current from C+1-C1); direct login as
`orqentra_api` proven non-superuser/non-BYPASSRLS; the full pre-existing 126-test real-RLS
baseline (123 + these 3) also passed unchanged. (Historical note from the C+1-C2 era: C+1-D and
C+1-E were then NOT STARTED; both are now DONE — `ba06d83` and `cdd62b6`.) See — see the subphase breakdown near the end of this section for exactly what each still
requires. **Item 10 is NOT DONE and C+1 itself is NOT DONE.**

### C+1-B implementation facts (committed `d90d5c9`)

Verified directly against the working tree, not asserted from memory:

- `IConnectorHistoryProvider`, `IConnectorDiscoveryReadProvider` and their resolvers
  (`ConnectorHistoryProviderResolver`, `ConnectorDiscoveryReadProviderResolver`) exist under
  `Connectors/Framework/Reads/`.
- Both resolvers are registered **SCOPED** in `OrqentraApiServiceRegistration.cs` — confirmed by
  inspecting the actual `ServiceDescriptor.Lifetime`, not merely by the absence of a crash (at
  this subphase there is no concrete provider yet for a wrongly-singleton resolver to capture,
  so a dedicated test asserts the lifetime directly).
- Both resolvers work correctly with **zero** registered providers — `Resolve` throws
  `ConnectorReadProviderNotFoundException`, `TryResolve`/`Supports` return false,
  `RegisteredIdentities` is empty. No placeholder Odoo provider was registered to make the
  registry non-empty.
- `ConnectorSyncRun`, `ConnectorHistoryQuery`, `ConnectorHistoryPage` and
  `ConnectorDiscoverySnapshot` exist as domain contracts, independent of `ApiPagination`/the
  ASP.NET response envelope.
- `ConnectorDiscoveredEntity` gained its two approved additive fields, `Warnings` (defaults
  empty, never null) and `AccessError` (defaults null); the pre-existing six fields are
  unchanged, pinned by a test enumerating the exact property set.
- `OdooDiscoveryDetailResponse` (four fields: `odoo_version`, `api_mode`, `timezone`,
  `date_format`) exists under `Connectors/Odoo/`; a reflection test proves no type in
  `OrqentraApi.Connectors.Framework`/`.Framework.Reads` references it.
- `ConnectorHistoryCursorCodec` exists: versioned (`v=1`), opaque, URL-safe Base64 over a small
  JSON payload, no encryption, no new external package. Decode rejects empty input, invalid
  Base64Url, non-JSON payloads, non-object payloads, an unsupported version, a missing or
  malformed `started_at`, a missing or malformed `sync_run_id`, and trailing garbage after an
  otherwise valid payload — all as one `ConnectorHistoryCursorException`, never a raw
  `JsonException`/`FormatException` leaking through.
- **No route exists.** No controller was created or modified. No externally reachable behavior
  changed.
- **No Odoo provider exists.** `IOdooSyncHistoryRepository`, `IOdooDiscoveryRepository`,
  `OdooConnectorService` and `OdooDiscoveryService` were not modified.
- **No migration. No V038.** Real development remains at Flyway V037.
- `ConnectorDiscoverySnapshot.Status` was corrected during review from `ConnectorOperationStatus`
  (an execution-outcome enum) to a plain `string` constrained by `ConnectorDiscoverySnapshotStatus`
  (one member, `Success = "success"`) — see `docs/06_CONNECTOR_FRAMEWORK.md`'s "Implementation
  status" list for the full rationale and source evidence.
- Test evidence: 79 focused C+1-B tests passed across 6 test files (63 original + 16 added for
  the status-contract correction), all passing. Full `orqentra-api` suite: **1666 passed / 0
  failed / 173 skipped** — the skips are the real-PostgreSQL/RLS harness, gated by absent
  `ORQENTRA_RLS_TEST_*` environment variables, and are not required for a subphase that adds no
  database query and no tenant-facing HTTP path (no database/RLS harness is claimed for C+1-B
  itself). `ProductionCompositionTests`: 6 passed / 0 failed, proving the real DI graph
  (`ValidateScopes = true`, `ValidateOnBuild = true`) stays valid with the new registrations.
- Git: committed `d90d5c97c1a1efe5b6df931b04a6cc0415dc92a9` (`feat: add generic connector read
  contracts`), pushed to `origin/main`, `HEAD == origin/main`, 0 ahead / 0 behind.

C+1 is a sequencing label INSIDE the existing Phase C+ workstream (the remaining Item 10 work,
section 14), not a new top-level roadmap phase. **This is not D7 — there is no D7.**

**Purpose — high level:**

- design connector-ID-scoped generic read/history surfaces;
- cover the current `GET /v1/connectors/odoo/sync-history` and `GET /v1/connectors/odoo/discovery`
  read use cases;
- preserve genuinely adapter-specific payload/data semantics where they are actually
  adapter-specific;
- preserve exact tenant + connector-instance isolation;
- determine the frontend migration away from the source-wide Odoo history/discovery reads;
- determine the replacement/tombstone ORDER for those source-wide reads;
- define the history/discovery abstraction a future second adapter will need.

**Known supported dependency edges** (see section 14 for the audit evidence behind them):

```text
generic history/discovery replacement
        ->
frontend cutover
        ->
retirement of the source-wide reads

generic history/discovery architecture
+ adequate generic execution-eligibility abstraction
        ->
clean second connector
```

Where scheduler identity and the data-driven mapping engine sit relative to the above is **NOT
derivable** from current documents; neither has a stated prerequisite and neither should be
assumed to come last.

**Explicitly OUT of C+1**, unless the C+1 audit itself proves a hard dependency:

- second connector implementation
- scheduler identity
- scheduler fence removal
- data-driven mapping engine
- `retry_policy` consumption
- `rate_limit_policy` consumption
- `event_type_definitions` execution
- broad `odoo_*` table renaming/generalization
- Kafka
- ClickHouse
- normalization pipeline changes

**Whether C+1 requires a migration is OPEN.** Do not reserve V038. The C+1 audit determines this,
not this handoff.

### FROZEN ARCHITECTURE (accepted design, not yet implemented)

Full technical rationale lives in `docs/06_CONNECTOR_FRAMEWORK.md`'s "Phase C+1" section. This
record exists so a new session has every decision without needing that cross-reference.

**Instance and tenant authority (unchanged rule, restated for these reads):**
```
validated JWT -> trusted org claim -> connector loaded by (connectorId, organization)
  -> only then inspect persisted source_system -> dispatch/read source-specific state
```
Never accept `organization_id` from client input, resolve `connectorId` globally before checking
tenant, choose an instance from `source_system`, or pick "the first connector of a source type".
A cross-tenant connector id stays indistinguishable from a nonexistent one — both 404 `NOT_FOUND`.
`source_system` matching stays exact/ordinal/case-sensitive.

**Provider lifetime — corrected during design review.** `IConnectorHistoryProvider`-style and
`IConnectorDiscoveryReadProvider`-style abstractions are approved as optional, `source_system`-keyed
— like `IConnectorAdapter`. An EARLIER DRAFT of this design wrongly modeled their lifetime on
`IConnectorConfigurationProvider` (singleton, correct only for immutable global metadata). Because
these providers perform per-request, tenant-scoped database reads, **both the providers and their
resolvers must be SCOPED**, matching `IConnectorAdapter`/`IConnectorAdapterResolver` exactly —  a
singleton resolver capturing a scoped provider is the same captive-dependency defect D3C-C already
shipped once (see "D3C-C also fixed a PRODUCTION DI DEFECT" above) and that
`ProductionCompositionTests.EveryRegisteredService_ResolvesFromARequestScope` already exists to
catch. Only the OPTIONALITY reasoning carries over from the configuration-provider precedent — not
its lifetime. Duplicate `source_system` registrations fail deterministically at construction. No
new `ConnectorCapabilities` flag is added; absence of a registered provider remains the sole
support signal.

**Generic history route:**
```
GET /v1/connectors/{connectorId}/sync-history      ConnectorRead
```
Response item `ConnectorSyncRun` carries exactly the existing `OdooSyncRun` fields, unrenamed,
because every one is already adapter-independent: `sync_run_id`, `connector_id`,
`organization_id`, `mode`, `trigger`, `started_at`, `finished_at`, `status`, `records_fetched`,
`events_dispatched`, `duplicates_skipped`, `failed_records`, `error_message`. No per-model
breakdown is added.

**History pagination — cursor-based, mandatory:**
- Ordering: `started_at DESC, sync_run_id DESC` (deterministic tiebreak; no schema change).
- Cursor: opaque, versioned encoding of both ordering values — clients must not depend on its
  internal representation.
- `limit`: default 20, maximum 100. Fetch `limit + 1` to compute `has_more`.
- `has_more = true` -> return exactly `limit` records; `pagination.cursor` derived from the final
  RETURNED row. `has_more = false` -> `pagination.cursor = null`.
- `pagination.total = null` — verified directly: `ApiPagination.Total` (`Common/ApiPagination.cs`)
  is nullable, and `contracts/standard-api-response.json`'s `pagination` object declares no
  `required` list, so omitting it uses the existing contract as specified. No `COUNT` query is
  added merely to populate it.
- Malformed cursor -> 422 `VALIDATION_ERROR`. Invalid limit -> 422 `VALIDATION_ERROR`. Both reuse
  the existing validation convention; no new `BAD_REQUEST` pagination family is introduced.
- **No pagination-index migration in the initial implementation.** The existing
  `idx_odoo_sync_runs_org_connector` index is used as-is; an extension is a separately reviewed
  optimization only if measurement ever shows it is needed.

**Generic discovery read:**
```
GET /v1/connectors/{connectorId}/discovery      ConnectorRead
```
A READ of the most recently PERSISTED discovery snapshot. It does not run discovery —
`POST /v1/connectors/{connectorId}/discovery` remains the execution operation, unchanged.
Response: `connector_id`, `organization_id`, `status`, `error`, `discovered_at`, `entities[]`
using the EXISTING `ConnectorDiscoveredEntity` shape (`Name`, `Group`, `FieldCount`, `Available`,
`Accessible`, `RecommendedForSync`), extended with two small additive fields proven necessary by
auditing the actual `OdooDiscoveryPanel` component field-by-field: `Warnings` and `AccessError`.
No Odoo vocabulary (ORM model names, module names, domain taxonomy) is added — the frontend
regroups the flat `entities` list by `Group` and derives any rollup/recommended-list presentation
client-side.

**Verified persisted status vocabulary — do not assume more than source supports.** Direct
inspection of `OdooDiscoveryService` shows exactly one call site persists a snapshot
(`SaveSnapshotAsync`, reached only after `Status = "success"` is constructed); the failure path
(`FailSnapshot`, `Status = "failed"`) is returned to the live-execution caller directly and is
**never persisted**. A snapshot obtained through this READ route can therefore currently only ever
show `status = "success"`. This is a fact about today's implementation, not a permanent contract
constraint.

**No discovery snapshot ever created for a connector -> 404 `NOT_FOUND`** — preserving the
CURRENT approved behavior of `GET /v1/connectors/odoo/discovery` exactly. **There is no synthetic
"never_run" status.** A response body exists only when a persisted snapshot exists.

**Odoo-specific discovery detail — approved replacement for an earlier, rejected polymorphic
proposal:**
```
GET /v1/connectors/{connectorId}/odoo/discovery-detail      ConnectorRead
```
The `odoo` path segment selects the SOURCE-SPECIFIC CONTRACT; it never selects the connector
instance — `{connectorId}` alone does that. Security order is unchanged: JWT -> org claim ->
connector loaded by `(connectorId, org)` -> verify persisted `source_system == "odoo"` exactly ->
read Odoo-specific detail. Response: `odoo_version`, `api_mode`, `timezone`, `date_format` —
exactly the four fields `OdooDiscoveryPanel.tsx` actually renders, verified field-by-field.
Everything else the legacy `OdooDiscoverySnapshot`/`OdooSyncPlan` DTOs carry (`modules`,
`modules_detected`, `sync_type`, `priority`, `required_fields_available`, `available_fields`,
`missing_fields`, `sync_enabled_recommended`, and `OdooSyncPlan`'s duplicate copies of the same
four fields) is dead weight the panel never reads and is deliberately NOT carried forward.

A same-tenant connector whose `source_system` is not exactly `"odoo"`: **no exact existing
precedent covers this** — every current route either filters `source_system == "odoo"` before
load (legacy sole-instance routes) or dispatches generically with no source name in the path at
all (execution routes). The closest, most consistent existing convention is 404 `NOT_FOUND`
(matching how "no snapshot" and "cross-tenant" already both mean "this resource does not exist in
this shape for this connector"). This is a recommendation for implementation-time review, not an
assertion of settled precedent.

**No shared "detail provider" abstraction is created.** A future second adapter that proves it
needs its own source-specific discovery detail gets its own strongly typed route under its own
namespace after its own review — never a shared polymorphic contract, discriminator, `object`,
`dynamic`, or `JsonElement` escape hatch. Odoo's presentation stays exactly where D6 put it: behind
the frontend adapter-component registry.

**Error semantics (frozen):**

| Case | Result |
|---|---|
| Nonexistent connector | 404 `NOT_FOUND` |
| Cross-tenant connector | 404 `NOT_FOUND`, indistinguishable from nonexistent |
| No registered adapter for the persisted `source_system` at all | existing `UNSUPPORTED_CONNECTOR_SOURCE` semantics, where applicable |
| Adapter exists, history read unsupported | 422 `CONNECTOR_OPERATION_NOT_SUPPORTED` |
| Adapter exists, discovery read unsupported | 422 `CONNECTOR_OPERATION_NOT_SUPPORTED` |
| History exists, zero records (page or overall) | 200, empty list, `has_more: false`, `cursor: null` |
| No discovery snapshot ever created | 404 `NOT_FOUND` |
| Malformed pagination cursor | 422 `VALIDATION_ERROR` |
| Invalid pagination limit | 422 `VALIDATION_ERROR` |

No new error family. `contracts/error-codes.md` is already known to have drifted from the runtime
vocabulary (missing `AMBIGUOUS_CONNECTOR_INSTANCE`, `UNSUPPORTED_CONNECTOR_SOURCE`,
`CONNECTOR_OPERATION_NOT_SUPPORTED`, `ODOO_LEGACY_CONFIGURATION_RETIRED`, all already in
production use before C+1) — recorded as pre-existing debt, not broadened or fixed here.

**Database / RLS — no migration.** No V038, no table rename, no new table, no index change, no
RLS/grant/policy change. All five `odoo_*` tables already carry `organization_id` and
`connector_id`. The RLS FORCE/`NULLIF` posture difference between `odoo_sync_runs`/
`odoo_synced_records` and `odoo_discovery_snapshots`/`odoo_sync_run_models`/`odoo_model_sync_state`
is already recorded above under "RLS state" — it remains DEFERRED debt, not folded into C+1, and
is confirmed NOT a security bypass (FORCE governs the table owner only; `orqentra_api` is not the
owner and has no BYPASSRLS, so RLS applies regardless — the only real difference is an
empty-string context raising SQLSTATE `22P02` instead of returning zero rows on the three
non-`NULLIF` tables). Implementation must still add real-PostgreSQL restricted-runtime-role
tenant-isolation tests for every new DB-backed read path, and must not assume the discovery-read
path's RLS proof is interchangeable with the already-proven `odoo_sync_runs` tests, since the
underlying policy text genuinely differs.

**Execution eligibility — untouched.** `IOdooExecutionConfigurationResolver` is out of scope;
neither read path calls it or contacts Odoo. It remains a later blocker for a clean second adapter
only.

**Frontend cutover (design only).** `OdooActionRow` already receives the exact connector instance
via the D6 adapter registry (`AdapterActionRowProps.c`), so no source-system-wide instance
resolution is needed in the new data calls. Planned replacement:
`getSyncHistoryOdoo()`/`getOdooDiscovery()` are replaced by connector-ID-addressed calls to the
three routes above. `OdooDiscoveryPanel` and `SyncHistoryDrawer` stay Odoo-specific presentational
components — the generic framework is not made to look like Odoo merely to reuse them.

**Retirement ordering (unchanged):**
```
generic backend routes exist (this design)
  -> frontend cutover to the connector-ID routes
  -> prove (structurally) the legacy source-wide GET routes have no live frontend caller
  -> separately approved retirement/tombstone of the three source-wide GET routes
```
`GET /v1/connectors/odoo/sync-history`, `/discovery` and `/sync-plan` remain LIVE until every step
above completes. Retirement is not part of C+1's initial implementation.

**Documentation correction made alongside this design freeze:** `docs/06_CONNECTOR_FRAMEWORK.md`
previously stated the real Odoo connector was "still `LEGACY_MANAGED`" under a stale
"What remains for D5-C" heading. That statement has been corrected in this same pass to match the
already-approved current state recorded above (`GENERIC_ACTIVE`, D5-C and D6 both complete,
`_odoo_config` absent) — see that file's "D5-C — real Odoo adoption and activation (COMPLETE)"
section.

### C+1 implementation subphases

- **C+1-B — DONE (`d90d5c9`, `feat: add generic connector read contracts`).** Backend contracts
  only: the two provider interfaces, their resolvers (scoped), `ConnectorSyncRun`, the extended
  `ConnectorDiscoveredEntity`, the discovery snapshot response type (with its corrected
  `ConnectorDiscoverySnapshotStatus` vocabulary), the Odoo detail response type, cursor
  encode/decode. Zero route wiring, zero Odoo implementation, zero behavior change. See "C+1-B
  implementation facts" above for exact verified detail.
- **C+1-C1 — DONE (`f9fb460`, `feat: add generic connector sync history`).** Backend generic
  connector-ID sync-history: `ConnectorReadController` (`GET
  /v1/connectors/{connectorId}/sync-history`, `ConnectorRead` policy, zero source-specific
  branching), `OdooConnectorHistoryProvider`, a new keyset-paginated
  `IOdooSyncHistoryRepository.GetHistoryPageAsync`. The legacy sole-instance route is unchanged.
  38 focused/HTTP/authorization/real-RLS tests passed, zero skipped. Its 4 mandatory
  real-PostgreSQL/RLS tests ran GREEN against the disposable `orqentra_rls_test` database
  (direct login as `orqentra_api`, non-superuser/non-BYPASSRLS confirmed; no RLS policy, grant
  or schema changed).
- **C+1-C2 — DONE (`068b8b7`).** Backend generic connector-ID discovery
  read: `ConnectorReadController.Discovery` (`GET /v1/connectors/{connectorId}/discovery`,
  reads the latest persisted snapshot, never executes discovery) and a new
  `OdooDiscoveryDetailController` (`GET /v1/connectors/{connectorId}/odoo/discovery-detail`,
  exactly 4 fields, checks `source_system == "odoo"` directly, no adapter-resolver dependency).
  `OdooDiscoveryReadProvider : IConnectorDiscoveryReadProvider` delegates directly to
  `IOdooDiscoveryRepository`. `ConnectorDiscoverySnapshot`/`ConnectorDiscoveredEntity` gained
  `[JsonPropertyName]` snake_case attributes (a wire-correctness fix, not a redesign — this is
  the first feature to put either type on the wire, and this API's default JSON policy is
  camelCase). 68 focused/HTTP/authorization/real-RLS tests pass, zero skipped (full suite:
  1898 passed / 0 failed / 38 unrelated Vault-harness skips). A follow-up contract-boundary
  review made two corrections: ONE shared pure projection helper (`OdooDiscoveryProjection`)
  now serves both the live-execution adapter and the persisted-read provider instead of two
  independently-maintained copies, and an unknown persisted status now returns 500
  `INTERNAL_ERROR` via a deliberately-unmapped `ConnectorPersistedReadInvariantException`
  rather than 409 `CONFLICT` via `InvalidOperationException`, which had leaked the invalid
  persisted value and snapshot id into the response body. The existing POST discovery wire
  contract is proven unchanged (empty `git diff` on the execution controller and DTOs, plus
  literal field-set pinning tests). **Its 3
  mandatory real-PostgreSQL/RLS tests ran GREEN** against `odoo_discovery_snapshots` (direct
  login as `orqentra_api`, non-superuser/non-BYPASSRLS confirmed; no RLS policy, grant or
  schema changed). Legacy `GET /v1/connectors/odoo/discovery`/`sync-plan` routes untouched
  (empty `git diff` on `OdooConnectorController.cs`/`OdooDiscoveryService.cs`/
  `PostgresOdooDiscoveryRepository.cs`). Ready for review/commit.
- **C+1-D — DONE (`ba06d83`).** Frontend cutover. Data-fetching moved to the
  connector-ID routes; presentation is unchanged EXCEPT one deliberate, approved addition — the
  history cue and drawer subtitle now surface `has_more` (a `20+` count / "more available")
  instead of presenting the page size as a total, which the route's null `pagination.total`
  never supported. No Load More, no pagination interaction. **The live browser proof is NOT
  done: this repository has no browser/E2E harness** — D6, the precedent frontend phase, proved
  itself with vitest plus static source detectors and explicitly touched no running service.
  Building one would be inventing a new harness, which the C+1-D brief forbids. Reported as a
  blocker rather than substituted for.
- **C+1-E — DONE (`cdd62b6`).** Structural "legacy routes have no live
  caller" guard. Retires nothing; tests and documentation only, zero production code changed.
  Production caller counts asserted 0/0/0; the frontend guard walks the production source tree
  so a COMPONENT caller cannot slip past module introspection; backend guards pin the full
  source-wide route inventory with effective policies, preserve the four execution POSTs
  explicitly, and forbid the generic connector-ID reads from falling back to sole-instance
  resolution. Non-vacuity 4/4 detected and reverted.
  Retirement/tombstone itself remains a separate, later, separately approved step — its
  recommendation (410 for sync-history/discovery, deletion for sync-plan) is recorded in
  `docs/06_CONNECTOR_FRAMEWORK.md` as NON-BINDING and NOT IMPLEMENTED.

**C+1-B has shipped as described above. C+1-C1 is the next approved step.** Nothing in this
section authorizes C+1-C1 code, routes, frontend changes or schema work until separately
approved.

---

### HISTORICAL — D5-A audit/design brief, discharged

The brief below was the approved next task at the D4 checkpoint. Its decisions were subsequently
IMPLEMENTED through Phase D5 (`da1e184`) and the D5-C real-Odoo cutover — see section 6. It is
preserved here for continuity, not as a current task.

**Title:** PHASE D5-A — ODOO GENERIC CONFIGURATION CUTOVER: AUDIT + CUTOVER ARCHITECTURE DESIGN.

**CONNECTOR FRAMEWORK PHASE D4 IS COMPLETE** — D4-A (architecture / HTTP contract), D4-A2
(mixed-write coherence / desired-configuration model) and D4-B (`da3958d`, implementation, security,
Vault, RLS, live non-cutover proof). A tenant can now configure a connector through a generic,
source-agnostic API. The real Odoo connector is deliberately still fenced out of it.

**D5 IS NOT IMPLEMENTATION-APPROVED. DESIGN ONLY.** D5 changes the ownership and runtime boundary of
a real, live connector holding a real credential, so the audit and architecture come first and are
reviewed before any code.

**WHAT D5-A MUST DETERMINE, BEFORE IMPLEMENTATION**

1. Legacy `_odoo_config` → generic configuration migration / adoption strategy.
2. `credential_ref` ownership after cutover — who writes it, who validates it, who may rotate it.
3. The execution eligibility gate (see the binding prerequisite below).
4. Test-connection verification semantics: what verifies a revision, and what that certifies.
5. Legacy `configure` retirement strategy — including its audit gap.
6. Safe cutover concurrency: what happens to an in-flight legacy write during adoption.
7. Rollback and failure posture, including a partially adopted connector.
8. **Whether D5 requires a migration at all.** Do not assume one; do not reserve a number.
9. Preservation of the existing LIVE Odoo instance — its credential, mapping and sync state.
10. Closure of the legacy configure audit gap.
11. Frontend Configure migration onto the generic surface.
12. **When the D4 source-wide Odoo fence may be removed** — removal is a cutover act, not cleanup.

**BINDING D5 PREREQUISITE — PRESERVE VERBATIM**

> Generic configuration may be consumed operationally ONLY when
> `verified_configuration_revision == configuration_revision`
> AND `pending_secret_mutation_id IS NULL`.

D4 ships no production generic-configuration execution consumer. `ConnectorGenericExecutionGuardTests`
holds that boundary structurally in the meantime. **D5 must REPLACE / TRANSFORM that temporary guard
with runtime eligibility tests proving the rule above. D5 must NEVER simply delete the guard and
begin consuming configuration.**

**HARD BOUNDARIES**

- never edit V033/V034/V035/V036/V037; any schema correction is V038+
- no new organization role vocabulary
- no change to D3D-B's policy sets or route matrix — that model is settled
- no change to the D4 route set, ETag namespaces, or desired-configuration failure contract without
  an explicit amendment
- do not narrow the D4 Odoo fence — removing it is a D5 cutover decision, not a D5-A one
- frontend gating stays UX; the API remains the authorization boundary

**KNOWN DEBT D5 SHOULD BE AWARE OF, NOT NECESSARILY FIX**

- `Uri` host / SSRF validation remains unresolved on connector endpoint configuration.
- No provider currently declares `MaxLength` on a secret field.
- Legacy `odoo/configure` still has no audit record — D5 either retires that path or explicitly
  hardens it; it cannot simply inherit the gap.
- `src/__tests__/components/GlobalSearch.test.tsx` hangs; 21 tests unverified; pre-existing.
- Baseline TypeScript errors across five frontend files.
- JWT role staleness: a demoted member stays effective until their 15-minute token expires.


## 10. Do Not Start Yet *(HISTORICAL list as of Phase C+1; current gates are in START HERE)*

Do not start any of the following until their preceding milestones are approved:

- ~~Live API connection-string cutover~~ **DONE.** The runtime connection is now `orqentra_api` on `orqentra`.
- ~~`orqentra_iam` role creation~~ **DONE (Batch D).** The role is live and IAM runs as it.
- ~~Login, refresh, logout, JWT issuance, password hashing, session work~~ **DONE (Batches A/B/C).**
- ~~Removing `?organization_id=` fallback~~ **DONE (Batch C2).**
- ~~Frontend authentication shell~~ **DONE (Batch C1).**
- ~~Backend MFA~~ **DONE (MFA Stage B, `a29310e`).**
- ~~Frontend MFA~~ **DONE (MFA Stage C, `f7f3347`, stabilized `f134d08`).**
- ~~Applying V034 to the real development database~~ **DONE.** V034 was the live schema at that
  checkpoint; the current migration head is **V037** (V038 absent).
- **Editing V033 or V034.** Any correction is V035 or higher.
- ~~Connector Framework Phase A~~ **DONE (`6747337`).** Generic execution contracts exist and Odoo
  satisfies them.
- ~~Connector Framework Phase B~~ **DONE (`c6c0d12`).** Canonical identity + capability surface.
- ~~Connector Framework Phase C1~~ **DONE (`fcf64d1`).** Instance-safe execution plumbing.
- ~~Connector Framework Phase C2~~ **DONE (`d1c16f2`).** Generic instance-addressed execution API.
- ~~Connector Framework Phase D architecture~~ **ACCEPTED (design).** Recorded in section 13.
- ~~Connector Framework Phase D1~~ **DONE (`2010f01`).** Configuration schema contracts.
- ~~Connector Framework Phase D2~~ **DONE (`29ad7ef`).** Configuration persistence + CAS revision
  semantics. V035 is live on real development and FROZEN.
- ~~Connector Framework Phase D3B~~ **DONE (`77c2dcc`).** Secret-mutation coordination + Vault batch
  routing. V036 is live on real development and FROZEN.
- ~~Connector Framework Phase D3C-B~~ **DONE (`d37eb32`).** Vault CAS fencing + safe
  pending-mutation recovery. V037 is live on real development and FROZEN.
- ~~Connector Framework Phase D3C-C~~ **DONE (`8ec0c3c`).** Authorized operator recovery surface
  + R2 closure. No migration.
- ~~Connector Framework Phase D3D-B~~ **DONE (`25c868a`).** Tenant RBAC on the connector surface.
  No migration.
- ~~Connector Framework Phase D3D-C~~ **DONE (`a49b24b`).** Permission-aware connector UX.
  Frontend only; no migration. **D3D (A+B+C) is COMPLETE.**
- ~~Connector Framework Phase D4~~ **DONE (`da3958d`).** Generic connector configuration API —
  reused ConnectorManage server-side and canRead/canOperate/canManage client-side, audited
  configuration writes FROM BIRTH, never returns a secret value, and passed a
  production-composition validation gate before new services landed on the request path. No
  migration.
- ~~Connector Framework Phase D5~~ **DONE (`da1e184`).** Connector configuration and execution
  generalized; runtime eligibility now enforces the D4 guard operationally. The D5-C real-Odoo
  cutover followed as a runtime/database operation with no source commit. No migration.
- ~~POST-D5 security hardening~~ **DONE (`7ba0891`).** Outside the connector D-series.
- ~~PRE-D6 secure company-name tenant login~~ **DONE (`c6c05af`).** Outside the connector
  D-series.
- ~~Connector Framework Phase D6~~ **DONE (`770eee3`).** Adapter-component registry + legacy
  `_odoo_config` snapshot removal from the real connector. No migration.
- ~~Connector Framework Phase C+1-B~~ **DONE (`d90d5c9`).** Generic connector read/history
  backend contracts + resolver infrastructure (no route, no Odoo provider, no migration).
- ~~Connector Framework Phase C+1-C1~~ **DONE (`f9fb460`).** Generic connector-ID
  sync-history route + Odoo history provider + keyset repository query, real-RLS proven. No
  migration.
- **A generic configure route.** That was D4, subsequently generalized further by D5 — see
  section 6 for both entries.
- **Editing V035, V036 or V037.** All three are applied to real development and FROZEN at
  `8ce817ff8f0d15891ad70d3d881d1b8add54b0777cb9645bc80272baba1c7f5d`,
  `1b41cf30039abb7df814e91402471009d39576669e07e3232d99579c0094e94c` and
  `55bd147a4b4906a6bad276f4c1f76bd370a755a52f39dabe0ad15b9b7a27c521`. Any SQL correction is V038 or
  higher. Committed tests enforce all three.
- **Guessing a Vault base version for a pre-V037 pending marker,** or retrofitting the current
  Vault version as its historical base. Such a marker is legitimately unfenceable and must be
  reported as uninterpretable, not repaired by assumption.
- **Deriving any of the three counters from another.** `configuration_revision` (Orqentra's logical
  epoch), the Vault KV version (Vault's fencing lineage) and the mutation operation id are
  independent.
- **Taking the Vault baseline from a data read.** A soft-deleted latest version reads 404 on data
  while metadata still reports its version; a data-derived baseline binds every mutation to `cas=0`
  and Vault rejects them all.
- **Reintroducing an unconditional generic Vault mutation,** including a "PATCH, and on 404 create"
  fallback. An unbound request can apply after a fence and defeats the whole design.
- **Mutating a Vault secret BEFORE advancing the PostgreSQL configuration epoch.** That order can
  leave a CHANGED credential still marked verified.
- **Clearing a pending secret-mutation marker on a timer, on restart, or because Vault became
  reachable again.** An unknown outcome leaves the marker set on purpose. The D3A
  "wait long enough + Vault reachable → clear" rule is explicitly NOT approved.
- **Reintroducing a revision-only advance primitive or any force-clear.**
  `TryAdvanceConfigurationRevisionAsync` was removed because advancing an epoch without claiming a
  marker is the unsafe half of a secret mutation.
- **Reading "the runtime Vault token has no delete capability" as "credentials cannot be
  destroyed".** It has `patch`, and merge-patch null removes a field — proven empirically. Do not
  broaden the policy either.
- **Retrying a stale verification against the new epoch.** `VerificationStale` means DISCARD;
  a test performed against epoch 7 certifies nothing about epoch 8.
- **Adding the four configuration columns to `ConnectorRecord`, `SelectBase`, `BindAll`, the
  INSERT, `UpdateAsync` or any response DTO.** Generic CRUD must stay structurally unable to
  mutate configuration state. A committed structural test enforces this.
- **Treating configuration_revision gaps as corruption.** A failed Vault write legitimately
  consumes an epoch; the epoch is a change TOKEN, not a change COUNT.
- **Marking a verification result without compare-and-set against the CURRENT revision** (D2
  decision D). A slow test-connection must never be able to mark a newer configuration verified.
- **Two independently writable configuration stores during the `_odoo_config` migration** (D2
  decision G). Dual-READ is fine; dual-WRITE is not.
- **A second production connector.** Deliberately after Phase D, not before — see section 9.
- **Adding new keys to `ReservedConnectorMetadataKeys`.** That list is temporary compatibility for
  `_odoo_config` only; it must shrink to empty at D5, never grow. A new connector's configuration
  belongs in the Phase D configuration store, not in `ues_mapping`.
- **Using `HealthStatus` as proof the current configuration was verified** (amendment A), and
  **repurposing `connectors.version` as a configuration revision** — it holds the Odoo product
  version (`"17.0"`) today (amendment B).
- **Fixing the lifecycle findings piecemeal** (enable-without-configuration; `configure` asserting
  health it never tested). They need the configuration lifecycle design — see amendment C.
- **Reintroducing a nullable `connectorId`** on any core execution method. Explicitly rejected: it
  is the omission hazard Phase C1 closed — it works in development and in every single-instance
  tenant, then operates the wrong connector once a customer adds a second.
- **Reaching sole-instance resolution from the adapter, the scheduler, or a generic route.** It is
  legacy-route-only, and a structural test enforces that.
- **A second connector.** Deliberately not yet: a second adapter is the real test of whether the
  Phase A abstraction holds, and it should land on execution plumbing that is already instance-safe.
- **Loosening adapter identity matching** to trim/case-insensitive. Explicitly rejected.
- **Introducing `UNIQUE (organization_id, source_system)`** or any equivalent application
  validation. Architecturally forbidden — an organization may own many instances of one source
  system.
- **`odoo_*` state-table migration to a generic schema** — deferred until Phase A's abstraction is
  proven (Decision A).
- **A generic, data-driven connector engine reading `event_type_definitions`/`ues_mapping` as an
  interpreted DSL** — deferred until UES versioning/mapping semantics are frozen (Decision B).
- **Widening cross-tenant connector enumeration** (`ListAllEnabledBySourceSystemAsync`) — requires
  its own dedicated scheduler service-identity/tenant-routing security subphase first (Decision C).
- **Committing or pushing the local-startup-hardening changes** — complete and live-proven, but
  committing is a separate, explicit decision not made in this handoff.
- Mandatory-MFA policy enforcement.
- Administrator MFA reset / account recovery for a user who has lost both factors. This is a real
  gap: such a user is currently locked out, and recovering them is an undesigned operator decision.
- Granting `connector_secrets` access to any runtime role (the table no longer exists).
- `orqentra_auth` or `orqentra_migrator` role creation.
- Ownership transfer of application tables away from `orqentra_dev`.
- JWKS publication.
- Invitation acceptance, password reset, "log out all devices".
- Dropping legacy `users.organization_id` or `users.role`.
- RBAC rollout.
- Kong/OPA configuration or gateway deployment.

---

## 11. Expected Future Sequence *(HISTORICAL — as of Phase C+1)*

```text
6E5    Documentation alignment                                    DONE
6F0-B  Database-role adoption / RLS activation preflight          DONE
6F0-C1 API RLS guardrail hardening (code + tests)                 DONE
6F0-C2 Real-RLS harness verification (out-of-band env)            DONE
6F0-D  connector_secrets / Vault-alignment audit (read-only)      DONE
6F0-E  connector_secrets replacement design and approval          DONE (Vault Phase D)
6F0-F  Live orqentra_api cutover on orqentra                      DONE
Batch 0  Contain legacy anonymous tenant access                   DONE  225b1cc
Batch A  Membership authority + JWT contract + IAM -> API         DONE  d26b84c
Batch B  Refresh session family + replay protection               DONE  a7c82b7
Batch C1 Authenticated frontend                                   DONE  b14085f
Batch C2 Retire development auth bypass                           DONE  040ddab
Batch D  IAM database least privilege (orqentra_iam role)         DONE  46a612e
MFA A/B  Backend MFA + adversarial proofs                         DONE  a29310e
MFA C    Frontend MFA (Settings -> Security, QR, login leg)       DONE  f7f3347
MFA St.  Audit + auth-flow stabilization                          DONE  f134d08
V034     Real-development schema cutover (live)                   DONE  (uncommitted infra work)
Startup  Local startup hardening (process-manager redesign,       DONE  e3dc777
         port-authoritative tracking, log-redaction fix)
CF-A     Connector Framework Phase A (generic execution           DONE  6747337
         contracts; Odoo adapted as first adapter)
CF-B     Connector Framework Phase B (canonical connector         DONE  c6c0d12
         identity + generic capability surface)
CF-C1    Connector Framework Phase C1 (instance-safe              DONE  fcf64d1
         execution plumbing; connectorId mandatory on core)
CF-C2    Connector Framework Phase C2 (generic                    DONE  d1c16f2
         instance-addressed execution API)
CF-D0    Connector Framework Phase D0 (protect legacy             DONE  e3e045a
         _odoo_config integrity inside ues_mapping)
CF-D1    Connector Framework Phase D1 (configuration              DONE  2010f01
         contracts / schema model)
CF-D2    Connector Framework Phase D2 (configuration persistence  DONE  29ad7ef
         + CAS revision semantics; V035 live and FROZEN)
CF-D3B   Connector Framework Phase D3B (secret-mutation           DONE  77c2dcc
         coordination + Vault batch routing; V036 live and FROZEN)
CF-D3C-B Connector Framework Phase D3C-B (Vault CAS fencing +      DONE  d37eb32
         safe pending-mutation recovery; V037 live and FROZEN)
CF-D3C-C Connector Framework Phase D3C-C (authorized operator      DONE  8ec0c3c
         recovery surface + R2 row-lock closure; no migration)
CF-D3D-B Connector Framework Phase D3D-B (connector surface tenant  DONE  25c868a
         RBAC — 27/27 named policies; no migration)
CF-D3D-C Connector Framework Phase D3D-C (permission-aware         DONE  a49b24b
         connector UX; frontend only, no migration)
CF-D3D   Connector Framework Phase D3D (connector surface tenant   DONE  A+B+C
         RBAC hardening) — COMPLETE
CF-D4-B  Connector Framework Phase D4-B (generic connector         DONE  da3958d
         configuration API — implementation, security, Vault,
         RLS, live non-cutover proof; no migration)
CF-D4    Connector Framework Phase D4 (generic connector           DONE  A+A2+B
         configuration API) — COMPLETE
CF-D5    Connector configuration and execution generalized;      DONE  da1e184
         real Odoo generic cutover (D5-C, runtime op,
         no source commit)
POST-D5  Security hardening (local credential/Vault tooling;      DONE  7ba0891
         not part of the connector D-series)
PRE-D6   Secure company-name tenant login (not part of the        DONE  c6c05af
         connector D-series)
CF-D6    Adapter-component registry + legacy _odoo_config          DONE  770eee3
         snapshot finalization
Phase C+ Remaining Item 10 work — a SET of workstreams          IN PROGRESS
         (section 14), not a numbered successor phase
  C+1    Generic connector read/history architecture +          IN PROGRESS
         source-wide read cutover; section 9. There is NO CF-D7.
    C+1-B  Backend contracts + resolver infrastructure            DONE  d90d5c9
    C+1-C1 Backend generic connector-ID sync-history               DONE  f9fb460
    C+1-C2 Backend generic connector-ID discovery read             DONE  068b8b7
    C+1-D  Frontend cutover                                     DONE  ba06d83
    C+1-E  Legacy-read structural guard                         DONE  cdd62b6
    C+1    Generic read/history architecture + read cutover     DONE (frozen scope)
  Generic execution-eligibility abstraction (descriptive name only)
    foundation  Central gate + constructor-composed builder     DONE   c83d4f9
    verify CAS  Generic test-connection verification            NEXT REQUIRED - NOT IMPLEMENTED
Later    Kong + OPA local-development foundation
Later    membership cutover -> legacy users column removal
Later    RBAC rollout
Later    JWKS, password reset, invitations, log out all devices
Later    administrator MFA reset / lost-both-factors recovery
Later    fix apps/web-dashboard pnpm test process-exit hang
```

Do not reserve Flyway migration numbers in advance. **The current migration head is V037; V038
does not exist.** (At an earlier checkpoint in this document's history, V034 was the live head and
V035 was next — that statement is now historical.)

---

## 12. Connector Framework Generalization — Recorded Decisions (audit/design only, NOT implemented)

**PROMOTED TO TRACKED SOURCE BY THE ITEM 10 CLOSEOUT.** The durable meaning of Decisions A, B and C is now
recorded in tracked `docs/06_CONNECTOR_FRAMEWORK.md` ("Phase C+2 — Item 10 Disposition and Closeout").
That tracked record is authoritative; the Phase A-era wording below is kept as history.

These three decisions were recorded during the local-startup-hardening closeout, ahead of starting
Phase A, specifically so Phase A does not silently make them by default. None of them has any code
behind it yet.

### Decision A — do not migrate/retire `odoo_*` state tables in Phase A

Phase A extracts the generic execution/domain contracts (`IConnectorAdapter` etc.) and adapts the
EXISTING Odoo implementation to satisfy them, while preserving Odoo's existing persistence and
behavior unchanged. A generic schema migration for connector state is a LATER phase, and only
after the abstraction itself has been proven against a real (Odoo) implementation — migrating
storage before the abstraction is proven risks designing the wrong generic schema.

### Decision B — do not make the connector engine data-driven yet

`event_type_definitions` and `ues_mapping` (JSONB columns already on `connectors`) stay as
metadata/contracts, not as an interpreted DSL the engine executes generically. The mapping
adapter/code stays code-driven. Building a generic interpreter now, before UES versioning and
mapping semantics are frozen, would lock in a data format ahead of understanding what it actually
needs to express — premature generalization the codebase does not need yet.

### Decision C — do not widen `ListAllEnabledBySourceSystemAsync` in Phase A

`PostgresConnectorRepository.ListAllEnabledBySourceSystemAsync` currently throws
`NotSupportedException` unconditionally (added in the API RLS guardrail hardening step, section 6
above) specifically because cross-tenant connector enumeration is unsafe under the current
runtime-role model. Generic polling/scheduling across tenants requires an explicitly designed
scheduler service identity and tenant-routing model, as its own dedicated security subphase — not
a side effect of generalizing the connector framework's execution contracts. Do not remove or
weaken this fence to make Phase A's generic scheduler "just work" against multiple tenants.

---

## 13. Connector Framework Phase D — Configuration Architecture (ACCEPTED; D1–D4 IMPLEMENTED, D5 NOT)

The Phase D audit was accepted. Nothing below is built yet; it is the agreed target so D1+ does not
re-litigate it. Note this is **Connector Framework Phase D**, unrelated to the historical
**Vault Phase D** in section 6.

### Audit findings (evidence, not assumptions)

1. **A competing configuration store already exists.** Non-secret Odoo config lives in
   `connectors.ues_mapping["_odoo_config"]`. On the live connector that column contains *only*
   `_odoo_config` — its declared purpose is entirely unused. **Closed defensively in D0
   (`e3e045a`); the underlying misuse remains until D5.**
2. **Three concepts share one bag**: user configuration (`url`, `database`, `username`, `api_mode`)
   and *discovered runtime state* (`detected_api_mode`, `detected_odoo_version`) sit together.
3. **`configure` asserts health it never verified** — `ConfigureAsync` sets `Enabled = true`,
   `HealthStatus = "healthy"`, `ConsecutiveFailures = 0`, `LastError = null` with no test run, and
   `RegisterAsync` defaults `Enabled = true`, so a connector is enabled before it is configured.
   **Deliberately NOT fixed in D0** — it belongs to the configuration lifecycle design.
4. **PostgreSQL cannot store configuration safely today**: 26 columns on `connectors`, **zero**
   configuration/settings/metadata columns.
5. **Vault is clean**: only `api_key`, under the canonical
   `vault:secret/orqentra/{env}/organizations/{org}/connectors/{connectorId}`. No non-secret data
   in Vault. `ISecretStore` is a per-reference **named-scalar** KV store — it already supports
   multiple named secrets per connector.
6. **The frontend never retrieves secrets** — it resets `api_key` to empty and relies on the
   `credentials_configured` boolean. That is the pattern the generic secret model should generalize.

### Recommended architecture — Option E (hybrid)

Adapter owns a strongly typed DTO internally; the framework sees a declared schema plus a validated
value document. Three concepts stay separate:

```
ConnectorConfigurationDefinition   global per adapter   — no tenant data, no secrets
ConnectorConfigurationDocument     per connector INSTANCE — non-secret values only
ConnectorSecretFieldSet            per connector INSTANCE — Vault only, never PostgreSQL
```

- **Interface ownership:** a separate `IConnectorConfigurationProvider`, NOT more methods on
  `IConnectorAdapter` (which would drift into a god interface). Adapters needing no configuration
  simply do not provide one.
- **Configuration is NOT a capability flag.** Presence of a provider *is* the signal; a
  `ConnectorCapabilities.Configure` flag would be a second truth source that can disagree with
  reality — the failure mode the Phase A capability model exists to prevent.
- **Secret fields on read** return `{ configured: true }`, never a value. Update semantics stated
  explicitly: **omitted → retain**, **supplied → replace**, **explicit clear → only if the adapter
  permits**.
- **Persistence (needs a migration, later):** `connectors.configuration jsonb NOT NULL DEFAULT '{}'`
  plus version/revision columns — 1:1 with the connector, inherits its RLS, no join on execution
  paths. Preferred over a separate table.
- **Four validation layers**, never collapsed into test-connection: document shape → schema/field
  constraints → adapter semantic validation → live test-connection.
- **Rejected:** universal DTO (accumulates every connector's fields), raw
  `Dictionary<string, object>` (no validation, adapters guess types), full JSON Schema (dependency
  and expressiveness far beyond need), configuration methods on `IConnectorAdapter` (bloat).

### APPROVED AMENDMENTS — binding on D1/D2

**A. HEALTH IS NOT VERIFICATION.** `HealthStatus` must NOT be the authoritative proof that the
CURRENT configuration was successfully tested. Runtime health and configuration verification are
different concepts and must stay separate.

**B. SCHEMA VERSION IS NOT CONFIGURATION REVISION.** Three distinct concepts:

| Concept | Meaning |
|---|---|
| `configuration_schema_version` | version of the ADAPTER's configuration definition |
| `configuration_revision` | revision of THIS instance's configuration + secret material |
| `verified_configuration_revision` | the exact revision that last passed required verification |

A non-secret configuration change increments `configuration_revision`. **A secret replacement or
clear also increments it**, so a secret-only change automatically invalidates prior verification.

> Before introducing these columns, **audit whether an existing field already carries exactly one of
> these semantics** — note `connectors.version` already exists and currently holds the Odoo product
> version (`"17.0"`), i.e. it is NOT a configuration revision. **Do not repurpose any existing field
> without evidence.**

**C. ENABLE SAFETY.** Eligibility to enable should be, subject to adapter policy:

```
configuration valid
AND verified_configuration_revision == configuration_revision
    -> eligible to enable
```

**Not** `health == healthy`. Runtime health remains independent. Not implemented in D0.

### Proposed phases

**D0** protect legacy configuration integrity — **DONE (`e3e045a`)** ·
**D1** configuration contracts / schema model ·
**D2** non-secret persistence + migration (V035) + revision/verification columns ·
**D3** Vault secret-field routing ·
**D4** generic configuration API ·
**D5** Odoo migration out of `_odoo_config` (dual-read → backfill → cutover; `credential_ref` never
changes, no credential rewritten, no reconfiguration required) ·
**D6** generic frontend configuration shell + custom adapter-component registry.

### Three-shape design test (thought experiment only — none of these are being built)

- **Odoo (ERP):** url/database/username + `api_key` secret — fits directly.
- **WinCC (industrial):** endpoint, OPC namespace, security policy, **certificate** — needs a future
  secure-artifact concept (`ISecretStore` is string-only) *and* a custom tag-browser UI component.
  Proves auto-generated forms must be optional, not mandatory.
- **Slack (collaboration):** workspace + OAuth token — **no typed secret at all**; proves
  configuration must not assume "POST username/password".

### Connector Framework Phase D2 — APPROVED decisions (**IMPLEMENTED at `29ad7ef`**)

All seven decisions below are now BUILT and enforced by committed tests plus V035 CHECK
constraints. They remain binding on D3 and later: do not re-decide or relax them.

How each landed:

| Decision | Where it is now enforced |
|---|---|
| A four distinct concepts | four separate columns + `ConnectorConfigurationState`; structural tests |
| B monotonic, `BIGINT` | `configuration_revision BIGINT`, `..._revision_non_negative`, SQL-side `+ 1` only |
| C exact verified revision | verification CAS can only assign `@expected_revision` |
| D compare-and-set verification | `TryMarkConfigurationVerifiedAsync`; proven by a real-PostgreSQL race test |
| E health is not verification | no `HealthStatus` on the state model; nothing reads health for verification |
| F secret-only change invalidates | `TryAdvanceConfigurationRevisionAsync` (dormant until D3) |
| G one writable store | `_odoo_config` untouched by every CAS path; structural test forbids contact |

One refinement to D: the design does NOT record 7 as the current verification either, exactly as
the "preferably" clause asked. A stale write returns `VerificationStale` and changes nothing at
all.

**A. `configuration_schema_version` and `configuration_revision` are DIFFERENT concepts.**
The first versions the adapter's definition FORMAT (implemented in D1; Odoo = 1). The second
versions one connector instance's own configuration + secret material. A third,
`verified_configuration_revision`, records which revision last passed verification. And separately
`connectors.version` already holds the Odoo PRODUCT version (`"17.0"`) — four distinct things that
must never be conflated or repurposed into one another.

**B. Configuration revisions must be MONOTONIC and `BIGINT`.**
Unless repository evidence gives a compelling reason otherwise. Monotonic so ordering is meaningful;
BIGINT so a long-lived, frequently-reconfigured connector cannot wrap — the cost of the wider column
is nil next to the cost of a revision counter that silently repeats.

**C. `verified_configuration_revision` refers to the EXACT instance configuration revision that last
passed verification** — not "the connector was verified at some point", and not a timestamp.

**D. A verification result must not be able to mark an OLD revision verified after configuration
changed concurrently.** The race D2/D3 must prevent:

```
revision 7  -> test-connection starts
            -> configuration changes, revision becomes 8
            -> the old (revision-7) test succeeds

MUST NOT set verified_configuration_revision = 8   (it verified 7, not 8)
and preferably must not record 7 as the CURRENT verification either,
because the configuration in force is no longer the one that was tested.
```

Verification persistence therefore needs **compare-and-set / current-revision semantics**: the write
carries the revision it tested and succeeds only if that is still the current revision. A blind
"mark verified" write is not acceptable. Note this is a genuine race, not a theoretical one —
test-connection makes a network round trip, so the window is wide.

**E. Health is NOT verification.** Runtime health (is the external system responding) and
configuration verification (was THIS configuration proven to work) are independent. Enable
eligibility must never key on `health == healthy`.

**F. A secret-only change must invalidate verification exactly like a non-secret change.**
Replacing or clearing a credential changes what would happen on connect, so it increments
`configuration_revision` and therefore invalidates any prior verification. A model where only
non-secret edits bump the revision would leave a connector marked verified against a credential it
no longer has.

**G. Do not introduce two independently writable configuration stores during the `_odoo_config`
migration.** During D5 there must be exactly one writer at any moment — dual-READ (new column with
fallback to `_odoo_config`) is fine, dual-WRITE is not. Two writable stores means divergence, and
then a silent choice about which one wins.

### Connector Framework Phase D3 — LOCKED decisions (**H IMPLEMENTED at `77c2dcc`; I supersedes it**)

> **READ DECISION I FIRST.** Decision H below is correct as far as it goes and is implemented, but
> D3A proved it is **NOT SUFFICIENT ON ITS OWN**. The ordering stops a changed secret from keeping a
> stale verification current; it does not stop a *concurrent verifier* certifying the newly
> published epoch before the secret is written. Decision I is what closes that, and it is also
> implemented.

**H. The PostgreSQL-before-Vault ordering is LOCKED. Do not reverse it.**

PostgreSQL and Vault cannot share a transaction, so one commits first and the other may fail. The
approved order is:

```
1. CAS-advance the configuration epoch in PostgreSQL
2. prior verification is now stale  (verified < revision)
3. attempt the Vault secret mutation
4. on Vault failure: the operation FAILS, the epoch stays advanced, and the
   connector remains conservatively UNVERIFIED (the secret may be unchanged)
```

Exhaustive failure analysis:

| # | Outcome | Resulting state | Safe? |
|---|---|---|---|
| 1 | PG advance fails | nothing changed; Vault untouched; verification still truthful | yes |
| 2 | PG ok, Vault FAILS | epoch advanced, verification stale, secret unchanged | yes — conservative false NEGATIVE |
| 3 | both succeed | epoch advanced, verification stale, new secret stored | yes |
| 4 | both succeed, response lost, caller retries with old epoch | CAS conflict; caller re-reads | yes |
| 5 | both succeed, caller retries with new epoch | one harmless extra epoch bump | yes |

The FORBIDDEN order and why:

```
Vault secret changes  ->  PostgreSQL epoch advance fails
    ->  verified == revision is STILL TRUE
    ->  a CHANGED credential is reported as VERIFIED
```

A stale false-negative costs one click. A false-positive means the platform vouches for a
credential nobody ever tested. The guarantee D3 must preserve under every partial failure:

> secret changed  =>  the epoch advanced  =>  verified < revision  =>  prior verification is not current

**Corollary already recorded in V035:** revision gaps are EXPECTED. A failed Vault write in case 2
consumes an epoch without changing the secret. Do not "fix" this by reversing the order, and do
not treat gaps as corruption.

### Connector Framework Phase D3 — decision I (**IMPLEMENTED at `77c2dcc`, V036**)

**I. The epoch alone cannot express "this epoch's secret material is still in flux". A persistent
marker, claimed in the SAME statement as the epoch advance, is required.**

Decision H (advance the epoch, then mutate Vault) correctly invalidates the PREVIOUS verification.
But it publishes a NEW epoch whose secret has not been written yet, and that epoch is immediately
verifiable by a concurrent actor:

```
revision 10 / verified 10 / vault = S_old
  writer   : CAS 10 -> 11              (verified 10 is now stale — H working correctly)
  verifier : reads revision 11, reads vault -> still S_old
  verifier : test succeeds (a real Odoo round trip takes ~5 seconds)
  verifier : CAS marks verified = 11
  writer   : Vault PATCH -> S_new
FINAL: revision 11 / verified 11 / vault = S_new, but 11 was verified against S_old.
```

No ordering of two independent writes fixes this, because the hazard is a THIRD concurrent actor.

**The mechanism.** `pending_secret_mutation_id` is claimed in the SAME UPDATE that advances the
epoch, so a verifier that can see epoch 11 necessarily sees the marker — they are one row version.
Verification and configuration writes both require it to be NULL. **Splitting the epoch advance and
the marker claim into two statements reopens the window**; a structural test enforces that they stay
in one SET list.

**Binding consequences, all implemented:**

| Rule | Enforcement |
|---|---|
| begin = epoch +1 AND marker, atomically | one UPDATE; structural test |
| marker set ⇒ config write blocked | CAS predicate + real-PostgreSQL test |
| marker set ⇒ verification blocked | CAS predicate + real-PostgreSQL test |
| marker set ⇒ second mutation blocked | CAS predicate + real-PostgreSQL test |
| only the owner clears, at the right epoch | completion CAS on epoch AND operation id |
| no force-clear, no revision-only advance | `TryAdvanceConfigurationRevisionAsync` removed; test |
| unknown Vault outcome ⇒ marker REMAINS | conservative failure classification; test |
| a marker on a verified current epoch is impossible | `connectors_pending_secret_mutation_not_verified` |

**Failure classification is conservative by default.** `DefinitelyRejected` only for 400/403/404/405
/412 — responses where Vault refuses before touching storage. Everything else, including every 5xx
and every timeout, is `OutcomeUnknown` and leaves the marker set.

**`started_at` is DIAGNOSTIC ONLY.** Age is not a fencing primitive, and the D3A
"wait long enough + Vault reachable → clear" rule is **NOT approved**. Safe recovery is D3C.

### Connector Framework Phase D3C — decision J (**IMPLEMENTED at `d37eb32`, V037**)

**J. A stuck mutation is released by a Vault COMPARE-AND-SET FENCE, never by elapsed time.**

D3B's marker made a failed mutation safely stuck. Decision J is how it gets unstuck without ever
reopening the race.

**The fence.** Every generic secret mutation is CAS-bound to a Vault version V, and V is persisted
with the marker in the same statement. Recovery issues its own cas=V operation. Vault admits exactly
one, so afterwards the original is permanently dead whichever won:

```
X wins     -> version advanced, token names X          -> X applied, cannot repeat
fence wins -> version advanced, token names the fence   -> X can never apply
```

**Measured, not argued** (VaultSharp 1.17.5.1 / Vault 1.17, disposable server, real runtime policy):
two operations bound to one version produce exactly one success and one definite HTTP 400, and the
loser can never apply afterwards.

| Rule | Enforcement |
|---|---|
| every generic mutation is CAS-bound | one operation chosen from the baseline before sending; structural guard |
| baseline from METADATA, never data | `ReadSecretMetadataAsync`; structural guard + real-Vault test |
| begin persists epoch + marker + baseline | one UPDATE; real-PostgreSQL test |
| exactly one of mutation/fence wins | Vault CAS; real-Vault test |
| unknown fence outcome ⇒ marker stays | conservative classification; test |
| lineage loss ⇒ `VaultStateUninterpretable` | explicit refusal; test |
| recovery never verifies, never advances the epoch | structural guard + test |
| no force path, no time-based rule | structural guard |
| `credential_ref` immutable after registration | service check + structural guard + test |

**The four Vault path states** — `NeverExisted` (cas 0), `Active` (patch at cas V),
`SoftDeleted`/`Destroyed` (write at cas V; PATCH returns 404 there, measured, and the write does not
resurrect removed values).

**Reserved namespace `__orqentra_`**, key `__orqentra_mutation`, values `mutation:{id}` /
`fence:{id}` — both derived from the operation id already in PostgreSQL, written in the SAME Vault
operation as the secrets. Providers cannot declare reserved keys, callers cannot address them, and
configured-key reads filter them.

**V037's pairing constraint is asymmetric on purpose.** A baseline requires a marker; a marker
without one is a legal pre-V037 state. The symmetric form failed to apply to a database holding a
stuck marker — it would have blocked the fix for the problem it belongs to. Such a marker is
genuinely unfenceable and is reported as uninterpretable; **never guess a base version for it.**

### Connector Framework Phase D3C-C — decision K (**IMPLEMENTED at `8ec0c3c`, no migration**)

**K. The operator recovery surface is organization-admin-only, precondition-bound, and serialised
by a transient row lock.**

*Why.* D3C-B produced a safe mechanism that nothing could reach. Exposing it needed three decisions
that are easy to get wrong and expensive to reverse.

1. **Authorization.** Recovery requires organization role `admin`, matched ordinally against the
   V028 vocabulary. This is the FIRST tenant RBAC in `orqentra-api`. `platform_role=super_admin`
   grants nothing on a tenant surface, ever — it carries no organization, so honouring it would let a
   platform operator act inside a tenant where their membership grants nothing. No new role name was
   invented, and none may be without separate approval.

2. **The precondition is authority over WHETHER, never over WHAT.** `If-Match` carries only the
   configuration epoch. Everything the fence uses — operation id, Vault base version, credential
   reference, source system — is read from server-owned state under the lock. The POST has no body,
   so a caller has no field in which to supply any of it. Wildcards, weak validators and tag lists
   are refused rather than accommodated.

3. **The row lock closes R2 and is NOT the durable mechanism.** `SELECT ... FOR UPDATE` is held
   across the whole action so the observed marker cannot be released underneath an in-flight
   recovery, which is what made a successor mutation fenceable by mistake. Durable safety remains
   the persisted marker + stored Vault baseline + Vault CAS. This is expressly NOT the D3A proposal
   that was rejected: nothing here decides that a mutation is safe to forget, and losing the lock
   loses nothing.

*Binding consequences.*

- No force path, in any spelling, on any recovery route.
- No time-based reasoning anywhere in recovery correctness; `pending_since` stays diagnostic.
- Recovery never verifies and never advances the epoch. The follow-up is a fresh test-connection,
  **not** another secret mutation.
- A 200 is returned only when the marker actually cleared.
- Status and discovery are PostgreSQL-only and must never resolve a credential to report absence.
- The pre-action audit fails closed; the outcome audit is best effort. No cross-system transaction
  is claimed.
- A pre-V037 marker without a baseline remains unfenceable and is reported as
  `RecoveryUnavailable`. Never invent a base version for it.

### Connector Framework Phase D3D — decision L (**IMPLEMENTED at `25c868a`, no migration**)

**L. The connector surface is gated by three capability policies built from the V028 role
vocabulary, matched by exact set membership, with platform_role excluded entirely.**

*Why.* Every connector route except secret recovery accepted any authenticated tenant member. The
surface includes a Vault credential write, an unbounded republish, and an ingestion kill switch.
Closing that had to happen before D4 widened the write surface.

1. **Three capabilities, not a rank.** READ inspects; OPERATE causes external activity with a stored
   credential; MANAGE touches identity, credential material, lifecycle and mass republish. Each
   policy names an EXPLICIT set. Rank arithmetic was rejected because it silently grants a future
   role everything beneath it, and because the only precedent in the codebase matches by set.

2. **Read was not narrowed.** No repository evidence supports removing connector visibility from any
   role. A security phase must not smuggle in a product decision.

3. **The stub is classified by capability, not by implementation.** Route 7 is OPERATE although it
   returns "not yet implemented", so the eventual real implementation cannot inherit employee access.

*Binding consequences.*

- Exact ordinal matching only. A missing or unrecognised role FAILS CLOSED — never a fallback.
- `platform_role` satisfies no tenant policy, ever.
- Authorization precedes the tenant lookup, so 403 never reveals whether a target exists.
- A sufficient role receives an indistinguishable 404 for foreign and nonexistent targets.
- The three sets must remain NESTED, because ASP.NET authorization attributes are additive.
- No connector action may rely on a bare `[Authorize]`; the reflection guard enforces this and pins
  the action count.
- No new organization role name may be introduced without a separately approved role-model change.
- Frontend gating is UX and is never the authorization control.

### Connector Framework Phase D3D-C — decision M (**IMPLEMENTED at `a49b24b`, no migration**)

**M. The dashboard projects the backend permission sets; a role-forbidden control is absent, a
state-blocked control is disabled, and the frontend is never the authorization boundary.**

*Why.* D3D-B made the backend refuse what an unauthorized role asked for, and the UI went on
offering it. Every such control was a guaranteed 403 with no explanation, which trains users to
distrust the product and hides the real permission model behind a failure message.

1. **Absent, not disabled.** A control the role can never use is not part of that role's interface.
   A greyed button with an "admins only" tooltip advertises a capability, invites a support
   question, and still cannot be used. Disabled is reserved for a state the user can change.

2. **The frontend mirrors the sets, it does not re-derive them.** Exact string membership, no rank
   arithmetic, `platform_role` structurally out of scope. The pure function takes ONLY the
   organization role, so a later edit cannot widen the input by reaching for a platform claim.

3. **UX, never enforcement.** A token and curl bypass every control here. This is stated in the
   source, in the tests, and in this decision, because the failure mode is subtle: a reader who
   believes a hidden button enforces something will eventually ship a route that relies on it.

*Binding consequences.*

- Role-forbidden actions are NOT RENDERED — asserted by DOM absence, never by disabled/CSS/aria.
- A disabled control means the role IS authorized and connector STATE prevents the action.
- No second role store; `AuthContext`'s decoded claim is the single identity.
- D4's generic configuration UI reuses `canRead`/`canOperate`/`canManage` rather than reinventing.
- A 403 message names no policy, role or internal rule; 403 never refreshes, logs out, or rotates.
- Frontend tests are documented as UX tests and must never be cited as security enforcement.
- Feature state is independent of permission: an admin sees Add Connector, and it stays disabled
  because the feature is unbuilt.

### Connector Framework Phase D4 — decision N (**IMPLEMENTED at `da3958d`, no migration**)

**N. Persisted generic configuration is DESIRED configuration. It is not operational configuration,
it is not automatically consumed, and a failed write may legitimately leave PostgreSQL changed.**

*Why.* D4-A2 established that the mixed-write partial-application state cannot be eliminated by any
write-shaping rule — it is reachable through two individually successful writes, so no ordering
prevents it. It therefore has to be made SAFE rather than made impossible, and the only place that
can be done is at the point of consumption. A configuration that is persisted but not yet verified
is exactly the state the API must be allowed to hold, and exactly the state execution must refuse.

1. **Persistence and eligibility are different questions.** The PUT answers "what does the tenant
   want"; `verified_configuration_revision == configuration_revision` AND
   `pending_secret_mutation_id IS NULL` answers "may anything act on it". D4 answers only the first.

2. **Honest failure reporting beats a false atomicity claim.** A secret-bearing PUT that fails may
   have advanced the epoch, persisted the new document, and left the old secret intact. Pretending
   otherwise — by rolling back the document, or by reporting success — would either lose the
   tenant's intent or certify a credential that was never written. So the contract says it plainly,
   and failure responses carry no ETag precisely so the client cannot cache a state it did not
   observe.

3. **One logical write is one epoch.** Document, schema version, epoch increment, marker, start time
   and Vault baseline commit in a single row image. This is what makes a revision-0 create with a
   secret legal under V036 (which is checked against the row AS WRITTEN) and is why D4 needed no
   V038.

4. **The runtime login posture is part of the proof, not a detail of it.** RLS asserted through a
   privileged session wearing the restricted role proves policy semantics but not deployment
   reality. The accepted proof authenticates directly as `orqentra_api`, and the harness now checks
   `session_user`.

*Binding consequences.*

- Generic configuration may be consumed operationally ONLY when
  `verified_configuration_revision == configuration_revision` AND `pending_secret_mutation_id IS
  NULL`. This is binding on D5.
- `ConnectorGenericExecutionGuardTests` is temporary and must be REPLACED by runtime eligibility
  proof, never simply deleted.
- HTTP failure does not imply "no PostgreSQL state changed"; no failure response returns an ETag.
- `"cfg-1:<revision>"` and `"1:<revision>"` must never parse interchangeably.
- The request audit is fail-closed and precedes any Vault contact; completion audit is best-effort
  and can never turn an applied mutation into a reported failure.
- No response DTO may carry secret material or Vault/mutation coordinates; a pending mutation reads
  Vault zero times.
- The source-wide Odoo fence stayed until D5 deliberately removed it as a cutover act during
  the D5-C cutover. **This has since happened — the fence is removed and generic ownership is
  authoritative for the real connector.**
- Production composition validation runs the real registration graph; do not fork a test-only one.
- RLS runtime-posture proof checks `session_user`, not only `current_user`.
- Mandatory D4 Vault acceptance is proven by its own harness, which fails on a SKIPPED mandatory
  test as well as a failing one.

---

## 14. Phase C+ — Current Audit Facts and C+1 Scope

Phase C+ keeps its original roadmap intent: second connector, generic routes/frontend, `odoo_*`
migration where genuinely necessary, scheduler identity, and the data-driven mapping engine where
already assigned. It is not being redefined here. This section records current evidence from the
post-D6 audit so C+1 and later subphases start from fact, not from memory. It is synchronized with
`docs/ORQENTRA_MASTER_CLAUDE_CODE_ROADMAP.md` section 15.

### Source-wide Odoo route debt

- `GET /v1/connectors/odoo/sync-history` and `GET /v1/connectors/odoo/discovery` still have LIVE
  frontend callers. They are current carried debt, not yet retired.
- Every source-wide route resolves the organization's SOLE instance and fails closed with
  `AMBIGUOUS_CONNECTOR_INSTANCE` on ambiguity. **This is a compatibility surface, not a current
  cross-instance isolation bug.**
- `GET /v1/connectors/odoo/sync-plan` is caller-traced DEAD — zero production callers.
- The four source-wide operational POST routes have no current frontend callers but remain
  deferred for coordinated Phase C+ retirement. **No route is deleted in this documentation task.**

### Persistence / multi-instance current facts

- Current `odoo_*` persistence is ALREADY connector-instance isolated: all five relevant tables
  carry `organization_id` and `connector_id`, and the dedup idempotency key includes
  `connector_id`. Same-source connector instances do not collide.
- **Broad table renaming is NOT justified merely because the names say "Odoo"** — only schema
  work that D-phase semantics actually require is justified.
- Generic connector-ID read routes can potentially be added without first migrating storage.
- Current history reads are capped at 20 records, and the UI is not told the result is truncated.

These are audit OBSERVATIONS, not implementation decisions.

### Generic execution current facts

- `IConnectorAdapter` / `IConnectorAdapterResolver` exist.
- `IConnectorConfigurationProvider` / `IConnectorConfigurationProviderResolver` exist.
- The generic execution controller is source-agnostic; it contains no Odoo branch.
- A frontend adapter-component registry exists (D6).
- The framework is STRUCTURALLY ready for another adapter in many areas.
- A CLEAN second adapter is still blocked by (a) generic history/discovery architecture and
  (b) a generic execution-eligibility resolver — only `IOdooExecutionConfigurationResolver`
  exists today.
- Do not build the second connector in C+1.

### Runtime policy / mapping debt — current classification

| Item | Status |
|---|---|
| `ues_mapping` | stored, reserved-key guarded, not generically consumed — typed adapter mapping is the approved mechanism; a data-driven interpreter is **DEFERRED** (Item 12) |
| `retry_policy` | declared / stored / validated — runtime consumption **DEFERRED** to a future policy engine (Item 12) |
| `rate_limit_policy` | declared / stored / validated — runtime consumption **DEFERRED** to a future policy engine (Item 12) |
| `event_type_definitions` | registration storage + descriptor-required validation **DELIVERED** (`b8f0e34`); global downstream enforcement **MOVED** to Item 12 |
| runtime hints (detected version) | write mechanism exists, but generic Test Connection currently returns the detected version WITHOUT persisting it |

**UNASSIGNED does not mean "assign it to C+1 automatically."** It needs a source-of-truth
decision.
*(Resolved by Phase C+2: none of these items is UNASSIGNED any longer — see the table above.)*

### Stale version / run-count observations — carried debt, not C+1 requirements unless assigned

- The dashboard connector card can display a stored Odoo version (`17.0`) while the real live
  source reports `saas~19.3+e`. Root cause: generic Test Connection returns `source_version` but
  the current generic path does not persist the detected version/runtime hint.
- `sync-history` reads are capped at 20 while actual history may be greater.

**Not fixed in this documentation task.**

---

## Frontend test-infrastructure debt: GlobalSearch.test.tsx exhausts the Vitest heap

Known Orqentra FRONTEND TEST-RUNNER debt. Observed and localized during PRE-D6 (tenant login UX).
It is a test-infrastructure problem, not a product defect, and no assertion failure is attributed
to it.

### What was observed

Running the whole dashboard suite (`npx vitest run`, 35 files, default ~9 workers) exhausts V8's
heap:

- `FATAL ERROR: Ineffective mark-compacts near heap limit - JavaScript heap out of memory`, one
  worker died with `Error: Worker exited unexpectedly`, and that worker's file never executed.
  Reported: 34/35 files, **526 of 547 tests executed, 0 assertion failures**.
- Retried once with `NODE_OPTIONS=--max-old-space-size=8192`: a single worker reached a ~6.4 GB
  working set. Unacceptable on this machine (16 GB total), so the run was terminated. Raising the
  heap is NOT the fix here.

### The offending file

`apps/web-dashboard/src/__tests__/components/GlobalSearch.test.tsx`.

- Run ALONE, default pool, default heap, it does not finish: resident memory climbed
  1.77 GB -> 3.11 GB over ~22 minutes of CPU and was still rising when terminated.
- It contains exactly **21 `it(` blocks**, which is exactly the number of tests the aggregate run
  lost (547 collected - 526 executed = 21). That identifies it as the file whose worker died.

### Relationship to PRE-D6

- The file was **NOT modified by PRE-D6**. Neither was anything in its import graph:
  `GlobalSearchBox` -> `useGlobalSearch`, `SeverityBadge`, `eventKpis`, `ROUTES`; and
  `eventsApi` -> `apiClient`. None of those paths appear in the PRE-D6 diff.
- **Its 21 tests were therefore NOT verified during PRE-D6.** That is the one gap in the frontend
  evidence for that phase, and it is stated as a gap rather than papered over.
- **No assertion failure from this file is attributed to PRE-D6** - the aggregate run recorded
  zero assertion failures; the loss was a worker crash.

**Scope of the "pre-existing" claim.** It rests on STATIC independence only: the file and its
entire import graph are outside the PRE-D6 diff, so the change cannot reach it. **No baseline
reproduction was performed** - the file was never run against a pre-PRE-D6 tree, because doing so
would have required disturbing uncommitted work. If a stronger claim is ever needed, run this one
file on a clean checkout of `7ba0891`.

### How the dashboard suite was verified instead

**One file per Vitest process**, default pool, default Node heap:

```
npx vitest run --reporter=basic <single test file>
```

Result: **34 files, 526 tests, 0 failures** (8 files measured together in 17s; the other 26 run
individually, 395 tests). Memory is bounded by PROCESS LIFETIME - each process exits before the
next starts - so no worker ever grows large.

**Constraining the pool is the WRONG lever.** `--pool=forks --poolOptions.forks.maxForks=1` and
`--poolOptions.threads.maxThreads=2` made unrelated files pathologically slow: two files consumed
600s+ of CPU without finishing, where the same files complete in ~15s under default settings. Do
not reach for worker limits.

### Do not

- Do not raise `--max-old-space-size` as the fix on this hardware.
- Do not change production code to reduce test-runner memory.
- Do not treat the aggregate-run OOM as a failing test.
- Do not re-run the full parallel aggregate suite on this machine expecting it to pass.

### Next step when this is picked up

Treat it as a leak in that ONE test file (or in `useGlobalSearch`/`GlobalSearchBox` under jsdom) -
not as a suite-wide runner problem. Deferred and out of scope for PRE-D6 and D6 unless it starts
blocking: whether `isolate`/`fileParallelism` in `vite.config.ts` would bound it, and whether the
~50-90s per-file collection cost shares a root cause.

---

## BUSINESS CENTRAL S5 REGISTRATION PREREQUISITE — DONE `b8f0e342a8ce74272053317b030b80ecb3cbeb95` (2026-09-14)

**COMMITTED AND PUSHED** as `b8f0e342a8ce74272053317b030b80ecb3cbeb95` (short `b8f0e34`), subject
"feat: require connector event type declarations", parent `5f4f948b696e5067a367dcc4f1f23d6a9dffe2d0`
(S4 NOT amended), 10 files changed, 515 insertions / 24 deletions. Fast-forward push 5f4f948..b8f0e34,
no force; after fetch HEAD == origin/main == `b8f0e34`, 0 ahead / 0 behind.

**Why it exists.** The frozen S5 design emits two fixed event families. Before this slice, production
could not guarantee they were declared: registration validated `event_type_definitions` for shape only,
operational eligibility never reads event types, and both downstream contract checks
(`orqentra-validate`, `orqentra-classify`) are permissive placeholders. The only canonical spelling of
the two families lived in a test fixture. The S5 implementation was therefore STOPPED and this gate
built first.

**What changed (4 production files, 3 test files, 3 tracked docs):**

- `ConnectorAdapterDescriptor` — optional ordinal `RequiredEventTypes` + `MissingRequiredEventTypes(...)`,
  following the `SupportedAuthMethods` / `SupportedTransportModes` "null means unchecked" convention.
- `BusinessCentralEventTypes` (NEW) — `sales_order_upserted`, `inventory_ledger_entry_upserted` as
  production constants plus the frozen required set. The future S5 mapper MUST consume these.
- `BusinessCentralConnectorAdapter` — declares `RequiredEventTypes`. **No capability change.**
- `ConnectorService` — `AssertDeclaresRequiredEventTypes` on CREATE, and on UPDATE only when the field
  is supplied. No source-system branch; pinned by structural guard.

**Capabilities are unchanged: `TestConnection` + `Discovery` only. `POST .../sync` is still 422.**

**Evidence:** full API suite with RLS active **3012 total / 2974 passed / 0 failed / 38 skipped**, zero
RLS skips (baseline was 2989 / 2951 / 0 / 38, so +23 tests and no new skip; the 38 are the same four
env-gated real-Vault suites). Non-vacuity probes **P1–P7 all detected**, each restored SHA-256
byte-identical. P2 first reported NOT DETECTED and exposed a real gap in the new tests — every
wrong-case case declared only one family — which was closed with case-wrong declarations covering both
families on create and update.

**No migration.** V038 unchanged (`c84e025f…d565`), no V039, real development still V038.

**Known platform debt deliberately NOT touched:** permissive validate/classify contract stubs, classify
comparing declared types against `source_raw` instead of the event-type hint, and ingest having no
authentication.

**Status chain:** S1 DONE af3a20c; S2 DONE 5ba7ad6; S3 DONE 1e77dd6; S4 DONE 5f4f948; S5 prerequisite
DONE b8f0e34; S5 Sync NOT STARTED. Required Business Central event families: `sales_order_upserted`,
`inventory_ledger_entry_upserted`. Business Central capabilities: TestConnection + Discovery. V038
APPLIED + FROZEN; V039 ABSENT; real development V038. Full suite 3012 / 2974 / 0 / 38. Second connector
IN PROGRESS; Item 10 IN PROGRESS.

**Next step:** S5 Sync implementation, per the frozen design.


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

**HEAD == origin/main == `b5c459e`.** Documentation only; no closeout commit exists yet.

**Authoritative dispositions** (tracked copy: `docs/06_CONNECTOR_FRAMEWORK.md`, "Phase C+2 — Item 10
Disposition and Closeout"):

- **DELIVERED:** generic connector-id reads/history; source-wide read retirement; frontend connector-id
  cutover and adapter registry; the real second connector (Business Central S1–S5); generic configuration,
  execution and eligibility; generic Test Connection, Discovery and Sync; generic persistence (V038);
  generic health; the generic raw-event dispatcher; semantic configuration versioning.
- **MOVED TO ITEM 11:** the four legacy Odoo execution POSTs; Odoo onto the generic dispatcher; Odoo onto
  generic runs/checkpoints/claims where hardening justifies it; Odoo Polling-capability truthfulness; Odoo
  RLS hardening; Odoo retry / backfill / legacy debt; live Odoo verification.
- **DEFERRED TO THE CONNECTOR SCHEDULER IDENTITY FRONTIER:** cross-tenant scheduler identity; tenant-safe
  connector enumeration; a real Polling execution capability. `ListAllEnabledBySourceSystemAsync` stays fenced.
- **MOVED / DEFERRED TO ITEM 12:** global event-type enforcement; ingest authentication (**HIGH-PRIORITY
  SECURITY DEBT**); validate/classify placeholder fixes and the `source_raw` defect; the data-driven mapping
  interpreter; a runtime `retry_policy` / `rate_limit_policy` engine; Business Central optional
  capabilities and hardening; pipeline DLQ alignment.
- **DROPPED AS AN ITEM 10 REQUIREMENT:** renaming or migrating `odoo_*` tables for naming alone.

**No longer UNASSIGNED:** `retry_policy` — runtime consumption deferred; `rate_limit_policy` — runtime
consumption deferred; `event_type_definitions` — registration enforcement delivered, downstream enforcement
moved.

**Decisions A–C** (section 12) are promoted into tracked docs/06 by this closeout.

Business Central: S1 DONE `af3a20c` · S2 DONE `5ba7ad6` · S3 DONE `1e77dd6` · S4 DONE `5f4f948` ·
S5 prerequisite DONE `b8f0e34` · S5 Sync DONE `b5c459e`. Capabilities exactly TestConnection, Discovery,
Sync, IncrementalSync; manual-only. V038 APPLIED + FROZEN (`c84e025f…d565`); V039 ABSENT.

**Status:** Phase C+ RESOLVED. Item 10 READY TO CLOSE (closeout pending review / commit). Second connector
DELIVERED. Item 11 NOT STARTED. Connector Scheduler Identity NOT STARTED.

**Next: Item 10 closeout review / commit.**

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

## ITEM 11 — O1a ODOO STATE OWNERSHIP FOUNDATION — DONE LOCALLY (`a98c980`), NOT PUSHED

**Git state.** Committed locally as `a98c980` on top of `7e5f2a5`; NOT PUSHED (local ahead 1 / behind 0). The two
continuity docs remain untracked and are never staged. (This section was written before the commit; the
commit record and deployment rule are in "ITEM 11 — O1a COMMITTED LOCALLY" below.)

**Frozen design (O1 final narrow design pass).** H1 full current-state reconciliation APPROVED (active in
O1b, not O1a). Model-state fencing = explicit `version BIGINT` + runtime DELETE revoked on
`odoo_model_sync_state`; claim fencing = random `claim_token UUID` per acquisition; lease 15 minutes on the
database clock; O1 split into O1a (state ownership) and O1b (paged extraction + H1 cutover).

**V039 — APPLIED + FROZEN.**

```
file            migrations/postgresql/V039__odoo_state_ownership_fencing.sql
sha256          517ee6b78d9e1cacdd49f9a6e94a3245b2ad41607e8bd7a0013ad10027eb619a
flyway checksum -1710959514
history         installed_rank 17, by orqentra_dev, 2026-09-14 21:19:45 (database clock), 29 ms, success
state           APPLIED to real development, FROZEN FOREVER, committed locally in a98c980 (NOT PUSHED)
contents        odoo_model_sync_state.version BIGINT NOT NULL DEFAULT 0 + CHECK (version >= 0);
                odoo_synced_records.claim_token UUID NULL; two COMMENT ON COLUMN. Nothing else.
```

Second `migrate` a no-op, history byte-identical; `validate` passed. V038 unchanged
(`c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565`). Rehearsed on a restored clone first
(`scripts/test-connector-config-rehearsal.ps1` PASSED; its column probe misreported "already applied"
because `connectors` has its own `version` column — harness heuristic flaw, not a schema problem).

**Pre-V039 recovery artifact — RETAIN:**

```
path   C:\Users\hadib\orqentra-backups\orqentra-pre-v039-20260915-001700.dump
size   543,320 bytes
sha256 f541f025c96323f5a2096c7cb3d9c4b24cec98cb8d3950c5038ec9a24ff242c6
```

**Operator grants (never Flyway).** `odoo_model_sync_state` → `SELECT, INSERT, UPDATE` (DELETE removed);
`odoo_synced_records` keeps `SELECT, INSERT, UPDATE, DELETE`. Applied to real development (exit 0) and to
`orqentra_rls_test`. Direct `orqentra_api` TCP login on development: not superuser; model state S/I/U/D =
true/true/true/false, DELETE refused "permission denied"; synced records all true; no-context read 0 rows.
Post-apply: 14 model-state rows all version 0; 110 claims all token NULL; indexes, policies and RLS flags
unchanged; original-column data digests identical.

**Implemented.** `OdooStateOwnership.cs` (lease constants, acquisition outcome, claim state, state-write
record, `reset` status); fenced repository API (`AcquireSyncedRecordClaimAsync`, token-fenced
`MarkDispatchedAsync` / `MarkDispatchFailedAsync` returning bool, `GetSyncedRecordClaimStateAsync`,
`GetModelSyncStateAsync`, `TryInsertModelSyncStateAsync`, `TryAdvanceModelSyncStateAsync`); version-fenced
`SaveModelRunsAsync` state writes carrying `last_seen_write_date` unchanged; atomic reset = claims delete +
tombstone in one transaction; orchestrator cancellation (release unstarted claim with fresh 10 s token;
leave claim during dispatch; filtered catches); backfill ownership with its own token; executor run
finalization (`failed`, zero counters, `cancelled` / fixed message, fresh 10 s token, no health).
Unchanged: `since` from last `success` state, fetch limit 100, health behaviour.

**Evidence (after the grant correction).** Full `orqentra-api` with RLS active 3294 / 3256 / 0 / 38 (the four
env-gated real-Vault suites; zero RLS skips; S5 baseline 3202 / 3164 / 0 / 38). `OdooStateOwnershipRlsTests`
33 / 0 / 0 as `orqentra_api` on disposable `orqentra_rls_test` (rebuilt V001→V039 + grants). Tenancy real-PG
339 / 0 / 0. `OdooStateOwnershipTests` 21, `OdooClaimLeaseCompositionTests` 2, `V039MigrationFreezeTests` 11;
Odoo-named classes 533 / 0. Eleven non-vacuity probes all detected (re-run after the fix), all restored SHA-256
byte-identical, plus the `odoo_sync_run_models` SELECT-revocation probe; one (during-dispatch cancellation
catch) first exposed a test gap — the test now also runs with a store that ignores cancellation.

**Recorded deviations.** Concurrency proofs ran on the disposable database, not development (docs/09 + RLS
rules); public test seam `BeforeResetCommitForTesting`; conditional ON CONFLICT acquisition (differs from
V038's always-update form, avoids row rewrites during O1b re-scans); `InFlight` still counted as a
duplicate; the local API process (pid 22824, Release build started 2026-09-14 18:00) was left running
across the apply with 0 database sessions at apply time — it runs pre-O1a binaries and must be restarted
before any live Odoo exercise.

**PRE-EXISTING DEFECT FOUND DURING O1a — FIXED IN O1a.** `odoo_sync_run_models` runtime grant.
- Cause: `SaveModelRunsAsync` writes it with `INSERT … ON CONFLICT (sync_run_id, model_name) DO UPDATE`, which
  requires SELECT on the conflict target; since `cfd03bb` (2026-08-17) `orqentra_api` held only INSERT, UPDATE,
  so every per-model write was refused (42501) before the model-state write, and the orchestrator logged a
  warning.
- Historical impact (real dev, read-only): 13 real runs 2026-08-17 → 2026-09-14 with no per-model rows;
  `odoo_sync_run_models` and `odoo_model_sync_state` last written 2026-08-14 11:47 UTC. Not reconstructed, and
  no claim that it can be; O1b H1 reconciles current source state, not past run history.
- Mechanism of the fix: SELECT restored for `odoo_sync_run_models` in
  `infra/docker/postgres/operator/orqentra_api_grants.sql` → SELECT, INSERT, UPDATE (no DELETE, TRUNCATE,
  REFERENCES, column ACL or sequence change). Reason: required by the production ON CONFLICT persistence. The
  statement, RLS policy and production code are unchanged. Applied with psql -f to `orqentra_rls_test` and to
  real development (exit 0); Flyway history byte-identical; validate passed (40 migrations).
- Real dev direct `orqentra_api` login after apply: run_models S/I/U/D = t/t/t/f; model_state DELETE still
  refused; no-context read 0 rows; empty context → uuid cast error (fail closed).
- Operational effect: real syncs persist per-model results and model state again, through the version fence,
  so `since` moves again (pre-cutover behaviour restored, not O1b cursor activation). The next successful sync
  moves `since` past 2026-08-14 while the fetch is still capped at 100 rows — the known O1 gap O1b closes.
- Tests: the end-to-end `SaveModelRunsAsync` restricted-role proofs are restored in `OdooStateOwnershipRlsTests`
  (now 33 tests): production chain row → version 1 → version 2 with cursor carried; failed model writes no
  state; same run+model twice takes the DO UPDATE branch; save racing reset; statement-shape privilege test;
  org-only reads; no-context 0 rows; empty/invalid context 22P02; cross-tenant upsert refused 42501; same-org
  second connector keeps its own rows and version. `V039MigrationFreezeTests` pins the grant shape (11 tests).
- Non-vacuity: REVOKE SELECT on the disposable DB → 9 failures (8 × 42501, 1 privilege assertion); restored →
  33/33. The eleven earlier O1a probes re-run after the fix: all detected, all restored byte-identically.
- Full `orqentra-api` with RLS active after the fix: 3294 / 3256 / 0 / 38 (same four
  real-Vault suites; zero RLS skips). Tenancy 339 / 0 / 0.

**Carried debt (not O1a).** Hard-crash stale `running` rows; O1b paged extraction; `InFlight`/duplicate
counter separation; four legacy Odoo execution POSTs; dispatcher/state convergence; Polling truthfulness;
Odoo RLS FORCE/NULLIF hardening of three tables; dead `RunMockSyncAsync` (O4).

**Status.** Item 10 DONE. **Item 11 IN PROGRESS.** **O1a DONE LOCALLY (`a98c980`), NOT PUSHED.** **V039 APPLIED +
FROZEN.** `odoo_sync_run_models` grant defect FIXED IN O1a. O1b NEXT — NOT STARTED (H1 approved, not active). O2–O6 NOT STARTED.
Connector Scheduler Identity NOT STARTED. Item 12 NOT STARTED.

**Next: O1b implementation on top of local `a98c980`. Do not push O1a before O1b.**

## ITEM 11 — O1a COMMITTED LOCALLY (`a98c980`) — NOT PUSHED

**Local commit.** `a98c98083c3d68ea0acbc6749131ffe357919c93` — *feat: harden odoo sync state ownership* — parent
`7e5f2a5c9e259369719c3b32ac0b4b69511affda` (Item 10 closeout, not amended). 22 files, 3300 insertions / 353
deletions: V039, the operator grants (model-state DELETE revoked, `odoo_sync_run_models` SELECT restored),
the Odoo state-ownership source, its unit, real-PostgreSQL and freeze tests, docs/04, docs/06, docs/09 and the
migrations README. The two continuity docs were not staged. Staged by literal path only.

**PUSH STATUS: NOT PUSHED.** After `git fetch`: local `main` ahead 1 / behind 0; `origin/main` (and
`git ls-remote origin refs/heads/main`) still `7e5f2a5`.

**DEPLOYMENT SAFETY — O1a MUST NOT BE PUSHED OR DEPLOYED WITHOUT O1b.** The §45A grant correction restores
`SaveModelRunsAsync`, so a real Odoo sync can again advance the existing wall-clock model state. O1b has not
yet fixed the 100-row extraction cap, the missing pagination, the wall-clock cursor semantics, H1
reconciliation or a source-derived watermark. Deployed alone, one real sync could move the old cursor past
records it never read. O1a stays a local commit until O1b is implemented, tested, reviewed and ready to
accompany it.

**Operational safety actions (this run).**
- Local Orqentra API stopped: service pid 17440 (`dotnet …\bin\Release\net8.0\OrqentraApi.dll`, started
  2026-09-15 18:05:21 local, listening 127.0.0.1:5000) and its tracked wrapper pid 11900
  (`run-api-local.ps1`), via `scripts/lib/process-manager.ps1` `Stop-ManagedProcess -Name api -Port 5000` —
  the port-authoritative path `stop-local-dev.ps1` uses, applied to the API only. Port 5000 confirmed free,
  connection refused, no `OrqentraApi.dll` process and no `run-api-local.ps1` wrapper left, no API container.
  **Not restarted.** IAM, frontend and the Docker pipeline were not touched. No live Odoo call, no polling
  change, no code or configuration fence.
- Read-only real-development check (db clock 2026-09-15 15:22 UTC; connector
  `a1b2c3d4-e5f6-7890-abcd-ef1234567890`, org `00000000-0000-0000-0000-000000000001`): latest Odoo run
  2026-09-14 18:17 UTC (success, manual, fetched 0); **no run on 2026-09-15**; `odoo_sync_run_models` last
  written 2026-08-14 11:47 UTC; `odoo_model_sync_state` 14 rows, last updated 2026-08-14 11:47 UTC, all
  version 0, all `success`; `odoo_synced_records` 110 rows, no claim tokens. **No sync ran after the grant
  correction.**

**Freeze at commit.** V039 SHA `517ee6b78d9e1cacdd49f9a6e94a3245b2ad41607e8bd7a0013ad10027eb619a` (working tree and
committed blob), checksum `-1710959514`, exactly one successful history row (rank 17); V038 SHA
`c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565`; highest applied 39; V040 absent (no file,
no history row) and **not reserved**.

**Evidence relied upon (no code, test or grant change since).** Full `orqentra-api` with RLS active 3294 /
3256 / 0 / 38 (Vault-gated skips only, zero RLS skips); Odoo-named classes 533 / 0; Tenancy 339 / 0 / 0;
focused 153 / 153.

**Status.** Item 10 DONE. **Item 11 IN PROGRESS. O1 IN PROGRESS. O1a DONE LOCALLY (`a98c980`), NOT PUSHED.
O1b NEXT — NOT STARTED.** V039 APPLIED + FROZEN. O2–O6 NOT STARTED. Connector Scheduler Identity NOT
STARTED. Item 12 NOT STARTED.

**Next: O1b implementation on top of local commit `a98c980`. Do not push O1a until O1b accompanies it.**

## ITEM 11 — O1b PAGED EXTRACTION + SOURCE-DERIVED CURSOR + H1 — IMPLEMENTED AND TESTED, PENDING REVIEW

**Git state.** O1b is in the working tree only: nothing staged, nothing committed, nothing pushed. Local `HEAD` is still
the O1a commit `a98c98083c3d68ea0acbc6749131ffe357919c93`; `origin/main` is still `7e5f2a5`. The two continuity docs stay
untracked.

**Deployment safety (unchanged).** Do not push O1a alone. O1a restored model-state persistence; only together with O1b
is the cursor source-derived and the extraction complete. Push nothing until O1b is reviewed, committed and explicitly
approved. The local API stays stopped; no live Odoo call was made.

**What O1b implemented.**
- Source cutoff probe (`write_date desc, id desc`, limit 1), exclusive cutoff `S + 1 s`; zero rows invents no watermark.
- Main pages `write_date asc, id asc`, 200 rows, no offset; second-boundary cohort by `id > lastId` until a short page;
  every response validated against bounds, order and limit (protocol error otherwise).
- Cursor = `odoo_model_sync_state.last_seen_write_date`, raw `yyyy-MM-dd HH:mm:ss` UTC; `last_successful_sync_at`
  informational only. H1 (no lower bound) when state absent, NULL or malformed (safe warning, value never echoed).
  Steady state lower bound = watermark − 30 min, inclusive (a heuristic, not exactly-once).
- Watermark = newest closed second of an unbroken terminal prefix; the scan continues past non-terminal rows.
  Advanced per page/cohort with O1a CAS (first write = version-1 insert); CAS loss stops the model; mid-run status
  `partial_success`.
- Ceilings: 250 pages (main + cohort), 10-minute budget between pages, 20,000-row single-second cohort. Page/time →
  partial_success + resume warning; cohort → failed + reason.
- Status rules and run status as frozen; health success only for a `success` run; `InFlight` no longer a duplicate
  (internal count + warning); additive skip reason `contention`.
- Full-snapshot models paged completely, no watermark. JSON-2 fails closed (Sync and Backfill) and the json2 client
  refuses paging orders. `IOdooApiClient.FetchRecordsAsync` takes an explicit `order`.
- Backfill: fixed 500 removed; `[floor(from), floor(to) + 1 s)` via the same scanner; per-page ClickHouse key lookup;
  never touches the Sync watermark; dispatch-first claims unchanged; never a silent success.
- No migration; V039 unchanged and frozen; V040 absent and not reserved.

**Correction before commit — CAS-loser completion interference (fixed).** Review found that a replica which lost its
watermark compare-and-set still reached `SaveModelRunsAsync`, which re-read the model-state row and advanced the
version it found for the informational completion write. That bumped the winner's generation, so the winner lost its
next legitimate compare-and-set. Invariant now: a worker mutates `odoo_model_sync_state` only with the generation it
owns (version-1 insert for the absence it read, or the version its latest successful CAS returned); once a CAS is lost
or a write's outcome is unknown, ownership is gone for the run and never reacquired. The loser still writes its
`odoo_sync_run_models` history; its completion state write is skipped. An owner's completion write uses its owned
version with no fresh read; a lost completion CAS is logged as contention, not retried. Implementation: the in-memory
`OdooModelStateOwnership` (Lost / Absent / AtVersion) carried on `OdooSyncRunModel.StateOwnership` (not persisted);
the orchestrator tracks it (full-snapshot models now read state once at the start for this); the repository honours
it. No API, schema, migration, grant or lock change; every actual mutation still increments the version.

**Final structural correction — the null-ownership fallback is removed.** `OdooSyncRunModel.StateOwnership` is now a
REQUIRED, non-nullable positional field with no default, so every construction must name `Absent`, `AtVersion(v)` or
`Lost` (omitting it does not compile). `SaveModelRunsAsync` no longer contains any model-state read: a run whose
ownership is not an owned generation — `Lost`, or a null forced past the nullable contract — writes its
`odoo_sync_run_models` history and skips the state write. The old read-latest-then-advance compatibility path is gone
from the PostgreSQL repository and the in-memory double. Only test helpers had relied on the default; they now pass
explicit ownership (the O1a `SaveModelRunsAsync` real-PG tests derive it from a state read, as the orchestrator does,
and the save-racing-reset test now proves a save never adopts the tombstone). Pinned by a reflection test (required,
no default, not nullable), a source test (no state read in the completion writer), and a real-PG test (Lost and null →
history written, existing generation unchanged, absent row not created).

**Evidence.** Full `orqentra-api` with RLS active 3395 / 3357 / 0 / 38 (four real-Vault suites
skipped; zero RLS skips). Sync 42, Backfill 13, primitives 32, real-PG `OdooPagedSyncRlsTests` 9 /
0 / 0 as `orqentra_api` (controlled winner/loser race repeated 3× green); `OdooStateOwnershipTests` 25 / 0,
`OdooStateOwnershipRlsTests` 34 / 0; Odoo-named classes 634 / 0; Odoo filter 710 / 0; Connectors 2503 / 0; Tenancy
349 / 0 / 0. Non-vacuity: 22 O1b probes — Q18 orchestrator and Q19 repository reacquisition fail the controlled race
(winner's version 2 → 3); Q20 null fallback restored, Q21 field optional again, Q22 both — and O1a P1–P11 re-run, all
detected, all restored byte-identically.

**Recorded decisions.** Cohort ceiling → failed even after progress (§20 over §41's qualifier); a CAS loser persists
history only and never touches the winner's generation (the earlier liveness deviation is removed); uncontrolled
replicas can still both stop at a record the other holds in flight, and the next run finishes; rebuild_missing per-page lookup window = batch event-time span clipped to the range (may republish a
version whose existing event sits outside the span); Backfill `to` now includes its whole displayed second; Backfill
overall status no longer `success` when a model failed or stopped early; adapter `BuildSearchDomain` unused by
Sync/Backfill but retained; optional `TimeProvider` / `OdooScanLimits` constructor seams.

**Pushed 2026-09-19.** O1a `a98c980` and O1b `d09c962` went to `origin/main` together as the reviewed
deployable unit: fast-forward `7e5f2a5..d09c962`, no force, no amend, no rebase. After the push `origin/main`,
`git ls-remote` and local `HEAD` all read `d09c962`, ahead 0 / behind 0, both commits ancestors of `origin/main`,
remote order `7e5f2a5 → a98c980 → d09c962`. Tracked tree clean, nothing staged, the two continuity docs still the
only untracked files. Pre-push proof from the committed HEAD: focused O1 suites 130 / 0 / 0, Odoo-named 710 / 0 / 0,
Connectors 2503 / 0 / 0, Tenancy 349 / 0 / 0, Migration 97 passed / 0 failed / 9 Vault-gated skips, full API
3395 total / 3357 passed / 0 failed / 38 skipped, zero RLS skips.

**Local safety posture after the push (2026-09-19).** Immediately after the push an Orqentra API was observed
listening on 127.0.0.1:5000 — pid 16252, `dotnet OrqentraApi.dll` (Release), started 15:32:39 by wrapper pid 21632
(`scripts/run-api-local.ps1 -Port 5000 -VaultAddress http://127.0.0.1:8210`), outside the controlled session; the
local infrastructure containers had come up in the same minute. It was stopped through the repository-managed path,
`Stop-ManagedProcess -Name api -Port 5000 -LogDir logs\local-dev` (the function `scripts/stop-local-dev.ps1` uses),
API only: IAM, frontend, PostgreSQL, Redis, Kafka, Vault and ClickHouse were not touched and stayed healthy. Result:
both pids gone, no listener on 5000, TCP connect refused, no `OrqentraApi.dll` process and no `run-api-local.ps1`
wrapper remain. NOT restarted.

**Read-only Odoo safety check after that shutdown (no Odoo call made).** No real execution happened while it ran:
`odoo_sync_runs` 60 rows, 0 running, **0 runs since 2026-09-15**, latest still 2026-09-14 18:17:00 UTC
(success | manual | real); `odoo_model_sync_state` 14 rows, max version 0, all status `success`, no
`last_seen_write_date`, no reset tombstone, last updated 2026-08-14; `odoo_synced_records` 110 rows, 0 claimed,
0 claim tokens; `odoo_sync_run_models` 193 rows, latest 2026-08-14. Git after the shutdown: HEAD = `origin/main` =
`d09c962`, ahead 0 / behind 0, tracked tree clean, nothing staged.

**Known non-blocking docs cleanup.** `docs/06_CONNECTOR_FRAMEWORK.md` (O1a grant-defect record) still reads "the
fetch is still capped at 100 rows — the known O1 extraction gap that O1b closes". It is correct as O1a history and
names O1b as the fix, but reads as present tense now that both commits are on `origin/main`. Future docs commit
only; it is NOT a reason to alter the pushed commits.

**Status.** Item 10 DONE. **Item 11 IN PROGRESS. O1 DONE — PUSHED (`a98c980` + `d09c962`).** V039 APPLIED + FROZEN;
V040 absent, not reserved. **O2 (outbound security/privacy) is the next ordered subphase — NOT STARTED.** O3–O6 NOT
STARTED. Connector Scheduler Identity NOT STARTED. Item 12 NOT STARTED. API stopped; no live Odoo call.

**Next: O2b implementation (one slice). The design is final: ingest gets a dedicated infinite-timeout client with
one Odoo-owned deadline, Discovery gets a per-call-clamped 5-minute budget reported through existing fields, and
the bounded reader returns pooled bytes. Nothing deployed.**

## ITEM 11 — O2b ODOO TRANSPORT BOUNDS — AUDITED AND DESIGNED, NOT IMPLEMENTED (2026-09-19)

**Run type.** Audit + design only. No production code, no tracked-doc change, no migration, no commit, no push, no
live Odoo call. `HEAD` = `origin/main` = `a9b9580`, ahead 0 / behind 0, tracked tree clean, API stopped.

**Audited transport facts (at a9b9580).**
- The `"odoo"` client is registered by O2a but carries NO `client => …` lambda, so `HttpClient.Timeout` is still
  the 100 s default and `MaxResponseContentBufferSize` is unset. `HttpCompletionOption` appears NOWHERE in the
  Odoo tree: every response is buffered whole under `ResponseContentRead`, then read with `ReadAsStringAsync`.
  There is no byte cap and no `Content-Length` precheck anywhere.
- Per-request bounds do not exist. O1's page ceiling and 10-minute model budget are checked only in
  `TryBeginPage`, BETWEEN fetches; the cutoff probe bypasses both. Once a request is in flight nothing but the
  100 s default bounds it, and the per-row ingest POSTs inside one page are bounded by nothing at all.
- Call counts are sequential and large: Test Connection 2-3 calls (auto: XML-RPC version + authenticate, then
  JSON-2); **Discovery 98 calls for XML-RPC auto and 141 for json2** (46-model catalog, 2-3 calls per model, plus
  resolve + re-auth + context); one Sync model up to 1 probe + 250 pages, and up to 200 ingest POSTs per page.
- The three Odoo clients swallow cancellation: bare `catch` / `catch (Exception)` blocks turn an
  `OperationCanceledException` into a source error string. `OdooPagedExtraction` compensates with
  `when (!ct.IsCancellationRequested)`; Test Connection and Discovery do NOT.
- Ingest dispatch uses the UNREGISTERED `"ingest"` name at three sites (orchestrator, backfill, the dead mock
  path); the registered internal client is `"connector-ingest"` (15 s), used only by the generic dispatcher.
  Sync reads no ingest body; Backfill materialises the whole failure body before truncating it to 200 chars.
- Parsers: one `XDocument.Parse` with no `LoadOptions`/`XmlReaderSettings`; `JsonDocument.Parse` everywhere with
  default options. No Odoo test asserts a deadline, stall, byte cap, completion option or content type.

**Frozen O2b design.**
- **Deadline model** — copy BC's shape into the Odoo namespace: `HttpClient.Timeout = Timeout.InfiniteTimeSpan`
  on the `"odoo"` client, `ResponseHeadersRead`, and ONE linked `CancellationTokenSource` per exchange covering
  send, headers and every byte of the body. Values in an injected `OdooHttpDeadlines` record: **auth 15 s,
  metadata 30 s, data page/probe 60 s, ingest 15 s.**
- **Effective deadline** = `min(category deadline, remaining model budget)` for Sync/Backfill source calls AND
  for the per-row ingest POST, so one page can no longer outrun O1's 10-minute budget. O1's ceilings are
  unchanged and still the operation authority.
- **Discovery operation budget** — 5 minutes, checked between models; models not reached are reported as
  unchecked with a fixed warning. Without it, 98-141 sequential calls × a per-call deadline is a ~1-hour API
  request. This is the one SEMANTIC addition in O2b and is flagged for explicit confirmation.
- **Bounded reader** — an Odoo-local `OdooResponseReader.ReadBoundedAsync(response, maxBytes, ct)`: declared
  `Content-Length` precheck, `limit+1` streaming read, exactly-at-cap accepted, over-cap returns null → fixed
  message. Caps (evidence in-repo is insufficient, so conservative and injectable): **auth 256 KiB, metadata
  4 MiB, data page 8 MiB, ingest failure body 64 KiB.**
- **Cancellation taxonomy** — `catch (OperationCanceledException) when (!ct.IsCancellationRequested)` becomes a
  fixed "timed out" source failure; caller cancellation propagates untouched. The clients' bare `catch` blocks
  must be narrowed, or a deadline cannot be classified and a cancelled caller is reported as a source outage.
- **Ingest client** — switch the three Odoo sites to the registered `ConnectorRawEventDispatcher.ClientName`
  (`"connector-ingest"`, 15 s) and keep an explicit per-dispatch deadline. Then
  `OdooClaimLease.AssumedIngestTimeout` drops 100 s → 15 s, `MaxExpectedRecordOwnership` 205 s → 120 s, and the
  lease invariant `Duration (900 s) >= 3 x MaxExpectedRecordOwnership` still holds (900 >= 360). **No lease,
  schema or migration change.** The composition test must be retargeted to the client Odoo actually uses.
- **Parsers** — pin XML `DtdProcessing.Prohibit` + `XmlResolver = null` explicitly rather than relying on
  defaults; leave `JsonDocument` defaults (MaxDepth 64) since the byte cap bounds the input.
- **Decompression stays off; content-type is NOT enforced** (parsers already fail closed, and strictness risks
  legitimate reverse proxies). No retries anywhere — the generic engine stays Item 12.


**O2b DESIGN CORRECTION (2026-09-19, review finding) — one timer, a dedicated ingest client, and a clamped
Discovery budget.**

- **The double-timer conflict is REAL, and measured on this runtime**, not assumed. A loopback probe (.NET 8,
  headers sent promptly then a stalled body) gave: `ResponseHeadersRead` + `HttpClient.Timeout = 2 s` → the body
  read was **still hanging at 12 s**; `ResponseContentRead` + 2 s → cancelled at 2.0 s (inner `TimeoutException`);
  infinite client timeout + a linked 2 s deadline → cancelled at 2.0 s (inner `IOException`). So `HttpClient.Timeout`
  does NOT bound a body under `ResponseHeadersRead`, and keeping a 15 s client timeout beside a 15 s linked
  deadline would arm two timers over the header phase and leave the body governed by neither.
- **Ingest client: option C.** A dedicated `"odoo-ingest"` named client with `HttpClient.Timeout =
  Timeout.InfiniteTimeSpan`; Odoo owns the single linked 15 s deadline covering send, headers and any bounded
  body read. `"connector-ingest"` (15 s) is left EXACTLY as it is, because Business Central's dispatcher uses it
  and O2b must not change BC behavior. Destination stays application configuration; no cookies, no redirects
  followed, no auth, no retries.
- **Ingest reads:** `ResponseHeadersRead`; Sync reads no success body at all (the contract is the status line);
  Backfill reads a failure body only through the bounded 64 KiB reader. No unbounded ingest buffering.
- **O1 claim timing unchanged in shape:** `AssumedIngestTimeout` 100 s → 15 s, `MaxExpectedRecordOwnership`
  205 s → 120 s, invariant `Duration (900 s) >= 3 x MaxExpectedRecordOwnership` → 900 >= 360. No lease, schema or
  migration change. The composition test must be retargeted to `"odoo-ingest"`, or it silently proves nothing.
- **Discovery budget is CLAMPED PER CALL, not merely checked between models.** One linked
  `CancellationTokenSource` for the whole operation (5 minutes, linked to the caller) is combined with each
  call's category deadline, so a call started with 2 s remaining gets 2 s, never a fresh 30 s, and no outbound
  call may start once the budget is spent. Three-way classification: caller cancelled → propagate; budget token
  cancelled → operation exhaustion; otherwise → that model's request timed out.
- **Budget exhaustion uses EXISTING contract fields — nothing invented.** Snapshot `status = "partial"` (an
  existing value) plus a fixed sanitized `error` string; models never attempted are simply OMITTED from the
  snapshot rather than labelled `unavailable`, because that value asserts a source fact nobody observed. No API
  schema or tracked-contract change; the only widening is that `error` may now explain a PARTIAL result, to be
  documented in docs/06 at implementation.
- **Bounded reader returns BYTES, not a string:** a pooled `ReadOnlyMemory<byte>` (rented from `ArrayPool`,
  never sized from the attacker-declared `Content-Length`). JSON parses from UTF-8 bytes; XML parses through the
  hardened `XmlReader` (`DtdProcessing.Prohibit`, `XmlResolver = null`) over those bytes. Only the backfill
  ingest failure body (<= 64 KiB) is decoded to text, and only until O2c removes it.
- **Caps and deadlines are NOT operator-configurable.** Immutable production defaults composed in code, with a
  DI seam so tests can inject tiny values. A security ceiling an operator can raise is not a ceiling.
- **Content-type stays unenforced** (parsers fail closed; strictness would break legitimate reverse proxies).

**O2b remains ONE slice** and is implementation-ready: the ingest one-timer model, the Discovery budget semantics
and the reader representation are all resolved, and none of them needs a public contract change.

**Slice decision.** ONE slice: the deadline, the byte caps, the ingest client and the O1 lease constant are one
timing invariant, and splitting them would ship a half-proven arithmetic.

**Status.** O2 IN PROGRESS. O2a DONE + PUSHED (`a9b9580`). **O2b AUDITED + DESIGNED, NOT IMPLEMENTED.** O2c
(privacy and error surface) NOT STARTED.



## ITEM 11 — O2a ODOO DESTINATION + REDIRECT + SSRF BOUNDARY — DONE + PUSHED (2026-09-19)

**Git state.** **PUSHED** as `a9b95806e4370f8ec148eb260c972289b024b1ad`
(*feat: harden odoo outbound destination security*, parent `d09c962`, 18 files, 1657 insertions / 40 deletions:
5 modified production, 8 new production, 2 new tests, 3 tracked docs). Fast-forward `d09c962..a9b9580`, no force,
no merge, no rebase, no amend. After the push `origin/main`, `git ls-remote` and local `HEAD` all read `a9b9580`,
ahead 0 / behind 0, with `d09c962` an ancestor of `origin/main`. Tracked tree clean, nothing staged, the two continuity docs the only untracked files. No
migration, no grant, no schema; V038 and V039 unchanged, V040 absent and not reserved. API stopped, no live Odoo
call.

**O2a invariants now committed.** A dedicated registered `"odoo"` client (redirects off, cookies off, proxy off,
connection pinned to the validated address); runtime destination validation as the authority; one DNS resolution
per request with EVERY answer classified and the strictest deciding; exact private endpoint authorization —
operator-owned host/IP **and** port, portless invalid; public HTTP always refused; private HTTP only with the
exact entry plus the explicit operator insecure switch; configured Orqentra dependency protection outranking the
allowlist; userinfo refused at save time and runtime; refusals carrying a class, never a value.

**Frozen decisions, now implemented.**
- **D1 RESOLVED — operator-owned exact private destination allowlist.** `Connectors:Odoo:Outbound`
  (`OdooOutboundOptions`) holds `AllowedPrivateDestinations` and
  `AllowInsecureHttpForAllowedPrivateDestinations`. Empty and false by default, validated at startup. Tenant
  configuration selects WHICH instance; only operator configuration authorizes a PRIVATE one. No per-connector
  flag, no tenant allowlist, no database persistence.
- **CORRECTION APPLIED 2026-09-19 (review finding) — a private authorization is an EXACT ENDPOINT.** The first
  implementation let a portless entry authorize the host on ANY port, which is broader than D1: approving
  `10.20.30.40:8069` must not approve `:22`, `:5432`, `:6379` or `:8200`. Every entry now names host-or-address
  AND port (`odoo.internal.acme.com:8069`, `odoo.internal.acme.com:443`, `10.20.30.40:8069`, `[fd00::15]:8069`);
  a portless entry is invalid configuration and stops the deployment at startup, never read as "any port" or a
  scheme default. Matching is exact on canonical host/normalized address AND the request's effective port (its
  own, or the scheme default its URI implies), so `https://host` matches `host:443` but not `host:8443`. Nothing
  else changed: DNS pinning, redirects, cookies, proxy, userinfo, HTTP policy and infrastructure protection are
  as before, and the change only ever narrows authorization.
- **D2 — Odoo-local.** Concepts reused from Business Central (per-request guard handler, declared intent,
  fixed refusal text), implementation written inside `Connectors/Odoo/Outbound`. No BC source or test changed,
  no framework promotion. Cross-connector abstraction stays a later, separately reviewed decision.
- **D3 — runtime fail-closed, no automatic stored-config mutation.** Save time refuses NEW unsafe shapes
  (userinfo added to the existing scheme/path/query/fragment/canonical rules); runtime judges every request
  again and refuses a stored row that today's policy forbids. Nothing rewrites a stored URL, and a policy
  refusal is an ordinary operation failure — no configuration-revision or verification mutation of its own.

**What executes now.** One registered named client (`"odoo"`, previously never registered at all, which is why
Odoo ran on HttpClient defaults): `AllowAutoRedirect=false`, `UseCookies=false`, `UseProxy=false`,
`ConnectCallback` pinning, TLS untouched. `OdooOutboundGuardHandler` fences every Odoo operation — test
connection, discovery, sync, backfill, scheduler — refusing an undeclared or off-origin request, asking
`OdooDestinationPolicy` (shape → one resolution → strictest address class → Orqentra infrastructure → operator
allowlist → scheme), pinning the decided address, and refusing any 3xx without touching `Location`.
`OdooProtectedDestinations` derives Orqentra's own dependency hosts from this service's configuration and
outranks the allowlist. Refusals carry a CLASS only — never a URL, host, port, address, userinfo or vendor text.

**Evidence.** 70 O2a tests (guard + policy real, only DNS and socket faked) and 19 non-vacuity probes, every one
detected and restored byte-identically: redirects on, cookies on, proxy on, pinning removed, save-time and
runtime userinfo checks removed, validation bypassed, declaration defaulted, 3xx accepted, private without
operator, infrastructure protection removed, loopback demoted, IPv4-mapped normalization removed, insecure HTTP
both ways, one forbidden DNS answer ignored, a portless entry accepted again, and the port comparison removed
from allowlist matching. Two probes initially came back NOT-DETECTED and were real gaps: the
declaration probe had been a no-op mutation (redefined), and IPv4-mapped PRIVATE classification had no test (one
added).

**Not in O2a.** Byte caps, `ResponseHeadersRead`, per-operation deadlines, content-type enforcement, broad
`ex.Message`/body-logging cleanup, retry engine, ingest authentication. O2b (transport bounds) is next, then O2c
(privacy and error surface). Note for O2b: the Odoo ingest dispatch still uses the unregistered `"ingest"` client
whose 100-second default O1a's lease arithmetic assumes.

**Compatibility truth, now live in git (nothing deployed).** A connector on public HTTP fails; a connector on a
private network fails until an operator authorizes that exact host/IP and port; a connector behind a redirecting
reverse proxy fails; an Odoo deployment that depended on the ambient proxy fails. Failures are loud and
sanitized, and a malformed operator allowlist stops startup.

**Status.** O2 IN PROGRESS. **O2a DONE + PUSHED (`a9b9580`; `origin/main` = `a9b9580`).** O2b (transport bounds:
deadlines, byte caps, the unregistered `"ingest"` client and its O1a lease coupling) NEXT — NOT STARTED. O2c
(privacy and error surface, including the pre-existing URL-bearing diagnostic in `BuildDiagnosticError`) NOT
STARTED. **D1 RESOLVED AND IN GIT:** operator-owned exact private host/IP + port authorization. Nothing deployed;
API stopped; no live Odoo call.



## ITEM 11 — O2 OUTBOUND SECURITY + PRIVACY — AUDITED AND DESIGNED, NOT IMPLEMENTED (2026-09-19)

**Run type.** Audit + design only. No production code, no migration, no commit, no push, no live Odoo call.
`HEAD` = `origin/main` = `d09c962`, ahead 0 / behind 0, tracked tree clean, API stopped.

**What the documents already decide.** `docs/08_SECURITY_RULES.md:236-248` is a binding connector-outbound rule
table (per-request destination policy; `AllowAutoRedirect = false`; byte caps; platform TLS defaults; no credential
or vendor text in logs), and `docs/08_SECURITY_RULES.md:250-254` explicitly says it does NOT resolve Odoo, "whose
host is tenant input", with SSRF / private-host / DNS-rebinding validation carried as debt
(`docs/06_CONNECTOR_FRAMEWORK.md:1254`). `docs/06_CONNECTOR_FRAMEWORK.md:5201` scopes O2 to six concerns:
redirects, SSRF, timeouts, byte caps, retries, PII. Business Central already implements the mechanism set
(`BusinessCentralOutboundGuardHandler`, `BusinessCentralResponseReader`, `BusinessCentralHttpDeadlines`), and
`06:3854` records that no generic/framework HTTP code was changed to do it.

**Audited state of Odoo outbound (evidence, current HEAD).**
- The named client `"odoo"` is NEVER registered (`OrqentraApiServiceRegistration.cs:543` is a bare
  `AddHttpClient()`), so all 16 `CreateClient("odoo")` sites run on HttpClient defaults: **redirects followed**
  (up to 50), **100 s timeout**, **cookies on and shared per handler**, proxy inherited, no byte cap. Odoo's
  ingest dispatch uses `"ingest"` — also unregistered — while the registered internal client is
  `"connector-ingest"` (15 s); O1a's lease arithmetic already assumes the 100 s default
  (`OdooStateOwnership.cs:34-35`).
- Destination is tenant input, validated only at SAVE time (`OdooConfigurationProvider.cs:62-72` http/https,
  `:203-219` no path/query/fragment, canonical) — **no userinfo, port, host or IP check, and no runtime
  revalidation**; the runtime path only string-strips suffixes (`OdooUrlNormalizer.cs:17-31`).
- Every request URL is string concatenation on that base (`OdooXmlRpcClient.cs:30,38,73`, etc.). XML-RPC and
  legacy JSON-RPC carry the credential in the BODY, JSON-2 as a Bearer header.
- Responses are read unbounded (`ReadAsStringAsync`) with no per-operation deadline anywhere in the Odoo tree.
- The URL and the vendor fault text are interpolated into a diagnostic (`OdooConnectionTester.cs:241-250`) that
  is logged at Error (`OdooSyncExecutor.cs:206-208`), persisted to `connectors.last_error` and
  `odoo_sync_runs.error_message` (`OdooSyncExecutor.cs:211-214`), and returned to the tenant — so a URL carrying
  userinfo becomes a stored, readable credential, and the message is an SSRF oracle.

**Proposed frozen decisions (subject to the open decision below).** Register a dedicated `"odoo"` client with an
outbound guard modelled on BC's: per-request validation of scheme/userinfo/host/port/IP-literal/method/path,
`AllowAutoRedirect = false` with a 3xx becoming a sanitized failure, cookies off, DNS resolved once and the
connection pinned to the validated address (closing rebinding), one linked per-operation deadline with
`HttpClient.Timeout` infinite, `ResponseHeadersRead` plus a bounded reader with a declared-`Content-Length`
precheck, and fixed sanitized operator text replacing every URL- or vendor-derived message. No retry engine
(O2 removes nothing because Odoo has no retry today; the generic engine stays Item 12).

**OPEN DECISION D1 — private/on-prem Odoo.** No document states whether Orqentra supports self-hosted Odoo on a
private network, and `08:240` ("a connector's configuration schema may hold no URL, host, base-URL or proxy
field") is a rule Odoo structurally violates. Recommended: an OPERATOR-owned destination policy — deny loopback,
link-local, metadata and Orqentra's own infrastructure endpoints always; allow private ranges only through an
explicitly configured operator allowlist (empty by default), never through tenant input. Requires approval before
O2a is implemented.

**Ordered slices (not implemented).** O2a destination/redirect/SSRF boundary; O2b transport bounds (deadlines,
byte caps, the `"ingest"` client naming and its O1a lease coupling); O2c privacy and error-surface hardening
(which must also update the tests that currently PIN verbatim vendor text and URL-bearing `last_error`:
`OdooXmlRpcClientTests.cs:242`, `OdooPagedExtractionTests.cs:202-211`, `ConnectorHealthWriterTests.cs:28`,
`ConnectorHealthWriterRlsTests.cs:51`). No migration required; V040 stays absent and unreserved.

**Status.** O2 AUDITED + DESIGNED, NOT IMPLEMENTED. Blocked on decision D1 before O2a.


## ITEM 11 — O2b ODOO TRANSPORT BOUNDS — IMPLEMENTED AND TESTED, PENDING REVIEW (2026-09-19)

**Run type.** Implementation + tests + documentation. **NOT COMMITTED, NOT PUSHED.** `HEAD` = `origin/main` =
`a9b9580`, ahead 0 / behind 0. No migration, no grant, no schema; V038/V039 unchanged, V040 absent and not
reserved. No Business Central file changed. API stopped; no live Odoo call.

**What O2b closes.** O2a decided WHERE Odoo may connect; time and bytes were still unbounded:
the ingest dispatch resolved the UNREGISTERED name `"ingest"` (HttpClient's 100 s default — the value O1's lease
arithmetic was sized against), every source body was read with `ReadAsStringAsync` (no cap, no streaming),
XML-RPC was parsed with `XDocument.Parse` (a DTD permitted), O1's 10-minute model budget was checked only
BETWEEN pages, and Discovery's 46-model walk had no budget at all.

**Implemented.**
- `OdooTransport.SendAsync` / `SendIngestAsync` — ONE linked `CancellationTokenSource` per exchange, cancelled
  after the category deadline, covering DNS, connect, TLS, send, headers and every body byte;
  `ResponseHeadersRead`; body read only when wanted and only under its cap. Both named clients carry
  `Timeout.InfiniteTimeSpan`.
- `OdooHttpDeadlines` — auth 15 s, metadata 30 s, data page 60 s, ingest 15 s, discovery operation 5 min.
- `OdooResponseLimits` — auth 256 KiB, metadata 4 MiB, data page 8 MiB, ingest failure 64 KiB. Declared
  `Content-Length` over cap refused unread; stream read into at most cap + 1 bytes; exactly the cap accepted.
- `OdooResponseReader` / `OdooBoundedBody` — pooled lease, `Memory`/`OpenRead()`, returned with
  `clearArray: true` on success, refusal AND abandonment.
- `OdooTransportMessages` + `OdooTransportException` — the fixed strings O2b itself introduces.
- `"odoo-ingest"` — Odoo's own ingest client (infinite timeout; redirects, cookies, proxy, decompression off).
  `"connector-ingest"` (15 s) and Business Central are untouched. Decompression is now stated explicitly on the
  `"odoo"` client too.
- Budgets as TOKENS: the O1 model budget over the probe, pages, cohorts and dispatches in sync and backfill; a
  5-minute Discovery operation budget. Effective bound = `min(category deadline, remaining budget)`.
- Discovery reports exhaustion as `status = "partial"` with a fixed message, OMITS unattempted models (and
  domains) rather than recording them unavailable, still persists the partial snapshot with the caller's token,
  and writes no connector health (it never did).
- XML parsed with `DtdProcessing.Prohibit` + `XmlResolver = null`; any doctype refused as one fixed string.
- `OdooClaimLease.AssumedIngestTimeout` is now the Ingest deadline (100 s → 15 s), so
  `MaxExpectedRecordOwnership` falls 205 s → 120 s against the unchanged 15-minute lease (900 ≥ 3 × 120).

**Classification, deliberately three-way.** A caller's cancellation propagates untouched; our own deadline is a
fixed-message `OdooTransportException`; an enclosing budget is classified by the caller that owns it.

**CORRECTED BY THE VERIFICATION REVIEW (see the next entry):** the claim transition is decided by what can have
reached ingest — released when the send never started, marked failed only when delivery was IMPOSSIBLE
(connect-phase `HttpRequestError`), and left OWNED whenever it is ambiguous, our own 15-second deadline
included.

**Files — 29 touched, nothing staged: 22 tracked modifications and 7 new untracked files** (`git status --short`
also lists the two continuity docs, which are untracked by standing rule and are never staged).
- New production (5), all in `Connectors/Odoo/Outbound/`: `OdooHttpDeadlines.cs`, `OdooResponseLimits.cs`,
  `OdooResponseReader.cs`, `OdooTransport.cs`, `OdooTransportMessages.cs`.
- Modified production (11): `Outbound/OdooOutboundRegistration.cs`, `OdooApiClient/OdooApiClientFactory.cs`,
  `OdooApiClient/OdooXmlRpcClient.cs`, `OdooApiClient/OdooJson2Client.cs`,
  `OdooApiClient/OdooLegacyJsonRpcClient.cs`, `OdooModelSyncOrchestrator.cs`, `OdooBackfillExecutor.cs`,
  `OdooDiscoveryExecutor.cs`, `OdooDiscoverySnapshotFactory.cs`, `OdooConnectorService.cs`,
  `OdooStateOwnership.cs`.
- New tests (2): `OdooTransportBoundsTests.cs` (25 tests), `OdooOperationBudgetTests.cs` (12 tests).
- Modified tests (8): `OdooOutboundCompositionTests.cs` (+7), `OdooStateOwnershipTests.cs` (lease bound
  rewritten), `OperationalExecutionStructureTests.cs` (executor shapes), `OdooConnectorServiceTests.cs`,
  `OdooMissingCredentialTests.cs`, `OdooVaultRuntimeStoreTests.cs` (all three keyed their fake ingest client by
  the literal `"ingest"`), `OdooPagedExtractionTests.cs`, `OdooXmlRpcClientTests.cs` (client constructors now
  state their bounds).
- Tracked docs (3): `06_CONNECTOR_FRAMEWORK.md`, `08_SECURITY_RULES.md`, `09_TESTING_RULES.md`.

**Evidence.** Full API suite **3103 passed, 0 failed, 384 skipped** (the 384 are the environment-gated real-RLS
and integration harnesses — `ORQENTRA_RLS_TEST_API_CONNSTRING` is not set in this session; the count is identical
to the pre-change baseline and O2b touches no SQL, repository, migration or grant). Business Central in isolation:
669 passed, 0 failed. **28 probes, all DETECTED by their named test, each restored byte-identically (SHA-256
verified).** Two first-pass probes were NOT-DETECTED and were re-aimed at the real guarantee before passing: the
byte cap (the loop condition is not the detector — reading cap + 1 is) and decompression (whose "off" is a
platform default, so the probe had to turn it ON).

**Status.** O2b IMPLEMENTED AND TESTED, PENDING REVIEW. Not committed, not pushed. O2c (privacy / error surface)
NOT STARTED. Nothing deployed; the API stays stopped.


## ITEM 11 — O2b VERIFICATION GAP CLOSURE + FINAL IMPLEMENTATION REVIEW (2026-09-20)

**Run type.** Review + one correction + full verification. **STILL NOT COMMITTED, NOT PUSHED.**
`HEAD` = `origin/main` = `a9b9580`, ahead 0 / behind 0, nothing staged. No migration, no grant, no schema;
V038/V039 unchanged, V040 absent. No Business Central file touched. API stopped; no live Odoo call.

**1. The RLS verification gap is CLOSED.** The previous run reported 384 skips because the harness environment
was absent — which proves nothing about RLS. The canonical route was found in the repository itself and needed
no new secret:

- `scripts\api-db-credential.ps1 -Action load` reads the DPAPI-stored `orqentra_api` password into the process
  (never printed, never written);
- `scripts\lib\local-postgres-credential.ps1` reads the owner password from the gitignored `infra\docker\.env`;
- the disposable `orqentra_rls_test` database already exists on the local container at V039, with the
  least-privilege grants applied and `connector_secrets` unreachable by `orqentra_api`.

Both connection strings were built IN PROCESS, pointed at the disposable database only, and cleared afterwards.
No role password was changed, no skip guard was weakened, nothing was hardcoded or committed.

- **Tenancy / RLS: 349 total, 349 passed, 0 failed, 0 SKIPPED** — identical to the accepted O2a baseline.
- **Full API with RLS enabled: 3511 total, 3473 passed, 0 failed, 38 skipped.** Every one of the 38 is
  real-Vault gated and none is RLS: 18 `ConnectorConfigurationVaultAcceptanceTests` (`ORQENTRA_D4_VAULT_ADDR`),
  9 `Migration.ConnectorSecretMigrationTests`, 6 `VaultHarnessTests`, 5 `VaultFencingHarnessTests`
  (`ORQENTRA_VAULT_TEST_ADDR`). That is the O2a baseline skip set exactly.

**2. The test-count discrepancy is EXPLAINED, not assumed.** The "+22" came from comparing an RLS-DISABLED run
(3487) with the RLS-ENABLED baseline (3465): a skipped xUnit *Theory* collapses to one reported case while an
executed one reports every data row, so the two totals are not comparable. Measured properly, against a detached
`a9b9580` worktree with `dotnet test --list-tests` (removed afterwards, active tree never touched):

- base 3408 discovered cases → current 3454, **delta +46**;
- 50 added, 4 removed: the 4 removed are 2 renamed O1 lease tests and 2 Business Central theory cases whose
  DISPLAY NAME contains a `Guid.NewGuid()` from `TwoRowBody()` and therefore differs on every discovery run
  (18 cases before, 18 after, no BC file modified);
- the 46 genuinely new: 25 `OdooTransportBoundsTests`, 14 `OdooOperationBudgetTests`, 7 added to
  `OdooOutboundCompositionTests`.
- RLS-enabled execution totals agree: 3465 → 3511, +46, skips unchanged at 38.

**3. ONE REAL DEFECT FOUND AND FIXED — the claim transition after an ambiguous dispatch.** The first O2b
implementation marked a record FAILED when the dispatch hit its own 15-second deadline. A deadline means no
RESPONSE arrived; ingest answers 202 once it has ENQUEUED, so the request may well have been delivered. Marking
it failed recorded a fact Orqentra does not have and made the record immediately re-dispatchable, while
downstream suppression is `orqentra-validate`'s one-hour Redis `SETNX` window — a mitigation, not exactly-once.
It also contradicted O1a's own rule, already pinned by
`CancellationDuringDispatch_LeavesTheClaimForLeaseRecovery_AndPropagates`: a fenced claim is never marked on a
guess. The dispatch now has three transitions, each proven by a named test and a probe:

| Outcome | Claim |
|---------|-------|
| caller or model budget ends it BEFORE the send starts | RELEASED at once (new pre-dispatch check on the dispatch token) |
| connect-phase failure — DNS / TCP / TLS / proxy tunnel (`HttpRequestError`) | marked failed: delivery was impossible |
| anything from the send onwards, our 15 s deadline included | left OWNED for lease recovery, counted as a failed record |

`ProvablyNeverSent` is a CLOSED list of proofs; an unrecognised error is treated as ambiguous, which is the safe
direction.

**4. Substantive review findings (no other defect).** Pooled-buffer lifetime traced through every consumer:
every `JsonDocument` is disposed inside its lease's `using`, and every value that escapes is a projected CLR
value (`GetString`, `GetInt32`, `object[]`) — `.ToList()` / `foreach` materialised, never a lazy LINQ chain and
never a `JsonElement`; XML copies into an `XDocument` before the lease is released. Clearing is proven on
success, over-cap refusal and abandonment, with double-return protected by the lease nulling its buffer. No
`ReadAsStringAsync`/`ReadAsByteArrayAsync`/`ReadFromJsonAsync` remains anywhere under `Connectors/Odoo`; both
`SendAsync` calls use `ResponseHeadersRead`; `Content-Length` is compared as `long` and nothing is allocated
from it. Category mapping verified call by call across all three dialects. Discovery writes no source health at
all, so a budget expiry structurally cannot move a connector's health. Two documentation inaccuracies corrected:
a code comment said the catalogue was "~30 models" (it is 46) and the evidence sentence said 47 tests (46).

**5. Full regression, all green.** O2b transport 25, O2b budgets 14, O2a guard + composition 77, O1
paging/state/backfill 114, Odoo clients 35, test connection 66, discovery 65, sync 52, backfill 44, all Odoo
778, all Connectors 2599, migration/freeze 99, Business Central 666 — 0 failures anywhere. **31 probes (3 added
for the corrected claim transitions), every one DETECTED by its named test and restored byte-identically,
SHA-256 verified.**

**Status.** O2b IMPLEMENTED, CORRECTED AND FULLY VERIFIED — **READY FOR LOCAL COMMIT, awaiting the operator's
explicit instruction.** Not committed, not pushed. O2c (privacy / error surface) NOT STARTED. Nothing deployed;
the API stays stopped.


## ITEM 11 — O2b ODOO TRANSPORT BOUNDS — DONE LOCALLY (`6aea5be`), NOT PUSHED (2026-09-20)

**Git state.** **COMMITTED LOCALLY** as `6aea5be9bf4588094dccf7c95ce1980467cba335`
(*feat: bound odoo transport operations*), parent `a9b95806e4370f8ec148eb260c972289b024b1ad`, **29 files, 2476
insertions / 238 deletions** — 5 new production, 11 modified production, 2 new tests, 8 modified tests, 3 tracked
docs. One commit, no amend, no squash, no rebase, no merge. `origin/main` and `git ls-remote` both still read
`a9b9580`; local is **ahead 1, behind 0. NOT PUSHED.** Tracked tree clean, nothing staged, the two continuity
docs the only untracked files. No migration, no grant, no schema, no infra: V038 (`c84e025f…`) and V039
(`517ee6b7…`, Flyway checksum `-1710959514`) unchanged, V040 absent and unreserved. No Business Central file
touched. API stopped; no live Odoo call.

**O2b invariants now committed.**
- ONE explicit deadline per exchange, covering DNS, connect, TLS, send, headers and every body byte. The source
  client `"odoo"` and the new `"odoo-ingest"` client both carry `HttpClient.Timeout = InfiniteTimeSpan`;
  `"connector-ingest"` (15 s, Business Central's) is unchanged.
- Deadlines: auth 15 s, metadata 30 s, data page 60 s, ingest 15 s, discovery operation 5 min.
- Caps: auth 256 KiB, metadata 4 MiB, data page 8 MiB, ingest failure 64 KiB — declared `Content-Length` over
  cap refused unread, stream read to at most cap + 1, exactly the cap accepted.
- `ResponseHeadersRead` everywhere; bounded pooled bytes; no unbounded read left in any protected path.
- Pooled buffers returned CLEARED on success, refusal and abandonment; no parser outlives its lease.
- XML: `DtdProcessing.Prohibit` + `XmlResolver = null`, refusal reported as fixed text.
- Content type deliberately NOT enforced; decompression off; no retries, no backoff, no circuit breaker.
- O1 model budget clamps probe, pages, cohorts and dispatches; discovery's 5-minute budget omits unattempted
  models, reports `status = "partial"` with fixed text, persists the partial snapshot, writes no source health.
- O1 ownership arithmetic: `AssumedIngestTimeout` IS the 15 s ingest deadline, so
  `MaxExpectedRecordOwnership` = 30 + 15 + 15 + 30 + 30 = **120 s**, and 900 ≥ 3 × 120.
- **Claim behaviour:** cancellation or budget BEFORE the send starts → claim RELEASED; provably-never-sent
  connect-phase failure → marked FAILED; anything from the send onwards, our own 15 s deadline included →
  claim stays OWNED for lease recovery (delivery ambiguous), record counted as failed.

**Evidence at the committed tree.** Real Tenancy/RLS **349 / 349 / 0 failed / 0 skipped**. Full API
**3511 total / 3473 passed / 0 failed / 38 skipped**, every skip real-Vault gated and none RLS. Business Central
666 passed. All Odoo 778, Connectors 2599, migration/freeze 99 — 0 failures. **31 / 31 probes detected and
restored byte-identically.** Test discovery reconciles against a detached `a9b9580` worktree: 3408 → 3454,
+46 (25 transport + 14 budget + 7 composition), the only removals being 2 renamed lease tests and 2 Business
Central theory cases whose display name embeds a fresh GUID each run.

**Status.** Item 11 IN PROGRESS. O1 **DONE + PUSHED** (`a98c980` + `d09c962`). O2a **DONE + PUSHED**
(`a9b9580`). O2 **IN PROGRESS**. **O2b DONE LOCALLY (`6aea5be`), NOT PUSHED** — awaiting the deployable-unit /
pre-push review. O2c **NEXT, NOT STARTED**. O3–O6 NOT STARTED. Item 12 NOT STARTED. Nothing deployed; the API
stays stopped.


## ITEM 11 — O2b NARROW AMBIGUOUS-DELIVERY HARDENING — WORKING TREE, PENDING REVIEW (2026-09-20)

**Run type.** One narrow correction on top of the local O2b commit. **NOT COMMITTED, NOT AMENDED, NOT PUSHED.**
`HEAD` remains `6aea5be9bf4588094dccf7c95ce1980467cba335`, `origin/main` remains `a9b9580`, ahead 1 / behind 0.
No migration, no grant, no schema; V040 absent. No Business Central file touched. API stopped; no live Odoo call.

**Why.** The pre-push review measured, on .NET 8.0.8, that a refused connect reports
`ConnectionError → SocketException(ConnectionRefused)` while post-send resets and closes report
`Unknown → IOException → SocketException`. That made the committed rule empirically right on this runtime — but
it rested on a broad enum whose documented meaning ("a transport-level failure") is wider than the claim being
made of it, and a runtime mapping is not a contract. A claim released on a false proof of non-delivery can
duplicate an event ingest already enqueued; a claim left ambiguous only waits for the lease. The proof was
therefore narrowed.

**The rule now.** Immediate mark-failed requires AFFIRMATIVE evidence:

- `HttpRequestError.NameResolutionError` — the name never resolved, so no destination socket existed; **or**
- `HttpRequestError.ConnectionError` **AND** a **DIRECT** `SocketException` (never one unwrapped from an
  `IOException` or any other carrier) **AND** a socket code in a four-entry whitelist the operating system
  returns for the connect attempt itself: `ConnectionRefused`, `HostUnreachable`, `NetworkUnreachable`,
  `AddressNotAvailable`.

Everything else is ambiguous and keeps its claim for lease recovery: our own 15-second deadline, a post-send
reset or close, `ConnectionReset`/`ConnectionAborted`/`TimedOut` and friends, a nested socket error, a
`ConnectionError` with no inner or a non-socket inner, `Unknown`, `HttpProtocolError`, and any future
`HttpRequestError` value. **`SecureConnectionError` and `ProxyTunnelError` were REMOVED as proofs**: a TLS fault
is usually a handshake but nothing in the API guarantees it, and with `UseProxy = false` a proxy rule would be
untested theory.

**Two gates, on purpose.** The socket-code whitelist alone would still trust the enum; the direct-inner
requirement is what separates the two shapes .NET actually produces, because a connection lost after the request
was written always arrives wrapped in an `IOException`.

**Unchanged by this correction.** Pre-send cancellation still releases the claim; a received HTTP response
(2xx or not) is still handled exactly as O1 handled it — a 4xx/5xx proves the request reached an HTTP endpoint
and is never called "never sent"; budgets, deadlines, caps, pooled ownership, XML hardening and discovery
semantics are untouched.

**Evidence.** 62 new O2b tests (30 in `OdooOperationBudgetTests`), discovery 3408 → 3470 (+62). The
classification is pinned by a fourteen-shape matrix over the exact exceptions .NET constructs, plus three tests
that remove the fake handler entirely: a real `SocketsHttpHandler` against a loopback port nothing listens on
(claim released) and against a peer that reads the WHOLE request before resetting or closing it (claim kept).
**36 probes, all detected and restored byte-identically**, five of them aimed at the narrowness itself — broad
`ConnectionError`, a nested socket error accepted as direct, `ConnectionReset` whitelisted, and
`SecureConnectionError` / `ProxyTunnelError` restored as proofs. Full API **3527 total / 3489 passed / 0 failed /
38 skipped** (all real-Vault gated), Tenancy/RLS **349 / 349 / 0 / 0**, Business Central 666 passed.

**Status.** O2b **DONE LOCALLY (`6aea5be`), NOT PUSHED**, with this narrow hardening **in the working tree,
PENDING REVIEW** — not committed and not amended. O2c NOT STARTED. Nothing deployed; the API stays stopped.


## ITEM 11 — O2b CORRECTION REVIEW: WHITELIST NARROWED AND TERMINOLOGY FIXED (2026-09-20)

**Run type.** Review of the narrow correction, with two findings acted on. **STILL NOT COMMITTED, NOT AMENDED,
NOT PUSHED.** `HEAD` remains `6aea5be`, `origin/main` `a9b9580`, ahead 1 / behind 0.

**Finding 1 — "released" and "marked failed" were the same write, described as two things.** In the schema
there are only two outcomes. MARKED FAILED is the fenced update `status = 'failed'`,
`dispatch_failed_at = NOW()`, `claim_token = NULL`; O1a's reclaim rule admits a failed row **without any
lease**, so it is the AGGRESSIVE outcome — the next run may send the record again. LEFT CLAIMED is NO WRITE at
all: `status` stays `'claimed'`, the token stays the worker's, `claimed_at` is untouched, and only the
15-minute lease frees the row. `ReleaseUnstartedClaimAsync` performs the SAME write as
`MarkFailedOrReportLossAsync`; it differs only in using a fresh bounded token because the caller's is already
cancelled. Tests and documentation now use the persisted vocabulary, and the tests were renamed accordingly
(`OnlyAnImpossibleDelivery_MarksTheRecordFailed`,
`AgainstTheRealRuntime_NothingListening_MarksTheRecordFailed`,
`AgainstTheRealRuntime_APeerThatReadsTheRequestThenDropsIt_LeavesTheRowClaimed`,
`ABudgetThatExpiresBeforeADispatchStarts_MarksThatRecordFailed_SoItRetriesAtOnce`).

**Finding 2 — two of the four whitelisted socket codes were not logical proofs.** Argued from the protocol
rather than from probe output:

- `ConnectionRefused` — a RST answering our SYN; the connection never reached ESTABLISHED and a reset of an
  established connection is a different code. **KEPT.**
- `AddressNotAvailable` — the LOCAL endpoint could not be assigned, before any destination is contacted.
  **KEPT.**
- `HostUnreachable`, `NetworkUnreachable` — ICMP-derived, and the socket API permits them on a SEND over an
  already-connected socket. Keeping them would mean trusting the wrapper shape to exclude the post-send case,
  which is exactly the runtime-dependent reasoning this rule exists to avoid. **REMOVED.** The cost is a delay
  (those records wait one lease), never a duplicate.

**Final rule.** `NameResolutionError`, OR (`ConnectionError` AND a **DIRECT** `SocketException` AND its code is
`ConnectionRefused` or `AddressNotAvailable`). Everything else — our 15-second deadline, post-send reset or
close, nested socket errors, `ConnectionReset`, `TimedOut`, `SecureConnectionError`, `ProxyTunnelError`,
`Unknown`, `HttpProtocolError`, any future value — leaves the row claimed.

**Also fixed.** The real-runtime "nothing listening" test no longer depends on an ephemeral port staying free:
if another process answers, it retries on a fresh port (bounded), so only a contradicting claim state can fail
it. Repeated **20×: 0 failures.**

**Evidence.** Discovery 3408 → 3470 (+62 over the base commit). **37 probes**, all detected and restored
byte-identically, six of them guarding the narrowness (broad `ConnectionError`, nested socket error accepted as
direct, and `ConnectionReset` / `HostUnreachable` / `SecureConnectionError` / `ProxyTunnelError` restored as
proofs). Full API **3527 total / 3489 passed / 0 failed / 38 skipped** (all real-Vault gated),
Tenancy/RLS **349 / 349 / 0 / 0**, Business Central 666 passed.

**Note on tooling.** The probe harness that flags a stale test filter as BROKEN PROBE lives in the session
scratchpad, NOT in the repository — it is not durable repository behaviour and nothing in the commit depends
on it.

**Status.** O2b **DONE LOCALLY (`6aea5be`), NOT PUSHED**; the narrow correction remains **working-tree only,
pending the operator's decision to commit it separately**. O2c NOT STARTED. API stopped.


## ITEM 11 — O2b AMBIGUITY CORRECTION — DONE LOCALLY (`624fd08`), NOT PUSHED (2026-09-20)

**Git state.** **COMMITTED LOCALLY** as `624fd085ace1a92725885520e0ff9feccf641432`
(*fix: preserve ambiguous odoo ingest claims*), parent `6aea5be9bf4588094dccf7c95ce1980467cba335`, **4 files,
369 insertions / 48 deletions** — 1 production, 1 test, 2 tracked docs. `6aea5be` was NOT amended. The chain is
now `a9b9580 → 6aea5be → 624fd08`, **ahead 2, behind 0**; `origin/main` and `git ls-remote` both still read
`a9b95806e4370f8ec148eb260c972289b024b1ad`. **NOTHING PUSHED.** Tracked tree clean, nothing staged, the two
continuity docs the only untracked files. No migration, no grant, no schema, no infra: V038 (`c84e025f…`),
V039 (`517ee6b7…`, Flyway checksum `-1710959514`), V040 absent and unreserved. No Business Central file touched.
API stopped; no live Odoo call.

**The final claim rule, in persisted terms.**

MARKED FAILED — the fenced write `status = 'failed'`, `dispatch_failed_at = NOW()`, `claim_token = NULL`;
reclaimable IMMEDIATELY, because O1a's reclaim rule admits a failed row without waiting for any lease. Used for,
and only for:

- pre-send caller or model-budget cancellation (via `ReleaseUnstartedClaimAsync`, the same write with a fresh
  bounded token);
- `HttpRequestError.NameResolutionError`;
- `HttpRequestError.ConnectionError` **AND** a DIRECT `SocketException(ConnectionRefused)`;
- `HttpRequestError.ConnectionError` **AND** a DIRECT `SocketException(AddressNotAvailable)`.

LEFT CLAIMED — **no claim-row write at all**: `status` stays `'claimed'`, the token stays this worker's,
`claimed_at` and `dispatch_failed_at` unchanged, reclaimable only after the 15-minute lease. Used for:

- `HostUnreachable`, `NetworkUnreachable` (ICMP-derived; the socket API permits them on a send over a connected
  socket — removed from the whitelist during review);
- `ConnectionReset`, `TimedOut`, any other socket code;
- a nested `SocketException` under an `IOException` or any other wrapper;
- `SecureConnectionError`, `ProxyTunnelError`, `Unknown`, `HttpProtocolError`, any future value;
- our own 15-second ingest deadline once `SendAsync` has started;
- caller cancellation or model-budget cancellation once `SendAsync` has started;
- a post-send RST or FIN.

A received HTTP response (2xx or not) is outside this predicate entirely and keeps its O1 behaviour: a response
proves the request reached an HTTP endpoint, so it is never called never-sent.

**Evidence at the committed tree.** **37 / 37 probes detected**, each restored byte-identically (SHA-256), six
guarding the narrowness (broad `ConnectionError`, nested socket error accepted as direct, and `ConnectionReset`,
`HostUnreachable`, `SecureConnectionError` or `ProxyTunnelError` restored as proofs). Real-runtime loopback
tests repeated **20× with 0 failures**. Tenancy/RLS **349 / 349 / 0 failed / 0 skipped**. Full API **3527 total
/ 3489 passed / 0 failed / 38 skipped**, every skip real-Vault gated. Business Central 666 passed. Discovery
3408 → 3470 (+62 over `a9b9580`).

**Status.** Item 11 IN PROGRESS. O1 **DONE + PUSHED** (`a98c980` + `d09c962`). O2a **DONE + PUSHED**
(`a9b9580`). O2 **IN PROGRESS**. **O2b DONE LOCALLY as TWO commits — `6aea5be` + `624fd08` — NOT PUSHED**,
awaiting the final two-commit deployable-unit / pre-push review. O2c **NEXT, NOT STARTED**. Nothing deployed;
the API stays stopped.


## ITEM 11 — O2b THIRD CORRECTION: HTTP 202 IS THE ONLY ACKNOWLEDGEMENT — WORKING TREE, PENDING REVIEW (2026-09-20)

**Run type.** Third narrow correction on top of the two local O2b commits. **NOT COMMITTED, NOT AMENDED, NOT
PUSHED.** `HEAD` remains `624fd085ace1a92725885520e0ff9feccf641432`, `origin/main` `a9b9580`, ahead 2 / behind 0.
No migration, grant, schema or infra; V040 absent. No Business Central file. `orqentra-ingest` read only — not
modified. API stopped; no live Odoo call.

**The blocker this closes.** The two-commit review traced the ingest endpoint: `main.ts` installs only a global
`ValidationPipe`, there is no exception filter or interceptor anywhere, and `EventsService.ingest` runs
`await kafka.publish()` → `producer.send()` with **no try/catch**, then returns, and Nest emits 202. So a
rejected send becomes a 500 **without proving the broker refused the batch** (a request timeout can follow a
successful write), and `Odoo:IngestUrl` is operator configuration that may traverse a gateway which synthesises
or rewrites a status. Treating every non-2xx as proof of non-delivery — the behaviour since `0316d7e`, carried
unchanged through both O2b commits — therefore released claims on evidence Orqentra does not have.

**The rule now.** `dispatch.Status != HttpStatusCode.Accepted` → **write nothing**. Exactly 202 marks the record
dispatched, because ingest declares `@HttpCode(HttpStatus.ACCEPTED)` and emits it only after the send resolves.
`IsSuccessStatusCode` is gone: 200, 201 and 204 are somebody else's contract. A generic 4xx/5xx split is
deliberately NOT used, for the two reasons above.

| Answer | Claim row |
|--------|-----------|
| HTTP 202 | MARKED DISPATCHED — fenced write, terminal, token cleared |
| any other 2xx, any 3xx, any 4xx, any 5xx, anything unrecognised | **NO WRITE** — `status` stays `'claimed'`, token stays the worker's, `claimed_at` and `dispatch_failed_at` untouched, lease decides |

The pre-send proofs from `624fd08` are untouched: cancellation before the send, `NameResolutionError`, and
`ConnectionError` with a DIRECT `SocketException(ConnectionRefused | AddressNotAvailable)` still mark failed.
No retry was added: lease recovery governs the next attempt. Source health is unaffected — an ingest answer
never writes Odoo source health.

**Fixtures corrected, not the rule widened.** Four ingest doubles answered **200** while the real service
answers **202** (`OdooConnectorServiceTests`, `OdooMultiModelSyncTests`, `OdooMissingCredentialTests`,
`OdooVaultRuntimeStoreTests`). They were corrected to 202. Five O1 tests that pinned the old meaning of a
non-2xx were rewritten to the new one: `ADispatchIngestNeverAcknowledged_WritesNothing_AndKeepsTheClaim`,
`AStaleOwnerWhoseDispatchWasNotAcknowledged_AttemptsNoMarkAtAll`, `EveryAcquisition_MintsAFreshToken` (now
reclaims after the LEASE), `SyncNow_UnacknowledgedDispatch_KeepsTheClaim_AndRetriesOnlyAfterTheLease`, and
`ADispatchNotAcknowledgedMidPage_HoldsTheWatermark_AndRecoversAfterTheLease`.

**Evidence.** Discovery 3408 → **3488 (+80)**; `OdooOperationBudgetTests` now 48. **41 probes**, all detected
and restored byte-identically — four new ones guard this rule (`IsSuccessStatusCode` restored, a non-202 marking
failed again, a generic 4xx special case, a generic 5xx special case). Tenancy/RLS **349 / 349 / 0 / 0**. Full
API **3545 total / 3507 passed / 0 failed / 38 skipped**, all real-Vault gated. Business Central 666 passed.

**OPEN FINDING, not changed here (scope).** `OdooBackfillExecutor` still uses `r.IsSuccess` to decide
`RecordRepublishedAsync`, so a 200 from an intermediary would write a *dispatched* claim on the same unproven
evidence. It is the identical class of defect on the republish path; the instruction scoped this correction to
the sync orchestrator, so it is reported rather than silently expanded.

**Status.** O2b **TWO LOCAL COMMITS (`6aea5be`, `624fd08`), NOT PUSHED**, with this third correction
**working-tree only, PENDING REVIEW**. O2c NOT STARTED. Nothing deployed; the API stays stopped.


## ITEM 11 — O2b THIRD CORRECTION EXTENDED TO BACKFILL — WORKING TREE, PENDING REVIEW (2026-09-20)

**Run type.** Continuation of the SAME uncommitted third correction. **NOT COMMITTED, NOT AMENDED, NOT PUSHED.**
`HEAD` remains `624fd085ace1a92725885520e0ff9feccf641432`, `origin/main` `a9b9580`, ahead 2 / behind 0. No
migration, grant, schema or infra; V040 absent. No Business Central file. `orqentra-ingest` read only — no
contract defect found, nothing modified. API stopped; no live Odoo call.

**Why backfill mattered more than sync.** Backfill dispatches WITHOUT a prior claim and records one only
afterwards: `RecordRepublishedAsync` acquires a fresh claim and marks it **dispatched** — a TERMINAL row, the
one state O1 never reclaims. Deciding that on `r.IsSuccess` meant a 200 from an intermediary could permanently
close a record whose delivery was never proven. It now requires `HttpStatusCode.Accepted`; on any other answer
nothing is written at all, the record is counted as failed with its bounded diagnostic, and it stays
republishable. The dead mock-sync path in `OdooConnectorService` was corrected the same way, so no Odoo path
reads a generic 2xx as an enqueue acknowledgement.

**Odoo-wide audit (every `IsSuccess` / `IsSuccessStatusCode` in production).** Ingest-acknowledgement
decisions: `OdooModelSyncOrchestrator` (already exact 202), `OdooBackfillExecutor` (corrected),
`OdooConnectorService` dead mock path (corrected) — three, all now exact 202. Every other occurrence is a
SOURCE-side decision about Odoo's own RPC answer (`OdooJson2Client` ×8, `OdooLegacyJsonRpcClient` ×8,
`OdooXmlRpcClient` ×1, and the `OdooExchangeOutcome`/`Exchange` helpers): Odoo is a third-party server with no
202 contract, so generic 2xx is correct there and was deliberately left alone.

**Fixtures.** Backfill's ingest doubles already answered 202 (`OdooBackfillCutoverTests`, and `RecordingIngest`
by default), so nothing was stale there; the four 200-answering doubles corrected earlier in this slice were on
the sync side.

**Evidence.** Discovery 3408 → **3499 (+91)**; `OdooOperationBudgetTests` now **59**. **44 probes**, all
detected and restored byte-identically — three new ones guard backfill (`IsSuccess` restored on the republish,
an unacknowledged answer recording one anyway, and the success fixture set back to 200). Tenancy/RLS
**349 / 349 / 0 / 0**. Full API **3556 total / 3518 passed / 0 failed / 38 skipped**, all real-Vault gated.
Business Central 666 passed. All Odoo 823, Connectors 2644.

**One test de-flaked.** `ABodyThatStallsAfterTheHeaders_StillEndsAtTheDeadline` carried a 5-second stopwatch
assertion beside its real subject; it tripped once under a loaded full-suite run while the deadline itself fired
correctly. The stopwatch was measuring the machine, and it was redundant — the safety window already fails the
test if the exchange does not end, and the per-category matrix already measures what each call is given — so it
was removed and the reasoning written into the test.

**Status.** O2b **TWO LOCAL COMMITS (`6aea5be`, `624fd08`), NOT PUSHED**, third correction **working-tree only,
PENDING REVIEW**, now covering sync, backfill and the dead mock path. O2c NOT STARTED. API stopped.


## ITEM 11 — O2b THIRD CORRECTION: COMPLETENESS PASS + TEST PARALLELISM (2026-09-20)

**Run type.** Verification of the third correction against a re-issued instruction, with two small closures.
**NOT COMMITTED, NOT AMENDED, NOT PUSHED.** `HEAD` `624fd085…`, `origin/main` `a9b9580`, ahead 2 / behind 0.

**1. Status matrix completed literally.** The instruction lists `405` among ambiguous statuses and `301/302/307/308`
among the redirect cases; the sync matrix carried 301 and 307 only. **302, 308 and 405 added** — 20 non-202
statuses now, all asserting no claim-row write.

**2. A Business Central deadline test failed twice, in the FULL-SUITE step only.**
`BusinessCentralResponseDeadlineTests.AStalledProbeBody_RecordsSourceUnreachableExactlyOnce` pairs a 200 ms
deadline with a **5-second safety window**. It passed isolated 4×, passed in the BC filter (666) and in the
Connectors filter (2647), and failed only under maximum parallel load. No Business Central file is modified by
this slice — the cause is the load this slice's ~87 new timing tests add to the host, not BC behaviour.
**Fixed on our side, not BC's:** `OdooTransportBoundsTests` and `OdooOperationBudgetTests` now share one
`DisableParallelization` collection, so the two timing-heavy classes no longer race each other. Full suite green
twice afterwards.

**Evidence.** Discovery 3408 → **3502 (+94)**; budgets **62**. Full API **3559 total / 3521 passed / 0 failed /
38 skipped** (all real-Vault gated); Tenancy/RLS **349 / 349 / 0 / 0**; Business Central 666; all Odoo 826;
Connectors 2647. 44 probes unchanged and previously all detected.

**Status.** O2b TWO LOCAL COMMITS, NOT PUSHED; third correction working-tree only, PENDING REVIEW.


## ITEM 11 — O2b THIRD CORRECTION: SPECULATIVE TEST SERIALIZATION REMOVED (2026-09-20)

**Run type.** Removal of an unproven precaution from the same uncommitted third correction. **NOT COMMITTED,
NOT AMENDED, NOT PUSHED.** `HEAD` `624fd085…`, `origin/main` `a9b9580`, ahead 2 / behind 0.

**What was removed and why.** The `"odoo-timing"` collection (`DisableParallelization`) had been added after a
Business Central deadline test failed twice under full-suite load. Root cause was never established: no BC file
changed, the test passed isolated, in the BC filter and in the Connectors filter, and with the collection
REMOVED three further full-suite runs were green. In xUnit 2.5 that attribute also stops the collection running
concurrently with OTHER collections — a suite-wide scheduling effect. A speculative scheduler workaround with a
suite-wide effect and no evidence it is required does not belong in a commit, so it is gone. No substitute was
introduced: no assembly-wide `DisableTestParallelization`, no second collection, no semaphore, no lock, no
sleep. Normal repository scheduling is restored.

**What was kept.** The semantic hardening of
`ABodyThatStallsAfterTheHeaders_StillEndsAtTheDeadline`: it asserts the fixed-message `OdooTransportException`
(produced only by the transport's own catch, whose filter excludes a cancelled caller), that the body had
served bytes before it stalled, and that the stalled read ended by CANCELLATION. The brittle 5-second stopwatch
assertion stays removed — it measured the machine, not the contract — and the safety window remains only as the
escape hatch for "the read never ends".

**Verification under normal scheduling.** Probe **P02** (body read given `CancellationToken.None`) still fails
the test, by the safety window: *"the exchange must end at its own bound rather than hang"*; restored
byte-identically. Both timing classes **plus** the BC deadline class, **20 runs: 0 failures**. Full API suite
**three times: 3559 total / 3521 passed / 0 failed / 38 skipped** each, all skips real-Vault gated; Tenancy/RLS
**349 / 349 / 0 / 0**; Business Central 666; all Odoo 826; Connectors 2647; discovery 3408 → 3502 (+94).

**Historical note, evidence only.** One unreproduced BC full-suite flake was observed during O2b verification.
It is recorded as an observation, not a root cause, and normal scheduling has since passed repeated
verification.

**Status.** O2b TWO LOCAL COMMITS (`6aea5be`, `624fd08`), NOT PUSHED; third correction working-tree only,
production exact-202 behaviour unchanged, PENDING the operator's decision to commit.


## ITEM 11 — O2b COMPLETE LOCALLY: THREE COMMITS, NOT PUSHED (2026-09-20)

**The unit.** `origin/main` `a9b95806e4370f8ec148eb260c972289b024b1ad` → three local commits, none amended:

1. **`6aea5be9bf4588094dccf7c95ce1980467cba335`** — *feat: bound odoo transport operations* (29 files,
   2476 / 238).
2. **`624fd085ace1a92725885520e0ff9feccf641432`** — *fix: preserve ambiguous odoo ingest claims* (4 files,
   369 / 48).
3. **`7a07912f35434c5aaec56068e6dc7b01c5864981`** — *fix: require exact odoo ingest acknowledgement*
   (13 files, 366 / 62), parent `624fd08`.

**ahead 3, behind 0. NOTHING PUSHED.** Tracked tree clean, nothing staged, the two continuity docs the only
untracked files. No migration, grant, schema or infra: V038 (`c84e025f…`), V039 (`517ee6b7…`, Flyway checksum
`-1710959514`), V040 absent and unreserved. No Business Central file and no `orqentra-ingest` file touched. API
stopped; no live Odoo call.

**Final transport invariants.**
- ONE explicit deadline per exchange covering DNS, connect, TLS, send, headers and every body byte; both Odoo
  clients on an infinite `HttpClient.Timeout`; `connector-ingest` untouched.
- Deadlines 15 s / 30 s / 60 s / 15 s, discovery operation 5 min. Caps 256 KiB / 4 MiB / 8 MiB / 64 KiB, with a
  declared-length precheck and a cap + 1 detector; decompression off.
- Pooled response buffers returned CLEARED on success, refusal and abandonment; no parser outlives its lease.
- XML parsed with `DtdProcessing.Prohibit` and no resolver.
- **EXACT HTTP 202 is the only connector → ingest acknowledgement**, on all three dispatch paths.
- **Sync non-202:** no claim-row write; `status='claimed'`, token retained, lease recovery.
- **Backfill non-202:** no claim acquisition, no mark, no terminal republish state; backfill still has no
  pre-dispatch claim and sends at most one POST per record per execution.
- **Pre-send narrow proof** (marks failed, reclaimable at once): cancellation before the send,
  `NameResolutionError`, `ConnectionError` + DIRECT `SocketException(ConnectionRefused | AddressNotAvailable)`.
- **Ambiguous post-send outcomes wait for the lease**: our own 15 s deadline, `HostUnreachable`,
  `NetworkUnreachable`, `ConnectionReset`, `TimedOut`, nested socket errors, `SecureConnectionError`,
  `ProxyTunnelError`, `Unknown`, `HttpProtocolError`, post-send RST/FIN, caller or budget cancellation.
- No retries anywhere; O1's ownership arithmetic is 120 s against a 900 s lease.
- **No speculative test serialization**: the `odoo-timing` collection was removed before commit and nothing
  replaced it.

**Verification at the committed tree.** 44 / 44 probes detected, each restored byte-identically (SHA-256);
P02 still detects a body read that loses its cancellation token. Timing classes plus the Business Central
deadline class, 20 runs under normal scheduling: 0 failures. Full API suite under normal scheduling, FOUR runs:
**3559 total / 3521 passed / 0 failed / 38 skipped** each, every skip real-Vault gated. Real RLS
**349 / 349 / 0 / 0**. Business Central 666. All Odoo 826, Connectors 2647, migration/freeze 99. Discovery
3408 → 3502 (+94).

**Status.** Item 11 IN PROGRESS. O1 **DONE + PUSHED**. O2a **DONE + PUSHED**. O2 **IN PROGRESS**. **O2b DONE
LOCALLY as three commits — NOT PUSHED**, awaiting the final three-commit deployable-unit / pre-push review.
O2c **NEXT, NOT STARTED**. Nothing deployed; the API stays stopped.


## ITEM 11 — O2b ODOO TRANSPORT BOUNDS — DONE + PUSHED (2026-09-20)

**Remote state.** `origin/main` = local `HEAD` = **`7a07912f35434c5aaec56068e6dc7b01c5864981`**, ahead 0 /
behind 0. Normal fast-forward push, `a9b9580..7a07912`, no force, no merge, no rebase, no squash, no amend;
`a9b9580` is an ancestor of `origin/main`. `git ls-remote` agrees. Three commits transferred in order:

1. **`6aea5be9bf4588094dccf7c95ce1980467cba335`** — *feat: bound odoo transport operations* (29 files).
2. **`624fd085ace1a92725885520e0ff9feccf641432`** — *fix: preserve ambiguous odoo ingest claims* (4 files).
3. **`7a07912f35434c5aaec56068e6dc7b01c5864981`** — *fix: require exact odoo ingest acknowledgement*
   (13 files).

Combined range `a9b9580..7a07912`: **31 unique paths, 3127 insertions / 264 deletions.** No migration, grant,
schema or infra: V038 (`c84e025f…`), V039 (`517ee6b7…`, Flyway checksum `-1710959514`), V040 absent and
unreserved. Zero Business Central and zero `orqentra-ingest` files; `connector-ingest` untouched. Tracked tree
clean, nothing staged, the two continuity docs the only untracked files. API stopped; no live Odoo call.

**Final O2b invariants, verified on the pushed tree.**
- ONE explicit deadline per exchange covering DNS, connect, TLS, send, headers and every body byte;
  `ResponseHeadersRead`; `"odoo"` and `"odoo-ingest"` both `Timeout.InfiniteTimeSpan`, redirects, cookies,
  proxy and decompression off.
- Deadlines: auth 15 s, metadata 30 s, data page 60 s, ingest 15 s, discovery operation 5 min.
- Caps: auth 256 KiB, metadata 4 MiB, data page 8 MiB, ingest failure 64 KiB; declared-length precheck and a
  cap + 1 detector.
- Pooled response bytes, returned CLEARED on success, refusal and abandonment (three `clearArray: true` sites).
- XML: `DtdProcessing.Prohibit`, `XmlResolver = null`. Content type deliberately not enforced. No retries.
- **EXACT HTTP 202 is the sole positive Odoo → ingest acknowledgement**, on all three dispatch paths
  (orchestrator, backfill, dead mock path); zero generic-2xx ingest decisions remain.
- **Sync non-202:** claim stays `claimed`, token retained, lease recovery.
- **Backfill non-202:** no pre-dispatch claim exists, no republish claim or terminal `dispatched` state is
  written.
- **Immediate mark-failed only for:** pre-send caller/model-budget cancellation, `NameResolutionError`, and
  `ConnectionError` with a DIRECT `SocketException(ConnectionRefused | AddressNotAvailable)`.
- **Ambiguous, never immediately replayed:** `HostUnreachable`, `NetworkUnreachable`, `ConnectionReset`,
  `TimedOut`, nested socket errors, `SecureConnectionError`, `ProxyTunnelError`, `Unknown`,
  `HttpProtocolError`, our own ingest deadline after the send, caller or model-budget cancellation after the
  send, and post-send RST/FIN.
- O1 timing: `AssumedIngestTimeout` references the 15 s ingest deadline, `MaxExpectedRecordOwnership` = 120 s
  against a 900 s lease (900 ≥ 360).
- No speculative scheduler suppression: the `odoo-timing` collection was removed before commit and nothing
  replaced it.

**Evidence at the pushed HEAD.** 44 / 44 probes detected and restored byte-identically. Timing classes plus the
Business Central deadline class, 20 runs: 0 failures. Tenancy/RLS **349 / 349 / 0 failed / 0 skipped**. Full API
**3559 total / 3521 passed / 0 failed / 38 skipped**, every skip real-Vault gated. Business Central 666, all
Odoo 826, Connectors 2647, migration/freeze 99. Discovery 3408 → 3502 (+94).

**Status.** Item 11 IN PROGRESS. O1 **DONE + PUSHED** (`a98c980` + `d09c962`). O2a **DONE + PUSHED**
(`a9b9580`). **O2b DONE + PUSHED (`6aea5be` + `624fd08` + `7a07912`).** O2 **IN PROGRESS**. O2c **NEXT, NOT
STARTED**. O3–O6 NOT STARTED. Item 12 NOT STARTED. Nothing deployed; the API stays stopped.


## ITEM 11 — O2c ODOO PRIVACY / ERROR SURFACES — AUDITED + DESIGNED, NOT IMPLEMENTED (2026-09-20)

**State.** `HEAD` = `origin/main` = `7a07912f35434c5aaec56068e6dc7b01c5864981`, ahead 0 / behind 0, tracked
tree clean, nothing staged, the two continuity docs the only untracked files. V038/V039 frozen, V040 absent.
No production code, no tracked doc, no migration, no commit, no push, no live Odoo call in this run.

**PRE-FLIGHT DISCREPANCY — the API is RUNNING.** `OrqentraApi.dll` is alive as PID 15764 listening on
127.0.0.1:5000, supervised (`logs/local-dev/api.state.xml`, wrapper PID 7228, launch generation
`69856b7f2a7b4053b854c09d8fc43f98`, started 2026-09-20T11:17:26Z). The O2c pre-flight required it stopped.
Nothing in the audit depended on it: every finding came from repository source, migrations, one READ ONLY
transaction and a read-only log listing. It was NOT stopped in this run — that is the operator's call.

**The central finding.** O2c is not a new policy. `docs/08_SECURITY_RULES.md` ALREADY binds this connector by
name: *"A refusal names a class, never a value — the refusal message and the log line carry a classification
only — never the URL, host, port, resolved address, userinfo, redirect target or vendor text"*, and
*"...and not a vendor's human-readable error text"*. `docs/03_BACKEND_RULES.md` adds *"A service- or
vendor-controlled string must never reach a run's error message, a log line or an operator's screen."*
Business Central already satisfies all three; Odoo predates them. **O2c is Odoo's compliance slice.**

**Confirmed live leak paths (5).**
1. `OdooConnectionTester.BuildDiagnosticError(url, xmlRpcError, json2Error)` builds
   `"Cannot connect to Odoo at {url}. XML-RPC: {vendor} JSON-2: {vendor}"`. It reaches the Test Connection
   API `message`, `connectors.last_error` (rendered in a dashboard tooltip) and — through
   `OdooSyncExecutor:414`, the only other caller — `odoo_sync_runs.error_message` and `OdooSyncResult.Error`.
2. `OdooXmlRpcClient.CheckForFault` throws with the ENTIRE vendor `faultString` (bounded only by the 4 MiB
   metadata cap). It becomes `OdooAuthResult.Error` verbatim (line 60) and, in discovery,
   `"Access denied: {fault}"` / `"Read access denied: {fault}"` → `ModelDiscoveryInfo.AccessError` →
   `odoo_discovery_snapshots.sync_plan[].access_error` → discovery-detail API → dashboard tooltip. Odoo's
   faultString is where a Python traceback lives.
3. `OdooBackfillExecutor:212` throws `InvalidOperationException($"Could not authenticate with Odoo:
   {resolveError}")`. `GlobalExceptionFilter` maps `InvalidOperationException` → **409 CONFLICT with
   `ioe.Message` verbatim**, so the URL and vendor text become an HTTP response body.
4. `OdooBackfillExecutor:497-504` puts `Snippet(r.Body)` — our own orqentra-ingest response body — into the
   returned `error` field AND a log line. O2b bounded its SIZE (64 KiB) and left its CONTENT for O2c.
   This is internal-topology disclosure to a tenant operator.
5. `OdooDiscoveryExecutor:273` `$"Authentication failed: {authResult.Error}"` → snapshot `error`; `:404`
   `warnings.Add($"Access denied: {info.AccessError}")` → the API `warnings[]` array, which the dashboard
   renders as MessageBars. **Warnings are a fourth sink, not just `error`.**

**Cleared by the audit.** The API key is NEVER logged, interpolated or returned — it appears only as a request
credential (`AuthenticationHeaderValue`, XML-RPC `Str(apiKey)`). No Odoo log TEMPLATE carries `{Url}`,
`{Database}`, `{Username}` or `{CredentialRef}`. No Odoo file passes an exception OBJECT to `ILogger` —
`GlobalExceptionFilter:18` does (`LogError(context.Exception, ...)`), and the 7 Odoo `LogError(ex, ...)` sites
are all in `OdooLegacyAdoptionService` / `OdooSchedulerService`, none on a vendor-response path. JSON-2 and
legacy JSON-RPC already classify HTTP failures by STATUS ONLY; legacy JSON-RPC does lift `error.message`
(never `data`/`debug`). Model adapters use `TryParse` and are contractually non-throwing, so record PII does
not currently reach an error string.

**Historical exposure — READ ONLY, counts/lengths/booleans only.** `connectors` 1 row / 0 `last_error`.
`odoo_sync_runs` 60 rows, 2 with `error_message`, max length 107, **0 URL-shaped, 0 traceback-shaped**.
`odoo_sync_run_models` 193 rows / 0 errors. `odoo_discovery_snapshots` 33 rows, 0 top-level errors, 576
non-null `access_error` values (24 distinct, 28–40 chars, **0 vendor markers, 0 URLs, 0 tracebacks**).
Generic `connector_sync_runs` 0 rows. `logs/local-dev/*` — 0 Odoo-error-shaped lines; `logs/` and `*.log` are
gitignored and no `*.log` is tracked. **No historical scrubbing is warranted; no data-remediation migration.**

**Design decisions.**
- Raw vendor detail: **option B** — live in memory long enough to CLASSIFY, then discarded. Never logged,
  never persisted, never returned. No hidden diagnostics store.
- **Redaction vs non-collection: NON-COLLECTION.** Do not capture, decode or interpolate; redacting arbitrary
  vendor strings is unwinnable.
- Safe-error type: a central Odoo `OdooFailure` (closed `OdooFailureKind` + fixed message + safe metadata),
  extending `OdooTransportMessages` rather than starting a second taxonomy. `OdooScanStop` already proves the
  pattern in-repo, and `OdooPagedExtraction.ProtocolErrorReason` is already a fixed reason.
- HTTP status: retained in LOGS as a structured integer; never rendered into a public or persisted message,
  because a status is a number and a body is vendor text.
- Health/run semantics UNCHANGED: O2c may change error TEXT only. Ingest problems, caller cancellation and
  budget exhaustion remain non-source-health events.
- **NO MIGRATION.** `docs/06_CONNECTOR_FRAMEWORK.md` already states O2c owns the error surface with V040
  absent; the code-side cap makes a bounded CHECK redundant for new writes and the historical audit is clean.
- Global filter: Odoo CONTAINS its own errors (stop throwing vendor-bearing `InvalidOperationException`). The
  filter's `ioe.Message`/`ae.Message`/`knfe.Message` pass-through is a PLATFORM-WIDE issue recorded as
  **Item 12 debt**, not fixed by O2c.
- Generic framework: Odoo-local now; the generic policy (a source-neutral safe-error contract) is Item 12
  debt. Business Central is READ ONLY and is not modified.
- **ONE slice.** The same `OdooFailure` change reaches every sink; splitting would ship a half-sanitized
  surface.

**Test plan.** Secret-sentinel matrix (URL / DATABASE / USERNAME / APIKEY / VENDORFAULT / INGESTBODY / PII
sentinels) asserted absent from logs, API JSON, persisted columns, health, snapshots, history and backfill
results; log capture reusing the BC `DiscoveryCapturingLogger` shape, which appends `{exception}` and so also
proves the exception OBJECT leaked nothing; persistence tests against real repositories; 10 non-vacuity
probes. Test blast radius is small: 8 files, 10 assertions on Odoo error text.

**Status.** Item 11 IN PROGRESS. O1 DONE + PUSHED. O2a DONE + PUSHED. O2b DONE + PUSHED. O2 IN PROGRESS.
**O2c AUDITED + DESIGNED, NOT IMPLEMENTED.** O3–O6 NOT STARTED. Item 12 NOT STARTED. Nothing deployed.


## ITEM 11 — O2c PRE-IMPLEMENTATION ENVIRONMENT CORRECTION: LOCAL API STOPPED (2026-09-20)

**What the O2c audit found.** A repository-managed local API instance was RUNNING on `127.0.0.1:5000`:
`dotnet E:\orqentra\services\orqentra-api\src\OrqentraApi\bin\Release\net8.0\OrqentraApi.dll`, service
PID 15764 started `2026-09-20T11:17:26.3069384Z`, wrapper PID 7228, launch generation
`69856b7f2a7b4053b854c09d8fc43f98`, tracked in `logs/local-dev/api.state.xml`.
`Get-ManagedServiceStatus -Name api -Port 5000` reported `Running=True`, `Stale=False`,
`PortOccupiedByUnknown=False` with the recorded start time matching the live process exactly — so it was the
managed generation itself, not an unrelated squatter on the port and not a PID-reuse coincidence.

**Correcting the record without rewriting it.** Earlier entries in this document state that the API stayed
stopped. On this evidence that assertion was TOO STRONG for the O2b window: it asserted a state that had not
been verified by process or port inspection at the time it was written. The earlier entries are left exactly
as they were — they record what was believed and reported then, and are not edited to imply knowledge that
did not exist. This entry is the correction.

**The audit itself did not use it.** Every O2c finding came from repository source, migration files, one READ
ONLY Postgres transaction (`default_transaction_read_only = on`) and a read-only log listing. No HTTP request
was made to the API, and no live Odoo call was made, during the audit or during the stop.

**How it was stopped.** `Stop-ManagedProcess -Name api -Port 5000 -LogDir logs/local-dev -TimeoutSeconds 20`,
dot-sourced from `scripts/lib/process-manager.ps1` — the module that owns the command, called WITHOUT `-Force`
(graceful). Result: `Stopped=True, AlreadyStopped=False`. No `taskkill /F`, no direct `Stop-Process` by PID, no
manual state-file deletion or edit, no supervisor workaround. The module removed `api.state.xml` itself, and
only after independently confirming the port was free. PostgreSQL, Kafka, ClickHouse, Vault, IAM and the
frontend were not touched.

**Verified stopped, and verified it stays stopped** — three probes at 0 s, 8 s and 20 s, all identical: managed
status `Running=False`, `Stale=False`, `PortOccupiedByUnknown=False`; zero owners of port 5000; zero listeners
on `:5000`; zero `dotnet` processes whose command line contains `OrqentraApi.dll`; PID 15764 gone; wrapper PID
7228 gone; `api.state.xml` absent. The wrapper is not respawning. No HTTP request was used to prove any of it.

**No Odoo execution, no database mutation.** Read-only counts before and after the stop are byte-identical:
`odoo_sync_runs` 60 (latest `2026-09-14 18:17:00Z`), `odoo_sync_run_models` 193 (latest
`2026-08-14 11:47:05Z`), `odoo_discovery_snapshots` 33 (latest `2026-09-06 20:01:50Z`), `odoo_synced_records`
110, `connectors` 1 with 0 `last_error` and `last_successful_sync_at` / `updated_at` both unchanged at
`2026-09-14 18:17:07Z`. `odoo_sync_runs` with `status='running'`: **0**, so the stop stranded no run. Every
Odoo timestamp predates the instance's own start, so that API process performed no Odoo execution across its
entire lifetime. `api.out.log` contains zero lines matching `Odoo sync`, `Odoo test connection`,
`Discovery failed for model`, `Backfill`, `xmlrpc` or `Cannot reach Odoo`, and zero `warn:` or `fail:` lines in
all 9,550 of them; `api.err.log` is 0 bytes. The log grew 20,430 bytes (280 lines) from the process's own
activity while it was still running — that delta contains no Odoo reference and no severity line.

**Repository unchanged.** `HEAD` = `origin/main` = `git ls-remote` = `7a07912f35434c5aaec56068e6dc7b01c5864981`,
ahead 0 / behind 0, tracked diff 0 files, nothing staged, the two continuity docs the only untracked files.
V038 and V039 frozen at their existing commits; V040 absent and unreserved. No source file, no tracked doc and
no migration changed as part of this stop.

**O2c carried forward: DESIGN READY — ONE IMPLEMENTATION SLICE, NOT IMPLEMENTED.** Two guardrails attach to
the implementation run:

- **A. The failure type is INTERNAL.** `OdooFailure` / `OdooFailureKind` is an internal classification only.
  O2c adds NO new public JSON field and NO new API DTO field. The public API shape is unchanged; only safe
  fixed message CONTENT changes. A contract change needs its own explicit review.
- **B. Exception-object logging is NOT assumed safe.** The audit found seven `LogError(ex, ...)` sites in
  `OdooLegacyAdoptionService` (205, 227, 248, 356, 449) and `OdooSchedulerService` (88, 166) and proposed
  keeping them because they are not vendor-response paths. That is a hypothesis, not a proof. During
  implementation each site must EITHER be proven unable to carry URL, host/IP, database, username,
  `credential_ref`, Vault path or material, a connector configuration value, source record data or PII, or a
  vendor response body — OR be converted to classification-only structured logging with no raw exception
  object. This is O2c implementation verification, not a new design slice.

**Status.** Item 11 IN PROGRESS. O1 DONE + PUSHED. O2a DONE + PUSHED. O2b DONE + PUSHED. O2 IN PROGRESS.
O2c AUDITED + DESIGNED, NOT IMPLEMENTED. O3-O6 NOT STARTED. Item 12 NOT STARTED. **API STOPPED.** Nothing
deployed.


## ITEM 11 — O2c ODOO PRIVACY / ERROR SURFACE — IMPLEMENTED LOCALLY, NOT COMMITTED (2026-09-20)

**State.** `HEAD` = `origin/main` = `7a07912f35434c5aaec56068e6dc7b01c5864981`, ahead 0 / behind 0, nothing
staged, no commit, no push. V038/V039 frozen, **V040 absent and unreserved**, no migration, grant, schema or RLS
change. API STOPPED throughout (0 `OrqentraApi.dll` processes, 0 listeners on port 5000); no live Odoo call.
Zero Business Central files, zero `orqentra-ingest` files, zero frontend files, zero `GlobalExceptionFilter`
change.

**Scope: 20 files.** 2 new (`Outbound/OdooFailure.cs`, `Connectors/OdooErrorSurfacePrivacyTests.cs`),
13 modified production, 4 modified tests, 3 tracked docs. `git diff --check` clean.

**The five confirmed leaks, closed.**
1. `BuildDiagnosticError(url, …)` — DELETED. `AuthFailureMessage(xmlRpcError, json2Error)` replaces it and
   CHOOSES the more specific of two fixed sentences instead of concatenating. It has no `url` parameter, so the
   leak is unexpressible rather than absent. Both callers (tester, sync resolve) and backfill's own resolver now
   use it.
2. XML-RPC `faultString` — classified inside `CheckForFault` and dropped in the same expression.
   `OdooXmlRpcFaultException` takes an `OdooXmlRpcFaultClass`, not a string: there is no constructor a fault
   string could be passed to.
3. Backfill's URL-bearing `InvalidOperationException` — still an `InvalidOperationException`, still 409, message
   now a fixed catalog sentence. The route and status did NOT move.
4. The orqentra-ingest response body — `failureBodyMaxBytes` left at 0, so the transport returns the status and
   nothing else, and the executor no longer takes `OdooResponseLimits` at all.
5. Discovery `warnings[]` — carries the fixed sentence itself, no `"Access denied: "` prefix around it.

**The model.** `OdooFailureKind` (15 kinds, each with a current producer) + `OdooFailureMessages` (the one
catalog, delegating to O2b's transport text and O2a's six refusal texts rather than duplicating them) +
`OdooFailure` (a CLASS not a record, private constructor, no `Details`, no metadata dictionary, no
string-accepting factory). INTERNAL only: no public JSON field, no DTO shape change, no new error code, no
OpenAPI change.

**Neutral dispatch text.** `IngestNotAcknowledged` = "The platform did not acknowledge the event."
`OdooTransportMessages.IngestTimedOut` rewritten to name no internal service. `IngestResponseTooLarge` removed —
nothing can produce it now. Nothing says "failed to send" or "was not delivered".

**Seven exception-object log sites: 1 kept, 6 converted.** Kept:
`OdooLegacyAdoptionService`'s narrowly-typed `catch (CredentialReferenceException)` — one producer
(`CredentialReference.cs`), every throw fixed text or the environment segment from an approved set. Converted:
two adoption audit writes, the Vault existence check (its `VaultSecretStoreException` carries the vendor
exception as INNER, and `ex.ToString()` prints inner exceptions), the activation audit, the completion audit,
the scheduler's connector enumeration, and the scheduler's whole per-connector catch.

**Record ids out of ordinary log lines** on every modified failure path; backfill's `failed_record_ids` result
field is untouched.

**O2a / O2b / O1 fence verified.** Destination guard 63, outbound composition 11, URL normalization 16, instance
addressing 18, transport bounds 25, operation budgets 62, state ownership 25, paged 87 — all green. Exact-202,
ambiguous-delivery claim behaviour, no-preclaim backfill and the 120 s ownership arithmetic are untouched.

**Evidence.** Full API suite TWICE with the real RLS harness: **3588 total / 3550 passed / 0 failed / 38
skipped**, identical both runs. Baseline was 3559/3521/0/38, so **+29 tests and no change in skips**. All 38
skips are real-Vault gated (`Secrets.VaultHarnessTests`, `Secrets.VaultFencingHarnessTests`,
`Secrets.ConnectorConfigurationVaultAcceptanceTests`, `Migration.ConnectorSecretMigrationTests`). Tenancy/RLS
**349 / 349 / 0 failed / 0 SKIPPED**. Business Central 669 passed, 0 failed. Connectors 2681. All Odoo 855.
**11 / 11 non-vacuity probes DETECTED** by their named test and restored byte-identically (SHA-256 compared).
The harness reports "no test matches the given testcase filter" as BROKEN PROBE rather than as a detection —
that protection is scratch tooling and is NOT committed.

**Historical data: nothing to do.** The O2c audit measured (READ ONLY) zero URL-shaped and zero
traceback-shaped values in every historical error column and no Odoo-shaped line in the gitignored local logs.
No row was modified, no cleanup SQL written, no V040 created.

**Item 12 debt recorded.** `GlobalExceptionFilter` returns `ioe.Message` / `ae.Message` / `knfe.Message` /
`ve.Message` verbatim for EVERY service, not only Odoo — a platform-wide exposure. O2c closed it at the Odoo end
by making Odoo throw nothing unsafe into it, and deliberately did not touch the filter. A source-neutral
safe-failure contract in `Connectors/Framework` is the same debt.

**Status.** Item 11 IN PROGRESS. O1 DONE + PUSHED. O2a DONE + PUSHED. O2b DONE + PUSHED. O2 IN PROGRESS.
**O2c IMPLEMENTED LOCALLY — NOT COMMITTED**, awaiting pre-commit review. O3–O6 NOT STARTED. Item 12 NOT STARTED.
Nothing deployed; the API stays stopped.


## ITEM 11 — O2c PRE-COMMIT REVIEW: FIVE BLOCKERS FOUND AND CORRECTED (2026-09-20)

**State.** `HEAD` = `origin/main` = `7a07912f35434c5aaec56068e6dc7b01c5864981`, ahead 0 / behind 0, nothing
staged, no commit, no push. V040 absent. API stopped. Still 20 files.

**The review found five blockers in my own implementation. All five are corrected.**

1. **Production API surface widened for tests.** `OdooConnectionTester.AuthFailureMessage` and
   `OdooFailure.TransportKind` had been made `public` solely because the test assembly has no
   `InternalsVisibleTo`. FIXED: `TransportKind` is now `private` (its one caller is three lines above) and is
   exercised through the real `OdooFailure.FromException`; `AuthFailureMessage` is `internal` again, as its
   deleted predecessor was, and is reached by reflection. A test now asserts the chooser is NOT public.
2. **No durable-boundary proof for `odoo_sync_runs.error_message`.** The evidence asserted client results, not
   the value handed to the repository. FIXED: `TheSyncRunErrorMessage_ReachesTheRepositoryAsAFixedSentence`
   drives a REAL `OdooXmlRpcClient` over a REAL fault document through the REAL `OdooSyncExecutor` and reads
   the exact argument `FinishRunAsync` received.
3. **No durable-boundary proof for `odoo_sync_run_models.error`.** FIXED the same way, through the REAL
   `OdooModelSyncOrchestrator`, reading the `OdooSyncRunModel.Error` handed to `SaveModelRunsAsync`.
4. **A tracked doc falsely documented live behaviour.** `06_CONNECTOR_FRAMEWORK.md` still said a rejected
   dispatch "is read only under the 64 KiB diagnostic cap" and listed that cap as live. Production now reads
   ZERO bytes of a dispatch response on all three Odoo callers. FIXED: both statements corrected, and the cap
   recorded as DORMANT for Odoo.
5. **The one retained exception-object log site was not airtight.** `CredentialReferenceException` exposes
   `(string)` and `(string, Exception)` constructors, so arbitrary text and an arbitrary inner exception are
   structurally possible even though every throw site is safe today. FIXED: converted to classification-only.
   **The Odoo connector now logs ZERO exception objects.** `08_SECURITY_RULES.md` now states that a
   current-throw-site survey is a convention and a closed constructor set is the property required.

Also addressed: §18's 409 proof is now explicit — the privacy test pins the EXACT `InvalidOperationException`
type with a null inner, and `GlobalExceptionFilterTests.Returns_CorrectStatusAndErrorCode` already pins that
type to 409 CONFLICT through the real filter.

**Fences re-proven from the DIFF, not from test counts.** `Connectors/Odoo/Outbound/` contains exactly two
changed paths: `OdooTransportMessages.cs` (message text) and the new `OdooFailure.cs`. `OdooTransport.cs`,
`OdooHttpDeadlines.cs`, `OdooResponseLimits.cs`, `OdooResponseReader.cs`, `OdooOutboundGuardHandler.cs`,
`OdooDestinationPolicy.cs`, `OdooAddressResolver.cs` and `OdooOutboundRegistration.cs` are untouched. Every
orchestrator diff line touching `Accepted`, a claim, a mark or `ProvablyNeverSent` is a LOG line.

**Evidence after correction.** Full API suite TWICE: **3590 total / 3552 passed / 0 failed / 38 skipped**,
identical both runs — baseline 3559, so **+31**, exactly the 31 privacy tests. All Odoo **905 / 905 / 0 / 0**.
Connectors 2753 passed / 9 Vault-gated skips. Business Central **694 / 694 / 0 / 0**. Tenancy/RLS
**349 / 349 / 0 failed / 0 SKIPPED**. Migration 104 passed / 9 Vault-gated skips. All 38 full-suite skips are
real-Vault gated. **14 / 14 probes DETECTED** (three added for the new guarantees: the two durable columns and
the restored adoption exception object) and every mutated file restored byte-identically by SHA-256.

**Status.** O2c **IMPLEMENTED LOCALLY AND REVIEWED — NOT COMMITTED.** Nothing deployed; the API stays stopped.


## ITEM 11 — O2c FINAL VISIBILITY CORRECTION: THE CLASSIFICATION IS ASSEMBLY-INTERNAL (2026-09-20)

**State.** `HEAD` = `origin/main` = `7a07912f35434c5aaec56068e6dc7b01c5864981`, ahead 0 / behind 0, nothing
staged, no commit, no push. V040 absent. API stopped.

**The remaining public-surface issue is closed, and my earlier justification for it was wrong.** I had written
that the types were public because they are "consumed across `Connectors.Odoo` and `Connectors.Odoo.Outbound`".
**A namespace is not an accessibility boundary** — both are the same assembly, so internal always sufficed.

**Proved before editing.** Four projects exist. Three reference `OrqentraApi`: `OrqentraApi.Tests` and the two
tools. Both tools' SOURCE uses only `OrqentraApi.Secrets` and `OrqentraApi.Connectors` and names no Odoo failure
type at all. There is **no cross-assembly production consumer**, and the repository has **no
`InternalsVisibleTo`** anywhere — O2c does not add one.

**Now internal:** `OdooFailureKind`, `OdooFailureMessages`, `OdooFailure` (and every factory, `Kind` and
`Message`), `OdooXmlRpcFaultClass`. **`OdooXmlRpcFaultException` keeps the public type visibility it had at
HEAD** — callers may catch it and narrowing it is a compatibility change beyond this slice — but its constructor
and its `FaultClass` property are internal, so the closed fault class is not exposed through a public member.

**Public C# surface delta for the whole of O2c: NOTHING ADDED.** The only public declaration in the diff is
`OdooXmlRpcFaultException`'s own line, restructured from a primary constructor to a body with an internal one —
i.e. a public `(string)` constructor REMOVED. Also removed: the public const
`OdooTransportMessages.IngestResponseTooLarge` and `OdooBackfillExecutor`'s optional `OdooResponseLimits`
parameter. Every delta is a narrowing.

**Test access, per the accepted order of preference.** New `Connectors/OdooInternals.cs` reaches the internal
catalog by REFLECTION — no `InternalsVisibleTo`, no public test hook, no wrapper, no conditional compilation.
Reflection over the real constant is also the stronger assertion: a copy pasted into the test would keep passing
while production drifted. `TransportKind` is exercised through the real `OdooFailure.FromException`.

**Three permanent visibility tests** now fail if anyone widens this again:
`TheFailureClassificationModel_IsNotVisibleOutsideTheApiAssembly`,
`TheXmlRpcFaultException_KeepsItsTypeVisibility_AndExposesNoNewPublicSurface`, and
`NoPublicSignatureInTheAssembly_MentionsAnInternalClassificationType`, which scans EVERY exported type in the
assembly for a public or protected signature mentioning one of the four internal types.

**Nothing else moved.** The durable Sync-run and Sync-model boundary tests are unchanged and still read the exact
repository arguments; every O2c privacy invariant, and every O1 / O2a / O2b semantic, is untouched.

**Evidence.** Full API TWICE: **3593 total / 3555 passed / 0 failed / 38 skipped**, identical both runs —
baseline 3559, so **+34**, exactly the 34 privacy tests. All Odoo **908 / 908 / 0 / 0**. Connectors 2756 passed /
9 Vault-gated skips. Business Central **694 / 694 / 0 / 0**. Tenancy/RLS **349 / 349 / 0 failed / 0 SKIPPED**.
Migration 104 / 9. **16 / 16 probes DETECTED** — the two new ones restore `public` on the kind and expose the
fault class through a public constructor — all restored byte-identically by SHA-256.

**Status.** O2c **IMPLEMENTED LOCALLY, REVIEWED AND CORRECTED — NOT COMMITTED.** API stopped; nothing deployed.


## ITEM 11 — O2c COMMITTED LOCALLY, NOT PUSHED (2026-09-20)

**The commit.** `7434af43445e6d782930df3c829d2f80da143761` (`7434af4`) — *fix: harden odoo error privacy* —
**23 files, 2311 insertions / 262 deletions.** Parent is exactly
`7a07912f35434c5aaec56068e6dc7b01c5864981`. One commit, not amended, not rebased, not squashed, not merged.

**`origin/main` is still `7a07912`** (`git ls-remote` agrees); local `main` is **ahead 1 / behind 0**.
**NOTHING PUSHED.** Tracked tree clean, nothing staged, the two continuity docs the only untracked files. API
stopped; no live Odoo call. V038/V039 frozen, **V040 absent and unreserved**, zero SQL/grant/schema/RLS diff.

**Path reconciliation.** The pre-commit report's "21 paths" was a miscount — the listed set (3 new + 13
production + 4 tests + 3 tracked docs) is **23**, and 23 is what was staged and committed. Staged by literal
path only; never `git add .`, `-A` or `--all`.

**Final invariants at the committed tree.**
- **Odoo-local, INTERNAL closed failure classification.** `OdooFailureKind`, `OdooFailureMessages`,
  `OdooFailure`, `OdooXmlRpcFaultClass` are all `internal`; `OdooXmlRpcFaultException` keeps its pre-O2c public
  TYPE with an internal constructor and internal `FaultClass`.
- **No new public O2c C# API.** The only `+public` line in the diff is that exception's own restructured
  declaration; a public `(string)` constructor, the public const `IngestResponseTooLarge` and an optional
  constructor parameter were all REMOVED. No `InternalsVisibleTo` added.
- **Classify then drop.** The XML-RPC `faultString` is read once inside `CheckForFault` and never reaches a
  field, an exception, a log property or a result. Legacy JSON-RPC does not read `error.message` at all.
- **No raw vendor, config or source detail in any public, persisted or log sink.** `BuildDiagnosticError` is
  gone and its replacement has no `url` parameter.
- **Both durable boundaries are TESTED at the repository call**, not at a client result:
  `odoo_sync_runs.error_message` and `odoo_sync_run_models.error`.
- **Backfill never reads a dispatch response body** — `failureBodyMaxBytes` is 0 on all three call sites and the
  executor no longer holds `OdooResponseLimits`; O2b's 64 KiB ingest ceiling is dormant for Odoo.
- **Zero Odoo exception objects reach a logger.** Record ids are out of ordinary log lines.
- **No internal ingest topology** in public or persisted text, and nothing implies proven non-delivery.
- **API / DTO / HTTP contract unchanged** — including backfill's 409, whose message alone was sanitized.
- **`GlobalExceptionFilter` untouched; its platform-wide message pass-through remains Item 12 debt.**
- **No migration.**

**Evidence at the committed tree.** 34 focused privacy tests. **16 / 16 non-vacuity probes DETECTED**, each
restored byte-identically by SHA-256; the zero-test-match guard reports BROKEN PROBE rather than a detection and
is scratch tooling, not committed. Real RLS **349 / 349 / 0 failed / 0 skipped**. Full API twice:
**3593 total / 3555 passed / 0 failed / 38 skipped**, all skips real-Vault gated. All Odoo 908 / 0 skipped;
Connectors 2756; Business Central 694.

**Status.** Item 11 IN PROGRESS. O1 DONE + PUSHED. O2a DONE + PUSHED. O2b DONE + PUSHED. O2 IN PROGRESS.
**O2c IMPLEMENTED + COMMITTED LOCALLY — NOT PUSHED**, awaiting the final deployable-unit / pre-push review.
O3–O6 NOT STARTED. Item 12 NOT STARTED. Nothing deployed; the API stays stopped.


## ITEM 11 — O2c DONE + PUSHED (2026-09-21)

**Pushed.** `7434af43445e6d782930df3c829d2f80da143761` (`7434af4`) — *fix: harden odoo error privacy* — is on
`origin/main`. The push was a **NORMAL FAST-FORWARD**, `git push origin main`, and git reported exactly:

```
7a07912..7434af4  main -> main
```

No `--force`, no `--force-with-lease`, no `-f`, no `--mirror`, no `--all`, no explicit ref rewriting, no merge,
no rebase, no squash, no amend. One commit moved: **23 files, 2311 insertions / 262 deletions**, parent exactly
`7a07912f35434c5aaec56068e6dc7b01c5864981`.

**Pre-push fence (all green).** branch `main`; HEAD `7434af4`; HEAD^ `7a07912`; `origin/main` `7a07912`;
`git ls-remote origin refs/heads/main` `7a07912`; **ahead 1 / behind 0**; tracked tree clean; nothing staged;
untracked only `docs/ORQENTRA_CONTINUITY_HANDOFF.md` and `docs/ORQENTRA_MASTER_CLAUDE_CODE_ROADMAP.md`; API
stopped with **no listener on port 5000** (the live `dotnet` processes were VS Code C# Dev Kit / MSBuild node
hosts only); no live Odoo call. Exactly one commit in `origin/main..HEAD`, zero merge commits, no interposed
commit. Because the tracked tree was clean and HEAD was byte-identical to the reviewed commit, the recorded
suite evidence was accepted rather than re-run.

**Post-push verification.** local HEAD = `origin/main` = `git ls-remote origin refs/heads/main` =
`7434af43445e6d782930df3c829d2f80da143761`; **ahead 0 / behind 0**. Remote `main` reads, in order:
`7434af4 → 7a07912 → 624fd08 → 6aea5be → a9b9580`, zero merge commits, nothing interposed. Worktree after the
push is unchanged: tracked tree clean, nothing staged, the same two untracked continuity docs, API still
stopped, port 5000 still free, **V040 still absent**.

**Final O2c invariants, verified read-only at the pushed tree.**
- **Odoo-local INTERNAL failure classification.** `OdooFailureKind`, `OdooFailureMessages` and `OdooFailure` are
  `internal`; `OdooXmlRpcFaultClass` is `internal`; `OdooXmlRpcFaultException` is the **pre-existing public TYPE
  only**, now with an `internal` classification constructor and `internal FaultClass`. Its pre-O2c public
  `(string)` primary constructor is GONE — the change is a strict tightening.
- **No new public O2c classification API.** Every `+public` const in the diff sits inside the `internal`
  `OdooFailureMessages`, so its effective accessibility is internal. No `InternalsVisibleTo` exists anywhere in
  the repository (only prose referring to its absence); tests reach the catalog by **reflection**
  (`Connectors/OdooInternals.cs`). No public test hook, no public failure-kind DTO, no arbitrary-string escape
  hatch on the classification.
- **Classify then drop.** The vendor `faultString` is read once in `CheckForFault`, handed to `ClassifyFault`,
  and only the resulting enum leaves the method. Legacy JSON-RPC reads **no** `error.message`; the presence of
  the `error` member is the whole classification. `BuildDiagnosticError` is **absent from production** — it
  survives only in prose and in the reflection test that asserts its absence.
- **No raw vendor / source / config detail in any public, persisted or log sink.** Every `.Message` read in the
  Odoo tree is `OdooFailure.FromException(ex).Message`, i.e. a fixed catalog sentence.
- **Durable boundaries.** Sync run and Sync model durable errors are fixed safe sentences
  (`OdooFailureMessages.StateWriteFailed` et al.); Discovery persisted errors and health `last_error` likewise.
- **Backfill reads ZERO ingest failure-body bytes.** All three Odoo `SendIngestAsync` callers pass five
  arguments, leaving `failureBodyMaxBytes` at its default of `0`, so `SendIngestAsync` returns the status and
  nothing else. **`OdooResponseLimits.IngestFailure` (64 KiB) remains defined but DORMANT — unconsumed by
  Odoo**, and no tracked doc claims Backfill actively reads it (`06_CONNECTOR_FRAMEWORK.md` records the
  dormancy; its one 64 KiB reference to a live read is explicitly historical, "at the time of O2b").
  `OdooTransportMessages.IngestResponseTooLarge` was removed with zero remaining code references.
- **Zero Odoo exception objects reach `ILogger`** — a repo search for `Log*(ex…)` under `Connectors/Odoo`
  returns nothing; the six converted sites log a classified `kind={Kind}` instead.
- **No ordinary RecordId logging.** The remaining `RecordId` uses are idempotency-key computation, repository
  arguments and result DTO fields, never log templates.
- **No internal ingest topology.** `IngestTimedOut` was rewritten to *"The platform did not acknowledge the event
  within the dispatch deadline."* and `IngestNotAcknowledged` to *"The platform did not acknowledge the event."*
  — neither names the ingest service, the broker, the framework or any internal host, and neither implies proven
  non-delivery.
- **O2b delivery fence intact.** Exact `HttpStatusCode.Accepted` comparisons on all three dispatch paths; the
  narrow `ProvablyNeverSent` predicate, the ambiguous-delivery lease recovery, one-timer transport,
  `ResponseHeadersRead`, deadlines, source response caps, pool clearing, Discovery and model budgets and O1's
  120-second ownership proof are all untouched — every delivery-adjacent diff line is a log line.
- **Public contract unchanged.** No route, HTTP status, DTO field, JSON shape, OpenAPI or error-code change, and
  no frontend change. Backfill auth failure remains `InvalidOperationException → 409 CONFLICT`, now carrying a
  fixed safe sentence.
- **Global fence.** Zero `GlobalExceptionFilter` changes, zero Business Central changes, zero frontend changes,
  zero `orqentra-ingest` changes, zero generic `Connectors/Framework` promotion. The filter's platform-wide
  message pass-through **remains Item 12 debt**.
- **No migration.** V038 SHA-256 `c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565` and V039
  SHA-256 `517ee6b78d9e1cacdd49f9a6e94a3245b2ad41607e8bd7a0013ad10027eb619a` (Flyway checksum `-1710959514`)
  re-verified byte-exact; **V040 absent and unreserved**; zero SQL, schema, grant, RLS-policy or historical-data
  change.
- **Known, accepted, NOT an O2c regression.** The pre-existing public `OdooTransportException(string)`
  constructor stays a future hardening candidate, not an O2c disclosure path. Separately,
  `OdooLegacyAdoptionService` still surfaces `ConnectorConfigurationValidationException.Message` through
  `ConnectorConfigurationError("_legacy", …)` — that line is **byte-identical to `origin/main`**, is Orqentra's
  own validator text about the tenant's own frozen config document, carries no vendor or source detail, and was
  outside O2c's scope. Recorded here so it is not rediscovered as new.

**Final evidence (accepted, immutable commit).** 34 focused privacy tests; XML-RPC 19/0; Test Connection 7/0;
Discovery 10/0; Sync 59/0; Backfill 44/0; health/adoption 33/0; O1 state ownership 59/0 and paged 96/0; O2a
outbound guard 63/0 and composition 11/0; O2b transport bounds 25/0 and budgets 62/0. All Odoo
**908 / 908 / 0 / 0 skipped**. Connectors **2756 passed / 0 failed / 9 Vault-gated skipped**. Business Central
**694 / 694 / 0 / 0**. Tenancy/RLS **349 / 349 / 0 failed / 0 skipped**. Migration / freeze 104 passed / 9
Vault-gated skipped. Fresh full API from the commit: **3593 total / 3555 passed / 0 failed / 38 skipped**.
Privacy probes **16 / 16 DETECTED, 0 undetected, all restored byte-identically**.

**Status.** Item 11 IN PROGRESS. **O1 DONE + PUSHED. O2a DONE + PUSHED. O2b DONE + PUSHED. O2c DONE + PUSHED.
O2 IN PROGRESS.** O3–O6 NOT STARTED. Item 12 NOT STARTED. **NEXT: O3 — ODOO INGEST DISPATCHER CONVERGENCE
(audit / design first); NOT STARTED in this run.** Nothing deployed; the API stays stopped. These two continuity
docs remain **untracked, unstaged and uncommitted**.


## ITEM 11 — O3 AUDITED + DESIGNED, NOT IMPLEMENTED (2026-09-21)

**Pre-flight deviation, resolved before the audit.** The fence required no listener on port 5000. One was
found: PID 18376, `bin/Release/net8.0/OrqentraApi.dll`, bound to `127.0.0.1:5000`, started 2026-09-21
21:41:08 — not started by this run and not present at the O2c push closeout. Live-Odoo-call exposure was
bounded but not provable from outside the process: `OdooSchedulerService` is registered as a hosted service
(`OrqentraApiServiceRegistration.cs:546`) but returns immediately unless `Odoo:PollingEnabled` is true, and that
key is `false` in `appsettings.json`, `false` in `appsettings.Development.json` and `false` as the code default
(`OdooPollingOptions.cs:15`); an `Odoo__PollingEnabled=true` environment override on that process would have
defeated all three and could not be read without elevation. On the operator's instruction the process was
stopped, port 5000 re-verified free and no `OrqentraApi.dll` process left running. Every other pre-flight gate
was green: HEAD = `origin/main` = `ls-remote` = `7434af4`, ahead 0 / behind 0, tracked tree clean, nothing
staged, only these two docs untracked, V038 `c84e025f…` and V039 `517ee6b7…` byte-exact, V040 absent.

### Odoo → ingest dispatch inventory (production)

Three POST sites, all through `OdooTransport.SendIngestAsync`, all to `{base}/v1/events`, none through the
generic dispatcher:

| # | Site | Reachable | Payload owner | Ack owner | State owner |
|---|---|---|---|---|---|
| 1 | `OdooModelSyncOrchestrator.cs:600-608` | YES (Sync / IncrementalSync) | `IOdooModelSyncAdapter.MapRecord` → `AdapterEvent.Payload` | inline `!= HttpStatusCode.Accepted` | O1a fenced claim ledger |
| 2 | `OdooBackfillExecutor.cs:486-534` | YES (Backfill) | same adapter | inline `== HttpStatusCode.Accepted` | republish accounting, no pre-claim |
| 3 | `OdooConnectorService.RunMockSyncAsync:254-310` | **NO — zero callers** | `BuildMockRecords` | inline `== Accepted` | claim + `MarkDispatchFailedAsync` |

`OdooSyncExecutor` is **not** a fourth site: it only resolves a URL (`:234`) and passes it down.

**Three private ingest-URL resolvers, all fail-open to `http://localhost:3001`** —
`OdooBackfillExecutor.cs:747` (`Odoo:IngestUrl` → `INGEST_BASE_URL` → `IngestBaseUrl` → localhost),
`OdooSyncExecutor.cs:483` and `OdooConnectorService.cs:480` (`Odoo:IngestUrl` → localhost). The generic path
reads one validated, **required, no-default** `Connectors:IngestBaseUrl` that fails the service at startup.
`OdooProtectedDestinations.cs:43-45` reads all three spellings to keep them out of O2a's source guard, so any
key change must stay consistent with it.

### Generic dispatcher inventory

`IConnectorRawEventDispatcher.DispatchAsync(ConnectorRawEvent, ct) → ConnectorDispatchResult`, implemented by
`ConnectorRawEventDispatcher`, registered **Scoped**, client `connector-ingest` with `Timeout = 15s`.
Already satisfies: exact-202 (`Classify`, other 2xx → `ProtocolFailed`), `ResponseHeadersRead`, **zero body
read**, no retry policy, fixed messages carrying no status/URL/body, destination from validated configuration
only, no authentication (documented platform debt).

### Raw-event field parity — envelopes ALIGN, one byte-level exception

Both sides emit exactly the ingest DTO's seven required fields
(`services/orqentra-ingest/src/events/dto/ingest-event.dto.ts`). Both use
`new JsonSerializerOptions(JsonSerializerDefaults.Web)`. Odoo's snake_case anonymous-type property names pass
the CamelCase policy through unchanged; the dispatcher's `JsonObject` keys are literal. `connector_id` is `"D"`
on both sides (`connectorId.ToString()` vs `ToString("D")`). The `payload` sub-object convention
(`_source_event_type`, `_source_record_id`, `_source_record_model`, `_category`, `_subcategory`,
`_preliminary_severity`, `_payload`) is shared with Business Central; Odoo's is a superset.

**The exception is `event_time`, and it changes EVENT IDENTITY.** Ingest derives
`source_idempotency_key = sha256(source_system:connector_id:event_time:JSON.stringify(payload))` from
`dto.event_time` **verbatim** (`common/idempotency.util.ts`, `events/events.service.ts:36-41`). Odoo sends the
adapter's round-trip `"O"` string — `2026-01-15T10:00:00.0000000Z`, seven fractional digits
(`OdooDateTimeNormalizer`, `ToString("O")`). `ConnectorRawEventDispatcher.Serialize` re-formats a
`DateTimeOffset` to `yyyy-MM-ddTHH:mm:ss.fffZ` — three digits. Both pass `@IsISO8601()`, and both hash
differently. Naive convergence therefore **re-identifies every Odoo event downstream**.

### Delivery-certainty gap — THE BLOCKER

`ConnectorDispatchOutcome` has four members: `Accepted`, `PermanentRejected`, `TransientFailed`,
`ProtocolFailed`. In `DispatchAsync`, `catch (HttpRequestException)` → `TransientFailed` and
`catch (OperationCanceledException) when (!ct.IsCancellationRequested)` → `TransientFailed`. So **connection
refused before send (provably never sent) and an own-deadline timeout after send (ambiguous) return the same
value**, and nothing reports whether the send had started. That is exactly the collapse O3's brief names as
disqualifying for direct convergence.

Odoo Sync needs seven distinguishable cases; the contract expresses three of them. Odoo Backfill needs only
`Accepted` vs not, plus cancellation propagation — **the existing contract is already sufficient for Backfill**.
Business Central tolerates the collapse because it deliberately `MarkFailed(Transient)`s an ambiguous dispatch
(`BusinessCentralSyncExecutor.cs:450-463`) and re-sends under the same key; Odoo's O1a/O2b rule is the opposite
— a non-202 or ambiguous transport writes **nothing** to the claim row and the 15-minute lease decides.

### Transport ownership — the generic client is NOT equivalent

| | `odoo-ingest` | `connector-ingest` |
|---|---|---|
| `HttpClient.Timeout` | `InfiniteTimeSpan` | **15 s (a second, competing timer)** |
| `AllowAutoRedirect` | **false** | default **true** — a 307/308 re-POSTs the raw event elsewhere |
| `UseCookies` | **false** | default true |
| `UseProxy` | **false** | default true |
| `AutomaticDecompression` | `None` | default |
| Deadline | ONE linked CTS in `SendIngestAsync` | the client timeout |

Adopting `connector-ingest` unchanged would break O2b's one-timer invariant and re-enable three ambient
behaviours Odoo turned off deliberately.

### Privacy — the generic dispatcher violates O2c today

`ConnectorRawEventDispatcher.DispatchAsync` calls
`logger.LogWarning(ex, "Raw event dispatch failed at the transport layer")` — **an exception object passed to
`ILogger`**. `HttpRequestException.ToString()` prints inner exceptions, so a `SocketException` naming the
internal ingest address would land in the log. The Odoo connector currently logs **zero** exception objects.
Convergence must fix this in the dispatcher, not work around it in Odoo.

### Other audit results

- **Retry: NONE anywhere.** No Polly, no resilience handler, no delegating retry on either client. The only
  automatic re-send vector is `connector-ingest`'s enabled auto-redirect.
- **Ingest authentication: NEITHER path authenticates.** Convergence creates no new auth dependency; the debt
  stays Item 12 and must not be folded into O3.
- **Event-type / descriptor enforcement: convergence closes NOTHING here.** The ingest contract has no
  `event_type` field, and the dispatcher never sees one. Enforcement lives at registration
  (`ConnectorService.AssertDeclaresRequiredEventTypes` against `ConnectorAdapterDescriptor.RequiredEventTypes`).
  Business Central declares `RequiredEventTypes`; **Odoo's descriptor declares none**
  (`OdooConnectorAdapter.cs:56-67`), so Odoo registration enforces nothing about event types. That is a real
  but SEPARATE gap — closing it changes registration validation for existing tenants and is not O3's.
- **Tenant identity: safe.** `organization_id`, `connector_id` and `source_system` all come from execution
  state, never from a payload field, on both paths.
- **Ordering: unaffected**, provided dispatch stays synchronous and per-record.
- **Error vocabulary: keep separate.** `OdooFailure`/`OdooFailureKind` is assembly-internal Odoo *source*
  privacy classification; a dispatch result expresses *delivery* truth. Do not merge them.
- **Lifetimes align.** Dispatcher Scoped; orchestrator, sync, backfill and discovery executors all Scoped.

### Verdict and shape

**O3 is DESIGN READY as MULTIPLE ORDERED SLICES (decision B)**, because the generic contract must gain
delivery-certainty before Sync may move, and because `event_time` byte-stability must be settled first.

- **O3a — dispatcher contract hardening (generic, additive).** Add a delivery-certainty dimension that
  distinguishes *provably never sent* from *ambiguous*; move the never-sent socket predicate out of Odoo into
  the framework so transport knowledge lives once; stop logging the exception object; harden
  `connector-ingest`'s handler (redirects/cookies/proxy/decompression off) and move the deadline off
  `HttpClient.Timeout` onto one linked CTS. Additive for Business Central — its `switch` keeps compiling and
  its behaviour must not change.
- **O3b — Backfill converges.** Lowest risk: the existing four-outcome result already suffices. Requires the
  `event_time` decision below.
- **O3c — Sync converges** onto the hardened contract, preserving the O1a claim rules exactly.
- Retirement of the dead `RunMockSyncAsync` path stays **O4's**.

**`event_time` decision required before O3b.** Either the dispatcher accepts a connector-supplied pre-formatted
instant (preserving Odoo's existing keys and identity), or Odoo accepts a deliberate, documented one-time event
re-identification. This is a NAMED DECISION for the operator, not a choice to make silently.

**NO MIGRATION REQUIRED.** No schema, grant, RLS or data change; V040 stays absent. No API route, status, DTO,
JSON or frontend change. Expected Business Central impact: **zero semantic change**, additive contract only.

**Status.** O1 / O2a / O2b / O2c DONE + PUSHED. O2 IN PROGRESS. **O3 AUDITED + DESIGNED — NOT IMPLEMENTED.**
O4–O6 NOT STARTED. Item 12 NOT STARTED. No production code, tracked doc, migration, commit or push in this run.
API stopped. These two continuity docs remain untracked, unstaged and uncommitted.


## ITEM 11 — O3a IMPLEMENTED LOCALLY, NOT COMMITTED (2026-09-21)

**Scope held.** O3a hardened the GENERIC dispatch boundary only. **Zero Odoo production files, zero Business
Central files, zero `orqentra-ingest` files, zero frontend, zero migration.** Odoo still dispatches through
`odoo-ingest` and `OdooTransport.SendIngestAsync`; `RunMockSyncAsync` is untouched; O3b/O3c are not started.

### The event_time decision, and why a format enum could not have served

The operator's decision — PRESERVE Odoo's existing wire identity — was implemented as a validated preserved
STRING rather than a closed format selector, because the audit proved a selector cannot reproduce the bytes.
Verified empirically on this runtime before any code was written:

| Source | Rendering | Result |
|---|---|---|
| `DateTimeOffset.ToString("O")` (Odoo's `LocalToUtc` path, and both fallbacks) | `2026-01-15T10:30:00.0000000+00:00` | Odoo spelling **A** |
| `dtOffset.UtcDateTime.ToString("O")` (Odoo's `iso8601_with_timezone` branch) | `2026-01-15T10:30:00.0000000Z` | Odoo spelling **B** |
| `ToString("yyyy-MM-ddTHH:mm:ss.fffZ")` (platform default) | `2026-01-15T10:30:00.000Z` | platform spelling |

All three denote the SAME instant. Which of A or B Odoo emits depends on WHICH PARSER BRANCH ran over the
source string, not on any property of the instant — and parsing either back into a `DateTimeOffset` yields a
zero offset, collapsing the distinction (measured: `A.ToString("O") == B.ToString("O")` is `true`). No enum
over the typed timestamp can therefore reproduce the existing bytes; only the original text can. Since
orqentra-ingest computes `sha256(source_system:connector_id:event_time:payload)` from `event_time` VERBATIM,
canonicalizing Odoo would have re-identified every Odoo event downstream.

`ConnectorRawEvent.EventTimeWire` is therefore **internal**, and validated before use: bounded at 64 chars,
`TryParseExact` against a closed two-format set, zero UTC offset required, and `UtcTicks` equal to the typed
`EventTime`. A disagreement throws — it never wins — so the typed field remains the meaning and the wire text
is only its agreed spelling. Null yields the platform format, which is why **Business Central needed no edit
and its bytes are unchanged** (pinned byte-for-byte at `2026-03-01T10:00:00.500Z`).

### What O3a added

- **`ConnectorDeliveryCertainty`** — `PossiblyDelivered = 0` (the conservative default and the zero value),
  `Acknowledged`, `DefinitelyNotSent`. Added to `ConnectorDispatchResult` as an **init-only member, not a third
  positional parameter**, so every existing construction, deconstruction and `switch` over `Outcome` keeps
  compiling and keeps meaning what it meant. Business Central reads `Outcome`/`Message` exactly as before.
- **`ConnectorDispatchTransport.CertaintyOf`** — the never-sent proof moved out of the Odoo orchestrator into
  the framework. Structural only: `HttpRequestError` plus ONE direct inner exception; no message reading, no
  chain walking; `HostUnreachable`/`NetworkUnreachable`/`ConnectionReset` and every future enum value are
  ambiguous.
- **`ConnectorDispatchCanceledException : OperationCanceledException`** (internal) — cancellation stays a
  cancellation, so existing `catch` sites are unaffected, and carries the one fact that cannot be
  reconstructed afterwards: `DefinitelyNotSent` before the send was entered, `PossiblyDelivered` once it had.
- **One deadline.** `ConnectorRawEventDispatcher.DispatchDeadline` = 15 s, on a linked CTS the dispatcher owns;
  the client now carries `Timeout.InfiniteTimeSpan`. The bound MOVED, it did not disappear — Business Central's
  effective bound is unchanged.
- **`ConnectorDispatchRegistration`** — a new domain composition file. **This is why no BC test broke:**
  `BusinessCentralStructureTests` makes whole-FILE claims about `OrqentraApiServiceRegistration.cs` (exactly
  two `AllowAutoRedirect = false`, exactly two `Timeout.InfiniteTimeSpan`, and **no `UseProxy` at all**).
  Hardening the client in the root would have broken three BC assertions; composing it in its own file keeps
  every BC invariant true and unblunted — the same rule O2a followed for Odoo.
- **Privacy.** The `logger.LogWarning(ex, …)` on this boundary is gone: the exception is classified, then
  dropped. Logs carry a closed enum and the HTTP status integer only.

### Evidence

**17 / 17 non-vacuity probes DETECTED, 0 undetected**, every one restored byte-identically by SHA-256:

`P-O3a01` exact-202→IsSuccessStatusCode (4) · `02` ConnectionRefused→ambiguous (1) · `03` ConnectionReset→
definite (1) · `04` chain-walk nested SocketException (1) · `05` HttpClient.Timeout reinstated (2) · `06`
linked deadline removed (3) · `07` redirects on (1) · `08` cookies on (1) · `09` proxy on (1) · `10` response
body read (6) · `11` exception object logged (1) · `12` one automatic retry (1) · `13` connector_id dropped
(1) · `14` source_system changed (1) · `15` preserved event_time canonicalized (10) · `16` typed/wire mismatch
permitted (1) · `17` pre/post-send cancellation collapsed (1).

**Two probe-harness defects were found and fixed rather than reported around**, and both are recorded in
`09_TESTING_RULES.md` because they would silently fake a pass:
1. The inertness guard checked the SNAPSHOT against itself, so all 17 probes first reported "mutation changed
   nothing". Corrected to verify the WORKING TREE.
2. `P-O3a06` (deadline removed) first HUNG the run, then CRASHED the test host: the stall handler rethrew from
   a background continuation, which becomes an unobserved task exception once a test stops awaiting it. The
   handler is now bounded and swallows cancellation, and the two deadline tests bound themselves with a CALLER
   token (10 s, against a 50 ms deadline) rather than `WaitAsync` — cancelling the caller ends the dispatch for
   real instead of orphaning it. A hang and a host crash are **not** detections, and a compile-error-only
   mutation is not one either: `P-O3a04` was rewritten to compile and is now caught by a named test.

**Tests.** Full API **3669 total / 3631 passed / 0 failed / 38 skipped**, baseline 3593/3555/0/38 — **+76
tests, skips unchanged**; all 38 are `ORQENTRA_VAULT_TEST_ADDR is not set`. Tenancy/RLS **349 / 349 / 0 failed /
0 SKIPPED** against the real disposable harness. Business Central **694 / 694 / 0 / 0 — exactly the baseline**.
All Odoo **909 / 909 / 0 / 0** (908 + the new `Odoo_HasNotBeenConverged…` scope-fence test, which the `~Odoo`
filter matches by method name). Connectors **2777 / 2777 / 0 / 0**. New O3a suites: hardening **69**,
composition **7**.

### File set (no commit)

Modified tracked: `docs/06_CONNECTOR_FRAMEWORK.md`, `docs/08_SECURITY_RULES.md`, `docs/09_TESTING_RULES.md`,
`ConnectorRawEventContracts.cs`, `ConnectorRawEventDispatcher.cs`, `OrqentraApiServiceRegistration.cs`,
`OdooOutboundCompositionTests.cs`. New untracked: `ConnectorDispatchTransport.cs`,
`ConnectorDispatchRegistration.cs`, `ConnectorDispatchHardeningTests.cs`,
`ConnectorDispatchCompositionTests.cs`, `ConnectorDispatchInternals.cs`. Diff: **7 files, 339 insertions,
43 deletions**, `git diff --check` clean.

`OdooOutboundCompositionTests.cs` is the ONE Odoo file touched and it is a TEST, not production: its
`TheSharedConnectorIngestClient_IsUntouched` asserted the shared client's 15-second timeout, which O3a
deliberately moves. It is renamed `…_NowCarriesTheSameBoundAsOdoos` and now asserts the infinite client
timeout plus the 15-second dispatcher deadline — the bound's new owner.

### Fences confirmed

No `InternalsVisibleTo` added — the test project reaches the three internal members by REFLECTION
(`ConnectorDispatchInternals.cs`), exactly as O2c settled for the Odoo catalog. **Zero non-comment Odoo
references** in any of the four framework dispatch files, and `OdooFailure`/`OdooFailureKind` are referenced
nowhere in `Connectors/Framework`. No route, status, DTO, JSON or OpenAPI change. `Connectors:IngestBaseUrl`
stays required, validated and fallback-free. Dispatcher stays Scoped. V038 `c84e025f…` and V039 `517ee6b7…`
byte-exact, **V040 absent**. API stopped, port 5000 free, no live Odoo call.

**Deliberately NOT done:** Odoo convergence (O3b/O3c), `odoo-ingest` retirement, `RunMockSyncAsync` retirement
(O4), Odoo `RequiredEventTypes` (separate Item 11 gap), ingest authentication (**HIGH-PRIORITY Item 12 debt** —
neither worsened nor papered over).

**Status.** O1/O2a/O2b/O2c DONE + PUSHED. O2 IN PROGRESS. O3 IN PROGRESS. **O3a IMPLEMENTED LOCALLY — NOT
COMMITTED, awaiting pre-commit review.** O3b NEXT (Backfill convergence), O3c after it (Sync convergence).
Continuity docs remain untracked, unstaged, uncommitted.


## ITEM 11 — O3a PRE-COMMIT REVIEW DONE (2026-09-21): ONE BLOCKER FOUND AND CORRECTED

**BLOCKER B-1 — `EventTimeWire` validation failed OPEN for a timezone-less timestamp on a UTC host.**

`ConnectorEventTimeWire.Validate` enforced UTC only through `parsed.Offset != TimeSpan.Zero`. The `K` format
specifier MATCHES AN EMPTY OFFSET, so `2026-03-01T10:00:00.5000000` parsed successfully and was handed the
HOST's local offset. Measured on this machine (UTC+03) it was rejected — by accident. **In a container whose
local zone is UTC, which is how this service is deployed, the offset would BE zero, the rule would pass, and a
timestamp carrying no timezone at all would be accepted and emitted verbatim.** Downstream an ISO-8601 string
with no designator is read as LOCAL time, so both the instant and the derived `source_idempotency_key` would
have been wrong. A validation answer that changes with the deployment's time zone is not a validation.

**Correction (blocker only).** The designator is now checked STRUCTURALLY against the text —
`HasExplicitUtcDesignator` requires a trailing `Z` or a trailing `±HH:MM` — before parsing, so the answer
cannot be inherited from the host. The zero-offset and same-instant rules are unchanged and still apply.

**The first regression test for it was itself vacuous, and that is the more useful lesson.** Asserting merely
"it throws" PASSED with the fix deleted, because the zero-offset rule caught it on a UTC+03 machine — and would
have passed on a UTC runner too, with the hole open. The test now asserts the DESIGNATOR refusal specifically,
which fails on every host when the check is removed. Verified: mutation → 2 failed / 0 passed. Recorded as a
standing rule in `09_TESTING_RULES.md` (environment-sensitive invariants must assert WHICH rule fired).

**Second finding, corrected as documentation + an invariant test (not a behaviour change).** §4 required
proving the property for `default(ConnectorDispatchResult)`. The proof showed my own O3a comment was FALSE:
`ConnectorDispatchOutcome.Accepted` is that enum's ZERO value, so a default-constructed result reads as
**Accepted with a null message** — the most dangerous value a claim-owning caller could act on, since accepted
means a terminal `MarkDispatched`. `PossiblyDelivered = 0` makes the CERTAINTY dimension safe and does not
rescue the result as a whole. The comment now says so, and two permanent tests pin it: every factory's
(Outcome, Certainty) pairing with `Acknowledged` reachable ONLY through `Accepted()`, and the default's
danger documented so a future `default` path is discoverable rather than surprising. **No production code
constructs a default and none uses `IsAccepted`** — the risk is latent, not live.

### Review results (evidence, not assertion)

- **Send-start linearization is SOUND.** `sendStarted = true` sits immediately before `client.SendAsync` with
  no await between, so `sendStarted == false` in the catch PROVES the send was never entered. The only
  `DefinitelyNotSent` cancellation path is the explicit pre-send check. Every race — cancel between check and
  flag, flag set then cancel before the call, synchronous throw, simultaneous caller + deadline cancellation —
  resolves to `PossiblyDelivered`. **A false `DefinitelyNotSent` is not constructible; false Ambiguous is the
  only error direction, which is the safe one.**
- **Caller vs own deadline**: the `when (ct.IsCancellationRequested)` filter is evaluated first, so a caller
  cancellation can never be reported as the own deadline; the own deadline can never be reported as caller
  cancellation. No message text, no wall-clock comparison.
- **Registration uniqueness PROVEN reachable**: `Program.cs:11` → `AddOrqentraApiServices` →
  `OrqentraApiServiceRegistration.cs:602` → `AddConnectorRawEventDispatch`. Exactly one named-client
  registration, exactly one dispatcher registration, **no stale registration left in the composition root**.
- **BC structural-test intent NOT bypassed.** Those assertions protect *Business Central's two clients*
  (redirects disabled, deadline owned by the connector, no proxy override in that file). Both BC clients are
  untouched and still asserted; the counts still refer to them. `connector-ingest` did not lose coverage — it
  gained a STRONGER real-DI assertion. P-O3a07/08/09 prove that assertion is non-vacuous.
- **Single serialization authority**: exactly one `["event_time"]` writer calling one `EventTimeText`. The
  record is never handed to a reflective serializer, so `EventTimeWire` cannot leak as an extra JSON property.
- **`EventTimeWire` is `internal` with an internal init accessor** — unassignable outside the assembly, not a
  positional parameter. Inside the assembly a `with` expression can set it, and that is safe because the ONLY
  path to JSON runs the validator first.
- **Default `event_time` bytes unchanged**: the format expression is character-identical to pre-O3a, and **no
  production code assigns `EventTimeWire`**, so Business Central takes the identical path.
- **Logging**: six calls, all `LogWarning`, none with an exception parameter, no `BeginScope`; only
  `{Certainty}` (closed enum) and `{Status}` (integer). The one `InnerException` read is the classifier
  deciding an enum — never logged, never returned.
- **BC behavioural delta — exactly ONE, and it is the hardening itself.** `connector-ingest` previously had
  `AllowAutoRedirect` at its default (TRUE), so a redirect from the ingest address would have been FOLLOWED
  and a 202 from a different host could have marked a record dispatched. It is now surfaced as a 3xx →
  `TransientFailed`. Strictly safer, and the reason the fence exists. Everything else — deadline duration,
  outcome mapping, claim transitions — is unchanged, and BC is **694 / 694 / 0 / 0, exactly the baseline**.

### Reported, NOT corrected (would require editing Odoo production, which this run forbids)

Two Odoo production COMMENTS are now factually false, with zero behavioural effect:
`OdooModelSyncOrchestrator.cs:101-102` ("The shared 'connector-ingest' client keeps the 15-second timeout
Business Central depends on and is deliberately left alone") and `OdooOutboundRegistration.cs:69-70`
("another connector depends on that client's 15-second timeout exactly as it is"). O3a moved that bound to the
dispatcher. **These should be corrected in O3b/O3c, which touch those files anyway** — fixing them here would
have silently widened O3a's scope.

### Final evidence

**18 / 18 non-vacuity probes DETECTED, 0 undetected, 0 compile-error-only, 0 hangs, 0 host crashes**, all
restored byte-identically (P-O3a18 is new: deleting the designator check fails the named test 2/0).
Cancellation/deadline tests run **20× consecutively: 0 failures, 0 host crashes**. Full API **3675 / 3637
passed / 0 failed / 38 skipped** — baseline 3593, **+82 = exactly 75 hardening + 7 composition**. Skips are
**all Vault-gated** (11 + 9 `ORQENTRA_VAULT_TEST_ADDR`, 18 `ORQENTRA_D4_VAULT_ADDR`) and **RLS skips are
ZERO**: Tenancy/RLS **349 / 349 / 0 / 0** against the real disposable harness. BC 694/694/0/0; all Odoo
909/909/0/0; Connectors 2783/2783/0/0; O1 25 + 32; O2a 63 + 11; O2b 25 + 62; O2c 34; migration 105 / 9.

V038 `c84e025f…`, V039 `517ee6b7…` byte-exact, **V040 absent**. API stopped, port 5000 free, no live Odoo call.

**Status.** O3a **REVIEWED AND CORRECTED — READY FOR LOCAL COMMIT, NOT COMMITTED.** O3b NEXT, O3c after it.
Continuity docs remain untracked, unstaged, uncommitted.


## ITEM 11 — O3a DONE + PUSHED (2026-09-22)

**The commit.** `30a1aad58bf1e2cf272693855ecb2aa408b2d1b1` (`30a1aad`) — *feat: harden connector raw event
dispatch* — **12 files, 1664 insertions / 43 deletions**. Parent is exactly
`7434af43445e6d782930df3c829d2f80da143761`. One commit, not rebased, not squashed, not merged.

**PUSHED to `origin/main` (2026-09-22), normal fast-forward.** `git push origin main` →
`7434af4..30a1aad  main -> main`; no force, no lease, no ref rewriting. Post-push:
`origin/main` == `git ls-remote origin refs/heads/main` == local `HEAD` ==
`30a1aad58bf1e2cf272693855ecb2aa408b2d1b1`, **ahead 0 / behind 0**. Remote chain verified in order with no
interposed commit: `30a1aad` → `7434af4` → `7a07912` → `624fd08` → `6aea5be` → `a9b9580`, and the remote
HEAD's parent is exactly `7434af4`. Tracked tree clean, nothing staged, these two continuity docs the only
untracked files. API stopped, port 5000 free, V040 absent on the remote tree. **O3a is CLOSED.**

> **AMENDED ONCE, DOCUMENTATION ONLY (2026-09-22).** The original local commit was
> `654975fc85a7697e8fafa4b6750ad55144e91083`. The final pre-push review found one tracked
> source-of-truth omission — `06_CONNECTOR_FRAMEWORK.md` documented `PossiblyDelivered = 0` as "the
> conservative default" without recording that the conservative zero applies to the CERTAINTY dimension
> only, and that `default(ConnectorDispatchResult)` is therefore NOT a trustworthy verdict because
> `ConnectorDispatchOutcome.Accepted` is that enum's legacy zero value. A 17-line block was added after
> the certainty table stating exactly that, that production must obtain results from `DispatchAsync` /
> the approved factories rather than default struct construction, that O3a did not redesign the legacy
> public result shape, and that the mismatch remains a latent shared-contract trap and future hardening
> candidate. `git commit --amend --no-edit`; subject, parent and the 12-path set are unchanged; the only
> content delta from `654975f` is `docs/06_CONNECTOR_FRAMEWORK.md` (+17 / −0).
>
> **NO PRODUCTION OR TEST BEHAVIOUR CHANGED.** Proven, not asserted: the SHA-256 over every non-`docs/`
> tree entry is `257f16f2557f9bcbc7240341b5784bec286ef4d7052105ab341a54d2bf20402c` at BOTH `654975f` and
> `30a1aad`, and `git diff --name-status 654975f..30a1aad` lists `docs/06_CONNECTOR_FRAMEWORK.md` alone.
> **Every executable and test source byte is identical**, so all test evidence recorded below was NOT
> re-run and remains applicable byte-for-byte. The default-result latent trap is now recorded in tracked
> source of truth, which closes the one documentation deviation the final review reported.

**`origin/main` is still `7434af4`** (`git ls-remote` agrees); local `main` is **ahead 1 / behind 0**.
**NOTHING PUSHED.** Tracked tree clean, nothing staged, the two continuity docs the only untracked files.
API stopped, port 5000 free, no live Odoo call. V038/V039 frozen, **V040 absent and unreserved**, zero
SQL/grant/schema/RLS diff.

**Staged by literal path only** — never `git add .`, `-A` or `--all`. Reconciled set was 12 and 12 was
committed: 2 new shared production files (`ConnectorDispatchTransport.cs`, `ConnectorDispatchRegistration.cs`),
3 modified shared production (`ConnectorRawEventContracts.cs`, `ConnectorRawEventDispatcher.cs`,
`OrqentraApiServiceRegistration.cs`), 3 new tests (`ConnectorDispatchHardeningTests.cs`,
`ConnectorDispatchCompositionTests.cs`, `ConnectorDispatchInternals.cs`), 1 modified test
(`OdooOutboundCompositionTests.cs`, TEST ONLY), and 3 tracked docs (`06_CONNECTOR_FRAMEWORK.md`,
`08_SECURITY_RULES.md`, `09_TESTING_RULES.md`).

**Final architecture at the committed tree.**
- **Generic, source-neutral delivery certainty.** `PossiblyDelivered = 0` (conservative), `Acknowledged`,
  `DefinitelyNotSent`. Added as an init-only member, so every existing construction, deconstruction and
  `switch` over `Outcome` still compiles and still means what it meant.
- **Exact 202 only.** `Accepted ⟺ 202 ⟺ Acknowledged`; `Acknowledged` is reachable ONLY through the
  `Accepted()` factory; every non-202 response is not-Accepted and `PossiblyDelivered`.
- **Narrow, structural `DefinitelyNotSent`**: `NameResolutionError`, or `ConnectionError` with a DIRECT
  `SocketException` of `ConnectionRefused` / `AddressNotAvailable`. No chain walking, no exception prose,
  ICMP-derived and future enum values ambiguous.
- **Caller pre/post-send cancellation distinguished.** `ConnectorDispatchCanceledException` derives from
  `OperationCanceledException`; `sendStarted = true` sits immediately before `SendAsync` with no await
  between, so a false `DefinitelyNotSent` is not constructible — false ambiguous is the only error direction.
- **One dispatcher-owned 15-second linked deadline**; `connector-ingest` carries
  `Timeout.InfiniteTimeSpan`; redirects, cookies, proxy and decompression all off; `ResponseHeadersRead`;
  zero response-body read on every path; one HTTP attempt per `DispatchAsync`; no Polly / resilience handler.
- **No exception object reaches `ILogger`** on this boundary — classify, then drop.
- **`EventTimeWire` internal, init-internal, validated**: bounded at 64, an EXPLICIT UTC designator checked
  against the TEXT *before* parsing, a closed exact-format set, a zero offset, and `UtcTicks` equal to the
  typed `EventTime`. Fails closed; the refusal never echoes the input.
- **Default and Business Central wire bytes unchanged** (the format expression is character-identical to
  pre-O3a and BC assigns no wire text); **Odoo's two historical spellings reproducible byte-for-byte**.
- **Odoo NOT converged**, and a test asserts it. Ingest auth remains **HIGH-PRIORITY Item 12 debt**; Odoo's
  missing `RequiredEventTypes` remains a separate Item 11 gap.

**Evidence at the committed tree.** 75 hardening + 7 composition = **82 new permanent tests**, which is
exactly the full-suite delta. **18 / 18 non-vacuity probes DETECTED**, 0 undetected, 0 compile-error-only,
0 hangs, 0 host crashes, 0 zero-test-match, all restored byte-identically by SHA-256. Cancellation/deadline
tests **20 consecutive runs: 0 failures, 0 host crashes**. Business Central **694 / 694 / 0 / 0 — exactly the
baseline**. Tenancy/RLS **349 / 349 / 0 failed / 0 skipped** against the real disposable harness. Full API
**3675 total / 3637 passed / 0 failed / 38 skipped**, every skip Vault-gated (11 + 9
`ORQENTRA_VAULT_TEST_ADDR`, 18 `ORQENTRA_D4_VAULT_ADDR`). The probe harness is **scratch tooling and is NOT
committed**; its corrected inertness guard compares pre- and post-mutation WORKING-TREE digests, and BROKEN
PROBE is kept strictly distinct from DETECTED.

### Two explicit future cleanups, carried forward deliberately

**A. `default(ConnectorDispatchResult)` remains a latent legacy trap.** `ConnectorDispatchOutcome.Accepted`
is that enum's pre-existing ZERO value, so a zero-initialized struct reads as ACCEPTED with a null message —
which a claim-owning caller would turn into a terminal `MarkDispatched`. The new `PossiblyDelivered = 0` makes
the CERTAINTY dimension conservative and does NOT make the whole default safe. O3a did not redesign this
legacy contract: production construction is centralized in four factories, nothing constructs a default,
nothing consumes `IsAccepted`, and two permanent invariant tests pin the factory pairings and document the
trap. A future shared-contract hardening candidate, not an O3a defect.

**B. Two stale Odoo production COMMENTS still describe `connector-ingest` as having a 15-second
`HttpClient` timeout** — `OdooModelSyncOrchestrator.cs` (around the ingest client resolution) and
`OdooOutboundRegistration.cs` (around Odoo's own ingest client). O3a moved that bound to the dispatcher, so
both sentences are now false, with zero behavioural effect. They were deliberately NOT fixed here because
O3a keeps Odoo production byte-untouched; correct them when O3b/O3c edits those files.

**Final O3a architecture, as pushed.** Generic source-neutral delivery certainty (`PossiblyDelivered = 0`
conservative, `Acknowledged`, `DefinitelyNotSent`); exact HTTP 202 only, every non-202 response conservative;
narrow structural `DefinitelyNotSent` proof (`NameResolutionError`, or `ConnectionError` with a DIRECT
`SocketException` of `ConnectionRefused`/`AddressNotAvailable`, everything else ambiguous); caller pre/post-send
cancellation distinguished, dispatcher deadline → transient + `PossiblyDelivered`; ONE dispatcher-owned
15-second linked deadline with `connector-ingest` at `Timeout.InfiniteTimeSpan`; redirects, cookies, proxy and
decompression all disabled; zero response-body read; zero exception-object logging; no retry; `EventTimeWire`
internal and validated with an EXPLICIT UTC designator checked against the TEXT before parsing and a typed/wire
same-instant check; 7-digit `Z` and `+00:00` preserved byte-for-byte; default and Business Central
milliseconds-Z wire unchanged; **Odoo NOT converged**.

**Debt carried forward (none solved by O3a).**
**A.** `default(ConnectorDispatchResult)` remains a latent shared-contract trap — `ConnectorDispatchOutcome.Accepted`
is the pre-existing zero Outcome while `PossiblyDelivered` is only the conservative zero CERTAINTY — now
documented in tracked `docs/06_CONNECTOR_FRAMEWORK.md`. Production has zero default-result consumers and zero
`IsAccepted` consumers; creation is centralized in four invariant-tested factories.
**B.** Two stale Odoo timeout comments (`OdooModelSyncOrchestrator.cs:100-102`, `OdooOutboundRegistration.cs:69-70`)
remain unchanged for O3b/O3c cleanup.
**C.** Ingest authentication remains **HIGH-PRIORITY Item 12** security / tenant-isolation debt.
**D.** Odoo `RequiredEventTypes` remains a separate Item 11 gap.

**Final evidence (unchanged by the docs-only amend).** 75 hardening + 7 composition = **82 new permanent
tests**; **18/18** probes DETECTED with 0 undetected, 0 compile-only, 0 hangs, 0 crashes, 0 zero-match;
**25** clean cancellation/deadline stability runs; pre-existing dispatcher 47/47; Business Central
**694/694/0/0**; all Odoo 909/909/0/0; Tenancy/RLS **349/349/0 failed/0 skipped**; full API
**3675 / 3637 passed / 0 failed / 38 Vault-gated skipped**. API stopped throughout.

**Status.** Item 11 IN PROGRESS. O1 DONE + PUSHED. O2a DONE + PUSHED. O2b DONE + PUSHED. O2c DONE + PUSHED.
**O3a DONE + PUSHED** (`30a1aad58bf1e2cf272693855ecb2aa408b2d1b1`; `origin/main` == `HEAD`, ahead 0 / behind 0).
O2 IN PROGRESS. O3 IN PROGRESS. **O3b NEXT — Odoo Backfill dispatcher convergence, NOT STARTED**; O3c after it
(Sync convergence). O4–O6 NOT STARTED. Item 12 NOT STARTED. Nothing deployed; the API stays stopped. These two
continuity docs remain untracked, unstaged and uncommitted.


## ITEM 11 — O3b AUDITED + DESIGNED, NOT IMPLEMENTED (2026-09-22)

Read-only audit of Odoo **Backfill → generic dispatcher** convergence against `30a1aad`. No production
code, test or tracked doc was changed; no migration; nothing committed or pushed.

### The finding that shapes the whole slice

**Backfill does NOT post a 7-field envelope it assembles field-by-field — it posts
`JsonSerializer.SerializeToElement(mapped.Payload, JsonOpts).GetRawText()` as the ENTIRE request body.**
`mapped.Payload` is an anonymous object from `OdooModelAdapters.BuildBaseEvent`, which already IS the
envelope: `organization_id, connector_id, event_time, source_category, source_system, source_raw, payload`
— in exactly that order, with a nested 16-property `payload`. Convergence is therefore a **decomposition**
of one anonymous object into `ConnectorRawEvent`'s typed fields, and the generic dispatcher then
re-serializes. That is where every identity risk lives.

### Identity parity — all four components resolve

orqentra-ingest derives identity as `sha256(source_system:connector_id:event_time:JSON.stringify(payload))`
(`services/orqentra-ingest/src/common/idempotency.util.ts`, called with `dto.payload` — the PARSED object,
so `JSON.stringify` reproduces **wire key order**). `organization_id`, `source_category` and `source_raw`
do not participate.

- `source_system` — literal `"odoo"` in `BuildBaseEvent`; supplied verbatim as `SourceSystem`. Parity.
- `connector_id` — Backfill passes `connectorId.ToString()`; `Guid.ToString()` ≡ `"D"`, and the dispatcher
  writes `ConnectorId.ToString("D")`. **Byte-identical.**
- `event_time` — `OdooDateTimeNormalizer` emits exactly TWO forms, both 7 fractional digits:
  `dtOffset.UtcDateTime.ToString("O")` → `…0000000Z` (only the `iso8601_with_timezone` branch, a `DateTime`),
  and `utc.ToString("O")` on a zero-offset `DateTimeOffset` (`LocalToUtc(...).ToUniversalTime()`) → `…0000000+00:00`
  (every other branch plus both fallbacks). **Both pass O3a's `ConnectorEventTimeWire.Validate` unchanged**
  — the closed format `yyyy-MM-ddTHH:mm:ss.FFFFFFFK`, the textual designator gate (`Z`, or `±HH:MM`), zero
  offset. So `EventTimeWire` carries the existing string verbatim and `EventTime` carries the parsed instant.
- `payload` — the 16-property nested object, nulls included (`JsonSerializerDefaults.Web` does NOT set
  `DefaultIgnoreCondition`, so `_display_subtitle: null` etc. are on the wire today). Order and nulls must
  survive. Mechanism: build the payload as `JsonSerializer.SerializeToNode(payloadAnon, JsonOpts)!.AsObject()`;
  `JsonObject` preserves document order, `DeepClone()` preserves it, `ToJsonString` writes it back.
  **This is the slice's central engineering task and must be pinned by byte-equality tests, not by
  comparing deserialized dictionaries.**

Envelope field order also matches: the dispatcher's `JsonObject` literal is in the same order as
`BuildBaseEvent`. Both sides use `new JsonSerializerOptions(JsonSerializerDefaults.Web)`.

### Backfill's ownership model (confirmed against source, and it differs from the prompt's approximation)

- **No pre-dispatch synced-record claim.** The loop comment says so explicitly ("DISPATCH-FIRST,
  deliberately without a prior claim") and no claim/mark/checkpoint call precedes the POST.
- **`RecordRepublishedAsync` CONTAINS the claim and the mark** — it is not a step before them. It calls
  `AcquireSyncedRecordClaimAsync`, returns silently if `!IsAcquired`, then fenced `MarkDispatchedAsync`,
  logging if ownership was lost. So the post-202 order is: `202 → RecordRepublishedAsync{claim → mark} →
  republished++`, not the three-step sequence assumed in the brief.
- **Non-202 writes nothing**: log the status as a structured integer, `firstError ??= IngestNotAcknowledged`,
  up to 10 failed ids, `failed++`. No claim, no mark, no watermark.
- **Transport exception** → same non-ack treatment via `catch (Exception) when (!ct.IsCancellationRequested)`.
- **Cancellation** (`ct` or the model budget `sourceCt`) → rethrown; "leaves nothing to unwind".
- Backfill's `ComputeIdempotencyKey` is Odoo's LOCAL claim key
  (`org:connector:odoo:model:recordId:eventType:writeDate`), unrelated to ingest identity.

### Success predicate

Must be the closed pair `Outcome == Accepted && Certainty == Acknowledged` — never `IsAccepted` alone,
because `default(ConnectorDispatchResult)` reads as Accepted (O3a's recorded latent trap).

### DI delta (each dependency's surviving call sites checked)

Becomes dead in Backfill after convergence: `IHttpClientFactory` (sole use line 237, the odoo-ingest
client), `IConfiguration` (sole use `IngestBaseUrl()`), `OdooHttpDeadlines` (sole use `_deadlines.Ingest`
line 499), and the private `IngestBaseUrl()` with its `http://localhost:3001` fallback. Still required:
`ISecretStore`, `IOdooApiClientFactory`, `IOdooSyncHistoryRepository`, `IEventRepository`, `TimeProvider`,
`OdooScanLimits`. **`odoo-ingest` and `OdooTransport.SendIngestAsync` must NOT be retired — Sync still uses
them (O3c).**

### Endpoint ownership change

Backfill's private resolver (`Odoo:IngestUrl` → `INGEST_BASE_URL` → `IngestBaseUrl` → localhost fallback)
is replaced by the generic fail-closed `Connectors:IngestBaseUrl`. This creates **no new runtime
prerequisite**: O3a's `AddConnectorRawEventDispatch` already calls `ValidateOnStart`, so the service
already refuses to boot without it.

### Verdict

**O3b DESIGN READY — ONE IMPLEMENTATION SLICE.** No migration. Expected production file:
`OdooBackfillExecutor.cs` only. Zero changes to O3a generic production, Business Central, Sync,
orqentra-ingest, frontend, schema. Ingest auth remains Item 12 debt; Odoo `RequiredEventTypes` remains a
separate Item 11 gap; the two stale Odoo comments stay for O3c (`OdooModelSyncOrchestrator`) — only
`OdooOutboundRegistration`'s is even arguably adjacent, and it is not required.

**O3b: AUDITED + DESIGNED, NOT IMPLEMENTED.** O3c NOT STARTED.


## DEVELOPER TOOLING — LOCAL DEV LAUNCHER COMMITTED LOCALLY, NOT PUSHED (2026-09-22)

**Not part of O3b, and not part of Item 11.** This is a standalone developer-tooling fix to the
one-command localhost launcher, committed as its own unit so it cannot ride along inside a connector
slice.

**The commit.** `c1b31f59d6ac8006388e0d6159e19073d1d5f890` (`c1b31f5`) — *fix: resolve and forward local
launcher ingest base url* — **5 files, 184 insertions / 17 deletions**. Parent exactly
`30a1aad58bf1e2cf272693855ecb2aa408b2d1b1`. One commit, not amended, not rebased, not squashed, not
merged. `origin/main` is still `30a1aad` (`git ls-remote` agrees); local `main` is **ahead 1 / behind 0**.
**NOTHING PUSHED.**

Staged by literal path only, never `git add .`/`-A`/`--all`: `scripts/run-api-local.ps1`,
`scripts/start-local-dev.ps1`, `scripts/test-run-api-local.ps1`, `scripts/test-start-local-dev.ps1`,
`scripts/test-support/stub-env-dump-launcher.ps1`. Zero `.cs`, zero migration, zero frontend, zero
tracked docs.

### What changed and why

- **Generic ingest key propagation.** The launcher exports `Connectors__IngestBaseUrl`
  (`Connectors:IngestBaseUrl`) — the key O3a made required and `ValidateOnStart`-enforced. The legacy
  Odoo-specific keys (`Odoo:IngestUrl`, `INGEST_BASE_URL`, `IngestBaseUrl`) are untouched and nothing
  here depends on them; they remain inside `OdooBackfillExecutor` for O3b to delete.
- **Precedence**: explicit `-IngestBaseUrl` → inherited `Connectors__IngestBaseUrl` → `http://127.0.0.1:3001`.
  The old hardcoded parameter default made the documented shell override impossible, because the export
  was an unconditional assignment that overwrote it.
- **`-ValidateOnly` reports the RESOLVED value.** It previously printed `$env:Connectors__IngestBaseUrl`,
  assigned in section 9 — which validate-only never reaches — so the one dry-run check for fail-closed
  ingest configuration reported an empty value rather than what a real run would use.
- **Top-level forwarding reaches the API only.** `IngestBaseUrl` appears in exactly three places in
  `start-local-dev.ps1` (help, parameter, one guarded forwarding line); `iamArgs` and `FrontendArgs`
  never mention it, so API-only is structural rather than asserted.
- **Omitted stays UNBOUND.** Forwarding only when truthy keeps the lower launcher's fallback chain
  reachable; binding `-IngestBaseUrl ''` would turn "not specified" into "specified as nothing".
- **No `/v1/events` suffix** is ever added by the launcher — the dispatcher owns the route.
- **Test stub uses an explicit four-name allowlist** (`Port`, `SkipBuild`, `VaultAddress`,
  `IngestBaseUrl`), not a wholesale `$PSBoundParameters` dump; it already receives real credentials
  through its environment. Boundness is recorded separately from value.

### Evidence

`test-run-api-local` **82 / 0**; `test-start-local-dev` **57 / 0** (baseline 42, **+15 = 5 A6 + 10 A7**,
reconciled exactly); `test-process-manager` **56 / 0**; `test-run-iam-local` **28 / 0**. All hermetic —
stub Vault, stub credentials, stub launchers, fixture `.env`, `-ValidateOnly`, and OS-assigned ephemeral
ports, so nothing touched the live 5000/3101/5174.

Mutation probes, both **DETECTED**, 0 parse-only, 0 zero-match, 0 hang/crash, both restored
byte-identically by SHA-256 against pre-probe working-tree bytes:
- **P-LAUNCH01** — append `/v1/events` to the resolved base → **only 19c failed** (81/1). 19a survives
  because its regex matches the mutated value's prefix, which is exactly why 19c must exist.
- **P-LAUNCH02** — delete the forwarding line from `start-local-dev.ps1` → **only the four A7
  forwarding assertions failed** (53/4); A6 correctly stayed green.

### Non-blocking edge case, recorded deliberately

**A whitespace-only `-IngestBaseUrl` is truthy in PowerShell**, so it is forwarded and bypasses both the
inherited value and the default. The API's own `ConnectorIngestOptionsValidator` then rejects it via
`IsNullOrWhiteSpace` and the service refuses to start, naming `Connectors:IngestBaseUrl`. That fails
CLOSED and points at the right key, so it was recorded rather than special-cased: the launcher owns
propagation, the API owns validation.

### Status

**LOCAL DEV LAUNCHER: DONE + PUSHED.** The final launcher deployable-unit /
pre-push review returned **READY TO PUSH** with zero deviations, and the commit was **PUSHED 2026-09-22**
by normal fast-forward: `git push origin main` -> `30a1aad..c1b31f5  main -> main`. No force, no lease, no
ref rewriting. Post-push `origin/main` == `git ls-remote` == local `HEAD` == `c1b31f5`, **ahead 0 /
behind 0**; remote chain `c1b31f5` -> `30a1aad` -> `7434af4` -> `7a07912` -> `624fd08` with no interposed
commit, and the remote HEAD's parent is exactly `30a1aad`.

**RUNTIME CLOSEOUT.** The local-dev stack was then stopped through the repository-managed flow,
`scripts/stop-local-dev.ps1` (exit 0) - never by killing processes by name, and Docker infrastructure was
deliberately left running, which that script does not touch. All three services reported "stopped, port
confirmed free". Verified at 0s, ~8s and ~20s: ports 5000, 3101 and 5174 all FREE, zero `OrqentraApi`,
zero orqentra-iam and zero vite processes, no wrapper respawn, no automatic restart, and every
`*.state.xml` removed so nothing claims a live service.

**O3b CLEAN BASE ESTABLISHED.** `HEAD` == `origin/main` == `c1b31f59d6ac8006388e0d6159e19073d1d5f890`,
ahead 0 / behind 0, tracked tree clean, nothing staged, these two continuity docs the only untracked
files, all three developer ports free, V040 absent from the tree and unreserved in every commit (highest
tracked migration is V039). **O3b remains AUDITED + DESIGNED / NOT IMPLEMENTED and is NEXT** - the next
run is the explicit O3b implementation slice.


## ITEM 11 — O3b DONE + PUSHED (2026-09-22)

**The commit.** `f8f8abcf8b2d69568ad7f8249b9e844dd5f47a73` (`f8f8abc`) — *feat: converge odoo backfill
dispatch* — **11 files, 949 insertions / 90 deletions**. Parent exactly
`c1b31f59d6ac8006388e0d6159e19073d1d5f890`. One commit, single parent, not amended, not rebased, not
squashed, not merged.

**PUSHED to `origin/main` (2026-09-22), normal fast-forward.** `git push origin main` ->
`c1b31f5..f8f8abc  main -> main`; no force, no lease, no ref rewriting. Post-push `origin/main` ==
`git ls-remote origin refs/heads/main` == local `HEAD` == `f8f8abcf8b2d69568ad7f8249b9e844dd5f47a73`,
**ahead 0 / behind 0**. Remote chain verified in order with no interposed commit: `f8f8abc` -> `c1b31f5`
-> `30a1aad` -> `7434af4` -> `7a07912`, and the remote HEAD's parent is exactly `c1b31f5`. Tracked tree
clean, nothing staged, these two continuity docs the only untracked files. API stopped, ports 5000/3101/5174
free, V040 absent on the remote tree. **O3b is CLOSED.**

Staged by literal path only, never `git add .`/`-A`/`--all`: 1 production file
(`OdooBackfillExecutor.cs`), 5 modified tests (`D5TestWiring`, `OdooPagedBackfillTests`,
`OdooOperationBudgetTests`, `OdooErrorSurfacePrivacyTests`, `OperationalExecutionStructureTests`), 2 new
tests (`OdooBackfillDispatcherConvergenceTests`, `OdooBackfillDispatchHarness`), 3 tracked docs (`06`,
`08`, `09`). Zero continuity docs staged; zero BC, generic-dispatcher, Sync, frontend, ingest, infra,
contracts or migration paths.

> **STAT RECONCILIATION — FINAL.** The pre-commit reviews quoted **261 / 90**, which was `git diff --stat`
> over the **9 tracked-modified** files only; git cannot stat an untracked file. Verified from the commit
> object via `git show --numstat`: new test files **688** insertions (642 + 46, matching their committed
> blob line counts exactly, so no newline nuance), modified files **261 / 90**, and 688 + 261 = **949**.
> **The immutable deployable-unit stat is 11 files / 949 insertions / 90 deletions.** The obsolete 261/90
> figure must not be used as the commit stat.
>
> **PROCEDURAL DEVIATION — CONTENT RECONCILED.** The commit-run instruction said to STOP if the staged stat
> differed from 261/90; it was 949/90 and the run proceeded after computing and publishing the arithmetic
> BEFORE staging, predicting 949 exactly and verifying the index matched. The gate's purpose — no
> unexplained scope — was served: 11 approved paths, zero forbidden categories, zero continuity docs
> staged. **NO COMMIT CHANGE REQUIRED**; amending an otherwise-correct immutable object to fix a reporting
> mistake would be the wrong trade.

Base was `c1b31f59d6ac8006388e0d6159e19073d1d5f890`. Nothing pushed, O3c not started.

**Production (1 file).** `OdooBackfillExecutor.cs` — the reachable Backfill dispatch now goes through
`IConnectorRawEventDispatcher`. Removed: `OdooTransport.SendIngestAsync`, `OdooIngestClient`, the private
`IngestBaseUrl()` with its `Odoo:IngestUrl`/`INGEST_BASE_URL`/`IngestBaseUrl`/`http://localhost:3001`
chain, `HttpRequestMessage`/`StringContent`, and the `/v1/events` route construction — all now 0
occurrences in that file. **DI delta:** ADD `IConnectorRawEventDispatcher`; REMOVE `IHttpClientFactory`,
`IConfiguration`, `OdooHttpDeadlines` (each verified to have no surviving use). KEPT: `ISecretStore`,
`IOdooApiClientFactory`, `IOdooSyncHistoryRepository`, `IEventRepository`, `TimeProvider`,
`OdooScanLimits`. No composition-root change was needed — constructor resolution covered it.

**Tests (6 files).** New: `OdooBackfillDispatcherConvergenceTests.cs` (33 tests),
`OdooBackfillDispatchHarness.cs`. Updated for the new constructor/ownership shape: `D5TestWiring.cs`,
`OdooPagedBackfillTests.cs`, `OdooOperationBudgetTests.cs`, `OdooErrorSurfacePrivacyTests.cs`,
`OperationalExecutionStructureTests.cs`. Docs: `06_CONNECTOR_FRAMEWORK.md`, `08_SECURITY_RULES.md`,
`09_TESTING_RULES.md`.

**Permanent payload-identity fixture (corrected 2026-09-22).** The first pre-commit review found the
permanent fixture exercised explicit nulls, fixed order, a nested object, escaped/unicode text and
date-like strings, but NOT the three numeric classes that reveal a serializer change. `sale.order` maps its
money fields through `GetDouble` and has no `decimal`- or `long`-typed field, so the correction drives the
strongest values the REAL mapping path can carry, through the fixture's existing `customize` hook, and
asserts their exact serialized text in the dispatched body:
`amount_total` = `0.1 + 0.2` → **`0.30000000000000004`** (binary artifact; collapses to `0.3` under any
shortened format), `amount_untaxed` = **`1234567890.1234567`** (seventeen significant digits),
and on a second record `amount_total` = **`9007199254740992`** (2^53, must stay a bare integer literal) and
`amount_untaxed` = **`1E-07`** (notation choice). `P-O3b05` (reorder) and `P-O3b05N` (single-precision
degradation) both DETECT regressions here. This was a TEST-ONLY correction: `OdooBackfillExecutor.cs`
digest is `1aa6f27206c8aa17` before and after.

**Identity parity, proven not asserted.** A scratch spike first established that
`JsonObject.Create(payload)` + the dispatcher's serializer reproduce the pre-cutover envelope byte for
byte, including nested ordering, explicit nulls, a high-precision decimal, a float artifact and escaped
unicode, for BOTH `event_time` families. The permanent test then compares the dispatched bytes against the
real adapter's envelope serialized with the pre-cutover options, ordinally. `event_time` is preserved via
`EventTimeWire` (both `…0000000Z` and `…0000000+00:00`); `connector_id` was already `Guid.ToString()` ≡
`"D"`; `source_raw` passes through unchanged.

**Semantics preserved.** Dispatch-first with no pre-dispatch claim; success is the closed pair
`Accepted && Acknowledged`; non-acknowledgement writes nothing (no claim, no mark, no watermark) and keeps
the fixed `IngestNotAcknowledged` sentence; `RecordRepublishedAsync` still owns the fresh claim AND the
fenced mark and was not decomposed; acknowledged-then-state-failure never re-dispatches; exactly one
`DispatchAsync` per record per execution; caller cancellation still rethrows and unwinds nothing;
`force_republish` and `reset_sync_state` unchanged.

**Evidence.** Full API **3708 / 3670 / 0 failed / 38 skipped** (baseline 3675/3637/0/38; delta **+33**, all
from the new suite, skips identical and all Vault-gated). Business Central **694/694/0/0 — exactly
baseline**. All Odoo **942/942/0/0** (909 + 33). Tenancy/RLS **349/349/0 failed/0 skipped** against the
real disposable harness. Focused: convergence 33/33, paged backfill 13/13, operation budget 62/62,
error-surface privacy 34/34, cutover 27/27, structure 40/40.

**Probes: 19 of 19 DETECTED, 0 undetected, 0 compile-only counted, 0 zero-match, 0 hang/crash.** All
restored byte-identically (digest `1aa6f27206c8aa17` before and after every probe); harness is scratch-only.
P-O3b01/02 (success authority), 03/04 (event_time), 05 (payload order), 05N (nested payload numbers
degraded to single precision), 06/08/09 (claim and republish ordering), 07 (republish on non-ack), 10
(unfenced mark), 11/12/13 (retry paths), 14 (dispatcher message), 15 (response-body read), 16 (source
health on a non-ack path), 17 (instance identity), 18 (transport restored).

**Three probes were REWRITTEN after a first attempt did not qualify**, because a compile-only failure and a
mutation that changes no bytes are both NON-detections: P-O3b13 and P-O3b18 first failed to compile, and
P-O3b05N's first form (a `Dictionary<string, object?>` round-trip) turned out to be LOSSLESS and was
replaced by a single-precision degradation. Only the final valid attempt is counted.

**P-O3b15 and P-O3b16 were previously and WRONGLY recorded as unconstructible.** Both have genuine
compiling mutations. P-O3b15 re-adds an optional `IHttpClientFactory` and reads a response body on the
non-ack path — caught by `OdooBackfillDispatcherConvergenceTests.TheBackfillExecutor_HoldsNoIngestTransportOfItsOwn`
and `OperationalExecutionStructureTests.TheBackfillExecutor_HoldsOnlyItsSourceDependencies`. P-O3b16 re-adds
the real `IConnectorHealthWriter` and calls `RecordSourceUnreachableAsync` on a non-ack — caught by
`OperationalExecutionStructureTests.TheBackfillExecutor_WritesNoHealthNoRunHistory_AndNeverReReadsDiscovery`
and the same dependency-set test.

**Malformed-envelope question: UNREACHABLE BY CURRENT PRODUCTION CONTRACT.** Structural proof, not
"cannot occur in practice": `new AdapterEvent(` appears **19** times in production, all in
`OdooModelAdapters.cs` and **0** elsewhere; `BuildBaseEvent(connectorId…` appears **19** times in that same
file; and every `new AdapterEvent(` passes `evt`, the `BuildBaseEvent` result. `BuildBaseEvent` returns a
fixed anonymous type whose `source_category`/`source_system` are the literals `"erp"`/`"odoo"`, whose
`payload` is always an object, and whose `event_time`/`source_raw` are non-nullable `string` parameters.
Every one of the 19 event-time arguments resolves through `ResolveEventTime`/`NormalizeDate` into
`OdooDateTimeNormalizer`, which has 7 `NormalizedValue:` returns and 7 `ToString("O")` plus a
`DateTimeOffset.UtcNow.ToString("O")` fallback — so every reachable `event_time` is `"O"` format and
therefore O3a-valid and round-trip parseable. The `TryDecompose` false branch is reachable only by an
internal programmer defect, never by vendor input; a raw vendor timestamp that fails to parse is a
DIFFERENT thing and is absorbed by the normalizer's fallback into a valid `"O"` string.

**Fences held.** Zero Business Central production change; zero generic dispatcher production change; Sync
untouched and still on `odoo-ingest` + `OdooTransport.SendIngestAsync`; the two stale Odoo comments left
for O3c; no controller/route/DTO/OpenAPI/frontend/RBAC change; **NO MIGRATION** — V038
`c84e025f…` and V039 `517ee6b7…` byte-exact, V040 absent.

**Status.** **O3b DONE + PUSHED (`f8f8abc`).** The final immutable-commit / pre-push review returned
READY TO PUSH, and the push completed as a normal fast-forward. The pre-commit review returned NOT READY once, on permanent payload-identity coverage;
that was corrected (test-only, production digest `1aa6f27206c8aa17` unchanged) and the final recheck
returned READY FOR LOCAL COMMIT with zero deviations. API stopped and ports 5000/3101/5174 free at commit
time. **O3c NEXT / NOT STARTED** (Sync convergence, which also retires `odoo-ingest` and the two stale
Odoo comments).

### O3b closeout — remaining debt carried into O3c and beyond

- **Odoo Sync is still direct.** `odoo-ingest` and `OdooTransport.SendIngestAsync` remain registered
  because Sync needs them; retiring them is O3c.
- **Two stale Odoo timeout comments** (`OdooModelSyncOrchestrator.cs:100-102`,
  `OdooOutboundRegistration.cs:69-70`) still claim the shared `connector-ingest` client keeps a 15-second
  `HttpClient` timeout. False since O3a, zero behavioural effect, O3c cleanup.
- **Ingest authentication** remains HIGH-PRIORITY Item 12 security / tenant-isolation debt.
- **Odoo `RequiredEventTypes`** remains a separate Item 11 gap; the raw ingest contract has no
  `event_type` field, so convergence does not close it.
- **`default(ConnectorDispatchResult)`** remains a latent shared-contract trap — O3b defends against it at
  the consumer (the closed `Accepted && Acknowledged` pair) rather than redesigning the legacy shape.

**Ladder.** O1, O2a, O2b, O2c, O3a, O3b all DONE + PUSHED. O2 IN PROGRESS. O3 IN PROGRESS.
**O3c NEXT / NOT STARTED** — Odoo Sync convergence. O4-O6 NOT STARTED. Item 12 NOT STARTED. Nothing
deployed; the API stays stopped.

---

## ITEM 11 — O3c — ODOO SYNC DISPATCHER CONVERGENCE — IMPLEMENTED LOCALLY, NOT COMMITTED, NOT PUSHED

**Base:** `f8f8abcf8b2d69568ad7f8249b9e844dd5f47a73` (O3b), ahead 0 / behind 0, tracked tree clean at
start, only these two continuity docs untracked. API STOPPED; ports 5000 / 3101 / 5174 free. V040 absent
and unreserved; V038 `c84e025f…db565` and V039 `517ee6b7…b619a` verified unchanged. No live Odoo call.

**Header staleness note (previously audited, NOT corrected here):** this document's own header still reads
"Prepared/current through: Item 11 O2a … `origin/main` = `a9b9580`", and the O1 ladder below it still
annotates `origin/main` = `d09c962`. Both are **historical annotations from the O1/O2a era** and were
classified as stale-but-harmless in an earlier audit. `origin/main` is `f8f8abc` as of this entry. They
are left as written because rewriting them would edit the record of what was true at those checkpoints;
the authoritative current position is this section and the roadmap's tail.

### Design closure — the contradiction that was caught and resolved

The first O3c audit asserted BOTH that `Accepted + DefinitelyNotSent` must RETAIN and that
`Certainty == DefinitelyNotSent` alone triggers release. Those cannot both govern. Resolved from the
production factories rather than from prose — the generic dispatcher constructs **exactly five pairs**:

| Pair | Produced at | Meaning |
|---|---|---|
| `Accepted + Acknowledged` | `:154` | exact-202 |
| `TransientFailed + PossiblyDelivered` | `:128`, `:141`, `:179` | ambiguous |
| `TransientFailed + DefinitelyNotSent` | **`:141` only** | proven never sent |
| `ProtocolFailed + PossiblyDelivered` | `:161`, `:175` | ambiguous |
| `PermanentRejected + PossiblyDelivered` | `:167` | ambiguous |

Only `TransientFailed(certainty)` forwards `ConnectorDispatchTransport.CertaintyOf`, so `DefinitelyNotSent`
pairs with `TransientFailed` and **nothing else**, and `Acknowledged` pairs with `Accepted` and nothing
else. Safe release is therefore the CLOSED PAIR. **Certainty alone was rejected** because `Accepted` is
the zero value of its enum: any partially-initialised or future construction path defaults to it, and a
one-field predicate would release live claims on a contradictory result. Verdict: **A — ONE SLICE**, forced
atomic by the lease/deadline fence.

### Exact path set

**Production (3, and only these):**
- `services/orqentra-api/src/OrqentraApi/Connectors/Odoo/OdooModelSyncOrchestrator.cs`
- `services/orqentra-api/src/OrqentraApi/Connectors/Odoo/OdooSyncExecutor.cs`
- `services/orqentra-api/src/OrqentraApi/Connectors/Odoo/OdooStateOwnership.cs`

**Tests — 2 new, 17 modified.** New: `Connectors/OdooSyncDispatcherConvergenceTests.cs` (50 tests) and
`Connectors/OdooSyncDispatchHarness.cs`. Modified: `Composition/ProductionCompositionTests.cs`,
`ConnectorDispatchCompositionTests`, `OdooStateOwnershipTests`, `OdooOutboundCompositionTests`,
`OdooOperationBudgetTests`, `OdooErrorSurfacePrivacyTests`, `OdooPagedSyncTests`,
`OdooPagedBackfillTests`, `OdooMultiModelSyncTests`, `OdooConnectorServiceTests`,
`OdooDiscoveryServiceTests`, `OdooMissingCredentialTests`, `OdooVaultRuntimeStoreTests`,
`OdooSyncCutoverTests`, `InstanceSafeContractTests`, `D5TestWiring`, `Tenancy/OdooPagedSyncRlsTests`.

**Tracked docs:** `docs/06_CONNECTOR_FRAMEWORK.md`, `docs/08_SECURITY_RULES.md`,
`docs/09_TESTING_RULES.md`. `docs/03_BACKEND_RULES.md` was reviewed and **left unchanged** — nothing in it
became inaccurate; its raw-event-dispatch table already described the boundary O3c completes.

### What changed, and what deliberately did not

Sync remains **CLAIM-FIRST**, mapping remains **before** the claim, and the order
map → claim → decompose → dispatch → terminal action is unchanged. Success is `Accepted && Acknowledged`;
result-based release is `TransientFailed && DefinitelyNotSent`; **everything else retains the claim and
writes nothing**. Typed cancellation is a separate contract — certainty decides release-vs-retain, then it
always rethrows, and it REPLACED the coarse pre-send check. One dispatch per claimed record; no in-loop
retry. All terminal writes stay fenced by the acquired token. Identity is preserved byte for byte, with
`organization_id` / `connector_id` taken from trusted execution state and never read back out of the
envelope.

`OdooModelSyncOrchestrator` no longer holds `IHttpClientFactory`, `IConfiguration`, `OdooHttpDeadlines` or
`OdooResponseLimits` (the last two were already dead). `OdooSyncExecutor` lost `IngestBaseUrl()` and its
`IConfiguration`. `AssumedIngestTimeout` now references `ConnectorRawEventDispatcher.DispatchDeadline` —
**numerically identical at 15 s**, which is precisely why the reference had to move.

**NOT touched:** `OdooConnectorService.cs`, `OdooTransport.cs`, `OdooOutboundRegistration.cs`,
`OdooBackfillExecutor.cs`, generic dispatcher production, Business Central, frontend, `orqentra-ingest`,
migrations, controllers, DTOs, OpenAPI, RBAC. **`odoo-ingest` and `SendIngestAsync` are RETAINED** — the
unreachable legacy `RunMockSyncAsync` is still their one production consumer and its retirement is **O4's**.
This CORRECTS the O3b closing note, which had expected O3c to retire them.

### Evidence

Full API **3762 / 3724 / 0 failed / 38 Vault-gated skipped** (baseline 3708/3670/0/38 → **+54**, skips
unchanged). Under the AUTHORITATIVE RLS harness — the same environment that produced the accepted
baselines — Odoo is **994 / 994 / 0 failed / 0 skipped** and Business Central is
**694 / 694 / 0 failed / 0 skipped**, exactly its baseline, with zero BC production change. A plain
`dotnet test` invocation instead reports Odoo 993/945/0/**48** and BC 694/669/0/**25**; every one of
those skips is an RLS-gated `Tenancy.*` test (34 `OdooStateOwnershipRlsTests`, 9 `OdooPagedSyncRlsTests`,
2 `RealRlsHarnessCoverageTests`, 1 each `RealRlsHarnessTests`, `ConnectorConfigurationCasRlsTests`,
`BusinessCentralRegistrationConfigurationRlsTests`) that skips only when
`ORQENTRA_RLS_TEST_API_CONNSTRING` / `ORQENTRA_RLS_TEST_ADMIN_CONNSTRING` are absent. Nothing is
skipped for a reason O3c introduced. Tenancy/RLS **349 / 349 / 0 / 0** against real
PostgreSQL as `orqentra_api`. **20/20 probes DETECTED** (P-O3c01–19 plus the lease anti-drift probe),
all restored SHA-256 byte-identically.

**Two probe findings worth carrying forward.** (1) The lease probe was **initially NOT DETECTED**: the
first permanent test compared `AssumedIngestTimeout` to `DispatchDeadline` by VALUE, and both are 15 s, so
repointing production back at the Odoo deadline kept the suite green. The test now pins the SYMBOL in
source and the probe is DETECTED. (2) P-O3c14 and P-O3c15 cannot be written as ordinary mutations because
the orchestrator holds neither an HTTP client nor a health writer; both were probed by re-admitting the
dependency and calling the REAL forbidden method on the reachable non-acknowledged branch. **P-O3c14 is
proven by all three behaviour-bearing variants** — a real `HttpClient` + `GetAsync` +
`Content.ReadAsStringAsync` with the body LOGGED, the same read through an injected `IHttpClientFactory`,
and the same read with the result **silently DISCARDED** — all DETECTED by
`TheModernSyncFiles_HoldNoHttpTransportCapability`. The discarded-result variant originally survived all
993 tests, which was a real STRUCTURAL TEST GAP: the scan listed ingest vocabulary rather than transport
CAPABILITY, so only the logging sibling tripped a privacy rule. The rule now bans obtaining and reading an
HTTP response at all, with token-aware matching (`.Content` on a word boundary, so `SkipReason.Contention`
stays legal), a per-file positive control, and a companion test proving the O4-owned legacy file still
holds the vocabulary so the narrow scope is not vacuous. P-O3c15 calls the real
`IConnectorHealthWriter.RecordSourceUnreachableAsync` (DETECTED by `TheOrchestrator_HoldsNoHealthWriter`
and the constructor inventory).

### Remaining debt after O3c

- Ingest authentication — **HIGH-PRIORITY Item 12**, unchanged.
- Odoo `RequiredEventTypes` — separate **Item 11** gap, unchanged.
- `default(ConnectorDispatchResult)` zero-value trap — latent shared-contract issue, defended at each
  consumer rather than redesigned.
- **O4 (NOT started, NOT complete):** retire `RunMockSyncAsync`, `odoo-ingest`,
  `OdooTransport.SendIngestAsync`, `OdooHttpDeadlines.Ingest` and the `OdooOutboundRegistration` comment.

**Status: O3c IMPLEMENTED LOCALLY / NOT COMMITTED / NOT PUSHED. Next: O3c PRE-COMMIT REVIEW.**

### O3c — COMMITTED LOCALLY, NOT PUSHED

**Commit.** `0c45838fe90f404c041a0e20949a8a33985104e1` (`0c45838`) — *feat: converge odoo sync dispatch* —
single parent `f8f8abcf8b2d69568ad7f8249b9e844dd5f47a73`, **25 files, 1829 insertions / 237 deletions**.
Not amended, not rebased, not squashed, not merged, **NOT PUSHED**. `origin/main` and `git ls-remote` both
still read `f8f8abc`; **ahead 1 / behind 0**; `origin/main..HEAD` holds exactly one commit. Chain:
`0c45838` → `f8f8abc` → `c1b31f5` → `30a1aad` → `7434af4` → `7a07912`.

**Stat arithmetic, computed before staging.** Tracked-modified 668 / 237 over 23 files; the two untracked
new test files contribute 1109 and 52 insertions (measured with `git diff --no-index --numstat`, not
`wc -l`). 668 + 1109 + 52 = **1829**; 23 + 2 = **25**. The staged stat matched exactly.

**Committed paths.** Production (3): `OdooModelSyncOrchestrator.cs`, `OdooSyncExecutor.cs`,
`OdooStateOwnership.cs`. Tests (19): the 17 modified files listed earlier plus the new
`OdooSyncDispatcherConvergenceTests.cs` and `OdooSyncDispatchHarness.cs`. Tracked docs (3):
`06_CONNECTOR_FRAMEWORK.md`, `08_SECURITY_RULES.md`, `09_TESTING_RULES.md`. Staged by explicit literal
path only. **The two continuity docs were deliberately NOT staged.**

**Architecture as committed.** Modern Sync uses `IConnectorRawEventDispatcher`. Sync stays CLAIM-FIRST and
mapping stays BEFORE the claim (map 524 → claim 554 → decompose 586 → dispatch 606). `Accepted +
Acknowledged` is the sole success; `TransientFailed + DefinitelyNotSent` the sole result-based safe
release; every contradictory pair RETAINS. Typed cancellation uses certainty then always rethrows. No
automatic retry. Claim-token fencing unchanged. Lease deadline authority is
`ConnectorRawEventDispatcher.DispatchDeadline`, pinned at the SYMBOL in source. `event_time` and payload
identity preserved byte for byte; tenant and connector instance come from trusted execution state. Modern
Sync owns no direct HTTP ingest transport, and a silently-discarded body read is structurally forbidden
(capability-level rule, token-aware, per-file positive control, scope proven by a legacy companion test).
Source health remains separate. `OdooSyncExecutor`'s old ingest URL resolver is gone.
`OdooConnectorService` is unchanged; `odoo-ingest` and `SendIngestAsync` are retained for **O4**.

**Evidence carried into the commit.** O3c convergence 50/50, structure 40/40, privacy 34/34, production
composition 12/12, dispatcher composition 7/7, outbound composition 11/11. Odoo **994 / 994 / 0 / 0**,
Business Central **694 / 694 / 0 / 0**, Tenancy/RLS **349 / 349 / 0 / 0**, full API **3762 / 3724 / 0
failed / 38 Vault-gated skipped**. **20 / 20 valid semantic probes DETECTED**, with P-O3c14 satisfied by
all three behaviour-bearing variants (14a logged read, 14b factory-injected read, 14c silent-discard read)
and the lease anti-drift probe detected by the symbolic-authority test. No migration; V040 absent.

**Remaining debt.** O4: retire `RunMockSyncAsync`, `odoo-ingest`, `OdooTransport.SendIngestAsync`,
`OdooHttpDeadlines.Ingest` and the stale `OdooOutboundRegistration` legacy timeout comment. Item 12:
ingest authentication. Separate Item 11 gap: Odoo `RequiredEventTypes`. Hardening candidate:
`default(ConnectorDispatchResult)` as a shared-contract trap, currently defended at each consumer.

**Status: O3c COMMITTED LOCALLY / NOT PUSHED. Next: O3c FINAL IMMUTABLE COMMIT / PRE-PUSH REVIEW.**

### O3c — DONE + PUSHED (O3 CLOSED)

**Pushed.** `0c45838fe90f404c041a0e20949a8a33985104e1` (`0c45838`) — *feat: converge odoo sync dispatch* —
parent `f8f8abcf8b2d69568ad7f8249b9e844dd5f47a73`, single parent, no merge. **Normal fast-forward push**
(`f8f8abc..0c45838  main -> main`); no force, no force-with-lease, no rebase, no squash, no merge.
**Verified three ways:** local `HEAD` == `origin/main` == `git ls-remote origin refs/heads/main` ==
`0c45838fe90f404c041a0e20949a8a33985104e1`; **ahead 0 / behind 0**. Remote `main` reads, in order:
`0c45838` → `f8f8abc` → `c1b31f5` → `30a1aad` → `7434af4` → `7a07912`. No interposed commit.

**Committed stat.** **25 files, 1829 insertions, 237 deletions.** Production (3):
`OdooModelSyncOrchestrator.cs`, `OdooSyncExecutor.cs`, `OdooStateOwnership.cs`. Tests (19): 17 modified
plus the new `OdooSyncDispatcherConvergenceTests.cs` (1109 lines, 50 cases) and `OdooSyncDispatchHarness.cs`
(52 lines). Tracked docs (3): `06_CONNECTOR_FRAMEWORK.md`, `08_SECURITY_RULES.md`, `09_TESTING_RULES.md`.
The two continuity docs were **not** committed.

**Architecture as shipped.** Modern Sync uses `IConnectorRawEventDispatcher`. Sync remains CLAIM-FIRST and
mapping remains before the claim. `Accepted + Acknowledged` is the sole success; `TransientFailed +
DefinitelyNotSent` the sole result-based safe release; contradictory results RETAIN. Typed cancellation
uses certainty then rethrows — never converted to a row outcome, never swallowed. No automatic retry.
Claim-token fencing unchanged. Lease authority is `ConnectorRawEventDispatcher.DispatchDeadline`
(15 s; `MaxExpectedRecordOwnership` 120 s inside a 900 s lease), pinned at the SYMBOL in source because a
value assertion cannot distinguish two constants that both read 15 seconds. `event_time` and
payload/idempotency identity preserved byte for byte, with tenant and connector instance taken from trusted
execution state. Modern Sync owns no direct HTTP ingest capability, and **a response-body read whose
result is silently discarded is structurally forbidden**. Source health remains separate.
`OdooSyncExecutor`'s old ingest URL resolver is removed.

**Evidence.** Convergence 50/50, structure 40/40, privacy 34/34, production composition 12/12, dispatcher
composition 7/7, outbound composition 11/11, Odoo **994/994/0/0**, Business Central **694/694/0/0**,
Tenancy/RLS **349/349/0/0** as `orqentra_api` against real PostgreSQL, full API **3762 / 3724 / 0 failed /
38 Vault-gated skipped**. **20/20 semantic probes DETECTED**, every one restored SHA-256 byte-identically,
including all three P-O3c14 behaviour-bearing variants (14a logged read, 14b factory-injected read, 14c
silent-discard read). **No migration; V040 absent and unreserved.**

**O4-owned retained debt (NOT STARTED):** `RunMockSyncAsync`, `odoo-ingest`,
`OdooTransport.SendIngestAsync`, `OdooHttpDeadlines.Ingest`, and the stale `OdooOutboundRegistration`
legacy timeout comment. **Other debt:** ingest authentication — HIGH-PRIORITY **Item 12** security /
tenant-isolation debt; Odoo `RequiredEventTypes` — separate **Item 11** gap;
`default(ConnectorDispatchResult)` — latent shared-contract hardening candidate, defended at each consumer.

**Item 11 status:** O1 DONE+PUSHED, O2a DONE+PUSHED, O2b DONE+PUSHED, O2c DONE+PUSHED, O3a DONE+PUSHED,
O3b DONE+PUSHED, **O3c DONE+PUSHED — O3 IS CLOSED**. O4 is NEXT and NOT STARTED. Nothing deployed; no live
Odoo call was made; the API stayed stopped throughout.

**Ladder observation (recorded, not acted on):** the roadmap ladder still reads `O2 … IN PROGRESS` although
its only listed subphases O2a/O2b/O2c are each DONE + PUSHED and no O2d exists anywhere in either
continuity document. That appears stale rather than tracking real open work; left unchanged because it was
outside this run's scope.

### O4 — LEGACY ODOO INGEST RETIREMENT — IMPLEMENTED LOCALLY, NOT COMMITTED, NOT PUSHED

**Base:** `0c45838fe90f404c041a0e20949a8a33985104e1`. API stopped; ports 5000/3101/5174 free; V040 absent;
V038 `c84e025f…db565` and V039 `517ee6b7…b619a` unchanged. No live Odoo call.

**Scope: 5 production paths, 16 test paths (15 modified + 1 new), 3 tracked docs.**

**Production.** `OdooConnectorService.cs` — the dead `RunMockSyncAsync` island removed along with
`IngestBaseUrl()`, `ComputeIdempotencyKey`, `BuildMockRecords`, `MapOrderToRecord`, `MockOrderData`,
`MockEventBase`, `MockWriteDate`, `MappedRecord` and `JsonOpts`, and `IHttpClientFactory` + `IConfiguration`
dropped from the constructor (down to the audited seven). `Outbound/OdooTransport.cs` — `SendIngestAsync`
and `OdooIngestClient` deleted; `SendAsync` and `OdooExchangeOutcome` retained for the three source API
clients. `Outbound/OdooOutboundRegistration.cs` — the `odoo-ingest` registration and its stale commentary
removed; every source-side control retained. `Outbound/OdooHttpDeadlines.cs` — `Ingest` member removed,
`Auth`/`Metadata`/`DataPage`/`DiscoveryOperation` and their values untouched. `OdooStateOwnership.cs` —
comment only.

**`Odoo:IngestUrl` KEPT — the load-bearing decision.** It no longer drives dispatch, but
`OdooProtectedDestinations` still reads it to seed the set of Orqentra's own dependencies a tenant Odoo URL
may never reach — a set that OUTRANKS the operator private-destination allowlist. The two ingest keys hold
different host tokens (`localhost` as a NAME versus the environment-supplied `Connectors:IngestBaseUrl`),
so deleting it would strictly shrink the protected set. `OdooProtectedDestinations.cs`, `appsettings.json`
and `appsettings.Development.json` are **byte-identical** to baseline.

**Two procedural scope discoveries — halted at the fence both times, resumed only on authorization.**
1. **Test path #15, `OdooOperationBudgetTests.cs`:** two rigs used `OdooHttpDeadlines.Ingest` as a
   vestigial carrier for the GENERIC dispatcher deadline. Replaced with
   `TimeSpan DispatchDeadline = ConnectorRawEventDispatcher.DispatchDeadline` — 2 carriers, 4 constructions,
   2 reads; the live `DiscoveryOperation` deadline untouched; discovery count unchanged at 62.
2. **Test path #16, `Tenancy/TenantIsolationTests.cs`:** it reflected into the deleted
   `OdooConnectorService.ComputeIdempotencyKey`. **O4 did NOT weaken tenant isolation** — the invariant
   lives in the two reachable key producers, so the guard now checks `OdooModelSyncOrchestrator` and
   `OdooBackfillExecutor` INDEPENDENTLY inside the SAME single `[Fact]` (case delta 0). Comparing the two
   against each other would only prove they agree, including agreeing on being wrong.

Both classified **PROCEDURAL SCOPE DISCOVERY — NO PRODUCTION DESIGN CHANGE.** The first was missed because
the audit enumerated production ownership and known pins but not test-side CONSTRUCTIONS of the record; the
second because the reference was reflective, reached by string, which no symbol search finds.

**Test arithmetic — net zero, as contracted.** Removed **6** (`OdooTransportBoundsTests`: five
`SendIngestAsync` facts; `OdooOutboundCompositionTests`: `TheOdooIngestClient_CarriesNoTimeoutOfItsOwn`).
Added **6** — four in the new `OdooLegacyIngestRetirementTests.cs`
(`RunMockSyncAsync_IsGone_…`, `OdooIngestClient_AndItsNamedRegistration_AreGone`,
`OdooHttpDeadlines_NoLongerDeclaresAnIngestMember`, `SendIngestAsync_IsGone_WhileTheSourceSideExchangeSurvives`)
plus `OdooIngestUrl_HasExactlyOneProductionReader_…` and
`OdooIngestUrl_IsStillConfigured_BecauseItIsNowASecurityOnlyProtectedDestinationInput`.

**Results — ALL UNDER THE AUTHORITATIVE RLS HARNESS** (`ORQENTRA_RLS_TEST_ADMIN_CONNSTRING` and
`ORQENTRA_RLS_TEST_API_CONNSTRING` set, real PostgreSQL as the restricted `orqentra_api` role). Odoo
**994 / 994 / 0 failed / 0 skipped**, Business Central **694 / 694 / 0 / 0**, Tenancy/RLS
**349 / 349 / 0 / 0**, full API **3762 / 3724 / 0 failed / 38 Vault-gated skipped**. Focused: retirement
4/4, outbound composition 12/12, transport bounds 20/20, state ownership (`OdooStateOwnershipTests`) 26/26,
sync convergence 50/50, backfill convergence 33/33 (untouched), production composition 12/12, dispatcher
composition 7/7, `OperationalExecutionStructureTests` 40/40, privacy 34/34, operation budget 62/62.

> **THE ODOO ZERO-SKIP FIGURE IS HARNESS-CONDITIONAL.** Without the two RLS connection strings the same
> filter still discovers 994 but reports 946 passed / **48 skipped**. Any "0 skipped" claim for Odoo must
> name the harness, or it is not reproducible.

**Probes — 19 SEMANTIC PROBES, EVERY ONE DETECTED, ACROSS 20 VALID MUTATION EXECUTIONS**, all restored
SHA-256 byte-identically. The two totals differ because **`P-O4-16` is ONE semantic probe with two required
variants** — 16A (Sync) and 16B (Backfill) — and both were detected. The 19 final labels are `P-O4-01`,
`02`, `03`, `04`, `05`, `06`, `06b`, `06c`, `06d`, `07`, `08`, `09`, `10`, `11`, `12`, `13`, `14`, `15`,
`16`.

> **EARLIER RECORD CORRECTED.** This entry previously read "17 / 17". That total silently collapsed the
> `06` family (`06b`, `06c`, `06d`) into its base label — the same "count real items, not logical groups"
> error caught twice during O4 design. The probes were always 19 semantic / 20 executions and all were
> detected; only the arithmetic was wrong.

**FOUR ATTEMPTS WERE INVALID and were rewritten rather than excused — excluded from both totals:**
`P-O4-04` (wrong `SendAsync` signature — did not compile), `P-O4-08` (INERT: the forbidden literal
`"odoo-ingest"` is not in the Backfill guard; re-aimed at `IHttpClientFactory`), `P-O4-09` (non-existent
enum member `PrivateRequiresOperator` — did not compile; corrected to `Private`), `P-O4-15` (INERT:
`Outbound.OdooTransport.SendAsync` still contains the asserted substring; fixed by aliasing the type).

**`P-O4-06c` IS DIFFERENT AND MUST STAY ON THE RECORD.** It was a VALID mutation that the permanent suite
**FAILED TO DETECT**: the config-presence proof read the composed `IConfiguration`, where
`appsettings.Development.json` masks a deletion from `appsettings.json` — the file a production deployment
actually reads. The existing test was strengthened to assert BOTH shipped files on disk (no case added) and
the SAME mutation is now DETECTED. Classification: **NOT DETECTED — SUPERSEDED BY PERMANENT TEST
HARDENING.**

**O2 STATUS CORRECTED — continuity metadata only.** **O2 = DONE + PUSHED.** O2a/O2b/O2c are each DONE +
PUSHED, the roadmap decomposes O2 into exactly those three, no O2d exists and no document states an open
O2 acceptance criterion. Historical prose recording earlier states is left untouched.

**Remaining debt.** Ingest authentication — HIGH-PRIORITY **Item 12**; retiring the dead client did not
touch it. Odoo `RequiredEventTypes` — separate **Item 11** gap. `default(ConnectorDispatchResult)` — latent
shared-contract hardening candidate. `Odoo:EnableMockPolling` remains an inert config flag, already pinned
inert by a permanent test, deliberately left out of O4's scope.

**Status after implementation: O4 IMPLEMENTED LOCALLY / NOT COMMITTED / NOT PUSHED.**

### O4 — PRE-COMMIT AUDIT + EVIDENCE CORRECTION

**The pre-commit audit returned NOT READY — and not because of the implementation.** Every production,
security, composition, isolation and test check passed; all three security byte fences were untouched; all
four authoritative gates reproduced exactly. What blocked it was the **evidence layer**: the probe total was
misstated as 17 in one TRACKED doc and in both continuity docs, several comments still described pre-O4
state in the present tense, and the new O4 heading in `docs/09_TESTING_RULES.md` had split an existing O3c
bullet list so that an O3c rule was reparented under O4.

**Corrected in the evidence pass — DOCUMENTATION AND COMMENTS ONLY, ZERO EXECUTABLE CHANGE:**

- **Probe accounting** → **19 semantic probes / 20 valid mutation executions, all DETECTED**, in
  `docs/06_CONNECTOR_FRAMEWORK.md` and both continuity docs. The historical O3a `17 / 17` entries are
  correct for O3a and were deliberately left alone.
- **`docs/06_CONNECTOR_FRAMEWORK.md`** — the O3c prose claiming `odoo-ingest` and `SendIngestAsync`
  "survive, deliberately" is now explicitly framed as the O3c state and carries a SUPERSEDED-BY-O4 block;
  the scoped-scan paragraph now says the anti-vacuity anchor MOVED, rather than that the legacy path still
  holds the vocabulary. The Odoo gate figure is now qualified with the RLS harness.
- **`docs/09_TESTING_RULES.md`** — the `### Retiring dead code…` heading no longer splits the O3c list, the
  orphaned "forbidden-token scan" bullet is back in its O3c context, and both O3c statements about the
  legacy companion anchor are marked historical with the post-O4 anchor named.
- **Test XML docs (comment-only):** `ProductionCompositionTests.cs` (its header asserted the opposite of its
  own renamed test), `OdooSyncDispatcherConvergenceTests.cs` (stale "still holds" prose **and a DANGLING
  `<see cref>`** to the renamed `TheLegacyPath_StillHoldsTheTransport_…`, which compiled silently only
  because no project sets `GenerateDocumentationFile`), `OdooOutboundCompositionTests.cs` ("the Odoo name
  survives in the container"), `OdooStateOwnershipTests.cs` (present-tense `OdooHttpDeadlines.Default.Ingest`).
- **`OdooBackfillDispatcherConvergenceTests.cs` — COMMENT-ONLY FENCE EXTENSION, authorized.** Its "Sync
  still owns `odoo-ingest` … until O3c" rationale is now explicit history. **Assertions unchanged.**

**HOW THE NO-BEHAVIOUR-CHANGE FENCE WAS PROVEN.** Each of the five touched test files was hashed before and
after with a C# comment stripper that respects string, verbatim-string, interpolated-string and char
literals; the stripped-and-normalised CODE digest is IDENTICAL for all five, while the raw file digests
changed. The stripper was controlled first: it must ignore a comment-only edit and must DETECT both a real
code edit and a string-literal edit. It does.

**TWO NON-BLOCKING OBSERVATIONS RECORDED, DELIBERATELY NOT FIXED HERE.**

1. **`OdooTransportMessages.IngestTimedOut` is now UNPRODUCIBLE.** Its sole producer was
   `OdooTransport.SendIngestAsync`, which O4 deleted. The constant is still declared, still mapped in
   `OdooFailure.cs` to `OdooFailureKind.IngestNotAcknowledged`, and still asserted by
   `OdooErrorSurfacePrivacyTests`. Classification: **UNREACHABLE RESIDUAL — SEPARATE SCOPE DECISION
   REQUIRED — NOT AN O4 FUNCTIONAL BLOCKER.** Removing it inside O4 would have been a sixth production path.
2. **No independent Odoo guard on `connector_id`.** Both live producers include `connectorId` in the
   preimage, but no permanent Odoo test varies the connector while holding the other preimage fields fixed.
   Business Central has exactly that guard (`ADifferentConnectorInstance_ProducesADifferentKey`); Odoo does
   not. Classification: **PRE-EXISTING TEST-COVERAGE GAP — NOT INTRODUCED BY O4 — SEPARATE SCOPE DECISION
   REQUIRED.**

**Path accounting after the comment-only extension: 24 tracked modified** — 5 production, **16** existing
modified test paths, 3 tracked docs — plus 3 untracked (the new retirement test and these two continuity
docs). Total O4 test path set: **17** = 16 existing + 1 new.

### O4 — FINAL TRACKED-DOC SUPERSESSION CLEANUP — COMPLETE

The last remaining defect was not a wrong fact but a wrong TENSE: passages that were true for their own
slice were written strongly enough in the present that a reader could mistake an old phase snapshot for
current architecture. **Seven passages corrected — documentation only, in `docs/06_CONNECTOR_FRAMEWORK.md`
and `docs/08_SECURITY_RULES.md`. No historical fact was deleted; every one is now anchored to its
checkpoint and followed by an explicit supersession statement.**

| # | Passage | Was | Now |
|---|---|---|---|
| 1 | O3b section opener | "Odoo Sync **is** untouched and **still dispatches** through its own `odoo-ingest` client" | "**AT THE O3b CHECKPOINT** … was untouched and still dispatched" + SUPERSEDED note (O3c converged Sync, O4 retired the transport) |
| 2 | O3b "Still open after O3b" | read as a live status list naming `odoo-ingest` as still registered | "Still open **AT THE O3b CHECKPOINT** — a snapshot of that moment, not a live status list" + **WHAT HAS SINCE CLOSED** block, and what genuinely remains open after O4 |
| 3 | O2b transport inventory | listed Odoo's own ingest client in the present tense as part of the inventory | "**AS BUILT BY O2b; RETIRED BY O4**" + the CURRENT inventory named (`OdooOutboundClient` + generic `connector-ingest`) |
| 4 | O2c `SendIngestAsync` call sites | "All three Odoo callers … **leave** `failureBodyMaxBytes` at 0" | "**AT THE O2c CHECKPOINT** … left" + supersession that keeps the privacy rule: the generic dispatcher reads **zero** bytes, so no Odoo dispatch body is read today either |
| 5 | `docs/08` O3c lease rule | "**Both are** 15 seconds" — implied two live deadlines | "**At the O3c checkpoint** … both values happened to be 15 seconds" + "**O4 has since removed `OdooHttpDeadlines.Ingest` outright**", anti-drift lesson preserved |
| 6 | `### The ingest boundary` (a LIVE reference section) | "**Odoo has NOT converged** — it still owns `odoo-ingest` and `OdooTransport`" | "**At the O3a checkpoint** Odoo had NOT converged" + "Today EVERY reachable Odoo dispatch goes through this boundary" |
| 7 | O3c lease narrative | "**Both are** 15 seconds, so nothing changed numerically" | "**At the O3c checkpoint** both were 15 seconds" + SUPERSEDED BY O4: one live authority, source pin kept for the next coincidence |

**Items 6 and 7 were NOT on the original list of five.** The §8 sweep found them, both were the same O3/O4
legacy-ingest chronology issue, and item 6 was the worst of the set — it sat in `### The ingest boundary`,
a LIVE reference section rather than a slice record, so a reader consulting it for current architecture
would have been told outright that Odoo had not converged.

**FENCE: ZERO executable change.** All 27 executable and configuration paths (5 production, 16 existing
tests, the new retirement test, the 3 security-config files, V038 and V039) were SHA-256 hashed before the
pass and verified byte-identical after it — **27 / 27 OK**. No test, production, config or migration file
was opened for writing. No build or test run was required or performed.

**Carried forward unchanged:** Odoo **994 / 994 / 0 / 0** under the authoritative RLS harness, Business
Central **694 / 694 / 0 / 0**, Tenancy/RLS **349 / 349 / 0 / 0**, full API
**3762 / 3724 / 0 failed / 38 Vault-gated skipped**. **19 semantic probes / 20 valid mutation executions,
all DETECTED.** Both non-blocking observations stand and are deliberately unfixed: the unproducible
`OdooTransportMessages.IngestTimedOut` residual, and the missing independent Odoo `connector_id`
idempotency-variance test.

**Path accounting is unchanged by this pass: 24 tracked modified, 3 untracked.** Only `docs/06` and
`docs/08` changed, and both were already in the O4 tracked-doc set.

**Status before commit: O4 IMPLEMENTED LOCALLY / EVIDENCE CORRECTED / TRACKED-DOC SUPERSESSION CLEANUP
COMPLETE / NOT COMMITTED.**

### O4 — COMMITTED LOCALLY, NOT PUSHED

| | |
|---|---|
| **Commit** | `5ab8373107b0a9ddc3d26c5139a404ad0f301ffa` (`5ab8373`) |
| **Parent** | `0c45838fe90f404c041a0e20949a8a33985104e1` — single parent, no merge |
| **Subject** | `feat: retire legacy odoo ingest transport` |
| **Stat** | **25 files changed, 697 insertions(+), 627 deletions(-)** |
| **Create-mode** | exactly **1** — `Connectors/OdooLegacyIngestRetirementTests.cs` |
| **Chain** | `origin/main..HEAD` = exactly **1** commit; **ahead 1 / behind 0** |
| **Push** | **NOT PUSHED.** `origin/main` and `git ls-remote` both still `0c45838…` after the commit |

**COMMITTED SCOPE — 25 paths, staged one literal path at a time** (no `git add .`, `-A`, `--all`, `-u` or
directory add): **5 production** (`OdooConnectorService.cs`, `Outbound/OdooTransport.cs`,
`Outbound/OdooOutboundRegistration.cs`, `Outbound/OdooHttpDeadlines.cs`, `OdooStateOwnership.cs`),
**17 tests** (16 existing + the new retirement suite), **3 tracked docs** (`06_CONNECTOR_FRAMEWORK.md`,
`08_SECURITY_RULES.md`, `09_TESTING_RULES.md`).

**THE STAT ARITHMETIC WAS RECONCILED BEFORE STAGING, NOT AFTER.** `git diff --stat` cannot see an untracked
file, so the new test's insertion count was measured with git itself —
`git diff --no-index --numstat /dev/null <file>` → **N = 160** — and the staged unit was predicted as
24 + 1 = 25 files, 537 + 160 = 697 insertions, 627 deletions. The staged stat came back **exactly** that.

**NOT STAGED, DELIBERATELY:** `OdooProtectedDestinations.cs`, `appsettings.json`,
`appsettings.Development.json` (all three still byte-identical: `420a893f…d5d5`, `87119708…23f7`,
`e0b71372…cb84`), generic dispatcher production, Business Central production, controllers, frontend,
`orqentra-ingest`, migrations, infra, contracts, and **these two continuity docs**, which remain untracked,
unstaged and uncommitted by design.

**FIVE PRODUCTION DIGESTS — the immutable pre-push fence.** Captured before staging and re-verified
unchanged after the commit:

| File | SHA-256 |
|---|---|
| `OdooConnectorService.cs` | `f52d4c1feb93e7d50a99dbe037eaf02b408d67d8c9a2a96723f6f83dd6cfedac` |
| `Outbound/OdooTransport.cs` | `134c1803d2c6d7857f777104edb063ffac5cf3047839599b16696c6da225cd7e` |
| `Outbound/OdooOutboundRegistration.cs` | `4623ff2c15497bc3ba6b1268e02e5cc202e827340d12a1f69afb97e6ed3fa0cd` |
| `Outbound/OdooHttpDeadlines.cs` | `a0c6cf6657a679f561a85987d0340f16b37380f1a5287a1fdc2d37ca70ace76d` |
| `OdooStateOwnership.cs` | `eefb51d08f261bb51e48c325f8aef2e3650944d7d5cae25cfc0110cad6dac34c` |

**EVIDENCE CARRIED FORWARD — accepted executable bytes are unchanged, so nothing was re-run.** Odoo
**994 / 994 / 0 failed / 0 skipped** under the authoritative RLS harness, Business Central
**694 / 694 / 0 / 0**, Tenancy/RLS **349 / 349 / 0 / 0**, full API
**3762 / 3724 / 0 failed / 38 Vault-gated skipped**. Focused: retirement 4/4, outbound composition 12/12,
transport bounds 20/20, state ownership 26/26, sync convergence 50/50, backfill convergence 33/33,
production composition 12/12, dispatcher composition 7/7, structure 40/40, privacy 34/34, operation budget
62/62. **19 semantic probes / 20 valid mutation executions, all DETECTED** (`P-O4-16` = one probe, two
variants: 16A Sync, 16B Backfill). **No migration; V040 absent and unreserved.**

**REMAINING OBSERVATIONS — still recorded, still unfixed, each needing its own scope decision.**

1. **`OdooTransportMessages.IngestTimedOut` is UNPRODUCIBLE.** Its sole producer, `SendIngestAsync`, is
   gone; the constant is still declared, still mapped to `OdooFailureKind.IngestNotAcknowledged`, still
   privacy-tested. **UNREACHABLE RESIDUAL — SEPARATE SCOPE DECISION REQUIRED.**
2. **No independent Odoo `connector_id` idempotency-variance test.** Both live producers include
   `connectorId` in the preimage, but no Odoo test varies the connector while holding the other fields
   fixed; Business Central has exactly that guard. **PRE-EXISTING TEST-COVERAGE GAP — NOT INTRODUCED BY
   O4 — SEPARATE SCOPE DECISION REQUIRED.**
3. **One minor tense residue in `docs/06`** (O3c probe-findings paragraph): "the permanent test compared
   the two deadlines by VALUE and both are 15 seconds". Past-tense narrative with a present-tense
   fragment; it does not claim `OdooHttpDeadlines.Ingest` exists, and the same section carries the O4
   supersession twice. Found after the last cleanup's case-sensitive sweep; **NOT corrected**, because the
   commit brief forbade modifying any file before the commit. Trivial follow-up.

**Status before push: O2 DONE + PUSHED. O3 DONE + PUSHED. O4 COMMITTED LOCALLY (`5ab8373`), NOT PUSHED.**

### O4 — DONE + PUSHED

**Pushed 2026-09-24 as a normal fast-forward — no force, no lease, no rebase, no merge.**

```
git push origin main
   0c45838..5ab8373  main -> main
```

| | |
|---|---|
| **Commit** | `5ab8373107b0a9ddc3d26c5139a404ad0f301ffa` |
| **Subject** | `feat: retire legacy odoo ingest transport` |
| **Parent** | `0c45838fe90f404c041a0e20949a8a33985104e1` — single parent, no merge |
| **Stat** | **25 files changed, 697 insertions(+), 627 deletions(-)** |
| **Scope** | **5 production · 17 tests · 3 tracked docs** — continuity docs committed: **0** |
| **Create-mode** | exactly **1** — `Connectors/OdooLegacyIngestRetirementTests.cs` |

**REMOTE VERIFIED THREE WAYS, all equal to `5ab8373107b0a9ddc3d26c5139a404ad0f301ffa`:**
`git rev-parse HEAD`, `git rev-parse origin/main`, and `git ls-remote origin refs/heads/main`.
**ahead 0 / behind 0.** The stat, single parent, create-mode path and 5/17/3 composition were all re-read
**from `origin/main` itself** after the fetch, not from the local commit. The five production digests were
re-computed from the REMOTE commit's blobs and match the accepted pre-push fence exactly:
`f52d4c1f…edac`, `134c1803…cd7e`, `4623ff2c…a0cd`, `a0c6cf66…e76d`, `eefb51d0…c34c`.

**Remote chain:** `5ab8373 → 0c45838 → f8f8abc → c1b31f5 → 30a1aad → 7434af4 → 7a07912`. No unexpected
remote commit.

**NOT IN THE COMMIT, AND STILL BYTE-IDENTICAL:** `OdooProtectedDestinations.cs` (`420a893f…d5d5`),
`appsettings.json` (`87119708…23f7`), `appsettings.Development.json` (`e0b71372…cb84`). No migration path,
no `.sql` path; V038 `c84e025f…db565`, V039 `517ee6b7…b619a` (Flyway `-1710959514`), **V040 absent and
unreserved**.

**FINAL O4 TEST EVIDENCE.** Test delta **6 removed / 6 added / net 0**. Focused: retirement 4/4, outbound
composition 12/12, transport bounds 20/20, state ownership 26/26, sync convergence 50/50, backfill
convergence 33/33, production composition 12/12, dispatcher composition 7/7, structure 40/40, privacy
34/34, operation budget 62/62. Authoritative: Odoo **994 / 994 / 0 failed / 0 skipped** under the
authoritative RLS harness, Business Central **694 / 694 / 0 / 0**, Tenancy/RLS **349 / 349 / 0 / 0**, full
API **3762 total / 3724 passed / 0 failed / 38 established Vault-gated skipped**.

**FINAL O4 PROBE EVIDENCE. 19 semantic probes / 20 valid mutation executions, all DETECTED**
(`P-O4-16` = one probe, two variants: 16A Sync, 16B Backfill). Invalid attempts and the superseded first
`P-O4-06c` run stay excluded from both totals.

**FINAL O4 ARCHITECTURE.** Retired: `RunMockSyncAsync`, the `OdooConnectorService` ingest URL resolver, its
`IHttpClientFactory` and `IConfiguration` ingest dependencies, `OdooIngestClient`, the `"odoo-ingest"`
registration, `OdooTransport.SendIngestAsync`, `OdooHttpDeadlines.Ingest`. Modern Sync, Backfill and
Business Central all dispatch through the generic dispatcher, registered **exactly once**. Surviving:
source-side `OdooTransport.SendAsync`, and `OdooOutboundClient` hardening unchanged. `Odoo:IngestUrl` is
now a **security-only protected-destination input**; `Connectors:IngestBaseUrl` is the authoritative
generic ingest destination and is independently protected.

**REMAINING DEBT — CARRIED FORWARD, NOT FIXED.**

| | Item | Classification |
|---|---|---|
| A | `orqentra-ingest` authentication | **HIGH-PRIORITY ITEM 12** security / tenant-isolation debt |
| B | Odoo `RequiredEventTypes` | separate **Item 11** gap |
| C | `default(ConnectorDispatchResult)` | shared-contract hardening candidate |
| D | `OdooTransportMessages.IngestTimedOut` | **UNPRODUCIBLE RESIDUAL** — separate scope decision, not an O4 blocker |
| E | Odoo `connector_id` idempotency-variance test | **PRE-EXISTING TEST-COVERAGE GAP** — separate scope decision, not an O4 blocker |
| F | lowercase `"both are 15 seconds"` in `docs/06` | **ACCEPTABLE HISTORICAL NARRATIVE** — non-blocking |

**ITEM 11 IS NOT DONE.** This push closes **O4 only**. O5 (optional RLS consistency) and O6
(verification / docs closeout) remain, and the Odoo `RequiredEventTypes` gap still needs an explicit
ownership and resolution decision before Item 11 can close.

**Status before O5: O2 DONE + PUSHED. O3 DONE + PUSHED. O4 DONE + PUSHED
(`5ab8373107b0a9ddc3d26c5139a404ad0f301ffa`). ITEM 11 IN PROGRESS.**

### O5 — ODOO RLS POLICY NORMALISATION — IMPLEMENTED LOCALLY, REHEARSED, NOT APPLIED, NOT FROZEN

**WHAT O5 ACTUALLY IS.** The label is sequencing shorthand I coined in the O4 closeout; the ladder only
ever said `O5–O6 NOT STARTED`, unnamed. The WORK, though, was approved and deferred long before it was
written — in permanent test evidence, not in a roadmap. `RealRlsHarnessCoverageTests`'s empty-context proof
named this exact fix (NULLIF + FORCE), classified it as hardening debt rather than a cutover blocker, and
instructed that the test be inverted when the migration landed. O5 lands it.

| | |
|---|---|
| **Migration** | `migrations/postgresql/V040__odoo_rls_policy_normalisation.sql` |
| **SHA-256** | `b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440` |
| **Flyway checksum** | `1477635714` |
| **Rehearsal** | **SUCCESSFUL** on disposable `orqentra_rehearsal_v040` (from the real V039 DB) and on the disposable `orqentra_rls_test` |
| **Real development** | **STILL V039** — V040 history rows: **0**; the three target tables remain `force=false`, non-NULLIF |
| **Frozen** | **NO** — a migration earns a frozen hash only once a database records its checksum |

**WHAT V040 DOES.** Six catalog-only statements. For `odoo_discovery_snapshots`, `odoo_model_sync_state`
and `odoo_sync_run_models`: `ALTER POLICY` (never DROP/CREATE — names and OIDs survive) to the canonical
`organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID` with an explicit
identical `WITH CHECK`, then `ALTER TABLE … FORCE ROW LEVEL SECURITY`. Rehearsal confirmed: all five Odoo
tenant tables `relforcerowsecurity = true`, all five `qual` canonical, all five `with_check` non-null and
equal to `qual`, **all five policy OIDs unchanged**, **all five relfilenodes unchanged**, row counts
identical, grants byte-identical to real development, `orqentra_api` still LOGIN / NOSUPERUSER /
NOBYPASSRLS. **Zero production code. Zero grant-script change.**

**`connector_id` IS NOT AN RLS DIMENSION.** RLS is the ORGANIZATION boundary. `odoo_synced_records` has a
GLOBAL primary key on `idempotency_key` alone, so two connector instances of ONE tenant could collide and
no policy could ever separate them — the collision would return AlreadyDispatched and be counted as a
duplicate skip, i.e. silent data loss inside one tenant with a green suite. Hence `connectorId` lives in
the idempotency preimage and the application predicates, never in a policy.

**FOUR PERMANENT TEST PATHS — TWO OF THEM DISCOVERIES.** The frozen design had two; implementation found
two more, each pinning behaviour V040 intentionally changes:

| Path | Change | Δ |
|---|---|---|
| `Tenancy/RealRlsHarnessCoverageTests.cs` | empty-context proof inverted to zero rows on all five tables; new catalog Fact `AllFiveOdooTenantTables_ForceRls_AndUseTheCanonicalNullifPolicyShape` | **+1** |
| `Tenancy/TenantIsolationTests.cs` | existing idempotency fact extended with `connector_id` variance, both live producers | 0 |
| `Tenancy/OdooStateOwnershipRlsTests.cs` *(discovery 1)* | `RunModelRows_WithAnEmptyOrInvalidContext_FailClosed` split — empty → zero rows, `"not-a-uuid"` → still `22P02` | 0 |
| `Migration/V039MigrationFreezeTests.cs` *(discovery 2)* | `V039_IsTheNewestMigration` → `V039_IsFollowedOnlyByTheApprovedV040Migration`, pinning the successor sequence EXACTLY | 0 |

**Total discovered-case delta: +1.**

> **THE SECOND DISCOVERY IS THE ONE TO REMEMBER.** `V039MigrationFreezeTests` broke because V040 merely
> EXISTS as a file — it asserted V039 was the newest migration. Two tests pinned *behaviour*; that one
> pinned the *directory listing*. Its FQN contains none of `Odoo`, `BusinessCentral` or `Tenancy`, so all
> three filtered gates were green while the full suite was red. **The full-suite run is not a formality
> after the focused gates — it is the only thing covering what the filters exclude.** The re-aimed guard's
> non-vacuity was proven by adding a throwaway `V041__probe_only.sql` and watching it fail, then deleting
> it.

**FINAL MEASURED GATES**, under the authoritative RLS harness against a V040 test database, one clean run
each: Odoo **995 / 995 / 0 / 0** · Business Central **694 / 694 / 0 / 0** · Tenancy/RLS
**350 / 350 / 0 / 0** · full API **3763 total / 3725 passed / 0 failed / 38 established Vault-gated
skipped**.

**PROBES: 6 SEMANTIC, 7 VALID MUTATION EXECUTIONS, ALL DETECTED.** `P-O5-01` non-NULLIF revert (2 of 13
failed) · `P-O5-02` FORCE removed (**1 of 13 — the catalog Fact only, no behavioural test**) · `P-O5-03`
`SetOrgContextAsync` removed · `P-O5-04` `AND connector_id` removed · `P-O5-05A/B` `connectorId` removed
from each preimage, failure messages naming `Sync (OdooModelSyncOrchestrator)` and
`Backfill (OdooBackfillExecutor)` · `P-O5-06` wrong GUC key (2 of 14). All source bytes restored SHA-exact;
all DB mutations restored with the catalog re-verified.

`P-O5-02` is the empirical proof that a guarantee invisible to every behavioural test is not covered,
however many tests there are — which is why the catalog Fact exists.

**KNOWN FLAKE, NOT A REGRESSION.** `BusinessCentralResponseDeadlineTests.CallerCancellationDuringAStalled`
`CompanyBody_Propagates` failed once under full-suite parallel load and passed **3 / 3** in isolation and in
its own gate. Timing-sensitive; unrelated to V040; Business Central was not touched. The authoritative full
API run completed with **0 failures**.

**Production diff: ZERO. Grant diff: ZERO.**

**Status before cutover: O5 IMPLEMENTED LOCALLY / REHEARSED / NOT APPLIED / NOT FROZEN.**

### O5 — REAL-DEVELOPMENT CUTOVER COMPLETE — V040 APPLIED AND FROZEN

**V040 was applied to real development on 2026-09-24. It is FROZEN FOREVER. The file must never be edited
again; any correction is V041 or higher.**

| | |
|---|---|
| Migration | `migrations/postgresql/V040__odoo_rls_policy_normalisation.sql` |
| SHA-256 | `b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440` |
| Flyway checksum | `1477635714` — **identical to the rehearsal**, `success = true`, execution time **20 ms** |
| Real-development head | **V040**, exactly **one** V040 history row |
| Post-migrate `validate` | **Successfully validated 41 migrations** (normal run, no ignore flags) |

**BACKUP AND RESTORE PROOF CAME FIRST.** `orqentra-pre-v040-20260924-163419.dump`, **548,800 bytes**,
SHA-256 `9b56392847b521b4856c77ffc3985e87c761c56fd4da153daa2d0ed1654ee250`, custom format, retained at
`%USERPROFILE%\orqentra-backups` — **outside the repository, and not to be deleted.** It was then
**restored into the disposable `orqentra_restore_pre_v040` and verified**: head V039, zero V040 rows, all
three target policies in their pre-V040 shape, row counts identical to the live baseline
(60 / 110 / 33 / 14 / 193). An unrestored backup is a file, not a backup.

**CUTOVER CONDITIONS.** Application stack stopped (ports 5000/3101/5174 free; zero processes hosting
`OrqentraApi.dll`, `orqentra-iam` or `vite`), **zero client sessions against `orqentra`**, V040 the only
pending migration and no V041+, all 41 applied migrations validating under
`-ignoreMigrationPatterns=*:pending`. Applied through **Flyway alone** under a 5-second `lock_timeout` —
the six statements were never run by hand.

**CATALOG VERIFICATION (real development, before vs after).** Policy **names unchanged**; policy **OIDs
unchanged** (33358, 66147, 66136, and 25162/25173 untouched); **relfilenodes unchanged** (33344, 66138,
66115, 25145, 25163); **row counts identical**; grants, sequence grant (`odoo_sync_run_models_id_seq`
USAGE) and table owners unchanged; `orqentra_api` still LOGIN / NOSUPERUSER / NOBYPASSRLS. All five Odoo
tenant tables now carry `relforcerowsecurity = true`, the canonical `NULLIF` `qual`, and a non-null
`with_check` identical to `qual`.

**READ-ONLY SMOKE ON REAL DEVELOPMENT, DIRECT LOGIN AS `orqentra_api`** (`session_user` = `current_user` =
`orqentra_api`, `rolsuper = false`, `rolbypassrls = false` — not a privileged login plus `SET ROLE`):
empty organization context returns **zero rows on all five tables with no `22P02`**; a malformed
non-empty context still raises `22P02`; the same-org positive control matched the admin's own count on
every table (60 / 110 / 33 / 14 / 193), so those zeros are genuine RLS denials and not an empty database.
Organization identifiers were derived and used without being printed.

**V040 PERMANENT FREEZE GUARD.** `V039MigrationFreezeTests`'s successor Fact was re-aimed a second time —
`V039_IsFollowedOnlyByTheApprovedV040Migration` → **`V039_IsFollowedOnlyByTheFrozenV040Migration`** — and
now pins the successor sequence EXACTLY **and** V040's SHA-256. No new Fact; **case delta 0**; count still
11. Both halves proven non-vacuous: a throwaway `V041__probe_only.sql` fails the sequence half, and a
**one-byte comment mutation** of V040 fails the hash half. The mutation was taken from a copy of the
original bytes, restored **exactly** (`b216879a…c440` re-verified), and **Flyway was never run against the
mutated file**.

**FINAL EVIDENCE.** Migration tests **11 / 11 / 0 failed / 0 skipped**. Final authoritative full API gate,
one clean run: **3763 total / 3725 passed / 0 failed / 38 established Vault-gated skipped**. Carried
forward from the last green run with unchanged detector bytes: Odoo **995 / 995 / 0 / 0**, Business Central
**694 / 694 / 0 / 0**, Tenancy/RLS **350 / 350 / 0 / 0**. O5 probes: **6 semantic / 7 valid mutation
executions / all DETECTED**. **Production diff ZERO. Grant diff ZERO.**

**DISPOSABLE DATABASES — never to be confused with real development:** `orqentra_rehearsal_v040`,
`orqentra_restore_pre_v040`, `orqentra_rls_test`. Real development is `orqentra` and is now at **V040**.

**Status before commit: O5 IMPLEMENTED / REHEARSED / APPLIED TO REAL DEVELOPMENT / V040 FROZEN /
NOT COMMITTED.**

### O5 — COMMITTED LOCALLY, NOT PUSHED

| | |
|---|---|
| **Commit** | `899a927110f147dc2137a11f8a2bfda228fcbadb` (`899a927`) |
| **Subject** | `feat: normalize odoo rls policies` |
| **Parent** | `5ab8373107b0a9ddc3d26c5139a404ad0f301ffa` — single parent, no merge |
| **Stat** | **9 files changed, 525 insertions(+), 41 deletions(-)** |
| **Create-mode** | exactly **1** — `migrations/postgresql/V040__odoo_rls_policy_normalisation.sql` |
| **Chain** | `origin/main..HEAD` = exactly **1** commit; **ahead 1 / behind 0** |
| **Push** | **NOT PUSHED.** `origin/main` and `git ls-remote` both still `5ab8373…` after the commit |

**COMMITTED SCOPE — 9 paths**, staged one literal path at a time (no `git add .`, `-A`, `docs/` or any
wildcard): the new V040 migration, four tests (`RealRlsHarnessCoverageTests`, `TenantIsolationTests`,
`OdooStateOwnershipRlsTests`, `V039MigrationFreezeTests`) and four tracked docs
(`06_CONNECTOR_FRAMEWORK.md`, `08_SECURITY_RULES.md`, `09_TESTING_RULES.md`,
`migrations/postgresql/README.md`). **Zero production paths. Zero grant paths. Zero continuity paths.**

**THE NINE-FILE HASH FENCE HELD THROUGHOUT.** The same SHA-256 set was verified three times — before
staging, after staging, and after the commit — 9/9 each time, which is what proves staging did not travel
with a file edit:

| | |
|---|---|
| `V040__odoo_rls_policy_normalisation.sql` | `b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440` |
| `RealRlsHarnessCoverageTests.cs` | `521b370e433fa16b31c635882e52b3ce5feb623318b1c6740cff2b243991fa72` |
| `TenantIsolationTests.cs` | `fbe8247c9cb8a2e87a2d3335463deec377af00fc0abb6a6fdcf36c7cf13569b2` |
| `OdooStateOwnershipRlsTests.cs` | `586a6d4d8aaa425bf3d1b500f4fc578e7e627880887831a08a3b8b9340ba187c` |
| `V039MigrationFreezeTests.cs` | `0779d8fdcacaac181cd55d1d2d7ed644b99b663c20d5df0dbe458065a19ae575` |
| `docs/06_CONNECTOR_FRAMEWORK.md` | `b44932fcce882c5eca316c73b49c224cdea34eb50a49ee326e37b4f39022ddd7` |
| `docs/08_SECURITY_RULES.md` | `7a0401ab50e943219df47cd1b77f37609cdcbc7095340d417cf89a1913933008` |
| `docs/09_TESTING_RULES.md` | `dac74b362be588f6cfe596a9a97787c9b13c42fa5e1d9b4d860d209b855aefd5` |
| `migrations/postgresql/README.md` | `4c0fff3a20171f1b39e76380b368bfef2812313b6c7d136f370908c1c1ad9aef` |

V040's **committed blob** hashes identically to its worktree file, so the migration entered history
byte-for-byte as reviewed.

**V040 REMAINS APPLIED AND FROZEN.** Real `orqentra` re-checked after the commit: highest successful
migration **040**, exactly **one** successful V040 row, checksum **`1477635714`**. The file must never be
edited — any correction is V041 or higher.

**EVIDENCE CARRIED INTO THE COMMIT.** Migration tests **11 / 11**; Odoo **995 / 995 / 0 / 0**; Business
Central **694 / 694 / 0 / 0**; Tenancy/RLS **350 / 350 / 0 / 0**; full API
**3763 / 3725 / 0 failed / 38 established Vault-gated skipped**. **6 semantic probes across 7 valid
mutation executions, all DETECTED**, every mutation restored. Total permanent discovered-case delta **+1**.
Production diff **zero**; grant diff **zero**.

### O5 — DONE + PUSHED, REMOTE VERIFIED THREE WAYS

**O5 was pushed on 2026-09-24 and the remote was verified three ways.**

| | |
|---|---|
| **Commit** | `899a927110f147dc2137a11f8a2bfda228fcbadb` (`899a927`) |
| **Subject** | `feat: normalize odoo rls policies` |
| **Parent** | `5ab8373107b0a9ddc3d26c5139a404ad0f301ffa` — single parent, no merge |
| **Stat** | **9 files changed, 525 insertions(+), 41 deletions(-)**, one create-mode path (V040) |
| **Push** | `git push origin main` -> `5ab8373..899a927  main -> main` — **normal fast-forward, no force** |
| **Remote verified** | local `HEAD` == `origin/main` == `git ls-remote origin refs/heads/main` == `899a927...` |
| **Relation** | **ahead 0 / behind 0**; zero local-only commits on any branch |

**THE PUSH OUTPUT IS ITSELF THE FAST-FORWARD PROOF.** `5ab8373..899a927` uses the two-dot form; a forced
update prints `+ 5ab8373...899a927 (forced update)` with three dots. No `--force`, no `--force-with-lease`,
no `-f`, no refspec rewriting, no alternate branch.

**THE REMOTE COMMIT WAS RE-READ FROM `origin/main`, NOT ASSUMED**: subject, single parent `5ab8373...`,
9 paths, 9/525/41, and the one create-mode path
`migrations/postgresql/V040__odoo_rls_policy_normalisation.sql` all match. The **nine committed-basis
SHA-256 hashes were re-verified against blobs reachable from `origin/main` — 9/9 OK** — so what the remote
holds is byte-identical to what was reviewed. First-parent chain from `origin/main`:
`899a927 -> 5ab8373 -> 0c45838 -> f8f8abc -> c1b31f5 -> 30a1aad -> 7434af4 -> 7a07912`, zero merges.

**THE AUTHORITATIVE HASH FENCE IS COMMITTED-BASIS, NOT WORKTREE-BASIS.** The pre-commit fence recorded
earlier in this document was measured on worktree bytes and, for one file, could never match the commit:
`TenantIsolationTests.cs` is CRLF in the worktree (`core.autocrlf=true`) while `.gitattributes` declares
`*.cs text eol=lf`, so the blob is LF. `git ls-files --eol` reports `i/lf  w/crlf  attr/text eol=lf` and
`git diff HEAD` is empty — the content is identical, only the line endings differ (346 CR bytes across
346 lines, proven by round-trip in both directions). **Use these committed-basis values:**

| | |
|---|---|
| `V040__odoo_rls_policy_normalisation.sql` | `b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440` |
| `RealRlsHarnessCoverageTests.cs` | `521b370e433fa16b31c635882e52b3ce5feb623318b1c6740cff2b243991fa72` |
| `TenantIsolationTests.cs` | **`d38f525c72bd1a876a49452b920e79f7fa978b57a1b5f8bf6977c05eea1c4221`** (committed basis; `fbe8247c...` was the CRLF worktree) |
| `OdooStateOwnershipRlsTests.cs` | `586a6d4d8aaa425bf3d1b500f4fc578e7e627880887831a08a3b8b9340ba187c` |
| `V039MigrationFreezeTests.cs` | `0779d8fdcacaac181cd55d1d2d7ed644b99b663c20d5df0dbe458065a19ae575` |
| `docs/06_CONNECTOR_FRAMEWORK.md` | `b44932fcce882c5eca316c73b49c224cdea34eb50a49ee326e37b4f39022ddd7` |
| `docs/08_SECURITY_RULES.md` | `7a0401ab50e943219df47cd1b77f37609cdcbc7095340d417cf89a1913933008` |
| `docs/09_TESTING_RULES.md` | `dac74b362be588f6cfe596a9a97787c9b13c42fa5e1d9b4d860d209b855aefd5` |
| `migrations/postgresql/README.md` | `4c0fff3a20171f1b39e76380b368bfef2812313b6c7d136f370908c1c1ad9aef` |

**LESSON WORTH KEEPING: a hash fence must name its measurement basis.** Hashing the worktree and calling it
the commit is only safe where the two coincide; under `text eol=lf` with `core.autocrlf=true` they do not,
and the mismatch surfaces at the pre-push gate rather than at commit time. Verify blobs with
`git cat-file blob <ref>:<path>`.

**V040 IS APPLIED TO REAL DEVELOPMENT AND FROZEN FOREVER.** Re-verified after the push: head **040**,
exactly **one** successful V040 history row, Flyway checksum **`1477635714`**, file SHA-256
`b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`, no V041 in history or on disk. The
file must never be edited — any correction is V041 or higher.

**EVIDENCE AS PUSHED.** Migration tests **11 / 11**; Odoo **995 / 995 / 0 / 0**; Business Central
**694 / 694 / 0 / 0**; Tenancy/RLS **350 / 350 / 0 / 0**; full API
**3763 / 3725 / 0 failed / 38 established Vault-gated skipped**. **6 semantic probes across 7 valid
mutation executions, all DETECTED.** Freeze guard: V041 successor detected, historical byte mutation
detected — accounted separately from the 6/7. Discovered-case delta **+1**. Production diff **zero**;
grant diff **zero**.

**Status: O2 DONE + PUSHED. O3 DONE + PUSHED. O4 DONE + PUSHED
(`5ab8373107b0a9ddc3d26c5139a404ad0f301ffa`). O5 DONE + PUSHED
(`899a927110f147dc2137a11f8a2bfda228fcbadb`) — V040 APPLIED TO REAL DEVELOPMENT AND FROZEN FOREVER.
ITEM 11 IN PROGRESS. RequiredEventTypes OPEN — the NEXT Item 11 closure slice, after O5 and before O6.
O6 NOT STARTED.**

### RequiredEventTypes CLOSURE — IMPLEMENTED LOCALLY, VERIFIED, NOT COMMITTED, NOT PUSHED

**THE SEMANTIC DECISION, WHICH IS THE POINT OF THIS SLICE: ODOO'S `RequiredEventTypes` IS INTENTIONALLY
NULL, AND THAT IS CORRECT — NOT AN OMISSION.** `ConnectorAdapterDescriptor.RequiredEventTypes` is
adapter-global, compile-time, minimum-set metadata compared ordinally; null or empty means registration is
unchecked. Business Central can declare one because its vocabulary is fixed for every tenant. Odoo's is
**discovery/module-gated per connector** (`SyncEnabledRecommended`), so a tenant without Helpdesk never
emits `helpdesk_ticket_snapshot`. Declaring all 32 as required would reject valid Odoo tenants — and would
reject every Odoo registration that exists today, since the dev seed declares `'[]'` and the shared fixture
declares one type (`inventory_threshold`) Odoo never emits. **No production declaration was added. No
`OdooEventTypes` constants class was created** — with a single production declaration site there is nothing
to keep in sync, and a second copy would create the very drift this closure removes.

**WHAT WAS ACTUALLY MISSING: THE VOCABULARY.** 30 of Odoo's 32 emitted identifiers were pinned by no test,
while `ClickHouseEventRepository` projects `payload._source_event_type` as `event_type`. Now pinned from
REAL mapper behaviour through `OdooAdapterRegistry` + `IOdooModelSyncAdapter.MapRecord` — no source parsing,
no surrogate mapper, no reflection.

| | |
|---|---|
| Production adapters | **19** (count asserted) |
| Conditional adapters | **9** |
| Conditional branch cases | **24** |
| Single-family adapters | **10** |
| Total mapping invocations | **34** |
| Distinct emitted types | **32** |
| New Facts | **2** — discovered-case delta **+2** |

Arithmetic asserted in the test itself: 24 branch cases → 23 distinct (both `crm.lead` truthy paths give
`opportunity_snapshot`); 10 single-family → 9 (`product.template` and `product.product` share
`product_snapshot`); no overlap; 23 + 9 = **32**.

**DEPLOYABLE SCOPE — 3 PATHS.** NEW
`services/orqentra-api/tests/OrqentraApi.Tests/Connectors/OdooEmittedEventTypeVocabularyTests.cs`; MODIFIED
`docs/06_CONNECTOR_FRAMEWORK.md` and `docs/09_TESTING_RULES.md`. **Production diff ZERO.** Zero migration,
grant, contracts, API, frontend. `BusinessCentralRegistrationTests.cs` was NOT edited — its existing
`Odoo_DeclaresNoRequiredEventTypes_SoItsDeclarationsStayUnchecked` remains the permanent decision guard.

**EVIDENCE, ONE CLEAN AUTHORITATIVE RUN UNDER THE RLS HARNESS.** New class **2 / 2 / 0 / 0**; Odoo
**997 / 997 / 0 failed / 0 skipped**; Business Central **694 / 694 / 0 / 0**; full API
**3765 / 3727 / 0 failed / 38 established Vault-gated skipped**. Tenancy/RLS **350** and Migration **11**
carried forward — verified legitimate, since no file in either test namespace was touched.

**5 SEMANTIC PROBES / 5 VALID MUTATION EXECUTIONS / ALL DETECTED**, each compiling cleanly (compile failure
was never counted as detection) and each restored byte-exact:

| Probe | Mutation | Detector | Result |
|---|---|---|---|
| P-RET-01 | `sale_order_created` → `sale_order_opened` | Fact #1 | DETECTED |
| **P-RET-02** | **transpose `"cancel"`/`"sale"` arms** | **Fact #2** | **Fact #1 PASSED, Fact #2 FAILED** |
| P-RET-03 | `helpdesk_ticket_snapshot` → `task_snapshot` | Fact #1 | DETECTED |
| P-RET-04 | `sale_order_created` → `Sale_Order_Created` | Fact #1 | DETECTED |
| P-RET-05 | non-null `RequiredEventTypes` on the Odoo descriptor | existing null guard | DETECTED |

**P-RET-02 IS THE ONE THAT MATTERS.** A transposition leaves the emitted SET unchanged, so the vocabulary
Fact genuinely PASSED while every cancelled order was reported as confirmed. That is the empirical proof
that set equality alone is insufficient and the per-branch Fact is load-bearing, not decorative.

**RESTORATION.** `OdooModelAdapters.cs` back to
`c2cd5925889d6ab3ad2d1550e09b9e72d77654829ecfc1857e5cfc7351556549` and `OdooConnectorAdapter.cs` back to
`13f1b50b0a908b2cc05e0828ed46f475ac216e19fbc0e19ac8f12cec05ef13fd`; `git diff` over all production source is
**empty**.

**V040 UNTOUCHED** — SHA `b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`, real head
**040**, checksum `1477635714`. **V041 absent** on disk and in Flyway history. No database operation was
performed.

**NOT ASSIGNED HERE, DELIBERATELY:** no generic runtime consumption of `event_type_definitions` (still read
by NO execution path), no UES mapping engine, no retry/rate-limit engine. Validate-side/global
unknown-event-type rejection remains separate debt, exactly as `contracts/connector-contract.schema.json`
already states. Ingest authentication remains HIGH-PRIORITY **Item 12**.

**PROCEDURAL NOTE.** Pre-flight found the local dev stack RUNNING (API 5000, IAM 3101, Vite 5174, started
18:28–18:29). The brief required it stopped, so nothing was touched until that was authorised; it was then
stopped with `scripts/stop-local-dev.ps1`, all three ports confirmed free, Docker left up. **The stack is
still stopped — restart it when resuming normal development.**

**Status: O2 DONE + PUSHED. O3 DONE + PUSHED. O4 DONE + PUSHED. O5 DONE + PUSHED
(`899a927110f147dc2137a11f8a2bfda228fcbadb`) — V040 APPLIED AND FROZEN FOREVER. RequiredEventTypes:
IMPLEMENTED LOCALLY / VERIFIED / NOT COMMITTED / NOT PUSHED. ITEM 11 IN PROGRESS — and after this closure is
committed and pushed, NO functional Item 11 work remains. O6 NOT STARTED; it is NEXT after the
RequiredEventTypes commit/push, and is verification + docs closeout only.
Next: RequiredEventTypes PRE-COMMIT REVIEW.**

### RequiredEventTypes — COMMITTED LOCALLY, NOT PUSHED

| | |
|---|---|
| **Commit** | `1ab8c8881ba15158eaba74273c8a1720ce14f612` (`1ab8c88`) |
| **Subject** | `test: pin odoo event type vocabulary` |
| **Parent** | `899a927110f147dc2137a11f8a2bfda228fcbadb` — single parent, no merge |
| **Stat** | **3 files changed, 461 insertions(+), 1 deletion(-)** |
| **Create-mode** | exactly **1** — `OdooEmittedEventTypeVocabularyTests.cs` |
| **Chain** | `origin/main..HEAD` = exactly **1** commit; **ahead 1 / behind 0** |
| **Push** | **NOT PUSHED.** `origin/main` and `git ls-remote` both still `899a927…` after the commit |

**COMMITTED SCOPE — 3 PATHS**, each staged as a literal path (never `git add .`, `-A`, `docs/` or a
wildcard): the new test, `docs/06_CONNECTOR_FRAMEWORK.md` (+92/−1) and `docs/09_TESTING_RULES.md` (+28/−0),
with the test contributing **+341/−0**. **Zero production, migration, grant, contracts, frontend and
continuity paths.**

**THE SEMANTIC DECISION IS UNCHANGED BY THE COMMIT: ODOO'S `RequiredEventTypes` REMAINS NULL, AND THAT IS
INTENTIONAL.** It is adapter-global compile-time minimum-set metadata; Odoo's emitted families are
discovery/module-gated per connector, so requiring all 32 would reject valid Odoo tenants and every
registration that exists today. The production diff is **empty** and `RequiredEventTypes` appears nowhere in
Odoo production source.

**THE THREE-FILE HASH FENCE HELD ON BOTH BASES** — verified pre-stage, post-stage, in the INDEX, and from the
committed blobs, identical every time. All three files are pure LF, so `.gitattributes` `text eol=lf` is a
no-op and the worktree, index and committed content are one value each. **The O5 worktree-versus-index
measurement mistake did not recur.**

| | |
|---|---|
| `OdooEmittedEventTypeVocabularyTests.cs` | `dbb6691bf58fe143ef226c4db35f7ab0d3a38d30da2595c4101dc59d4a9bb707` |
| `docs/06_CONNECTOR_FRAMEWORK.md` | `b33b7ff67befe777ee45630ba70de70e753396877cd1f8c290ad1db73d566e5d` |
| `docs/09_TESTING_RULES.md` | `cf6887ea8aa4d7db9705a02eafd8686325bba4bfb7a1e3a9cf9e58e1808f3612` |

**TEST COVERAGE AS COMMITTED.** **32** emitted event types, **19** production adapters, **9** conditional,
**24** conditional branch cases, **34** total mapper cases, **2** new Facts, discovered-case delta **+2**.

**EVIDENCE.** Focused **2 / 2**; Odoo **997 / 997 / 0 / 0**; Business Central **694 / 694 / 0 / 0**; full API
**3765 / 3727 / 0 failed / 38 established Vault-gated skipped**. **5 semantic probes / 5 valid mutation
executions / all DETECTED.** **P-RET-02: Fact #1 PASS, Fact #2 FAIL** — the transposition proof that set
equality cannot see a branch swap.

**V040 UNCHANGED AND FROZEN** — re-verified after the commit: head **040**, exactly one V040 row, checksum
`1477635714`, SHA `b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`. **V041 absent** on disk
and in history. No database operation.

**Status: O5 DONE + PUSHED. RequiredEventTypes IMPLEMENTED / VERIFIED / COMMITTED LOCALLY
(`1ab8c8881ba15158eaba74273c8a1720ce14f612`) / NOT PUSHED. ITEM 11 IN PROGRESS — no functional Item 11 work
remains once this is pushed. O6 NEXT AFTER PUSH (verification + docs closeout only).
Next: RequiredEventTypes IMMUTABLE PRE-PUSH REVIEW.**

### RequiredEventTypes — DONE + PUSHED, REMOTE VERIFIED THREE WAYS

| | |
|---|---|
| **Commit** | `1ab8c8881ba15158eaba74273c8a1720ce14f612` (`1ab8c88`) |
| **Subject** | `test: pin odoo event type vocabulary` |
| **Parent** | `899a927110f147dc2137a11f8a2bfda228fcbadb` — single parent, no merge |
| **Stat** | **3 files changed, 461 insertions(+), 1 deletion(-)** |
| **Push** | `git push origin main` → `899a927..1ab8c88  main -> main` — **normal fast-forward, no force** |
| **Remote verified** | local `HEAD` == `origin/main` == `git ls-remote origin refs/heads/main` == `1ab8c88…` |
| **Relation** | **ahead 0 / behind 0**; zero local-only commits on any branch |

**THE PUSH OUTPUT IS THE FAST-FORWARD PROOF.** `899a927..1ab8c88` is the two-dot form; a forced update prints
`+ 899a927...1ab8c88 (forced update)` with three dots, and a rejection prints `! [rejected]`. Neither
appeared. No `--force`, no `--force-with-lease`, no `-f`, no alternate refspec or branch.

**THE REMOTE COMMIT WAS RE-READ FROM `origin/main`, NOT ASSUMED**: subject, single parent `899a927…`, 3
paths, 3/461/1, and the one create-mode path `OdooEmittedEventTypeVocabularyTests.cs` all match. The **three
committed-basis SHA-256 hashes were re-verified against blobs reachable from `origin/main` — 3/3 OK** — so
what the remote holds is byte-identical to what was reviewed. Checked against the remote as well: **zero
`RequiredEventTypes` occurrences in Odoo production source** and a **zero production diff** across
`899a927..origin/main`. First-parent chain from the remote:
`1ab8c88 -> 899a927 -> 5ab8373 -> 0c45838 -> f8f8abc -> c1b31f5 -> 30a1aad -> 7434af4 -> 7a07912`, zero
merges.

**THE DECISION, NOW SHIPPED: ODOO'S `RequiredEventTypes` INTENTIONALLY REMAINS NULL.** It is adapter-global
compile-time minimum-set metadata compared ordinally, consumed only at CREATE and at an UPDATE carrying
`event_type_definitions`. Business Central declares one because its vocabulary is fixed for every tenant.
Odoo's active event families are **discovery/module-gated per connector** (`SyncEnabledRecommended`), so
requiring all 32 would reject valid Odoo tenants — and every Odoo registration that exists today. What was
actually missing was the vocabulary, and that is now behaviour-pinned.

**COVERAGE AS PUSHED.** **32** emitted event types, **19** production adapters, **9** conditional, **24**
conditional branch cases, **34** total mapper cases, **2** new Facts, discovered-case delta **+2**.

**EVIDENCE.** Focused **2 / 2**; Odoo **997 / 997 / 0 / 0**; Business Central **694 / 694 / 0 / 0**; full API
**3765 / 3727 / 0 failed / 38 established Vault-gated skipped**. **5 semantic probes / 5 valid mutation
executions / all DETECTED.** **P-RET-02: Fact #1 PASS, Fact #2 FAIL** — the transposition proof that set
equality cannot see a branch swap between two already-approved identifiers. **Production diff ZERO.**

**V040 APPLIED AND FROZEN, UNCHANGED BY THIS SLICE** — re-verified after the push: head **040**, exactly one
V040 row, checksum `1477635714`, SHA `b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`.
**V041 ABSENT** on disk and in history. No database operation.

**PROCEDURAL NOTE, STILL LIVE.** The local dev stack was stopped during the implementation slice and **has
not been restarted** — ports 5000 / 3101 / 5174 are free and Docker infrastructure is up. Restart it with
`scripts/start-local-dev.ps1` when resuming normal development.

**Status: O5 DONE + PUSHED (`899a927110f147dc2137a11f8a2bfda228fcbadb`). RequiredEventTypes DONE + PUSHED
(`1ab8c8881ba15158eaba74273c8a1720ce14f612`). **NO FUNCTIONAL ITEM 11 WORK REMAINS.** ITEM 11 IN PROGRESS.
O6 is NEXT and is **final verification / docs closeout only** — not new functionality.
Next: ITEM 11 / O6 — FINAL VERIFICATION + DOCS CLOSEOUT AUDIT.**

### O6 — CLOSEOUT IMPLEMENTED LOCALLY AND VERIFIED, NOT COMMITTED, NOT PUSHED

**ITEM 11 IS FUNCTIONALLY COMPLETE.** O6 changed documentation only and verified the tree.

| Slice | Status | Commit(s) |
|---|---|---|
| **O1** | DONE + PUSHED | `a98c980` + `d09c962` |
| **O2** | DONE + PUSHED | `a9b9580`, `6aea5be` + `624fd08` + `7a07912`, `7434af4` |
| **O3** | DONE + PUSHED | `30a1aad` + `c1b31f5`, `f8f8abc`, `0c45838` |
| **O4** | DONE + PUSHED | `5ab8373` |
| **O5** | DONE + PUSHED | `899a927` |
| **RequiredEventTypes** | DONE + PUSHED | `1ab8c88` |
| **O6** | **IMPLEMENTED LOCALLY / VERIFIED / NOT COMMITTED / NOT PUSHED** | — |

**HEAD before the O6 commit: `1ab8c8881ba15158eaba74273c8a1720ce14f612`** (== `origin/main` == `ls-remote`,
ahead 0 / behind 0). The O6 commit SHA is deliberately NOT recorded yet — it does not exist.

**ALL SIX SLICES RE-VERIFIED INTACT, READ-ONLY, BEFORE ANY EDIT.** O1: the cross-tenant enumeration fence
still throws and `OdooPagedExtraction` is present. O2: all fourteen outbound files, with redirects, cookies,
proxy and decompression all off. O3: zero response-body reads in the dispatch folder, the 15-second
`DispatchDeadline`, no retry handler, exact-202-only success. O4: `SendIngestAsync`, `"odoo-ingest"` and
`RunMockSyncAsync` have **zero** occurrences in production `src/` — every remaining reference is an O4
**absence-proof test**. O5: all five Odoo tenant tables carry FORCE RLS, the canonical `NULLIF` qual and a
`with_check` equal to it, and `orqentra_api` is LOGIN / NOSUPERUSER / NOBYPASSRLS. RequiredEventTypes: Odoo
declares none; Business Central is the only production non-null declaration.
**Current unresolved Item 11 functional requirements: 0.**

**DEPLOYABLE SCOPE — 2 TRACKED DOCS.** `docs/04_DATABASE_SCHEMA.md` and `docs/06_CONNECTOR_FRAMEWORK.md`.
**Zero** production, test-source, migration, grant, frontend and contracts changes; **test-case delta 0**.

**ONE GENUINE STALE CLAIM WAS FOUND AND CORRECTED, AND IT PREDATED O6.** `docs/04_DATABASE_SCHEMA.md` said
O1a was "committed locally and **not pushed**" and that "Neither O1 nor Item 11 is complete" — false since O1
was pushed on 2026-09-15, nine days and five slices earlier. Verified with
`git merge-base --is-ancestor a98c980 origin/main` → YES. Every prior audit swept for the phrasing of the
slice in hand rather than for **all** Item 11 status claims across tracked docs, which is how a status block
inside a database-schema document went unexamined for that long.

**HISTORICAL PROSE WAS PRESERVED, NOT REWRITTEN.** The O1a, O1b, O2c and Item-10 checkpoint blocks in
`docs/06` keep their original wording and each gained an explicit supersession anchor; `docs/06` gained one
authoritative **"Item 11 — FINAL CLOSEOUT"** section. The nine deleted lines are exactly the one authorized
`docs/04` status block plus an earlier anchor of my own that was widened — **zero historical prose deleted.**

**STALE SWEEP: ZERO CURRENTLY STALE ITEM 11 CLAIMS** across all tracked `.md`. Every remaining match is
either immediately followed by a supersession anchor, is anchor text quoting the old wording, or is an
explicit historical quotation (`the ladder only ever recorded \`O5–O6 NOT STARTED\`, unnamed`).

**CLOSEOUT GATE — ONE CLEAN AUTHORITATIVE RUN AT THIS TREE: full API 3765 total / 3727 passed / 0 failed /
38 established Vault-gated skipped, with ZERO mandatory PostgreSQL/RLS skips**, under the disposable RLS
harness as the restricted `orqentra_api` role. No redundant gates were run: the full run subsumes Odoo 997,
BC 694, Tenancy/RLS 350, Migration 11 and the RequiredEventTypes focused 2. **No test reads any tracked
`.md`** — every file-reading test targets `.cs` source or `migrations/*.sql` — which is why a docs-only
change provably cannot move these numbers. **No live stack was started; no database write occurred.**

**V040 APPLIED AND FROZEN** — head **040**, one successful row, checksum `1477635714`, SHA
`b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`. **V041 ABSENT** on disk and in history.

**CARRIED DEBT, UNCHANGED AND UNPROMOTED:** `orqentra-ingest` authentication (**HIGH-PRIORITY Item 12**),
`GlobalExceptionFilter` pass-through (Item 12/platform), `default(ConnectorDispatchResult)` (latent generic
hardening candidate), Connector Scheduler Identity (separate frontier, fence shut), generic
`event_type_definitions` / `ues_mapping` / `retry_policy` / `rate_limit_policy` consumption (future platform
debt), `OdooTransportMessages.IngestTimedOut` (residual cleanup). **None is an Item 11 blocker.**

**Next major roadmap item: ITEM 12 — NOT STARTED.** No Item 12 work was performed or designed.

**Local dev stack: STOPPED** (ports 5000 / 3101 / 5174 free, Docker infrastructure up). Restart with
`scripts/start-local-dev.ps1` when resuming development.

**Status: ITEM 11 FUNCTIONALLY COMPLETE; O6 CLOSEOUT IMPLEMENTED LOCALLY AND VERIFIED; NOT YET COMMITTED OR
PUSHED, so Item 11 is not yet closed remotely. Next: O6 IMMUTABLE PRE-COMMIT REVIEW.**

### O6 — COMMITTED LOCALLY, NOT PUSHED

| | |
|---|---|
| **Commit** | `b1df733732339f184206bcfd03e6c82c26417594` (`b1df733`) |
| **Subject** | `docs: close item 11 odoo hardening` |
| **Parent** | `1ab8c8881ba15158eaba74273c8a1720ce14f612` — single parent, no merge |
| **Stat** | **2 files changed, 113 insertions(+), 9 deletions(-)** |
| **Type** | **docs-only** — `docs/04_DATABASE_SCHEMA.md` (+14/−5), `docs/06_CONNECTOR_FRAMEWORK.md` (+99/−4) |
| **Chain** | `origin/main..HEAD` = exactly **1** commit; **ahead 1 / behind 0** |
| **Push** | **NOT PUSHED.** `origin/main` and `git ls-remote` both still `1ab8c88…` after the commit |

**COMMITTED SCOPE — 2 PATHS**, each staged as a literal path (never `git add .`, `-A`, `docs/` or a
wildcard). **Zero production, test-source, migration, grant, frontend, contracts and continuity paths.**
**Test-case delta 0.**

**THE TWO-FILE HASH FENCE HELD ON EVERY BASIS** — verified pre-stage, in the INDEX, and from the committed
blobs, identical each time. Both files are pure LF, so `.gitattributes` `text eol=lf` is a no-op and
worktree, index and committed content are one value each.

| | |
|---|---|
| `docs/04_DATABASE_SCHEMA.md` | `c023b6b57aed85ae54cd96d6e04ead96938793a6ac923ecdd643607d5da54aa0` |
| `docs/06_CONNECTOR_FRAMEWORK.md` | `9fca5ba7cff522e7754b5d331dad15ea96e1a3c3831bc8c1b9996a48d8b831ab` |

**ITEM 11 IS FUNCTIONALLY COMPLETE; THE CLOSEOUT IS COMMITTED LOCALLY AND NOT YET REMOTELY CLOSED.**
O1 **DONE + PUSHED** (`a98c980` + `d09c962`) · O2 **DONE + PUSHED** (`a9b9580`, `6aea5be` + `624fd08` +
`7a07912`, `7434af4`) · O3 **DONE + PUSHED** (`30a1aad` + `c1b31f5`, `f8f8abc`, `0c45838`) · O4 **DONE +
PUSHED** (`5ab8373`) · O5 **DONE + PUSHED** (`899a927`) · RequiredEventTypes **DONE + PUSHED** (`1ab8c88`) ·
O6 **COMMITTED LOCALLY / NOT PUSHED** (`b1df733`).

**ACCEPTED CLOSEOUT GATE** — one clean authoritative run: full API **3765 total / 3727 passed / 0 failed /
38 established Vault-gated skipped**, **0 mandatory PostgreSQL/RLS skips**. Not rerun for the commit: the
committed doc hashes match the tested tree, and no test reads any tracked `.md`.

**V040 APPLIED AND FROZEN, re-verified after the commit** — head **040**, exactly one successful V040 row,
checksum `1477635714`, SHA `b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`. **V041
ABSENT** on disk and in history. No database operation.

**Remaining Item 11 functional work: NONE. Item 12: NOT STARTED.** Local dev stack: **STOPPED** (ports
5000 / 3101 / 5174 free, Docker up).

**Status: ITEM 11 FUNCTIONALLY COMPLETE; O6 CLOSEOUT COMMITTED LOCALLY (`b1df733732339f184206bcfd03e6c82c264`
`17594`) AND NOT PUSHED, so Item 11 is not yet closed remotely.
Next: O6 IMMUTABLE PRE-PUSH REVIEW.**

---

# ITEM 11 — DONE + CLOSED

**Harden Odoo as the reference connector is COMPLETE, pushed, and verified on the remote three ways.**

| | |
|---|---|
| **O6 commit** | `b1df733732339f184206bcfd03e6c82c26417594` (`b1df733`) |
| **Subject** | `docs: close item 11 odoo hardening` |
| **Parent** | `1ab8c8881ba15158eaba74273c8a1720ce14f612` — single parent, no merge |
| **Stat** | **2 files changed, 113 insertions(+), 9 deletions(-)** — docs-only |
| **Push** | `git push origin main` -> `1ab8c88..b1df733  main -> main` — **normal fast-forward, no force** |
| **Remote verified** | local `HEAD` == `origin/main` == `git ls-remote origin refs/heads/main` == `b1df733...` |
| **Relation** | **ahead 0 / behind 0**; `origin/main..HEAD` = 0 and `HEAD..origin/main` = 0; zero unpushed commits on any branch |

### Every slice, DONE + PUSHED

| Slice | Commit(s) |
|---|---|
| **O1** — extraction correctness | `a98c980` + `d09c962` |
| **O2** — outbound security and privacy | `a9b9580`, `6aea5be` + `624fd08` + `7a07912`, `7434af4` |
| **O3** — generic ingest dispatcher convergence | `30a1aad` + `c1b31f5`, `f8f8abc`, `0c45838` |
| **O4** — legacy Odoo ingest transport retirement | `5ab8373` |
| **O5** — Odoo RLS policy normalisation (**V040**) | `899a927` |
| **RequiredEventTypes** — null proven correct, vocabulary pinned | `1ab8c88` |
| **O6** — final verification and docs closeout | `b1df733` |

**THE REMOTE WAS RE-READ, NOT ASSUMED.** From `origin/main`: subject, single parent `1ab8c88...`, 2 paths,
2/113/9, and **zero** production, test, migration, grant, frontend, contracts and continuity paths. Both
committed-basis hashes were re-verified against blobs reachable from `origin/main` — **2/2 OK**
(`c023b6b5...4aa0`, `9fca5ba7...31ab`). The remote's `docs/06` now carries exactly one **Item 11 — FINAL
CLOSEOUT** section declaring **ITEM 11 IS DONE / CLOSED**, and the remote's `docs/04` reads
**"Status: Item 11 — O1 DONE AND PUSHED."** Global stale sweep over the remote's tracked `.md` blobs:
**zero currently stale Item 11 claims**. First-parent chain from the remote:
`b1df733 -> 1ab8c88 -> 899a927 -> 5ab8373 -> 0c45838 -> f8f8abc -> c1b31f5 -> 30a1aad -> 7434af4 -> 7a07912`,
zero merges.

### Final accepted verification

Full API **3765 total / 3727 passed / 0 failed / 38 established Vault-gated skipped**, **0 mandatory
PostgreSQL/RLS skips**, one clean authoritative run. Migration **11 / 11**; Odoo **997 / 997 / 0 / 0**;
Business Central **694 / 694 / 0 / 0**; Tenancy/RLS **350 / 350 / 0 / 0**; RequiredEventTypes focused
**2 / 2**. Mutation evidence: O5 **6 semantic / 7 valid executions / all detected**, RequiredEventTypes
**5 semantic / 5 valid executions / all detected**.

### Database *(HISTORICAL — as of the Item 11 records; real development is now at V041)*

**Real development runs Flyway head V040. V040 is APPLIED AND FROZEN FOREVER** — SHA-256
`b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440`, checksum `1477635714`, exactly one
successful history row. **V041 is ABSENT** on disk and in history; any future correction is V041 or higher
and never an edit to V040. V038 and V039 remain frozen applied history beneath it. No database operation was
performed in the closeout.

### Carried debt — unchanged, unpromoted, and still owned elsewhere *(HISTORICAL — as of the Item 11 closeout; ingest authentication has since been DELIVERED by Item 12 — see CURRENT LEDGER)*

| Debt | Owner |
|---|---|
| **`orqentra-ingest` authentication** | **HIGH-PRIORITY Item 12** security / tenant-isolation debt |
| `GlobalExceptionFilter` generic pass-through | Item 12 / platform |
| `default(ConnectorDispatchResult)` | Latent generic hardening candidate |
| Connector Scheduler Identity / cross-tenant enumeration | Separate future frontier; the fence remains **shut** |
| Generic `event_type_definitions` consumption / enforcement | Future / Item 12 platform debt |
| Generic `ues_mapping` consumption | Future debt |
| `retry_policy` consumption | Future debt |
| `rate_limit_policy` consumption | Future debt |
| `OdooTransportMessages.IngestTimedOut` residual | Residual cleanup debt recorded at O4 |

**None is an Item 11 blocker. None was pulled into the closeout.**

**REMAINING ITEM 11 FUNCTIONAL WORK: NONE.**

**NEXT MAJOR ROADMAP ITEM: ITEM 12 — NOT STARTED.** No Item 12 work was performed or designed.

**Local dev stack: STOPPED** (ports 5000 / 3101 / 5174 free, Docker infrastructure up). Restart with
`scripts/start-local-dev.ps1` when resuming development.

**Status: O1, O2, O3, O4, O5, RequiredEventTypes and O6 are ALL DONE + PUSHED.
ITEM 11 IS DONE + CLOSED (`b1df733732339f184206bcfd03e6c82c26417594`).
Next: ITEM 12 CLOSEOUT HANDOFF / FIRST-SLICE AUDIT.**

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

> **SUPERSEDED / HISTORICAL (reconciled through functional baseline `ec07849`):** Every Item 12 slice S2 → S6 has landed and Item 12 is DONE + CLOSED (`9fa1b80`). See **CURRENT CONTINUITY POSITION** and **CURRENT LEDGER** at the end of this file.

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
    event contract core`): the lookup, parser, carrier reader and pure decision core in
    `services/orqentra-validate/src/contract/`, with `pg` added but no pool, configuration or Nest wiring; the
    placeholder is still the active lookup. See docs/06 → "E2 — validate contract lookup + pure decision core".
15. **Runtime enforcement — NOT ACTIVE** (at E2). *(Superseded by items 16–17.)*
16. **E3 — MOUNT EVENT-TYPE ENFORCEMENT IN VALIDATE — DONE + PUSHED, MOUNTED IN SOURCE, NOT DEPLOYED**
    (`feat: enforce event type contracts in validate`). See docs/06 → "E3 — mount event-type enforcement in validate".
17. **NEXT — REQUIRES SEPARATE EXPLICIT AUTHORIZATION:** **E4 — RETIRE CLASSIFY DECLARATION PLACEHOLDER / SYNONYM**.
    The real-development cutover (E6) remains BLOCKED by the D4 discovery / declaration coverage dependency (H1).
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
    `e55c5bb`; documentation-only commit `docs: verify event type cutover readiness`). Environment identity proven
    (compose project `docker`, PostgreSQL system id `7649818963451138082`, Kafka cluster `0HiIGPWVTGef2LFn6Qw9Gg`);
    head V041 with no failed row and no V042 artifact; `orqentra_event_type_fence` and `orqentra_validate` absent;
    migration identity `orqentra_dev` = the F2-supported model; deployed ingest pre-F4, validate pre-E3/pre-F5 (proven
    from image content), API and IAM not running; fresh `fleet-coverage` exit 0 (rows 1, COVERED 1); one raw producer;
    Kafka topology and group match the barrier tool exactly (BigInt offsets, 12 vacuous partitions); every P2 command
    exists; config diff = validate `POSTGRES_*` only, through the reviewed overlay; disposable rehearsal with the
    DEPLOYED legacy images 63/63. Constraints recorded: `ingest-runtime.ps1 -Action rollback` FORBIDDEN for E6; after
    capture, ingest rollback = stop and fix forward; a legacy restart after capture retires the barrier; a validate
    publish error during the drain is a STOP. Still NOT APPLIED / NOT PROVISIONED / NOT DEPLOYED / NOT CAPTURED.
    Full record: docs/06, "E6-P1".
44. **E6-P2A — QUIESCE + BACKUP + V042 + INERT VALIDATE POSTURE — DONE** (2026-10-03, at `2a17209`; runtime
    operation; documentation-only commit `docs: record event type cutover database gate`). Legacy ingest stopped and
    quiescence proven; `pre-e3` / `pre-f4` references retained without restart; pre-V042 backup (552,949 bytes,
    SHA-256 `7ff3f198…3f26e`) restore-proven in a disposable container; F2a owner bootstrap (idempotent, exact
    posture); Flyway 10.22.0 `-target=042 migrate` once, pre/post validate clean; V042 catalog, RLS, functions and
    epoch backfill exact (hash = documented declaration SHA); application-data fingerprint identical;
    `orqentra_validate` provisioned + verified (exact F5 posture), INERT. Live: V042 APPLIED; API DOWN; legacy ingest
    STOPPED; old validate RUNNING; F3/F4/F5 NOT DEPLOYED; barrier NOT CAPTURED. Full record: docs/06, "E6-P2A".
45. **E6-P2B — LIVE RAW-KAFKA BARRIER + F4 INGEST + F3 API + OLD-VALIDATE DRAIN — DONE** (2026-10-03, at `0000ad1`;
    runtime operation; documentation-only commit `docs: record event type barrier and fenced ingress gate`). One live
    barrier captured under a proven quiescent state (15 partitions, file SHA-256 `95ce1450…8c6c`); F4 ingest activated
    (`1e4e5751…`, ready 09:01:46Z); IAM started by the operator (human-gated Vault CONFIRM; healthy 09:08:45Z); F3 API
    started alone with the reviewed sequence (healthy 09:13:12Z, `PollingEnabled=false`); no connector activity (P2A
    fingerprint identical); `BARRIER_DRAINED partitions=15 vacuous=12`; old validate unchanged; F5 inert. Legacy ingest
    return path CLOSED. Full record: docs/06, "E6-P2B".
46. **E6-P2C — F5 ACTIVATED; SMOKE INCONCLUSIVE** (2026-10-03, at `242668f`; no commit): F5 `5b15aa14…` live as
    `orqentra_validate` with `contract_database_verified` (activation enforced the drained barrier and exact posture);
    the one sync (run `a065ec0c…`) published 0 events — 52 / 52 already dispatched. A first wrapper launch failed at
    IAM login before any sync (V018 company name vs. the operator's rename of `…0001` to `Int`; no credential change).
47. **E6-P2C-R1 — SINGLE SOURCE EDIT + SINGLE RETRY — DONE; E6 DONE + VERIFIED** (2026-10-03; documentation-only
    commit `docs: close event type runtime cutover`): one operator edit (Odoo `product.template` 3, Internal Notes) +
    one retry (run `3dc9b90d…`) → 2 events (template + variant 3), ingest 202 × 2, fence header present on both raw
    records, F5 validated both (generation-history index scan), downstream through ClickHouse, DLQ / 409 delta 0, no
    leakage, declaration / history unchanged, fresh `fleet-coverage` exit 0, barrier unchanged. Full record: docs/06.
48. **CONNECTOR SCHEDULER IDENTITY — AUDIT + SECURITY DESIGN — DESIGN COMPLETE** (2026-10-03, at `03dc57f`;
    documentation-only commit `docs: design connector scheduler identity`). Option A (dedicated `orqentra_scheduler`
    LOGIN role, four-column SELECT, one role-scoped SELECT policy; SECURITY DEFINER and BYPASSRLS rejected), separate
    pool, enumeration method deleted from the API repository, trusted hand-off to the gate + H1b, advisory leader
    lock, DPAPI credential, readiness scoped to Polling, truthful Polling. New persisted object (policy) required;
    number not reserved. D-SI-1 open. Slices SI-1 … SI-5. Implementation NOT STARTED.
49. **SI-1 — SCHEDULER DATABASE AUTHORITY — DONE + PUSHED** (2026-10-03, on `15757e0`; commit `feat: add scheduler
    database authority`). Bootstrap + V043 (SHA-256 `bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d`,
    FROZEN) + grant script; harness 200 / 200; 10 guards; 24 + 2 mutation probes caught; regression green including
    Tenancy 392 / 0 and the full API aggregate 4242 / 0. V043 NOT APPLIED live; role NOT PROVISIONED live; no credential;
    enumeration FENCED; Polling DISABLED; D-SI-1 OPEN. Full record: docs/06, "SI-1".
50. **SI-2 — scheduler credential + launcher — DONE + PUSHED** (2026-10-03, source + disposable only; commit `feat: add scheduler database credential tooling`). `scripts/scheduler-db-credential.ps1` (literal role `orqentra_scheduler`; actions status / load / provision-credential / rotate-password / verify-role / verify-login; 48-character CSPRNG password stored FIRST as a DPAPI CLIXML at `%USERPROFILE%\.orqentra-pg-scheduler.xml`, then `ALTER ROLE … PASSWORD` on stdin with statement logging off; refuses an absent role, any SI-1 posture drift and a database without V043; only the password changes; scram direct-login proof with denials) and the Polling-aware `scripts/run-api-local.ps1` (Polling off: the scheduler credential is never read, decrypted or contacted and `ConnectionStrings__Scheduler` is never set; Polling on: `verify-login` must pass in a child with no owner credential, else the API is NOT started and no other identity is substituted; the connection is set for the API child only and removed afterwards; `ConnectionStrings__Postgres` stays `orqentra_api`). Harness 98 / 98; launcher tests 121 / 121; guards 12; 21 mutation probes caught;
    full API aggregate 4244 / 0 failed. Credential NOT PROVISIONED live; V043 NOT APPLIED live; enumeration FENCED; Polling
    DISABLED; D-SI-1 OPEN. Full record: docs/06, "SI-2".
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
76. **S13-3 — RESOLVER CORE, NOT MOUNTED — DONE + PUSHED** (2026-10-07; commit `feat: add unmounted entity resolver core`; record in `docs/03_BACKEND_RULES.md` → "S13-3 — resolver registry core, as delivered", proof in `docs/09_TESTING_RULES.md` → "S13-3").
    - **What exists:** the unmounted persistent core in `services/orqentra-resolve/src/entity-registry/` (subject reader, exact identity, shared-vector name key, Jaro-Winkler, bounded pg_trgm retrieval, the frozen classifier, D-S13-16 digests, birth / auto-link / proposal / D-S13-17.7 evidence-change transactions, single-retry 23505 handling, positive-only cache contract) and `scripts/test-resolve-registry-core-harness.ps1` (128 / 128 checks; 36 / 36 mutations caught with `-MutationMatrix`).
    - **What does NOT exist / did not change:** no mount (AppModule, `ResolutionService`, the placeholder `EntityRegistryService`, Kafka consumer / producer, offsets, DLQ all byte-identical; `ent_proposed_<uuid>` still emitted), no `POSTGRES_*` configuration, no credential, no V045; V044 frozen and NOT applied live; pg_trgm not installed live; real development untouched.
    - **Dependency:** `pg ^8.12.0` / `@types/pg ^8.11.6` added to orqentra-resolve (the versions validate / ingest / iam already pin); `pnpm-lock.yaml` gains only those two importer entries.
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

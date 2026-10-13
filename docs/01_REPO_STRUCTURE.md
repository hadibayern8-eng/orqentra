# 01 — Repository Structure

This document describes the layout of the Orqentra monorepo and the purpose of every top-level directory.

---

## Directory Map

```
orqentra/
├── apps/                   Client-facing applications
│   ├── web-dashboard/      Enterprise SaaS web application (React + TypeScript)
│   ├── marketing-site/     Public marketing website (Next.js)
│   └── mobile-app/         iOS and Android intelligence app (React Native)
│
├── services/               Backend microservices — one directory per service
│   ├── orqentra-api/       Protected resource API — validates IAM-issued JWTs (C# / .NET 8) — 114 endpoints
│   ├── orqentra-iam/       Authentication & identity owner — JWT issuance, sessions, MFA (TypeScript / NestJS)
│   ├── orqentra-ingest/    Event ingestion gateway (TypeScript / NestJS)
│   ├── orqentra-validate/  Normalization stage 1: validate + deduplicate + connector event-type contract enforcement (TypeScript / NestJS)
│   ├── orqentra-resolve/   Normalization stage 2: entity resolution (TypeScript / NestJS)
│   ├── orqentra-classify/  Normalization stage 3: rule engine + routing — no declaration authority (TypeScript / NestJS)
│   ├── orqentra-enrich/    Normalization stage 4: graph traversal + UES assembly (TypeScript / NestJS)
│   ├── orqentra-store/     Event persistence to ClickHouse (TypeScript / NestJS)
│   ├── orqentra-graph/     Entity dependency graph maintenance (TypeScript / NestJS)
│   ├── orqentra-vector/    Embedding decisions and Pinecone management (TypeScript / NestJS)
│   ├── orqentra-anomaly/   Anomaly scoring authority (C# / .NET 8)
│   ├── orqentra-correlate/ AI root cause correlation engine (TypeScript / NestJS)
│   ├── orqentra-forecast/  Forecast model evaluation (C# / .NET 8)
│   ├── orqentra-realtime/  WebSocket and SSE delivery (TypeScript / NestJS)
│   ├── orqentra-notify/    Multi-channel notification delivery (TypeScript / NestJS)
│   ├── orqentra-reports/   Incident report and PDF generation (TypeScript / NestJS)
│   └── orqentra-provision/ Tenant lifecycle orchestration (TypeScript / NestJS)
│
├── connectors/             Data source connectors — one directory per source system
│   ├── odoo/               Odoo ERP connector
│   ├── dynamics365/        Microsoft Dynamics 365 connector
│   ├── sap/                SAP ERP connector
│   ├── oracle-erp/         Oracle ERP Cloud connector
│   ├── jira/               Jira connector
│   ├── slack/              Slack connector
│   ├── teams/              Microsoft Teams connector
│   ├── gmail/              Gmail / Google Workspace connector
│   ├── exchange/           Microsoft Exchange connector
│   └── wazuh/              Wazuh SIEM connector
│
├── packages/               Shared internal libraries (not published externally)
│   ├── shared-types/       TypeScript type definitions for all services
│   ├── shared-config/      Environment config loaders and constants
│   ├── shared-logger/      Structured logging (Pino-based)
│   ├── shared-auth/        JWT validation, RBAC guards, org isolation for TypeScript services (never issues tokens)
│   └── shared-events/      Kafka producer/consumer factories and headers
│
├── contracts/              API and event contracts — source of truth for all integrations
│   ├── universal-event-schema.json       The UES JSON Schema definition
│   ├── connector-contract.schema.json    Connector registration schema
│   ├── standard-api-response.json        Standard REST response envelope
│   ├── kafka-message-headers.md          Required Kafka message headers
│   ├── error-codes.md                    All machine-readable error codes
│   └── openapi.yaml                      OpenAPI 3.1 specification
│
├── docs/                   Engineering documentation
│   ├── Orqentra_Master_Documentation.md  MASTER SOURCE OF TRUTH
│   ├── 00_IMPLEMENTATION_RULES_FOR_CLAUDE.md
│   ├── 01_REPO_STRUCTURE.md              (this file)
│   ├── 02_BUILD_ORDER.md
│   ├── 03_BACKEND_RULES.md
│   ├── 04_DATABASE_SCHEMA.md
│   ├── 05_API_SPEC.md
│   ├── 06_CONNECTOR_FRAMEWORK.md
│   ├── 07_UI_UX_SPEC.md
│   ├── 08_SECURITY_RULES.md
│   ├── 09_TESTING_RULES.md
│   ├── ORQENTRA_MASTER_CLAUDE_CODE_ROADMAP.md  LIVE EXECUTION STATUS AUTHORITY (tracked)
│   └── ORQENTRA_CONTINUITY_HANDOFF.md          Continuity handoff, kept in step with the roadmap (tracked)
│
├── infra/                  Infrastructure-as-code
│   ├── docker/             Docker Compose for local development (service overlays such as
│   │                       docker-compose.validate-db.yml are NEVER auto-merged; scripts/*-runtime.ps1 apply them)
│   │   └── postgres/operator/  Operator-run role/grant scripts (psql, migration identity) — e.g.
│   │                           orqentra_event_type_fence_grants.sql, the H1c-F2a fence-owner bootstrap that V042 requires
│   │                           (V042 refuses without it; run it before migrating to V042)
│   ├── kubernetes/         Kubernetes manifests (EKS production)
│   └── terraform/          AWS infrastructure (EKS, RDS, MSK, ElastiCache, Route53)
│
├── tools/                  Standalone operator console tools (C# / .NET 8) — never registered in the API host;
│   │                       each references orqentra-api only for its domain authority; tested in OrqentraApi.Tests
│   ├── OrqentraConnectorSecretMigration/        Legacy connector-secret → Vault migration / retirement
│   ├── OrqentraLegacySnapshotCleanup/           Removes the retained legacy Odoo configuration snapshot
│   ├── OrqentraEventTypeDeclarationPreflight/   READ-ONLY event-type preflight: declaration validity (--org / fleet)
│   │                                            and, since H1d, current-plan coverage (fleet-coverage)
│   └── OrqentraEventTypeDeclarationRepair/      Guarded one-row declaration repair (dry-run default, repair --yes)
│
├── CLAUDE.md               Claude implementation rules (checked into repo)
└── README.md               Project overview
```

**Build Order Step 13 — future files (design 2026-10-05; only S13-1's exist (2026-10-06), and no other file may be created
before its slice is authorized).** *(S13-2's files exist too since 2026-10-06.)* All of them extend existing services and directories. **No new service** is introduced. `orqentra-graph`
stays README-only until the Step 12 graph engine exists.

| Slice | Future location |
|---|---|
| S13-1 *(DONE 2026-10-06)* | `services/orqentra-api/src/OrqentraApi/Connectors/Framework/EntitySubjectTypes.cs` (approved vocabulary) and `.../Connectors/Odoo/Adapters/OdooEntitySubject.cs` (descriptor + the one stamping step), plus `EntitySubject` on `IOdooModelSyncAdapter` / `OdooAdapterBase`; tests in `tests/OrqentraApi.Tests/Connectors/OdooEntitySubjectContractTests.cs` (Business Central unchanged) |
| S13-2 *(DONE 2026-10-06)* | `migrations/postgresql/V044__entity_registry_authority.sql` (frozen, not applied live); `infra/docker/postgres/operator/orqentra_resolve_bootstrap.sql` + `orqentra_resolve_grants.sql`; the V044-conditional entity section of `orqentra_api_grants.sql`; `scripts/test-entity-registry-authority-harness.ps1`; `tests/OrqentraApi.Tests/Migration/EntityRegistryDatabaseAuthorityGuardTests.cs` |
| S13-3 *(DONE 2026-10-07; NOT MOUNTED)* | `services/orqentra-resolve/src/entity-registry/` — a NEW directory beside the still-mounted placeholder `src/entity/`: `entity-vocabulary.ts`, `subject-carrier.ts`, `name-key.ts`, `jaro-winkler.ts`, `matching-policy.ts`, `evidence-digest.ts`, `canonical-id.ts`, `registry-errors.ts`, `registry-result.ts`, `pg-entity-registry.ts`, `entity-cache.ts`, each with a `*.spec.ts`, plus `pg-entity-registry.integration.spec.ts` (disposable PostgreSQL), `entity-registry-not-mounted.spec.ts` and `entity-registry-contract.spec.ts`; no barrel `index.ts`. `scripts/test-resolve-registry-core-harness.ps1`. The `pg` dependency in `services/orqentra-resolve/package.json` |
| S13-4 *(DONE 2026-10-07; activation checked in OFF)* | `services/orqentra-resolve/src/config/resolve-env.ts` (activation gate + enabled-only `POSTGRES_*`), `src/bootstrap.ts` (startup before Nest), `src/entity-mount/` — `entity-mount.module.ts` (DI, `null` when disabled), `registry-database.ts` (bounded pool + PostgreSQL-reported posture / V044 check), `persistent-entity-resolver.ts` (PostgreSQL-confirmed cache orchestration), `redis-entity-cache-store.ts` (existing RedisService, bounded) — each with a spec, plus `mount-boundary.spec.ts` (replaces the S13-3 not-mounted spec) and `mounted-resolver.e2e.spec.ts` (disposable Kafka + Redis + PostgreSQL); modified `main.ts`, `app.module.ts` (`AppModule.forRoot`), `resolution/resolution.service.ts` (+ `resolution.service.persistent.spec.ts`), `health/health.controller.ts`; `scripts/test-resolve-mount-harness.ps1`. The legacy `src/entity/` placeholder stays for the disabled mode and ineligible events |
| S13-5 *(DONE 2026-10-07; disposable-proven, nothing live)* | `scripts/resolve-db-credential.ps1` (password / DPAPI store / read-only verification), `scripts/resolve-runtime.ps1` (preflight, render, activate, deactivate, status), `infra/docker/docker-compose.resolve-db.yml` (resolver-only overlay, never auto-merged), `scripts/lib/bounded-process.ps1` + `scripts/test-bounded-process.ps1` (trustworthy exit codes, timeouts), `scripts/test-resolve-tooling-guard.ps1` (permanent static guard), `scripts/test-resolve-credential-runtime-harness.ps1` (disposable proof + mutation matrix) — the E5 validate pattern |
| S13-6 *(DONE 2026-10-08; not deployed)* | `services/orqentra-api/src/OrqentraApi/Auth/EntityAuthorizationPolicies.cs` (EntityRead / EntityManage, registered in `OrqentraApiServiceRegistration.cs` with the repository); `Controllers/EntitiesController.cs` (rewritten: the five routes); `src/OrqentraApi/Entities/` — `EntityRegistryContracts.cs` (ids, vocabularies, read models, `IEntityRegistryRepository`), `EntityRegistryCursor.cs`, `PostgresEntityRegistryRepository.cs`, `EntityMergeAuditWriter.cs`, `Dto/EntityResponses.cs`; tests `tests/OrqentraApi.Tests/Entities/` (`EntityEndpointTests.cs`, `EntityRegistryCursorTests.cs`, `EntityApiGuardTests.cs`) and `tests/OrqentraApi.Tests/Tenancy/` (`EntityRegistryApiRlsTests.cs`, `EntityRegistryRlsFixture.cs`); harness `scripts/test-entity-api-harness.ps1` |
| S13-7 *(DONE 2026-10-09; not deployed)* | `apps/web-dashboard/src/pages/EntitiesPage.tsx` (placeholder replaced); `src/components/entities/` (`EntityRegistry.tsx`, `EntityDetailDrawer.tsx`, `MergeReviewQueue.tsx`, `ProposalDecisionDialog.tsx`, `EntityBadges.tsx`, `entityFormat.ts`); `src/services/entitiesApi.ts` (the five S13-6 routes only); `src/hooks/useEntities.ts`, `src/hooks/useEntityPermissions.ts`; `src/auth/entityPermissions.ts`; `src/types/entity.ts`; nav gating in `src/types/navigation.ts`, `src/data/placeholderNavigation.ts`, `src/layouts/Sidebar.tsx`, `src/hooks/useGlobalSearch.ts`. Tests: `src/__tests__/pages/EntitiesPage.test.tsx`, `services/entitiesApi.test.ts`, `auth/entityPermissions.test.ts`, `layouts/EntitiesNavigation.test.tsx`, `entities/entityContractGuard.test.ts` (+ `entities/entityFixtures.ts`); browser `browser/entities.pw.ts` + `browser/entityWorld.ts` (`browser/harness.ts` gained `MockReply.abort`); mutation harness `scripts/test-entity-ui-mutation-harness.ps1` |
| S13-8 *(DONE 2026-10-10; tests / harness only)* | `scripts/test-entity-registry-e2e-harness.ps1` (the disposable cross-service E2E + `-MutationMatrix`), `scripts/test-support/entity-e2e-stack.ps1` (stack operations), `scripts/test-support/entity-e2e-mutations.ps1` (the matrix), `scripts/test-entity-registry-e2e-guard.ps1` (static cross-slice guard); `apps/web-dashboard/e2e/` (`playwright.e2e.config.ts`, `tsconfig.json`, `entity-registry.e2e.pw.ts`, `entity-registry-tablet.e2e.pw.ts`, `support/` env / network gate / backend driver / `mint-token.mjs`, `fixtures/odoo-entity-subjects.json`); `services/orqentra-api/tests/OrqentraApi.Tests/Entities/EntityRegistryE2eFixtureTests.cs` (S13-1 fixture parity). No production file. |

Design authority: the `docs/03_BACKEND_RULES.md` section "Build Order Step 13".

---

## Naming Conventions

| Type | Convention | Example |
|------|-----------|---------|
| Service directories | `orqentra-{name}` | `orqentra-api` |
| Connector directories | source system or product-family name, lowercase | `dynamics365` |
| Package directories | `shared-{name}` | `shared-types` |
| Kafka topics | `orqentra.{stage}.{subtopic}` | `orqentra.raw.events.shared` |
| Redis keys | `orqentra:{domain}:{org_id}:{key}` | `orqentra:health:org_abc123` |
| PostgreSQL tables | `snake_case` | `entity_canonical` |

**A `connectors/` directory name is not an adapter identity.** These directories are standalone
connector packages (TypeScript), and several are named for a product FAMILY — `connectors/dynamics365`
covers Microsoft Dynamics 365 and is a Build-Step-7 placeholder holding only a README. An adapter's
identity is its exact `connectors.source_system` value, which is per PRODUCT and matched ordinally:
the implemented Microsoft connector is **Business Central**, identity
`dynamics365_business_central`, and it lives in-process in `orqentra-api`
(`Connectors/Dynamics365BusinessCentral/`), not under `connectors/`. (`orqentra-api`'s source-neutral connector
framework lives in `Connectors/Framework/`; the H1a event-type coverage authority is
`Connectors/Framework/EventTypeCoverage/` — not `Coverage/`, which `.gitignore` would exclude — and since H1b also
holds the run-admission `ConnectorEventTypeCoverageAdmission` the generic orchestrator consults; since H1c-F3
`Connectors/Framework/EventTypeFence/` holds the run's immutable `ConnectorEventTypeFence`; since H1c-F4 `orqentra-ingest`'s
`src/events/event-type-fence.ts` verifies it and names the raw `event_type_fence_generation` header, proved on real
PostgreSQL by `scripts/test-ingest-fence-harness.ps1`; since H1c-F5 `orqentra-validate` requires that header
(`src/validation/raw-envelope.ts`) and reads the generation's declaration history (`src/contract/pg-connector-contract-lookup.ts`),
and `services/orqentra-validate/tools/raw-backlog-barrier/` — operator tooling excluded from the image — holds the
pre-F4 raw-backlog activation barrier, proved by `scripts/test-validate-fence-harness.ps1`; since H1c
`Connectors/Framework/EventTypeCoverage/` also holds the declaration replacement guard (`ConnectorDeclarationReplacement.cs`)
and the current-plan source contract (`ConnectorCurrentPlanCoverage.cs`), with one source per adapter
(`Odoo/OdooCurrentPlanCoverageSource.cs`, `Dynamics365BusinessCentral/BusinessCentralCurrentPlanCoverageSource.cs`), and
`Connectors/Framework/Execution/IConnectorNextRunPlanReporter.cs` lets a discovery executor report its next-run plan,
proved on real PostgreSQL by `scripts/test-declaration-replacement-harness.ps1`.) Directory name and source
identity are therefore allowed to differ; `connectors.source_system` is the authority. See
`docs/06_CONNECTOR_FRAMEWORK.md`.

---

## Technology Split by Service

| Runtime | Services |
|---------|---------|
| TypeScript / NestJS | orqentra-iam, orqentra-ingest, orqentra-validate, orqentra-resolve, orqentra-classify, orqentra-enrich, orqentra-store, orqentra-graph, orqentra-vector, orqentra-correlate, orqentra-realtime, orqentra-notify, orqentra-reports, orqentra-provision |
| C# / .NET 8 | orqentra-api, orqentra-anomaly, orqentra-forecast |
| Kong (Lua) | orqentra-gateway (infra layer — not in /services) |
| Go 1.22 | Native Orqentra Agent (separate binary — not yet in this repo) |

---

## Authentication Ownership Boundaries

| Concern | Owner | Notes |
|---------|-------|-------|
| Password hashing, MFA, JWT issuance, refresh-token/session lifecycle, identity & organization-membership writes, invitation acceptance | `orqentra-iam` | Sole writer of `users` and session tables. JWKS-based key distribution is the approved target (not yet implemented); static PEM validation today. |
| JWT validation, tenant (RLS) context, resource authorization, tenant-facing resource APIs | `orqentra-api` | Protected resource API. Never issues tokens, hashes passwords, or writes sessions; may expose read-only identity views. |
| Edge JWT validation + OPA authorization, rate limiting | `orqentra-gateway` (Kong + OPA) | Approved target; gateway/OPA config lives under `infra/` and is **not yet present** in the repo. Primary edge control — backend services still enforce checks as defense in depth. |
| Shared JWT-validation / RBAC / org-isolation helpers | `packages/shared-auth` | TypeScript helpers for TypeScript services. .NET resource services (e.g., `orqentra-api`) validate the same IAM JWT contract using native .NET middleware/components. Neither is a token issuer. |

**S12-G0 (2026-10-12) — graph-related repository state (audit; nothing created).** `services/orqentra-graph`,
`services/orqentra-correlate`, `services/orqentra-provision`, `services/orqentra-anomaly` and `services/orqentra-vector`
contain a README only. Graph-related code that exists today: the enrich placeholder
`services/orqentra-enrich/src/enrich/graph/graph-traversal.service.ts` (returns `[]`) and the resolver placeholder
`services/orqentra-resolve/src/routing/routing-config.service.ts` (hardcoded `graph_engine: 'age'`). No Neo4j / AGE
dependency in any manifest, no compose service, no PostgreSQL extension source for AGE. The future layout (an AGE-capable
image source, a graph client port with AGE / Neo4j adapters, `orqentra-graph` as the sole writer, operator scripts for
identities) is proposed in `docs/03_BACKEND_RULES.md` → "S12-G0" and is not authorized yet.

**S12-G1 (2026-10-12) — AGE engine foundation (source + disposable proof; nothing mounted or cut over).** New paths:
`infra/docker/postgres/age/Dockerfile` (the pinned `postgres:16-alpine` digest + Apache AGE 1.6.0 from the SHA-512-pinned
Apache source release; **not referenced by any compose file**), `packages/shared-graph` (`@orqentra/shared-graph`: the
engine-agnostic graph client port, the AGE adapter, the per-org AGE namespace provisioner, bounds, a closed vocabulary and
typed failures — **no service, app or connector depends on it**; a static test enforces that) and
`scripts/test-graph-age-harness.ps1` (the disposable proof). The graph port lives in a shared package because the future
writer (`orqentra-graph`) and the future read-only traversers (enrich, correlate) will share one client. No Neo4j code,
no routing migration, no operator role / grant script and no credential tooling exist yet (S12-G2 … G4). Record:
`docs/03_BACKEND_RULES.md` → "S12-G1".

**S12-G2 (2026-10-12) — AGE runtime security + health (source + disposable proof; nothing mounted, provisioned or cut
over).** New paths: `infra/docker/postgres/graph/orqentra_graph_runtime.sql` (the hardened `orq_graph` wrapper schema —
future migration content, not applied anywhere live), `infra/docker/postgres/operator/orqentra_graph_bootstrap.sql` and
`orqentra_graph_grants.sql` (roles and the exact privilege surface), `scripts/graph-db-credential.ps1` (writer / reader
DPAPI credential tool) and `scripts/test-graph-db-credential.ps1`. `packages/shared-graph` is split into traversal
(`AgeTraversalClient`), mutation (`AgeMutationClient`) and provisioning (`AgeNamespaceProvisioner`) capabilities plus
`AgeGraphHealth`; it still has no consumer. Record: `docs/03_BACKEND_RULES.md` → "S12-G2".

**S12-G3 (2026-10-13) — per-organization graph routing authority (source + disposable proof; nothing applied live).**
New paths: `migrations/postgresql/V045__organization_graph_routing_authority.sql` (FROZEN SOURCE-ONLY), resolver
`src/routing/graph-route.ts` (vocabulary, `GraphRoutingError`, `servingRouteFromRows`) and `pg-graph-route-reader.ts`
(the authoritative route read; the Redis routing cache is gone), `packages/shared-graph/src/graph-routing.ts`
(`graphRouteFromRecord`, `GraphEngineSelector`, `RoutedGraphClientProvider`; still not mounted),
`scripts/test-graph-routing-harness.ps1` and `OrqentraApi.Tests/Migration/GraphRoutingAuthorityGuardTests.cs`. Record:
`docs/03_BACKEND_RULES.md` → "S12-G3".

**S12-G4 (2026-10-13) — Neo4j adapter (source + disposable proof; nothing mounted or deployed).** New paths:
`packages/shared-graph/src/neo4j/` (connection / credential derivation, the single Cypher statement site, session,
traversal, mutation, instance provisioner, authority bootstrap, health / readiness), `test/neo4j-adapter.spec.ts`,
`test/neo4j.integration.spec.ts`, `test/support/disposable-dns.ts` (test-only), `scripts/test-graph-neo4j-harness.ps1`.
`neo4j-driver` 6.2.0 added to shared-graph only (lockfile: that package and its two sub-packages). Record:
`docs/03_BACKEND_RULES.md` → "S12-G4".

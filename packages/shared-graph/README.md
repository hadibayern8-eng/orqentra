# shared-graph

Build Order Step 12 — the engine-agnostic graph client port, the Apache AGE clients, the per-organization AGE namespace
primitive and the graph health / readiness foundation. **Not mounted into any service.** Enrich keeps its `[]`
placeholder; `orqentra-graph`, `orqentra-correlate` and `orqentra-provision` have no code yet; there is no Neo4j adapter
(S12-G4). Records: `docs/03_BACKEND_RULES.md` → "S12-G1" and "S12-G2".

## Capabilities (S12-G2 split — nothing extends anything)

| port | class | database identity | future consumer |
|---|---|---|---|
| `GraphTraversalClient` (`namespaceStatus`, `traverse`) | `AgeTraversalClient` | `orqentra_graph_reader` | orqentra-enrich, orqentra-correlate |
| `GraphMutationClient` (`upsertVertex`, `upsertEdge`) | `AgeMutationClient` | `orqentra_graph_writer` | orqentra-graph |
| `GraphProvisioningClient` (`ensureNamespace`, `inspectNamespace`) | `AgeNamespaceProvisioner` | bootstrap / migration authority | orqentra-provision, operator |
| health / readiness | `AgeGraphHealth` | the runtime role being checked | every graph service |

No method accepts raw Cypher / SQL, a graph name, a schema, a label string or an endpoint.

## Runtime boundary

The runtime roles reach the graph **only** through the SECURITY DEFINER wrappers in schema `orq_graph`
(`infra/docker/postgres/graph/orqentra_graph_runtime.sql`). They have no usage on `ag_catalog`, no access to any graph
schema or table and no AGE entry point, so the reader cannot mutate the graph whatever the code does. Wrappers derive the
namespace `orq_g_<32 hex>` from the transaction tenant context (`app.current_organization_id`), accept only labels
registered by bootstrap authority, pass every value as a parameter, and never use variable-length traversal: the
traversal client runs a bounded breadth-first search of single hops, each with its own `statement_timeout`.

| module | role |
|---|---|
| `graph-client.port.ts` | the three capability interfaces |
| `organization-identity.ts` | `TrustedOrganizationId` — canonical, lower-case, non-nil UUID |
| `graph-vocabulary.ts` | closed, code-defined label vocabulary (S12-G2 has **no production vocabulary**; S13-G owns it) |
| `graph-bounds.ts` | frozen bounds: hops 1–5, result cap 100 (max 500), timeout 2000 ms (50–4000 ms) for the whole traversal |
| `graph-errors.ts` | `GraphClientError` with a closed failure code (incl. `graph_unauthorized`); never an empty result on failure |
| `age/age-statements.ts` | the only SQL the runtime clients send: fixed wrapper calls with bind parameters |
| `age/age-session.ts` | one transaction per operation; tenant context; per-statement server timeout; client deadline; destroy-on-failure |
| `age/age-traversal-client.ts` / `age/age-mutation-client.ts` | the two runtime capabilities |
| `age/age-namespace-provisioner.ts` | graph, labels, registry, ENABLE + FORCE RLS + tenant policy, org-stamp CHECK, executor grants |
| `age/age-graph-readiness.ts` | health (`SELECT 1`) and fail-closed readiness (AGE, plugin, wrapper version, identity, exact posture, namespaces, bounds, long-running backends) |

## Provisioning order (bootstrap authority; nothing of this is applied to real development yet)

1. image with AGE (`infra/docker/postgres/age`) · 2. `CREATE EXTENSION age` · 3. `infra/docker/postgres/operator/orqentra_graph_bootstrap.sql`
· 4. `infra/docker/postgres/graph/orqentra_graph_runtime.sql` · 5. `infra/docker/postgres/operator/orqentra_graph_grants.sql`
· 6. per organization `AgeNamespaceProvisioner.ensureNamespace` · 7. passwords: `scripts/graph-db-credential.ps1`.

## Tests

`pnpm --filter @orqentra/shared-graph test` runs the unit and static suites; `test/age.integration.spec.ts` runs only
under `scripts/test-graph-age-harness.ps1` (disposable PostgreSQL 16.14 + AGE 1.6.0; `-MutationMatrix` for the
non-vacuity proof).

## S12-G3 — engine selection through the per-organization route

`graph-routing.ts`: `graphRouteFromRecord(org, record)` validates an `organization_graph_routing` record (V045) and mints
a frozen `GraphRoute`; `GraphEngineSelector({ age })` selects the route's engine client for the caller's own organization
only — missing → `route_missing`, forged → `route_invalid`, other organization → `route_unauthorized`, unprovisioned →
`route_not_ready`, no adapter → `engine_unavailable`. No fallback in any direction; callers cannot name an engine,
endpoint or graph. `RoutedGraphClientProvider` reads the route on every call. Still NOT mounted; no Neo4j adapter (S12-G4).

## S12-G4 — Neo4j adapter (dedicated instance per Enterprise tenant)

`src/neo4j/`: `connectNeo4jRuntime(route, 'reader' | 'writer', provider)` (credential refs derived `<root>/reader`,
`<root>/writer` from the S12-G3 route), `connectNeo4jOperator('provisioner' | 'bootstrap', endpoint, credential)`,
`Neo4jTraversalClient`, `Neo4jMutationClient`, `Neo4jInstanceProvisioner`, `Neo4jAuthorityBootstrap`, `Neo4jGraphHealth`.
TLS (`neo4j+s`) only; tenant binding verified before every operation; exact Enterprise RBAC; AGE-compatible bounded
traversal; server-side timeouts. Server requirements: Neo4j 5.26.31 Enterprise, Bolt TLS REQUIRED, HTTP / HTTPS off,
usage reporting off, `db.transaction.monitor.check.interval` ≤ 50 ms. Still NOT mounted. Record:
`docs/03_BACKEND_RULES.md` → "S12-G4".

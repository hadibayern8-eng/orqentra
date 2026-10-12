# shared-graph

Build Order Step 12, **S12-G1** — the engine-agnostic graph client port, the Apache AGE adapter and the per-organization
AGE namespace primitive. **Not mounted into any service.** Enrich keeps its `[]` placeholder; `orqentra-graph`,
`orqentra-correlate` and `orqentra-provision` have no code yet; there is no Neo4j adapter (S12-G4 owns it). Full record:
`docs/03_BACKEND_RULES.md` → "S12-G1".

## Contents

| module | role |
|---|---|
| `graph-client.port.ts` | `GraphReader` (`namespaceStatus`, `traverse`), `GraphWriter` (+ `upsertVertex`, `upsertEdge`), `GraphNamespaceProvisioner` (`ensureNamespace`, `inspectNamespace`). No raw Cypher / SQL, graph name, schema, label string or endpoint is accepted. |
| `organization-identity.ts` | `TrustedOrganizationId` — a canonical, lower-case, non-nil UUID; the only organization input the port takes. |
| `graph-vocabulary.ts` | closed, code-defined label vocabulary (`defineGraphVocabulary`); the adapter accepts only member label objects. S12-G1 defines **no production vocabulary** (S13-G owns entity / `DEPENDS_ON`). |
| `graph-bounds.ts` | frozen bounds: hops 1–5, result cap 100 (max 500), timeout 2000 ms (50–4000 ms); invalid values fail before execution. |
| `graph-errors.ts` | `GraphClientError` with a closed failure code; never an empty result on failure. |
| `age/age-namespace.ts` | the frozen namespace format `orq_g_<32 lower-case hex of the org UUID>`. |
| `age/age-statements.ts` | the only place AGE statement text is assembled; every value is in the single agtype parameter. |
| `age/age-graph-client.ts` | the AGE adapter (one transaction per operation; tenant context; plugin LOAD; client deadline; destroy-on-failure). |
| `age/age-namespace-provisioner.ts` | bootstrap-authority namespace creation: graph, labels, ENABLE + FORCE RLS + tenant policy, org-stamp CHECK. Grants nothing. |

## Runtime requirements (AGE)

- the S12-G1 image (`infra/docker/postgres/age`) — it exposes `$libdir/plugins/age.so`, so a non-superuser can
  `LOAD '$libdir/plugins/age'`; nothing is added to `shared_preload_libraries`;
- `CREATE EXTENSION age` by bootstrap / migration authority (never by a runtime role);
- a runtime role needs `USAGE` on `ag_catalog`, `SELECT` on `ag_catalog.ag_graph`, `USAGE` on the org graph schema, DML on
  its label tables and `USAGE` on its sequences (S12-G2 owns the real identities and grants).

## Tests

`pnpm --filter @orqentra/shared-graph test` runs the unit and static suites; `test/age.integration.spec.ts` runs only
under `scripts/test-graph-age-harness.ps1` (disposable PostgreSQL 16.14 + AGE 1.6.0; `-MutationMatrix` for the
non-vacuity proof).

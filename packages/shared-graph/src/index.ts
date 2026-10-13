// Build Order Step 12 — graph engine foundation (S12-G1) + runtime security and health (S12-G2) + engine selection through
// the per-organization route (S12-G3). NOT mounted into any
// service (enrich keeps its placeholder; orqentra-graph / correlate / provision have no code yet). No Neo4j adapter
// exists; S12-G4 owns it.
export * from './graph-errors';
export * from './organization-identity';
export * from './graph-vocabulary';
export * from './graph-bounds';
export * from './graph-client.port';
export { DEADLINE_GRACE_MS } from './age/age-session';
export type { AgePool, AgePoolClient, AgeQueryResult } from './age/age-session';
export { AgeTraversalClient } from './age/age-traversal-client';
export { AgeMutationClient } from './age/age-mutation-client';
export { AgeNamespaceProvisioner, AGE_TENANT_POLICY, AGE_ORG_STAMP_CONSTRAINT } from './age/age-namespace-provisioner';
export {
  AgeGraphHealth,
  GRAPH_RUNTIME_ROLES,
  EXPECTED_AGE_VERSION,
  EXPECTED_RUNTIME_VERSION,
  RUNTIME_POSTURE_CHECKS,
  DEFAULT_LONG_RUNNING_THRESHOLD_MS,
} from './age/age-graph-readiness';
export type { GraphRuntimeRole, GraphReadinessCheck, GraphReadinessReport, GraphHealthReport } from './age/age-graph-readiness';
export { ageGraphNamespace, AGE_NAMESPACE_PATTERN, AGE_NAMESPACE_PREFIX } from './age/age-namespace';
export * from './graph-routing';

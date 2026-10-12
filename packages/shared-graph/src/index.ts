// Build Order Step 12, S12-G1 — graph engine foundation. NOT mounted into any service (enrich keeps its placeholder;
// orqentra-graph / correlate / provision have no code yet). No Neo4j adapter exists; S12-G4 owns it.
export * from './graph-errors';
export * from './organization-identity';
export * from './graph-vocabulary';
export * from './graph-bounds';
export * from './graph-client.port';
export { AgeGraphClient, DEADLINE_GRACE_MS } from './age/age-graph-client';
export type { AgePool, AgePoolClient, AgeQueryResult } from './age/age-graph-client';
export { AgeNamespaceProvisioner, AGE_TENANT_POLICY, AGE_ORG_STAMP_CONSTRAINT } from './age/age-namespace-provisioner';
export { ageGraphNamespace, AGE_NAMESPACE_PATTERN, AGE_NAMESPACE_PREFIX } from './age/age-namespace';

// Build Order Step 12 — graph engine foundation (S12-G1) + runtime security and health (S12-G2) + engine selection through
// the per-organization route (S12-G3) + the dedicated-instance Neo4j adapter (S12-G4). NOT mounted into any service
// (enrich keeps its placeholder; orqentra-graph / correlate / provision have no code yet).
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
export {
  connectNeo4jRuntime,
  connectNeo4jOperator,
  deriveNeo4jCredentialReference,
  NEO4J_RUNTIME_ROLES,
  NEO4J_PRINCIPALS,
  NEO4J_DATABASE,
} from './neo4j/neo4j-connection';
export type {
  Neo4jGraphConnection,
  Neo4jCredential,
  Neo4jCredentialProvider,
  Neo4jCredentialReference,
  Neo4jRuntimeRole,
  Neo4jAuthority,
} from './neo4j/neo4j-connection';
export { Neo4jTraversalClient } from './neo4j/neo4j-traversal-client';
export { Neo4jMutationClient } from './neo4j/neo4j-mutation-client';
export { Neo4jInstanceProvisioner } from './neo4j/neo4j-provisioning-client';
export { Neo4jAuthorityBootstrap, neo4jRoleModel } from './neo4j/neo4j-authority';
export type { Neo4jPrincipalPasswords } from './neo4j/neo4j-authority';
export { Neo4jGraphHealth, EXPECTED_NEO4J_VERSION, EXPECTED_NEO4J_EDITION } from './neo4j/neo4j-graph-readiness';

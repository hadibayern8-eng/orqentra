import type { GraphScalar } from './graph-bounds';
import type { GraphEdgeLabel, GraphVertexLabel } from './graph-vocabulary';
import type { TrustedOrganizationId } from './organization-identity';

/**
 * BUILD ORDER STEP 12 — THE ENGINE-AGNOSTIC GRAPH CLIENT PORT (S12-G1, split by capability in S12-G2). NOT MOUNTED.
 *
 * Three separate capabilities, implemented by separate classes over separate database identities, so a consumer can
 * only ever hold what it was given:
 *   GraphTraversalClient    read-only traversal          future orqentra-enrich / orqentra-correlate (reader identity)
 *   GraphMutationClient     typed idempotent upserts     future orqentra-graph (writer identity)
 *   GraphProvisioningClient namespace lifecycle          future orqentra-provision / operator (bootstrap authority)
 * No interface extends another.
 *
 * What the port deliberately does NOT accept: raw Cypher, raw SQL, a graph / namespace name, a schema, a label string,
 * an endpoint or a connection. A caller names an organization (TrustedOrganizationId only), a label object from the
 * closed vocabulary the client was built with, element keys, declared scalar properties and bounded integers. Nothing
 * here names AGE, PostgreSQL or SQL, so a Neo4j adapter (S12-G4) can implement the same contract.
 * Every method throws GraphClientError on failure; a result is only ever a success.
 */
export interface GraphVertexRef {
  readonly label: GraphVertexLabel;
  readonly key: string;
}

export interface GraphUpsertVertexCommand {
  readonly vertex: GraphVertexRef;
  readonly properties?: Readonly<Record<string, GraphScalar>>;
}

export interface GraphUpsertEdgeCommand {
  readonly label: GraphEdgeLabel;
  readonly from: GraphVertexRef;
  readonly to: GraphVertexRef;
  readonly properties?: Readonly<Record<string, GraphScalar>>;
}

export type GraphTraversalDirection = 'outbound' | 'inbound';

export interface GraphTraversalQuery {
  readonly start: GraphVertexRef;
  readonly edge: GraphEdgeLabel;
  readonly direction: GraphTraversalDirection;
  /** 1 … 5 (GRAPH_MAX_HOPS) */
  readonly maxHops: number;
  /** 1 … 500 (GRAPH_MAX_RESULT_LIMIT); default 100 */
  readonly limit?: number;
  /** 50 … 4000 ms for the WHOLE traversal (every hop shares it); default 2000 */
  readonly timeoutMs?: number;
}

export interface GraphTraversalVertex {
  readonly label: string;
  readonly key: string;
}

export interface GraphTraversalResult {
  /** false when the start vertex does not exist in the organization's namespace — a legitimate empty answer */
  readonly startFound: boolean;
  /** distinct reachable vertices (breadth first, nearest hops first), returned ordered by (key, label), at most `limit` */
  readonly vertices: readonly GraphTraversalVertex[];
  /** true when more than `limit` vertices were reachable */
  readonly truncated: boolean;
}

export type GraphNamespaceStatus = 'present' | 'absent';

/** Read-only traversal. The implementation's database identity cannot mutate the graph (S12-G2). */
export interface GraphTraversalClient {
  namespaceStatus(organizationId: TrustedOrganizationId): Promise<GraphNamespaceStatus>;
  traverse(organizationId: TrustedOrganizationId, query: GraphTraversalQuery): Promise<GraphTraversalResult>;
}

/**
 * Generic, idempotent element upserts. Identity is (organization, label, key) for a vertex and (organization, label,
 * from, to) for an edge; a replay writes the same element again, never a second one. At-least-once safe; never
 * exactly-once. No delete, no DDL.
 */
export interface GraphMutationClient {
  upsertVertex(organizationId: TrustedOrganizationId, command: GraphUpsertVertexCommand): Promise<void>;
  upsertEdge(organizationId: TrustedOrganizationId, command: GraphUpsertEdgeCommand): Promise<void>;
}

export interface GraphNamespaceInspection {
  readonly status: GraphNamespaceStatus;
  /** every registered vocabulary label exists in the namespace */
  readonly labelsComplete: boolean;
  /** every label table has the tenant policy, ENABLE + FORCE row level security and the org-stamp CHECK */
  readonly isolationComplete: boolean;
  /** the executor roles hold exactly their per-namespace table privileges (read: SELECT; write: SELECT/INSERT/UPDATE) */
  readonly executorGrants: boolean;
}

/**
 * Namespace lifecycle (bootstrap authority only, never a runtime identity). ensureNamespace is idempotent: a replay
 * creates nothing new and repairs nothing that is intact.
 */
export interface GraphProvisioningClient {
  ensureNamespace(organizationId: TrustedOrganizationId): Promise<{ readonly created: boolean }>;
  inspectNamespace(organizationId: TrustedOrganizationId): Promise<GraphNamespaceInspection>;
}

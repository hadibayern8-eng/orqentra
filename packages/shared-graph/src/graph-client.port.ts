import type { GraphScalar } from './graph-bounds';
import type { GraphEdgeLabel, GraphVertexLabel } from './graph-vocabulary';
import type { TrustedOrganizationId } from './organization-identity';

/**
 * BUILD ORDER STEP 12, S12-G1 — THE ENGINE-AGNOSTIC GRAPH CLIENT PORT. NOT MOUNTED INTO ANY SERVICE.
 *
 * What the port deliberately does NOT accept: raw Cypher, raw SQL, a graph / namespace name, a schema, a label string,
 * an endpoint or a connection. A caller names an organization (TrustedOrganizationId only), a label object from the
 * closed vocabulary the adapter was built with, element keys, declared scalar properties and bounded integers. The
 * adapter derives the namespace, the tenant context and the element stamp from the organization id itself.
 *
 * Shaped so a later Neo4j adapter (S12-G4) implements the same contract: nothing here names AGE, PostgreSQL or SQL.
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
  /** 50 … 4000 ms; default 2000 */
  readonly timeoutMs?: number;
}

export interface GraphTraversalVertex {
  readonly label: string;
  readonly key: string;
}

export interface GraphTraversalResult {
  /** false when the start vertex does not exist in the organization's namespace — a legitimate empty answer */
  readonly startFound: boolean;
  /** distinct reachable vertices, ordered by (key, label), at most `limit` */
  readonly vertices: readonly GraphTraversalVertex[];
  /** true when more than `limit` vertices were reachable */
  readonly truncated: boolean;
}

export type GraphNamespaceStatus = 'present' | 'absent';

/** Read-only traversal (the future enrich / correlate surface). */
export interface GraphReader {
  namespaceStatus(organizationId: TrustedOrganizationId): Promise<GraphNamespaceStatus>;
  traverse(organizationId: TrustedOrganizationId, query: GraphTraversalQuery): Promise<GraphTraversalResult>;
}

/**
 * Generic, idempotent element upserts (the future orqentra-graph writer surface). Identity is (organization, label,
 * key) for a vertex and (organization, label, from, to) for an edge; a replay writes the same element again, never a
 * second one. At-least-once safe; never exactly-once.
 */
export interface GraphWriter extends GraphReader {
  upsertVertex(organizationId: TrustedOrganizationId, command: GraphUpsertVertexCommand): Promise<void>;
  upsertEdge(organizationId: TrustedOrganizationId, command: GraphUpsertEdgeCommand): Promise<void>;
}

export interface GraphNamespaceInspection {
  readonly status: GraphNamespaceStatus;
  /** every declared vocabulary label exists in the namespace */
  readonly labelsComplete: boolean;
  /** every label table in the namespace has the tenant policy, ENABLE + FORCE row level security */
  readonly isolationComplete: boolean;
}

/**
 * Namespace lifecycle (the future orqentra-provision / operator surface; runs with bootstrap authority, never with a
 * runtime identity). ensureNamespace is idempotent: a replay creates nothing new and repairs nothing that is intact.
 */
export interface GraphNamespaceProvisioner {
  ensureNamespace(organizationId: TrustedOrganizationId): Promise<{ readonly created: boolean }>;
  inspectNamespace(organizationId: TrustedOrganizationId): Promise<GraphNamespaceInspection>;
}

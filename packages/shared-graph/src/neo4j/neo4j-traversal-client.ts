import { GraphClientError } from '../graph-errors';
import { assertElementKey, boundHops, boundResultLimit, boundTimeoutMs, GRAPH_DEFAULT_TIMEOUT_MS } from '../graph-bounds';
import type {
  GraphNamespaceStatus,
  GraphTraversalClient,
  GraphTraversalQuery,
  GraphTraversalResult,
  GraphTraversalVertex,
} from '../graph-client.port';
import { assertDefinedVocabulary, assertEdgeLabel, assertVertexLabel, type GraphVocabulary } from '../graph-vocabulary';
import type { TrustedOrganizationId } from '../organization-identity';
import { assertConnection, assertConnectionOrganization, neo4jInteger, type Neo4jGraphConnection } from './neo4j-connection';
import { runNeo4jWork } from './neo4j-session';
import { neo4jNeighbors, neo4jStartVertex } from './neo4j-statements';

/**
 * BUILD ORDER STEP 12, S12-G4 — READ-ONLY TRAVERSAL on a dedicated Neo4j instance. NOT MOUNTED.
 *
 * Built only on a READER connection (orqentra_graph_reader: ACCESS + MATCH + dbms.components + SHOW CONSTRAINT — Neo4j
 * itself refuses every write, schema, user or role operation for it). Semantics are the AGE adapter's (S12-G2): a bounded
 * breadth-first search of single hops (never variable-length syntax), at most maxHops ≤ 5 statements, each excluding
 * every visited vertex (cycles never re-expand) and asking only for the rows still needed (limit + 1 overall, so
 * truncation is detectable); the whole traversal is ONE read transaction whose server-side timeout is the budget.
 * Vertices are returned ordered by (key, label).
 */
export class Neo4jTraversalClient implements GraphTraversalClient {
  private readonly connection: Neo4jGraphConnection;
  private readonly vocabulary: GraphVocabulary;

  constructor(connection: Neo4jGraphConnection, vocabulary: GraphVocabulary) {
    this.connection = assertConnection(connection, 'reader');
    this.vocabulary = assertDefinedVocabulary(vocabulary);
  }

  async namespaceStatus(organizationId: TrustedOrganizationId): Promise<GraphNamespaceStatus> {
    const org = assertConnectionOrganization(this.connection, organizationId);
    try {
      await runNeo4jWork(this.connection, org, { mode: 'read', timeoutMs: GRAPH_DEFAULT_TIMEOUT_MS, checkBinding: true }, async () => undefined);
      return 'present';
    } catch (error) {
      if (error instanceof GraphClientError && error.failure === 'namespace_absent') return 'absent';
      throw error;
    }
  }

  async traverse(organizationId: TrustedOrganizationId, query: GraphTraversalQuery): Promise<GraphTraversalResult> {
    const org = assertConnectionOrganization(this.connection, organizationId);
    const startLabel = assertVertexLabel(this.vocabulary, query?.start?.label);
    const edge = assertEdgeLabel(this.vocabulary, query.edge);
    const key = assertElementKey(query.start.key);
    if (query.direction !== 'outbound' && query.direction !== 'inbound') throw new GraphClientError('invalid_request');
    const hops = boundHops(query.maxHops);
    const limit = boundResultLimit(query.limit);
    const timeoutMs = boundTimeoutMs(query.timeoutMs);
    const start = neo4jStartVertex(startLabel);
    const neighbors = neo4jNeighbors(edge, query.direction);

    return runNeo4jWork(this.connection, org, { mode: 'read', timeoutMs, checkBinding: true }, async (q) => {
      const startRows = await q(start, { organization_id: org, key });
      if (startRows.length === 0) return { startFound: false, vertices: [], truncated: false };
      const startId = startRows[0]?.['id'];
      if (startRows.length !== 1 || typeof startId !== 'string') throw new GraphClientError('query_failed');
      const visited = new Set<string>([startId]);
      const found: GraphTraversalVertex[] = [];
      let frontier: string[] = [startId];
      for (let hop = 1; hop <= hops && frontier.length > 0; hop++) {
        const needed = limit + 1 - found.length;
        if (needed <= 0) break;
        const rows = await q(neighbors, { organization_id: org, frontier, visited: [...visited], needed: neo4jInteger(needed) });
        if (rows.length > needed) throw new GraphClientError('query_failed');
        const next: string[] = [];
        for (const row of rows) {
          const id = row['id'];
          const label = row['label'];
          const vertexKey = row['key'];
          if (typeof id !== 'string' || typeof label !== 'string' || typeof vertexKey !== 'string' || visited.has(id)) {
            throw new GraphClientError('query_failed');
          }
          visited.add(id);
          next.push(id);
          found.push({ label, key: vertexKey });
        }
        frontier = next;
      }
      const ordered = [...found].sort((a, b) => (a.key < b.key ? -1 : a.key > b.key ? 1 : a.label < b.label ? -1 : a.label > b.label ? 1 : 0));
      return { startFound: true, vertices: ordered.slice(0, limit), truncated: found.length > limit };
    });
  }
}

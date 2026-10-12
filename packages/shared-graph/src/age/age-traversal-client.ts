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
import { assertTrustedOrganizationId, type TrustedOrganizationId } from '../organization-identity';
import { AGE_STATEMENTS } from './age-statements';
import { runAgeSession, type AgePool } from './age-session';

/**
 * BUILD ORDER STEP 12, S12-G2 — READ-ONLY TRAVERSAL over the hardened orq_graph reader wrappers. NOT MOUNTED.
 *
 * Built for the orqentra_graph_reader identity, which can execute ONLY namespace_present / namespace_posture /
 * vertex_id / neighbors / runtime_version / runtime_posture: it has no ag_catalog usage, no graph-schema or table
 * privilege and no writer wrapper, so it is technically unable to mutate the graph whatever this code does.
 *
 * Traversal is a bounded breadth-first search of single hops (never AGE variable-length syntax, whose engine code
 * ignores interrupts): at most maxHops (≤ 5) wrapper calls, each re-arming statement_timeout to the remaining budget,
 * each excluding every vertex already visited (cycles cannot re-expand), each asking only for the rows still needed
 * (limit + 1 overall, so truncation is detectable). Visited / frontier sets are bounded by limit + 2 ≤ 502 ids.
 */
export class AgeTraversalClient implements GraphTraversalClient {
  private readonly vocabulary: GraphVocabulary;

  constructor(
    private readonly pool: AgePool,
    vocabulary: GraphVocabulary,
  ) {
    this.vocabulary = assertDefinedVocabulary(vocabulary);
  }

  async namespaceStatus(organizationId: TrustedOrganizationId): Promise<GraphNamespaceStatus> {
    const org = assertTrustedOrganizationId(organizationId);
    return runAgeSession(this.pool, org, 'read', GRAPH_DEFAULT_TIMEOUT_MS, async (q) => {
      const present = (await q(AGE_STATEMENTS.namespacePresent)).rows[0]?.['present'];
      if (typeof present !== 'boolean') throw new GraphClientError('query_failed');
      return present ? 'present' : 'absent';
    });
  }

  async traverse(organizationId: TrustedOrganizationId, query: GraphTraversalQuery): Promise<GraphTraversalResult> {
    const org = assertTrustedOrganizationId(organizationId);
    const startLabel = assertVertexLabel(this.vocabulary, query?.start?.label);
    const edge = assertEdgeLabel(this.vocabulary, query.edge);
    const key = assertElementKey(query.start.key);
    if (query.direction !== 'outbound' && query.direction !== 'inbound') throw new GraphClientError('invalid_request');
    const hops = boundHops(query.maxHops);
    const limit = boundResultLimit(query.limit);
    const timeoutMs = boundTimeoutMs(query.timeoutMs);

    return runAgeSession(this.pool, org, 'read', timeoutMs, async (q, budget) => {
      await budget.armStatement();
      const startId = (await q(AGE_STATEMENTS.vertexId, [startLabel.name, key])).rows[0]?.['id'];
      if (startId === null || startId === undefined) return { startFound: false, vertices: [], truncated: false };
      const start = String(startId);
      const visited = new Set<string>([start]);
      const found: GraphTraversalVertex[] = [];
      let frontier: string[] = [start];
      for (let hop = 1; hop <= hops && frontier.length > 0; hop++) {
        const needed = limit + 1 - found.length;
        if (needed <= 0) break;
        await budget.armStatement();
        const rows = (await q(AGE_STATEMENTS.neighbors, [frontier, [...visited], edge.name, query.direction, needed])).rows;
        if (rows.length > needed) throw new GraphClientError('query_failed');
        const next: string[] = [];
        for (const row of rows) {
          const id = String(row['vertex_id']);
          const label = row['vertex_label'];
          const vertexKey = row['vertex_key'];
          if (typeof label !== 'string' || typeof vertexKey !== 'string' || visited.has(id)) {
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

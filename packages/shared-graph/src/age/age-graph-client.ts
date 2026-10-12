import { GraphClientError } from '../graph-errors';
import {
  assertElementKey,
  assertProperties,
  boundHops,
  boundResultLimit,
  boundTimeoutMs,
  GRAPH_DEFAULT_TIMEOUT_MS,
} from '../graph-bounds';
import type {
  GraphNamespaceStatus,
  GraphTraversalQuery,
  GraphTraversalResult,
  GraphTraversalVertex,
  GraphUpsertEdgeCommand,
  GraphUpsertVertexCommand,
  GraphWriter,
} from '../graph-client.port';
import { assertDefinedVocabulary, assertEdgeLabel, assertVertexLabel, type GraphVocabulary } from '../graph-vocabulary';
import { assertTrustedOrganizationId, type TrustedOrganizationId } from '../organization-identity';
import { classifyAgeFailure, type AgeFailurePhase } from './age-failure';
import { ageGraphNamespace } from './age-namespace';
import {
  AGE_STATEMENTS,
  parseAgtypeScalar,
  startVertexStatement,
  traversalStatement,
  upsertEdgeStatement,
  upsertVertexStatement,
} from './age-statements';

/**
 * BUILD ORDER STEP 12, S12-G1 — THE APACHE AGE ADAPTER BEHIND THE GRAPH PORT. NOT MOUNTED INTO ANY SERVICE.
 *
 * Every operation runs in ONE transaction on ONE pooled connection:
 *   BEGIN [READ ONLY] -> statement_timeout (transaction-local) -> app.current_organization_id (transaction-local,
 *   echoed back and compared) -> LOAD '$libdir/plugins/age' -> search_path -> namespace lookup -> the operation's
 *   parameterized cypher() -> COMMIT.
 * The namespace, the tenant context and the organization_id stamp on every element are all derived from the one
 * TrustedOrganizationId argument. The connection is injected (repository pattern: the caller owns credentials); this
 * module reads no environment, holds no secret and logs nothing.
 *
 * A whole-operation client deadline (timeout + DEADLINE_GRACE_MS) backs the server-side statement_timeout, so an
 * engine that stops answering still yields `query_timeout` — and the connection is destroyed, not reused. AGE 1.6.0's
 * variable-length traversal (age_vle.c / age_global_graph.c) has no CHECK_FOR_INTERRUPTS: the server honours
 * statement_timeout only between result rows, so the client deadline is the bound that always holds. Any failure
 * destroys the connection (no reuse of AGE session state after an error or a cancellation).
 */
export interface AgeQueryResult {
  readonly rows: readonly Record<string, unknown>[];
  readonly rowCount: number | null;
}
export interface AgePoolClient {
  query(text: string, values?: readonly unknown[]): Promise<AgeQueryResult>;
  release(destroy?: boolean | Error): void;
}
export interface AgePool {
  connect(): Promise<AgePoolClient>;
}

export const DEADLINE_GRACE_MS = 1000;

type Query = (text: string, values?: readonly unknown[]) => Promise<AgeQueryResult>;
type Mode = 'read' | 'write';

export class AgeGraphClient implements GraphWriter {
  private readonly vocabulary: GraphVocabulary;

  constructor(
    private readonly pool: AgePool,
    vocabulary: GraphVocabulary,
  ) {
    this.vocabulary = assertDefinedVocabulary(vocabulary);
  }

  async namespaceStatus(organizationId: TrustedOrganizationId): Promise<GraphNamespaceStatus> {
    return this.run(organizationId, 'read', GRAPH_DEFAULT_TIMEOUT_MS, false, async (_q, _graph, present) =>
      present ? 'present' : 'absent',
    );
  }

  async upsertVertex(organizationId: TrustedOrganizationId, command: GraphUpsertVertexCommand): Promise<void> {
    const org = assertTrustedOrganizationId(organizationId);
    const label = assertVertexLabel(this.vocabulary, command?.vertex?.label);
    const key = assertElementKey(command.vertex.key);
    const props = assertProperties(label.properties, command.properties);
    await this.run(org, 'write', GRAPH_DEFAULT_TIMEOUT_MS, true, async (q, graph) => {
      const text = upsertVertexStatement(graph, label.name, props.map(([n]) => n));
      const result = await q(text, [agtypeParams(org, { key }, props)]);
      if (result.rows.length !== 1) throw new GraphClientError('query_failed');
    });
  }

  async upsertEdge(organizationId: TrustedOrganizationId, command: GraphUpsertEdgeCommand): Promise<void> {
    const org = assertTrustedOrganizationId(organizationId);
    const label = assertEdgeLabel(this.vocabulary, command?.label);
    const fromLabel = assertVertexLabel(this.vocabulary, command.from?.label);
    const toLabel = assertVertexLabel(this.vocabulary, command.to?.label);
    const fromKey = assertElementKey(command.from.key);
    const toKey = assertElementKey(command.to.key);
    const props = assertProperties(label.properties, command.properties);
    await this.run(org, 'write', GRAPH_DEFAULT_TIMEOUT_MS, true, async (q, graph) => {
      const text = upsertEdgeStatement(graph, label.name, fromLabel.name, toLabel.name, props.map(([n]) => n));
      const result = await q(text, [agtypeParams(org, { from_key: fromKey, to_key: toKey }, props)]);
      if (result.rows.length === 0) throw new GraphClientError('endpoint_absent');
      if (result.rows.length !== 1) throw new GraphClientError('query_failed');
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
    return this.run(org, 'read', timeoutMs, true, async (q, graph) => {
      const params = [agtypeParams(org, { key }, [])];
      const start = await q(startVertexStatement(graph, startLabel.name), params);
      const count = parseAgtypeScalar(start.rows[0]?.['c']);
      if (typeof count !== 'number') throw new GraphClientError('query_failed');
      if (count === 0) return { startFound: false, vertices: [], truncated: false };
      const rows = await q(traversalStatement(graph, startLabel.name, edge.name, query.direction, hops, limit + 1), params);
      const vertices: GraphTraversalVertex[] = rows.rows.map((row) => {
        const l = parseAgtypeScalar(row['l']);
        const k = parseAgtypeScalar(row['k']);
        if (typeof l !== 'string' || typeof k !== 'string') throw new GraphClientError('query_failed');
        return { label: l, key: k };
      });
      return { startFound: true, vertices: vertices.slice(0, limit), truncated: vertices.length > limit };
    });
  }

  private async run<T>(
    organizationId: TrustedOrganizationId,
    mode: Mode,
    timeoutMs: number,
    requireNamespace: boolean,
    body: (q: Query, graph: string, present: boolean) => Promise<T>,
  ): Promise<T> {
    const org = assertTrustedOrganizationId(organizationId);
    const graph = ageGraphNamespace(org);
    let timer: ReturnType<typeof setTimeout> | undefined;
    const deadline = new Promise<never>((_resolve, reject) => {
      timer = setTimeout(() => reject(new GraphClientError('query_timeout')), timeoutMs + DEADLINE_GRACE_MS);
    });
    const lease: Lease = { expired: false, kill: () => undefined };
    const work = this.transaction(org, graph, mode, timeoutMs, requireNamespace, body, lease);
    try {
      return await Promise.race([work, deadline]);
    } catch (error) {
      if (error instanceof GraphClientError && error.failure === 'query_timeout') {
        // AGE 1.6.0's variable-length traversal never checks for interrupts, so a backend can outlive its
        // statement_timeout. Close the socket now: the pool must never wait on (or reuse) that connection.
        lease.expired = true;
        lease.kill();
      }
      throw error;
    } finally {
      clearTimeout(timer);
      work.catch(() => undefined);
    }
  }

  private async transaction<T>(
    org: TrustedOrganizationId,
    graph: string,
    mode: Mode,
    timeoutMs: number,
    requireNamespace: boolean,
    body: (q: Query, graph: string, present: boolean) => Promise<T>,
    lease: Lease,
  ): Promise<T> {
    let client: AgePoolClient;
    try {
      client = await this.pool.connect();
    } catch (error) {
      throw new GraphClientError('graph_unavailable', error);
    }
    let released = false;
    const release = (destroy: boolean) => {
      if (released) return;
      released = true;
      client.release(destroy ? true : undefined);
    };
    lease.kill = () => release(true);
    if (lease.expired) {
      release(true);
      throw new GraphClientError('query_timeout');
    }
    const q: Query = (text, values) => client.query(text, values);
    let phase: AgeFailurePhase = 'prepare';
    let failed = false;
    try {
      await q(AGE_STATEMENTS.begin[mode]);
      await q(AGE_STATEMENTS.statementTimeout, [String(timeoutMs)]);
      const context = await q(AGE_STATEMENTS.tenantContext, [org]);
      if (context.rows[0]?.['organization_id'] !== org) throw new GraphClientError('query_failed');
      await q(AGE_STATEMENTS.loadAge);
      await q(AGE_STATEMENTS.searchPath);
      const present = (await q(AGE_STATEMENTS.namespaceExists, [graph])).rows.length === 1;
      if (requireNamespace && !present) throw new GraphClientError('namespace_absent');
      phase = 'execute';
      const result = await body(q, graph, present);
      await q(AGE_STATEMENTS.commit);
      return result;
    } catch (error) {
      // Any failure DESTROYS the connection: AGE keeps per-session graph state, and after an error or a cancellation
      // that state is not trusted for the next operation. The rollback is best effort; closing the socket ends the
      // transaction on the server either way.
      failed = true;
      try {
        await q(AGE_STATEMENTS.rollback);
      } catch {
        // already unusable
      }
      throw classifyAgeFailure(error, phase);
    } finally {
      release(failed || lease.expired);
    }
  }
}

interface Lease {
  expired: boolean;
  kill: () => void;
}

/** The single agtype parameter: the adapter-owned stamp, the keys, then `p_<name>` for each declared property. */
function agtypeParams(
  org: TrustedOrganizationId,
  keys: Readonly<Record<string, string>>,
  props: readonly [string, unknown][],
): string {
  const params: Record<string, unknown> = { organization_id: org, ...keys };
  for (const [name, value] of props) params[`p_${name}`] = value;
  return JSON.stringify(params);
}

import { AgeTraversalClient, defineGraphVocabulary, GraphClientError, trustedOrganizationId, type TrustedOrganizationId } from '../src';
import { FakePool, happyHandler, pgError, rows, type Handler } from './support/fake-pool';
import { LINK, NODE, ORG_A, TEST_VOCABULARY } from './support/test-vocabulary';

const A = trustedOrganizationId(ORG_A);

async function failureOf(p: Promise<unknown>): Promise<string> {
  try {
    await p;
  } catch (e) {
    return e instanceof GraphClientError ? e.failure : `not-a-graph-error: ${String(e)}`;
  }
  return 'resolved';
}

const traversal = (over: Record<string, unknown> = {}) =>
  ({ start: { label: NODE, key: 'n-0' }, edge: LINK, direction: 'outbound', maxHops: 3, ...over }) as never;

/** A fake one-hop engine over an adjacency list: ids are strings, like node-postgres returns for bigint. */
function graph(adjacency: Record<string, string[]>, startId: string | null = '1'): Handler {
  return happyHandler((text, values) => {
    if (text.includes('orq_graph.vertex_id')) return rows({ id: startId });
    if (text.includes('orq_graph.neighbors')) {
      const frontier = values![0] as string[];
      const exclude = new Set(values![1] as string[]);
      const limit = values![4] as number;
      const seen = new Set<string>();
      const out = frontier.flatMap((f) => adjacency[f] ?? []).filter((id) => !exclude.has(id) && !seen.has(id) && seen.add(id));
      out.sort((x, y) => (`n-${x}` < `n-${y}` ? -1 : 1));
      return rows(...out.slice(0, limit).map((id) => ({ vertex_id: id, vertex_label: 'S12g1ProofNode', vertex_key: `n-${id}` })));
    }
    return undefined;
  });
}

describe('S12-G2 traversal client — protocol, bounded hops, parameterization', () => {
  it('PROTOCOL: REPEATABLE READ READ ONLY, timeout, echoed tenant context, then only orq_graph wrapper calls', async () => {
    const pool = new FakePool(graph({ '1': ['2'] }));
    await new AgeTraversalClient(pool, TEST_VOCABULARY).traverse(A, traversal());
    const t = pool.texts();
    expect(t.slice(0, 3)).toEqual([
      'BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ, READ ONLY',
      "SELECT set_config('statement_timeout', $1, true)",
      "SELECT set_config('app.current_organization_id', $1, true) AS organization_id",
    ]);
    expect(pool.calls[1]!.values).toEqual(['2000']);
    expect(pool.calls[2]!.values).toEqual([ORG_A]);
    expect(t[t.length - 1]).toBe('COMMIT');
    expect(t.some((x) => /cypher|ag_catalog|LOAD/i.test(x))).toBe(false);
    expect(pool.releases).toEqual([undefined]);
  });

  it('HOP-TIMEOUT-ARMED: statement_timeout is re-armed from the remaining budget before EVERY wrapper call', async () => {
    const pool = new FakePool(graph({ '1': ['2'], '2': ['3'], '3': ['4'] }));
    await new AgeTraversalClient(pool, TEST_VOCABULARY).traverse(A, traversal({ maxHops: 3, timeoutMs: 3000 }));
    const t = pool.texts();
    const wrapperCalls = t.map((x, i) => [x, i] as const).filter(([x]) => x.includes('orq_graph.'));
    expect(wrapperCalls).toHaveLength(4);
    for (const [, i] of wrapperCalls) {
      expect(t[i - 1]).toBe("SELECT set_config('statement_timeout', $1, true)");
      const armed = Number(pool.calls[i - 1]!.values![0]);
      expect(armed).toBeGreaterThan(0);
      expect(armed).toBeLessThanOrEqual(3000);
    }
  });

  it('BFS-BOUNDED: one wrapper hop per level, never more than maxHops, visited set excluded, rows requested = remaining need', async () => {
    const pool = new FakePool(graph({ '1': ['2', '3'], '2': ['1', '4'], '3': ['4', '5'], '4': ['6'], '6': ['7'] }));
    const r = await new AgeTraversalClient(pool, TEST_VOCABULARY).traverse(A, traversal({ maxHops: 2, limit: 10 }));
    expect(r.vertices.map((v) => v.key)).toEqual(['n-2', 'n-3', 'n-4', 'n-5']);
    const hops = pool.calls.filter((c) => c.text.includes('orq_graph.neighbors'));
    expect(hops).toHaveLength(2);
    expect(hops[0]!.values).toEqual([['1'], ['1'], 'S12G1_PROOF_LINK', 'outbound', 11]);
    expect(hops[1]!.values![1]).toEqual(['1', '2', '3']);
    expect(hops[1]!.values![4]).toBe(9);
  });

  it('CYCLES: a cycle never re-expands or duplicates a vertex', async () => {
    const pool = new FakePool(graph({ '1': ['2'], '2': ['3'], '3': ['1', '2'] }));
    const r = await new AgeTraversalClient(pool, TEST_VOCABULARY).traverse(A, traversal({ maxHops: 5 }));
    expect(r.vertices.map((v) => v.key)).toEqual(['n-2', 'n-3']);
    expect(pool.calls.filter((c) => c.text.includes('orq_graph.neighbors')).length).toBeLessThanOrEqual(3);
  });

  it('RESULT-CAP-GLOBAL: the cap applies across hops; limit + 1 detects truncation', async () => {
    const pool = new FakePool(graph({ '1': ['2', '3'], '2': ['4', '5'], '3': ['6', '7'] }));
    const r = await new AgeTraversalClient(pool, TEST_VOCABULARY).traverse(A, traversal({ maxHops: 5, limit: 3 }));
    expect(r.vertices).toHaveLength(3);
    expect(r.truncated).toBe(true);
    const asked = pool.calls.filter((c) => c.text.includes('orq_graph.neighbors')).map((c) => c.values![4]);
    expect(asked).toEqual([4, 2]);
  });

  it('PARAMETERIZED: label, key, ids and direction travel only as bind values', async () => {
    const pool = new FakePool(graph({ '1': [] }));
    await new AgeTraversalClient(pool, TEST_VOCABULARY).traverse(A, traversal({ start: { label: NODE, key: 'key-abc' }, direction: 'inbound' }));
    const start = pool.calls.find((c) => c.text.includes('vertex_id'))!;
    expect(start.text).toBe('SELECT orq_graph.vertex_id($1, $2) AS id');
    expect(start.values).toEqual(['S12g1ProofNode', 'key-abc']);
    for (const c of pool.calls) {
      expect(c.text).not.toContain('key-abc');
      expect(c.text).not.toContain('S12g1ProofNode');
      expect(c.text).not.toContain(ORG_A);
    }
  });

  it('BOUNDS-BEFORE-EXECUTION: invalid hops / limit / timeout / direction / key never reach the engine', async () => {
    const pool = new FakePool(graph({}));
    const client = new AgeTraversalClient(pool, TEST_VOCABULARY);
    for (const over of [
      { maxHops: 6 },
      { maxHops: 0 },
      { maxHops: -1 },
      { maxHops: 2.5 },
      { maxHops: Number.NaN },
      { limit: 501 },
      { limit: 0 },
      { timeoutMs: 4001 },
      { timeoutMs: 49 },
      { timeoutMs: Number.POSITIVE_INFINITY },
      { direction: 'both' },
      { start: { label: NODE, key: "x' OR 1=1" } },
    ]) {
      expect(await failureOf(client.traverse(A, traversal(over)))).toBe('invalid_request');
    }
    expect(pool.connects).toBe(0);
  });

  it('CLOSED-LABELS: forged or foreign-vocabulary labels are refused before any engine contact', async () => {
    const pool = new FakePool(graph({}));
    const client = new AgeTraversalClient(pool, TEST_VOCABULARY);
    const other = defineGraphVocabulary({ vertexLabels: [{ name: 'OtherNode' }], edgeLabels: [{ name: 'OTHER_LINK' }] });
    expect(await failureOf(client.traverse(A, traversal({ start: { label: { kind: 'vertex', name: 'S12g1ProofNode', properties: [] }, key: 'k' } })))).toBe('invalid_request');
    expect(await failureOf(client.traverse(A, traversal({ edge: other.edgeLabels[0] })))).toBe('invalid_request');
    expect(await failureOf(client.traverse(A, traversal({ edge: { kind: 'edge', name: 'X]-(m) DETACH DELETE m //', properties: [] } })))).toBe('invalid_request');
    expect(pool.connects).toBe(0);
  });

  it('NO-CALLER-GRAPH: caller fields (graph, namespace, cypher, sql) are ignored and never sent', async () => {
    const pool = new FakePool(graph({ '1': [] }));
    await new AgeTraversalClient(pool, TEST_VOCABULARY).traverse(
      A,
      traversal({ graph: 'orq_g_ffffffffffffffffffffffffffffffff', namespace: 'public', cypher: 'MATCH (n) DETACH DELETE n', sql: 'DROP' }),
    );
    for (const c of pool.calls) {
      expect(JSON.stringify([c.text, c.values])).not.toMatch(/ffffffff|DETACH|DROP|public/);
    }
  });

  it('INVALID-ORG-ADAPTER: an unvalidated organization id never reaches the engine', async () => {
    const pool = new FakePool(graph({}));
    const client = new AgeTraversalClient(pool, TEST_VOCABULARY);
    for (const bad of ['org-integration-test-001', 'Acme Corp', ORG_A.toUpperCase(), '', '00000000-0000-0000-0000-000000000000']) {
      expect(await failureOf(client.traverse(bad as TrustedOrganizationId, traversal()))).toBe('invalid_organization');
      expect(await failureOf(client.namespaceStatus(bad as TrustedOrganizationId))).toBe('invalid_organization');
    }
    expect(pool.connects).toBe(0);
  });

  it('EMPTY-IS-SUCCESS: absent start vertex and a start with no neighbours are ordinary successes', async () => {
    expect(await new AgeTraversalClient(new FakePool(graph({}, null)), TEST_VOCABULARY).traverse(A, traversal())).toEqual({
      startFound: false,
      vertices: [],
      truncated: false,
    });
    expect(await new AgeTraversalClient(new FakePool(graph({ '1': [] })), TEST_VOCABULARY).traverse(A, traversal())).toEqual({
      startFound: true,
      vertices: [],
      truncated: false,
    });
  });
});

describe('S12-G2 traversal client — typed failures (never an empty success)', () => {
  const failing = (match: string, code: string) =>
    new FakePool(happyHandler((t) => (t.includes(match) ? (Promise.reject(pgError(code)) as never) : t.includes('vertex_id') ? rows({ id: '1' }) : undefined)));

  it('FAIL-TYPED: wrapper / server errors map to closed codes and destroy the connection', async () => {
    const cases: [string, string, string][] = [
      ['orq_graph.vertex_id', 'OG001', 'namespace_absent'],
      ['orq_graph.vertex_id', 'OG002', 'graph_misconfigured'],
      ['orq_graph.vertex_id', 'OG003', 'invalid_request'],
      ['orq_graph.vertex_id', '42501', 'graph_unauthorized'],
      ['orq_graph.vertex_id', '42883', 'graph_misconfigured'],
      ['orq_graph.neighbors', '57014', 'query_timeout'],
      ['orq_graph.neighbors', '57P01', 'graph_unavailable'],
      ['orq_graph.neighbors', 'XX000', 'query_failed'],
    ];
    for (const [match, code, expected] of cases) {
      const pool = failing(match, code);
      expect(await failureOf(new AgeTraversalClient(pool, TEST_VOCABULARY).traverse(A, traversal()))).toBe(expected);
      expect(pool.releases).toEqual([true]);
      expect(pool.texts()).toContain('ROLLBACK');
    }
  });

  it('FAIL-TIMEOUT: a server-side cancellation is query_timeout, never an empty result', async () => {
    const pool = failing('orq_graph.neighbors', '57014');
    let caught: unknown;
    try {
      await new AgeTraversalClient(pool, TEST_VOCABULARY).traverse(A, traversal());
    } catch (e) {
      caught = e;
    }
    expect(caught).toBeInstanceOf(GraphClientError);
    expect((caught as GraphClientError).failure).toBe('query_timeout');
    expect((caught as GraphClientError).sqlState).toBe('57014');
  });

  it('FAIL-UNAVAILABLE: connection refusal is graph_unavailable', async () => {
    const pool = new FakePool(happyHandler());
    pool.connectError = Object.assign(new Error('connect ECONNREFUSED'), { code: 'ECONNREFUSED' });
    expect(await failureOf(new AgeTraversalClient(pool, TEST_VOCABULARY).traverse(A, traversal()))).toBe('graph_unavailable');
  });

  it('FAIL-DEADLINE: an engine that never answers yields query_timeout and the socket is destroyed at the deadline', async () => {
    const pool = new FakePool(happyHandler((t) => (t.includes('vertex_id') ? (new Promise(() => undefined) as never) : undefined)));
    const started = Date.now();
    expect(await failureOf(new AgeTraversalClient(pool, TEST_VOCABULARY).traverse(A, traversal({ timeoutMs: 50 })))).toBe('query_timeout');
    expect(Date.now() - started).toBeLessThan(3000);
    expect(pool.releases).toEqual([true]);
  });

  it('FAIL-QUERY-TEXT: the driver text is never carried', async () => {
    const pool = new FakePool(happyHandler((t) => (t.includes('vertex_id') ? (Promise.reject(pgError('XX000', 'secret property value 42')) as never) : undefined)));
    let caught: unknown;
    try {
      await new AgeTraversalClient(pool, TEST_VOCABULARY).traverse(A, traversal());
    } catch (e) {
      caught = e;
    }
    expect((caught as Error).message).not.toContain('secret');
    expect((caught as { cause?: unknown }).cause).toBeUndefined();
  });

  it('NAMESPACE-STATUS: present / absent come from the wrapper; a non-boolean answer is a failure', async () => {
    const present = (v: unknown) => new FakePool(happyHandler((t) => (t.includes('namespace_present') ? rows({ present: v }) : undefined)));
    expect(await new AgeTraversalClient(present(true), TEST_VOCABULARY).namespaceStatus(A)).toBe('present');
    expect(await new AgeTraversalClient(present(false), TEST_VOCABULARY).namespaceStatus(A)).toBe('absent');
    expect(await failureOf(new AgeTraversalClient(present(null), TEST_VOCABULARY).namespaceStatus(A))).toBe('query_failed');
  });
});

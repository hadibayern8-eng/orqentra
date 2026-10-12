import { AgeGraphClient, defineGraphVocabulary, GraphClientError, trustedOrganizationId, type TrustedOrganizationId } from '../src';
import { FakePool, happyHandler, pgError, rows } from './support/fake-pool';
import { LINK, NODE, ORG_A, TEST_VOCABULARY } from './support/test-vocabulary';

const A = trustedOrganizationId(ORG_A);
const NS_A = 'orq_g_' + ORG_A.split('-').join('');

async function failureOf(p: Promise<unknown>): Promise<string> {
  try {
    await p;
  } catch (e) {
    return e instanceof GraphClientError ? e.failure : `not-a-graph-error: ${String(e)}`;
  }
  return 'resolved';
}

const traversal = (over: Record<string, unknown> = {}) =>
  ({ start: { label: NODE, key: 'n-1' }, edge: LINK, direction: 'outbound', maxHops: 3, ...over }) as never;

describe('S12-G1 AGE adapter — transaction protocol and parameterization', () => {
  it('PROTOCOL: read runs BEGIN READ ONLY, timeout, echoed tenant context, LOAD plugin, search_path, namespace check', async () => {
    const pool = new FakePool(happyHandler((t) => (t.includes('count(s)') ? rows({ c: '0' }) : undefined)));
    await new AgeGraphClient(pool, TEST_VOCABULARY).traverse(A, traversal());
    const t = pool.texts();
    expect(t.slice(0, 6)).toEqual([
      'BEGIN READ ONLY',
      "SELECT set_config('statement_timeout', $1, true)",
      "SELECT set_config('app.current_organization_id', $1, true) AS organization_id",
      "LOAD '$libdir/plugins/age'",
      "SELECT set_config('search_path', 'ag_catalog, pg_catalog', true)",
      'SELECT 1 AS present FROM ag_catalog.ag_graph WHERE name = $1',
    ]);
    expect(pool.calls[1]!.values).toEqual(['2000']);
    expect(pool.calls[2]!.values).toEqual([ORG_A]);
    expect(pool.calls[5]!.values).toEqual([NS_A]);
    expect(t[t.length - 1]).toBe('COMMIT');
    expect(pool.releases).toEqual([undefined]);
  });

  it('TENANT-CONTEXT: a context that does not echo the organization fails closed', async () => {
    const pool = new FakePool(
      happyHandler((t) => (t.includes("'app.current_organization_id'") ? rows({ organization_id: 'other' }) : undefined)),
    );
    expect(await failureOf(new AgeGraphClient(pool, TEST_VOCABULARY).traverse(A, traversal()))).toBe('query_failed');
    expect(pool.texts()).not.toContain('COMMIT');
  });

  it('PARAMETERIZED: keys and property values travel only in $1, never in the statement text', async () => {
    const pool = new FakePool(happyHandler((t) => (t.includes('MERGE') ? rows({ k: '"x"' }) : undefined)));
    const client = new AgeGraphClient(pool, TEST_VOCABULARY);
    await client.upsertVertex(A, { vertex: { label: NODE, key: 'key-abc' }, properties: { proof_tag: "it's $$ a } tag", proof_rank: 2 } });
    const merge = pool.calls.find((c) => c.text.includes('MERGE'))!;
    expect(merge.text).toBe(
      `SELECT * FROM ag_catalog.cypher('${NS_A}', $$ MERGE (v:\`S12g1ProofNode\` {organization_id: $organization_id, key: $key}) ` +
        'SET v.proof_rank = $p_proof_rank, v.proof_tag = $p_proof_tag RETURN v.key $$, $1) AS (k ag_catalog.agtype)',
    );
    expect(merge.text).not.toContain('key-abc');
    expect(merge.text).not.toContain("it's");
    expect(merge.text).not.toContain('a } tag');
    expect(merge.text).not.toContain(ORG_A);
    expect(JSON.parse(merge.values![0] as string)).toEqual({
      organization_id: ORG_A,
      key: 'key-abc',
      p_proof_rank: 2,
      p_proof_tag: "it's $$ a } tag",
    });
  });

  it('ORG-STAMP: every vertex / edge / traversal statement constrains organization_id from the trusted org', async () => {
    const pool = new FakePool(
      happyHandler((t) => {
        if (t.includes('count(s)')) return rows({ c: '1' });
        if (t.includes('MERGE (a)')) return rows({ o: `"${ORG_A}"` });
        if (t.includes('MERGE (v')) return rows({ k: '"n-1"' });
        return undefined;
      }),
    );
    const client = new AgeGraphClient(pool, TEST_VOCABULARY);
    await client.upsertVertex(A, { vertex: { label: NODE, key: 'n-1' } });
    await client.upsertEdge(A, { label: LINK, from: { label: NODE, key: 'n-1' }, to: { label: NODE, key: 'n-2' } });
    await client.traverse(A, traversal());
    const cyphers = pool.calls.filter((c) => c.text.includes('ag_catalog.cypher('));
    expect(cyphers).toHaveLength(4);
    for (const c of cyphers) {
      expect(c.text).toContain('{organization_id: $organization_id');
      expect(JSON.parse(c.values![0] as string).organization_id).toBe(ORG_A);
    }
    const walk = cyphers[3]!.text;
    expect(walk).toContain('[:`S12G1_PROOF_LINK`*1..3 {organization_id: $organization_id}]->');
    expect(walk).toContain('WHERE m.organization_id = $organization_id AND id(m) <> id(s)');
  });

  it('HOP-LITERAL: the variable-length bound in the text is the validated hop count, never above 5', async () => {
    const pool = new FakePool(happyHandler((t) => (t.includes('count(s)') ? rows({ c: '1' }) : undefined)));
    const client = new AgeGraphClient(pool, TEST_VOCABULARY);
    await client.traverse(A, traversal({ maxHops: 5, direction: 'inbound', limit: 7 }));
    const walk = pool.calls.find((c) => c.text.includes('*1..'))!.text;
    expect(walk).toContain('<-[:`S12G1_PROOF_LINK`*1..5 {organization_id: $organization_id}]-');
    expect(walk).toContain('LIMIT 8');
  });

  it('BOUNDS-BEFORE-EXECUTION: invalid hops / limit / timeout / direction never reach the engine', async () => {
    const pool = new FakePool(happyHandler());
    const client = new AgeGraphClient(pool, TEST_VOCABULARY);
    for (const over of [
      { maxHops: 6 },
      { maxHops: 0 },
      { maxHops: -1 },
      { maxHops: 2.5 },
      { limit: 501 },
      { limit: 0 },
      { limit: -3 },
      { timeoutMs: 4001 },
      { timeoutMs: 0 },
      { timeoutMs: Number.POSITIVE_INFINITY },
      { direction: 'both' },
      { start: { label: NODE, key: "x' OR 1=1" } },
    ]) {
      expect(await failureOf(client.traverse(A, traversal(over)))).toBe('invalid_request');
    }
    expect(pool.connects).toBe(0);
  });

  it('CLOSED-LABELS: forged or foreign-vocabulary labels are refused before any engine contact', async () => {
    const pool = new FakePool(happyHandler());
    const client = new AgeGraphClient(pool, TEST_VOCABULARY);
    const other = defineGraphVocabulary({ vertexLabels: [{ name: 'OtherNode' }], edgeLabels: [{ name: 'OTHER_LINK' }] });
    const forgedVertex = { kind: 'vertex', name: 'S12g1ProofNode', properties: [] };
    const injected = { kind: 'vertex', name: 'X`) DETACH DELETE (n', properties: [] };
    expect(await failureOf(client.upsertVertex(A, { vertex: { label: forgedVertex as never, key: 'k' } }))).toBe('invalid_request');
    expect(await failureOf(client.upsertVertex(A, { vertex: { label: injected as never, key: 'k' } }))).toBe('invalid_request');
    expect(await failureOf(client.upsertVertex(A, { vertex: { label: other.vertexLabels[0]!, key: 'k' } }))).toBe('invalid_request');
    expect(await failureOf(client.traverse(A, traversal({ edge: other.edgeLabels[0] })))).toBe('invalid_request');
    expect(await failureOf(client.traverse(A, traversal({ edge: { kind: 'edge', name: 'S12G1_PROOF_LINK', properties: [] } })))).toBe(
      'invalid_request',
    );
    expect(pool.connects).toBe(0);
  });

  it('NO-CALLER-GRAPH: extra caller fields (graph, namespace, cypher, query) are ignored, never used', async () => {
    const pool = new FakePool(happyHandler((t) => (t.includes('count(s)') ? rows({ c: '0' }) : undefined)));
    const client = new AgeGraphClient(pool, TEST_VOCABULARY);
    await client.traverse(
      A,
      traversal({ graph: 'orq_g_ffffffffffffffffffffffffffffffff', namespace: 'public', cypher: 'MATCH (n) DETACH DELETE n', query: 'DROP' }),
    );
    for (const c of pool.calls) {
      expect(c.text).not.toContain('ffffffff');
      expect(c.text).not.toContain('DETACH');
      expect(c.text).not.toContain('DROP');
    }
    expect(pool.calls.find((c) => c.text.includes('ag_graph'))!.values).toEqual([NS_A]);
  });

  it('INVALID-ORG-ADAPTER: an unvalidated organization id never reaches the engine', async () => {
    const pool = new FakePool(happyHandler());
    const client = new AgeGraphClient(pool, TEST_VOCABULARY);
    for (const bad of ['org-integration-test-001', 'Acme Corp', ORG_A.toUpperCase(), '', '00000000-0000-0000-0000-000000000000']) {
      expect(await failureOf(client.traverse(bad as TrustedOrganizationId, traversal()))).toBe('invalid_organization');
      expect(await failureOf(client.namespaceStatus(bad as TrustedOrganizationId))).toBe('invalid_organization');
    }
    expect(pool.connects).toBe(0);
  });

  it('UNDEFINED-VOCABULARY: the adapter refuses a vocabulary not produced by defineGraphVocabulary', () => {
    expect(() => new AgeGraphClient(new FakePool(happyHandler()), { vertexLabels: [], edgeLabels: [] })).toThrow(GraphClientError);
  });
});

describe('S12-G1 AGE adapter — typed failures (never an empty success)', () => {
  it('FAIL-UNAVAILABLE: connection refusal / loss is graph_unavailable', async () => {
    const pool = new FakePool(happyHandler());
    pool.connectError = Object.assign(new Error('connect ECONNREFUSED 127.0.0.1:1'), { code: 'ECONNREFUSED' });
    expect(await failureOf(new AgeGraphClient(pool, TEST_VOCABULARY).traverse(A, traversal()))).toBe('graph_unavailable');
    const lost = new FakePool(() => {
      throw new Error('Connection terminated unexpectedly');
    });
    expect(await failureOf(new AgeGraphClient(lost, TEST_VOCABULARY).traverse(A, traversal()))).toBe('graph_unavailable');
    const shutdown = new FakePool(happyHandler((t) => (t.includes('count(s)') ? Promise.reject(pgError('57P01')) as never : undefined)));
    expect(await failureOf(new AgeGraphClient(shutdown, TEST_VOCABULARY).traverse(A, traversal()))).toBe('graph_unavailable');
  });

  it('FAIL-NAMESPACE-ABSENT: missing namespace is namespace_absent (lookup or AGE 3F000), not empty', async () => {
    const missing = new FakePool(happyHandler((t) => (t.includes('ag_graph WHERE name') ? rows() : undefined)));
    expect(await failureOf(new AgeGraphClient(missing, TEST_VOCABULARY).traverse(A, traversal()))).toBe('namespace_absent');
    expect(missing.texts().some((t) => t.includes('cypher('))).toBe(false);
    const raced = new FakePool(happyHandler((t) => (t.includes('count(s)') ? Promise.reject(pgError('3F000')) as never : undefined)));
    expect(await failureOf(new AgeGraphClient(raced, TEST_VOCABULARY).traverse(A, traversal()))).toBe('namespace_absent');
    expect(await new AgeGraphClient(new FakePool(happyHandler((t) => (t.includes('ag_graph WHERE name') ? rows() : undefined))), TEST_VOCABULARY).namespaceStatus(A)).toBe('absent');
  });

  it('FAIL-MISCONFIGURED: AGE plugin / catalog absent or privilege denied is graph_misconfigured', async () => {
    for (const code of ['58P01', '42P01', '42501']) {
      const pool = new FakePool(happyHandler((t) => (t.startsWith('LOAD') ? Promise.reject(pgError(code)) as never : undefined)));
      expect(await failureOf(new AgeGraphClient(pool, TEST_VOCABULARY).traverse(A, traversal()))).toBe('graph_misconfigured');
    }
    const noCatalog = new FakePool(happyHandler((t) => (t.includes('ag_graph WHERE name') ? Promise.reject(pgError('3F000')) as never : undefined)));
    expect(await failureOf(new AgeGraphClient(noCatalog, TEST_VOCABULARY).traverse(A, traversal()))).toBe('graph_misconfigured');
  });

  it('FAIL-TIMEOUT: server statement_timeout (57014) is query_timeout', async () => {
    const pool = new FakePool(happyHandler((t) => (t.includes('*1..') ? Promise.reject(pgError('57014')) as never : t.includes('count(s)') ? rows({ c: '1' }) : undefined)));
    expect(await failureOf(new AgeGraphClient(pool, TEST_VOCABULARY).traverse(A, traversal()))).toBe('query_timeout');
    expect(pool.texts()).toContain('ROLLBACK');
  });

  it('FAIL-DEADLINE: an engine that never answers still yields query_timeout, and the connection is destroyed', async () => {
    const pool = new FakePool(happyHandler((t) => (t.includes('count(s)') ? (new Promise(() => undefined) as never) : undefined)));
    const started = Date.now();
    expect(await failureOf(new AgeGraphClient(pool, TEST_VOCABULARY).traverse(A, traversal({ timeoutMs: 50 })))).toBe('query_timeout');
    expect(Date.now() - started).toBeLessThan(3000);
    // destroyed AT the deadline, while the query is still outstanding — the pool is never wedged by a runaway backend
    expect(pool.releases).toEqual([true]);
  });

  it('FAIL-QUERY: any other execution error is query_failed; the driver text is not carried', async () => {
    const pool = new FakePool(happyHandler((t) => (t.includes('count(s)') ? Promise.reject(pgError('XX000', 'secret property value 42')) as never : undefined)));
    let caught: unknown;
    try {
      await new AgeGraphClient(pool, TEST_VOCABULARY).traverse(A, traversal());
    } catch (e) {
      caught = e;
    }
    expect(caught).toBeInstanceOf(GraphClientError);
    expect((caught as GraphClientError).failure).toBe('query_failed');
    expect((caught as GraphClientError).sqlState).toBe('XX000');
    expect((caught as Error).message).not.toContain('secret');
    expect((caught as { cause?: unknown }).cause).toBeUndefined();
    // a connection that saw a failure is destroyed, never returned to the pool for reuse
    expect(pool.releases).toEqual([true]);
  });

  it('FAIL-ENDPOINT: an edge upsert with a missing endpoint is endpoint_absent, not a silent no-op', async () => {
    const pool = new FakePool(happyHandler());
    const client = new AgeGraphClient(pool, TEST_VOCABULARY);
    expect(await failureOf(client.upsertEdge(A, { label: LINK, from: { label: NODE, key: 'a' }, to: { label: NODE, key: 'zz' } }))).toBe(
      'endpoint_absent',
    );
    expect(pool.texts()).toContain('ROLLBACK');
  });

  it('EMPTY-IS-SUCCESS: a present start with nothing reachable is an ordinary empty success', async () => {
    const pool = new FakePool(happyHandler((t) => (t.includes('count(s)') ? rows({ c: '1' }) : undefined)));
    expect(await new AgeGraphClient(pool, TEST_VOCABULARY).traverse(A, traversal())).toEqual({ startFound: true, vertices: [], truncated: false });
    const absentStart = new FakePool(happyHandler((t) => (t.includes('count(s)') ? rows({ c: '0' }) : undefined)));
    expect(await new AgeGraphClient(absentStart, TEST_VOCABULARY).traverse(A, traversal())).toEqual({
      startFound: false,
      vertices: [],
      truncated: false,
    });
  });

  it('TRUNCATION: limit + 1 rows are fetched and only limit returned, flagged truncated', async () => {
    const many = Array.from({ length: 4 }, (_, i) => ({ l: '"S12g1ProofNode"', k: `"n-${i}"` }));
    const pool = new FakePool(happyHandler((t) => (t.includes('count(s)') ? rows({ c: '1' }) : t.includes('*1..') ? rows(...many) : undefined)));
    const r = await new AgeGraphClient(pool, TEST_VOCABULARY).traverse(A, traversal({ limit: 3 }));
    expect(r.vertices).toHaveLength(3);
    expect(r.truncated).toBe(true);
  });
});

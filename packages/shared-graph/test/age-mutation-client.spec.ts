import { AgeMutationClient, GraphClientError, trustedOrganizationId, type TrustedOrganizationId } from '../src';
import { FakePool, happyHandler, pgError, rows } from './support/fake-pool';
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

describe('S12-G2 mutation client — typed upserts through the writer wrappers', () => {
  it('UPSERT-PROTOCOL: write transaction, echoed tenant context, one fixed wrapper call, values only as parameters', async () => {
    const pool = new FakePool(happyHandler());
    await new AgeMutationClient(pool, TEST_VOCABULARY).upsertVertex(A, {
      vertex: { label: NODE, key: 'key-abc' },
      properties: { proof_tag: "it's $$ a } tag", proof_rank: 2 },
    });
    const t = pool.texts();
    expect(t[0]).toBe('BEGIN');
    const call = pool.calls.find((c) => c.text.includes('upsert_vertex'))!;
    expect(call.text).toBe('SELECT orq_graph.upsert_vertex($1, $2, $3::jsonb)');
    expect(call.values![0]).toBe('S12g1ProofNode');
    expect(call.values![1]).toBe('key-abc');
    expect(JSON.parse(call.values![2] as string)).toEqual({ proof_rank: 2, proof_tag: "it's $$ a } tag" });
    expect(t.some((x) => /cypher|ag_catalog/i.test(x))).toBe(false);
    expect(t[t.length - 1]).toBe('COMMIT');
  });

  it('UPSERT-EDGE: endpoint absent (wrapper false) is endpoint_absent, written true is success', async () => {
    const answer = (written: unknown) => new FakePool(happyHandler((t) => (t.includes('upsert_edge') ? rows({ written }) : undefined)));
    const cmd = { label: LINK, from: { label: NODE, key: 'a' }, to: { label: NODE, key: 'b' }, properties: { proof_weight: 0.5 } };
    const ok = answer(true);
    await new AgeMutationClient(ok, TEST_VOCABULARY).upsertEdge(A, cmd);
    expect(ok.calls.find((c) => c.text.includes('upsert_edge'))!.values).toEqual(['S12G1_PROOF_LINK', 'S12g1ProofNode', 'a', 'S12g1ProofNode', 'b', '{"proof_weight":0.5}']);
    expect(await failureOf(new AgeMutationClient(answer(false), TEST_VOCABULARY).upsertEdge(A, cmd))).toBe('endpoint_absent');
    expect(await failureOf(new AgeMutationClient(answer(null), TEST_VOCABULARY).upsertEdge(A, cmd))).toBe('query_failed');
  });

  it('UPSERT-VALIDATION: undeclared / reserved / non-scalar properties and bad keys never reach the engine', async () => {
    const pool = new FakePool(happyHandler());
    const client = new AgeMutationClient(pool, TEST_VOCABULARY);
    for (const properties of [{ organization_id: 'x' }, { key: 'x' }, { undeclared: 1 }, { proof_tag: { a: 1 } }, { proof_tag: 'x'.repeat(257) }]) {
      expect(await failureOf(client.upsertVertex(A, { vertex: { label: NODE, key: 'k' }, properties: properties as never }))).toBe('invalid_request');
    }
    expect(await failureOf(client.upsertVertex(A, { vertex: { label: NODE, key: "x'); DROP" } }))).toBe('invalid_request');
    expect(await failureOf(client.upsertVertex('Acme' as TrustedOrganizationId, { vertex: { label: NODE, key: 'k' } }))).toBe('invalid_organization');
    expect(pool.connects).toBe(0);
  });

  it('UPSERT-UNAUTHORIZED: a 42501 from the database is graph_unauthorized and the connection is destroyed', async () => {
    const pool = new FakePool(happyHandler((t) => (t.includes('upsert_vertex') ? (Promise.reject(pgError('42501')) as never) : undefined)));
    expect(await failureOf(new AgeMutationClient(pool, TEST_VOCABULARY).upsertVertex(A, { vertex: { label: NODE, key: 'k' } }))).toBe('graph_unauthorized');
    expect(pool.releases).toEqual([true]);
  });
});

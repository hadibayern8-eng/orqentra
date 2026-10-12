import { randomUUID } from 'crypto';
import { Pool, type PoolClient } from 'pg';
import {
  AgeGraphClient,
  AgeNamespaceProvisioner,
  ageGraphNamespace,
  AGE_NAMESPACE_PATTERN,
  GraphClientError,
  trustedOrganizationId,
  type TrustedOrganizationId,
} from '../src';
import { LINK, NODE, TEST_VOCABULARY } from './support/test-vocabulary';

/**
 * S12-G1 DISPOSABLE INTEGRATION PROOF against real PostgreSQL 16.14 + Apache AGE 1.6.0
 * (scripts/test-graph-age-harness.ps1 starts the cluster from the S12-G1 image, runs Flyway V001 -> V044 and
 * CREATE EXTENSION age, creates the two proof-only roles, and supplies these variables; it refuses any database whose
 * name does not end in graph_age_test). Skipped when the variables are absent; the harness requires zero skips.
 *
 * Organizations are fresh random synthetic UUIDs per run, so every run provisions brand-new namespaces with the
 * provisioner under test. Labels and data are test-only (S12g1ProofNode / S12G1_PROOF_LINK); no domain data.
 *
 * Grants below are PROOF-ONLY, issued by the disposable bootstrap identity; the runtime identities and their grants are
 * S12-G2. Proof roles: LOGIN NOSUPERUSER NOBYPASSRLS NOINHERIT, own nothing.
 */
const env = process.env;
const KEYS = ['HOST', 'PORT', 'DATABASE', 'ADMIN_USER', 'ADMIN_PASSWORD', 'WRITER_USER', 'WRITER_PASSWORD', 'READER_USER', 'READER_PASSWORD'];
const v = (k: string) => env[`ORQENTRA_GRAPH_AGE_TEST_${k}`] ?? '';
const enabled = KEYS.every((k) => v(k) !== '') && /graph_age_test$/.test(v('DATABASE'));
const suite = enabled ? describe : describe.skip;

const pool = (user: string, password: string, port = Number(v('PORT'))) =>
  new Pool({ host: v('HOST'), port, database: v('DATABASE'), user, password, max: 2, connectionTimeoutMillis: 5000 });

const org = () => trustedOrganizationId(randomUUID());
const A = org();
const B = org();
const C = org(); // dense graph for the real timeout
const X = org(); // caveat namespace: stamp CHECK deliberately removed to expose AGE's WITH CHECK bypass
const D = org(); // never provisioned
const NS = (o: TrustedOrganizationId) => ageGraphNamespace(o);

interface Attempt {
  readonly ok: boolean;
  readonly code: string | null;
  readonly rows: readonly Record<string, unknown>[];
  readonly rowCount: number;
}

/** One statement in its own transaction under the given tenant context (null = unset); commits only on success. */
async function attempt(p: Pool, context: string | null, sql: string, values: unknown[] = [], readOnly = false): Promise<Attempt> {
  const c: PoolClient = await p.connect();
  try {
    await c.query(readOnly ? 'BEGIN READ ONLY' : 'BEGIN');
    await c.query("LOAD '$libdir/plugins/age'");
    await c.query("SELECT set_config('search_path', 'ag_catalog, pg_catalog', true)");
    if (context !== null) await c.query("SELECT set_config('app.current_organization_id', $1, true)", [context]);
    try {
      const r = await c.query(sql, values);
      await c.query('COMMIT');
      return { ok: true, code: null, rows: r.rows, rowCount: r.rowCount ?? 0 };
    } catch (error) {
      await c.query('ROLLBACK');
      return { ok: false, code: (error as { code?: string }).code ?? null, rows: [], rowCount: 0 };
    }
  } finally {
    c.release();
  }
}

const cypher = (o: TrustedOrganizationId, body: string, cols = 'r ag_catalog.agtype') =>
  `SELECT * FROM ag_catalog.cypher('${NS(o)}', $$ ${body} $$, $1) AS (${cols})`;

async function failureOf(p: Promise<unknown>): Promise<string> {
  try {
    await p;
  } catch (e) {
    return e instanceof GraphClientError ? e.failure : `not-a-graph-error: ${String(e)}`;
  }
  return 'resolved';
}

suite('S12-G1 AGE integration (disposable PostgreSQL 16.14 + AGE 1.6.0)', () => {
  let admin: Pool;
  let writerPool: Pool;
  let readerPool: Pool;
  let writer: AgeGraphClient;
  let reader: AgeGraphClient;
  let provisioner: AgeNamespaceProvisioner;
  const W = v('WRITER_USER');
  const R = v('READER_USER');
  const adminSql = async (sql: string, values: unknown[] = []) => {
    const r = await attempt(admin, null, sql, values);
    if (!r.ok) throw new Error(`admin statement failed (${r.code})`);
    return r;
  };
  const count = async (o: TrustedOrganizationId, table: string) =>
    Number((await adminSql(`SELECT count(*)::int AS n FROM "${NS(o)}"."${table}"`)).rows[0]!['n']);

  beforeAll(async () => {
    admin = pool(v('ADMIN_USER'), v('ADMIN_PASSWORD'));
    writerPool = pool(W, v('WRITER_PASSWORD'));
    readerPool = pool(R, v('READER_PASSWORD'));
    provisioner = new AgeNamespaceProvisioner(admin, TEST_VOCABULARY);
    writer = new AgeGraphClient(writerPool, TEST_VOCABULARY);
    reader = new AgeGraphClient(readerPool, TEST_VOCABULARY);
    process.stdout.write(`S12-G1 synthetic orgs: A=${A} (${NS(A)}) B=${B} (${NS(B)}) C=${C} X=${X} D=${D} (never provisioned)\n`);
    for (const o of [A, B, C, X]) expect(await provisioner.ensureNamespace(o)).toEqual({ created: true });
    await adminSql(`GRANT USAGE ON SCHEMA ag_catalog TO ${W}, ${R}`);
    await adminSql(`GRANT SELECT ON ag_catalog.ag_graph TO ${W}, ${R}`);
    for (const o of [A, B, C, X]) {
      await adminSql(`GRANT USAGE ON SCHEMA ${NS(o)} TO ${W}, ${R}`);
      await adminSql(`GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA ${NS(o)} TO ${W}`);
      await adminSql(`GRANT USAGE ON ALL SEQUENCES IN SCHEMA ${NS(o)} TO ${W}`);
      await adminSql(`GRANT SELECT ON ALL TABLES IN SCHEMA ${NS(o)} TO ${R}`);
    }
    // dense 12-vertex complete digraph in C (bootstrap session: tenant context unset, stamp = C)
    const p = [JSON.stringify({ org: C })];
    await adminSql(cypher(C, "UNWIND range(0, 11) AS i CREATE (:S12g1ProofNode {organization_id: $org, key: 'd-' + toString(i)})"), p);
    await adminSql(cypher(C, 'MATCH (a:S12g1ProofNode), (b:S12g1ProofNode) WHERE id(a) <> id(b) CREATE (a)-[:S12G1_PROOF_LINK {organization_id: $org}]->(b)'), p);
  }, 60000);

  afterAll(async () => {
    await Promise.all([admin?.end(), writerPool?.end(), readerPool?.end()]);
  });

  it('AGE-LOADED: AGE 1.6.0 is installed in this database; nothing is preloaded server-wide', async () => {
    expect((await adminSql("SELECT extversion FROM pg_extension WHERE extname = 'age'")).rows[0]!['extversion']).toBe('1.6.0');
    expect((await adminSql('SHOW shared_preload_libraries')).rows[0]!['shared_preload_libraries']).toBe('');
  });

  it('LEAST-PRIVILEGE: proof roles are NOSUPERUSER NOBYPASSRLS, own nothing, and may LOAD only the plugins copy', async () => {
    const roles = await adminSql(
      'SELECT rolname, rolsuper, rolbypassrls, rolcreaterole, rolcreatedb FROM pg_roles WHERE rolname = ANY($1) ORDER BY rolname',
      [[W, R]],
    );
    expect(roles.rows).toHaveLength(2);
    for (const r of roles.rows) expect([r['rolsuper'], r['rolbypassrls'], r['rolcreaterole'], r['rolcreatedb']]).toEqual([false, false, false, false]);
    const owned = await adminSql('SELECT count(*)::int AS n FROM pg_class c JOIN pg_roles r ON r.oid = c.relowner WHERE r.rolname = ANY($1)', [[W, R]]);
    expect(owned.rows[0]!['n']).toBe(0);
    const c = await writerPool.connect();
    try {
      await expect(c.query("LOAD 'age'")).rejects.toMatchObject({ code: '42501' });
      await expect(c.query("LOAD '$libdir/plugins/age'")).resolves.toBeDefined();
    } finally {
      c.release();
    }
  });

  it('PROVISION-IDEMPOTENT: replay creates nothing; concurrent first provisioning creates exactly one namespace', async () => {
    const snapshot = async () =>
      (
        await adminSql(
          "SELECT (SELECT count(*) FROM ag_catalog.ag_graph WHERE name = $1)::int AS graphs, " +
            '(SELECT count(*) FROM ag_catalog.ag_label l JOIN ag_catalog.ag_graph g ON g.graphid = l.graph WHERE g.name = $1)::int AS labels, ' +
            "(SELECT count(*) FROM pg_policy p JOIN pg_class c ON c.oid = p.polrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = $1)::int AS policies, " +
            "(SELECT count(*) FROM pg_constraint k JOIN pg_class c ON c.oid = k.conrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = $1 AND k.conname = 'orq_graph_org_stamp')::int AS stamps",
          [NS(A)],
        )
      ).rows[0];
    const before = await snapshot();
    expect(before).toEqual({ graphs: 1, labels: 4, policies: 4, stamps: 4 });
    expect(await provisioner.ensureNamespace(A)).toEqual({ created: false });
    expect(await provisioner.ensureNamespace(A)).toEqual({ created: false });
    expect(await snapshot()).toEqual(before);
    const E = org();
    const results = await Promise.all([provisioner.ensureNamespace(E), provisioner.ensureNamespace(E)]);
    expect(results.filter((r) => r.created)).toHaveLength(1);
    expect((await adminSql('SELECT count(*)::int AS n FROM ag_catalog.ag_graph WHERE name = $1', [NS(E)])).rows[0]!['n']).toBe(1);
  });

  it('ISOLATION-INSPECT: provisioned namespaces report labels + ENABLE/FORCE RLS + policy + stamp complete', async () => {
    for (const o of [A, B]) expect(await provisioner.inspectNamespace(o)).toEqual({ status: 'present', labelsComplete: true, isolationComplete: true });
    expect(await provisioner.inspectNamespace(D)).toEqual({ status: 'absent', labelsComplete: false, isolationComplete: false });
    const flags = await adminSql(
      'SELECT bool_and(c.relrowsecurity) AS rls, bool_and(c.relforcerowsecurity) AS force FROM ag_catalog.ag_label l ' +
        'JOIN ag_catalog.ag_graph g ON g.graphid = l.graph JOIN pg_class c ON c.oid = l.relation WHERE g.name = $1',
      [NS(A)],
    );
    expect(flags.rows[0]).toEqual({ rls: true, force: true });
  });

  it('WRITE-REPLAY: vertex and edge upserts replayed create no duplicate physical elements', async () => {
    for (let replay = 0; replay < 3; replay++) {
      for (const k of ['n-1', 'n-2', 'n-3', 'n-4']) {
        await writer.upsertVertex(A, { vertex: { label: NODE, key: k }, properties: { proof_rank: replay } });
      }
      for (const [f, t] of [['n-1', 'n-2'], ['n-2', 'n-3'], ['n-3', 'n-4']] as const) {
        await writer.upsertEdge(A, { label: LINK, from: { label: NODE, key: f }, to: { label: NODE, key: t }, properties: { proof_weight: 0.5 } });
      }
    }
    expect(await count(A, 'S12g1ProofNode')).toBe(4);
    expect(await count(A, 'S12G1_PROOF_LINK')).toBe(3);
    const rank = await adminSql(cypher(A, "MATCH (n:S12g1ProofNode {key: 'n-1'}) RETURN n.proof_rank"), [JSON.stringify({})]);
    expect(rank.rows[0]!['r']).toBe('2');
    expect(await failureOf(writer.upsertEdge(A, { label: LINK, from: { label: NODE, key: 'n-1' }, to: { label: NODE, key: 'absent' } }))).toBe('endpoint_absent');
    expect(await count(A, 'S12G1_PROOF_LINK')).toBe(3);
  });

  it('ISOLATION-PORT: identical keys in A and B never mix; neither org reaches the other through the port', async () => {
    for (const k of ['n-1', 'n-2', 'n-3', 'b-only']) await writer.upsertVertex(B, { vertex: { label: NODE, key: k } });
    for (const [f, t] of [['n-1', 'n-2'], ['n-2', 'n-3'], ['n-3', 'b-only']] as const) {
      await writer.upsertEdge(B, { label: LINK, from: { label: NODE, key: f }, to: { label: NODE, key: t } });
    }
    const walk = (o: TrustedOrganizationId, key: string, client = writer) =>
      client.traverse(o, { start: { label: NODE, key }, edge: LINK, direction: 'outbound', maxHops: 5 });
    const keys = (r: { vertices: readonly { key: string }[] }) => r.vertices.map((x) => x.key);
    expect(keys(await walk(A, 'n-1'))).toEqual(['n-2', 'n-3', 'n-4']);
    expect(keys(await walk(B, 'n-1'))).toEqual(['b-only', 'n-2', 'n-3']);
    expect(await walk(A, 'b-only')).toEqual({ startFound: false, vertices: [], truncated: false });
    expect(await walk(B, 'n-4')).toEqual({ startFound: false, vertices: [], truncated: false });
    expect(keys(await walk(A, 'n-1', reader))).toEqual(['n-2', 'n-3', 'n-4']);
    // a caller-supplied graph / namespace field is ignored: A's own namespace answers
    const smuggled = await writer.traverse(A, { start: { label: NODE, key: 'n-1' }, edge: LINK, direction: 'outbound', maxHops: 5, graph: NS(B) } as never);
    expect(keys(smuggled)).toEqual(['n-2', 'n-3', 'n-4']);
    expect(await count(A, 'S12g1ProofNode')).toBe(4);
    expect(await count(B, 'S12g1ProofNode')).toBe(4);
  });

  it('MALICIOUS-ORG-INPUT: display names, slugs and injection text select no namespace and create nothing', async () => {
    const graphsBefore = (await adminSql('SELECT count(*)::int AS n FROM ag_catalog.ag_graph')).rows[0]!['n'];
    for (const bad of [
      'org-integration-test-001',
      'Acme Corp',
      `${NS(B)}`,
      `${B}'); SELECT ag_catalog.drop_graph('${NS(B)}', true); --`,
    ]) {
      expect(() => trustedOrganizationId(bad)).toThrow(GraphClientError);
      expect(await failureOf(writer.traverse(bad as TrustedOrganizationId, { start: { label: NODE, key: 'n-1' }, edge: LINK, direction: 'outbound', maxHops: 1 }))).toBe(
        'invalid_organization',
      );
      expect(await failureOf(provisioner.ensureNamespace(bad as TrustedOrganizationId))).toBe('invalid_organization');
    }
    // an un-canonicalized (cast, upper-case) id is refused by the adapter; trustedOrganizationId() would canonicalize it
    expect(await failureOf(writer.namespaceStatus(A.toUpperCase() as TrustedOrganizationId))).toBe('invalid_organization');
    expect((await adminSql('SELECT count(*)::int AS n FROM ag_catalog.ag_graph')).rows[0]!['n']).toBe(graphsBefore);
    const names = (await adminSql('SELECT name::text AS name FROM ag_catalog.ag_graph')).rows.map((r) => r['name'] as string);
    for (const n of names) expect(n).toMatch(AGE_NAMESPACE_PATTERN);
  });

  it('INJECTION-VALUES: hostile property text is stored verbatim as a value and executes nothing', async () => {
    const hostile = "x'}) MATCH (n) DETACH DELETE n // $$ ; DROP TABLE t; --";
    await writer.upsertVertex(A, { vertex: { label: NODE, key: 'hostile' }, properties: { proof_tag: hostile } });
    const r = await adminSql(cypher(A, "MATCH (n:S12g1ProofNode {key: 'hostile'}) RETURN n.proof_tag"), [JSON.stringify({})]);
    expect(JSON.parse(r.rows[0]!['r'] as string)).toBe(hostile);
    expect(await count(A, 'S12g1ProofNode')).toBe(5);
    expect(await count(A, 'S12G1_PROOF_LINK')).toBe(3);
  });

  it('HOPS-REAL: traversal never exceeds the requested hop bound; 6 is refused before execution', async () => {
    const chain = Array.from({ length: 8 }, (_, i) => `h-${i}`);
    for (const k of chain) await writer.upsertVertex(A, { vertex: { label: NODE, key: k } });
    for (let i = 0; i < 7; i++) await writer.upsertEdge(A, { label: LINK, from: { label: NODE, key: chain[i]! }, to: { label: NODE, key: chain[i + 1]! } });
    const walk = (key: string, maxHops: number, direction: 'outbound' | 'inbound' = 'outbound') =>
      writer.traverse(A, { start: { label: NODE, key }, edge: LINK, direction, maxHops }).then((r) => r.vertices.map((x) => x.key));
    expect(await walk('h-0', 5)).toEqual(['h-1', 'h-2', 'h-3', 'h-4', 'h-5']);
    expect(await walk('h-0', 2)).toEqual(['h-1', 'h-2']);
    expect(await walk('h-3', 5, 'inbound')).toEqual(['h-0', 'h-1', 'h-2']);
    expect(await failureOf(walk('h-0', 6))).toBe('invalid_request');
  });

  it('RESULT-CAP-REAL: results are capped and truncation is reported', async () => {
    await writer.upsertVertex(A, { vertex: { label: NODE, key: 's-hub' } });
    const leaves = Array.from({ length: 12 }, (_, i) => `s-leaf-${String(i).padStart(2, '0')}`);
    for (const k of leaves) {
      await writer.upsertVertex(A, { vertex: { label: NODE, key: k } });
      await writer.upsertEdge(A, { label: LINK, from: { label: NODE, key: 's-hub' }, to: { label: NODE, key: k } });
    }
    const five = await writer.traverse(A, { start: { label: NODE, key: 's-hub' }, edge: LINK, direction: 'outbound', maxHops: 1, limit: 5 });
    expect(five.vertices.map((x) => x.key)).toEqual(leaves.slice(0, 5));
    expect(five.truncated).toBe(true);
    const all = await writer.traverse(A, { start: { label: NODE, key: 's-hub' }, edge: LINK, direction: 'outbound', maxHops: 1, limit: 12 });
    expect(all.vertices).toHaveLength(12);
    expect(all.truncated).toBe(false);
  });

  it('TIMEOUT-REAL: an expensive traversal is cancelled by the engine and reported as query_timeout', async () => {
    const started = Date.now();
    expect(await failureOf(writer.traverse(C, { start: { label: NODE, key: 'd-0' }, edge: LINK, direction: 'outbound', maxHops: 5, timeoutMs: 50 }))).toBe(
      'query_timeout',
    );
    expect(Date.now() - started).toBeLessThan(3000);
    // the pool is healthy afterwards (the cancelled connection did not poison it)
    expect(await writer.namespaceStatus(C)).toBe('present');
  });

  it('FAILURES-REAL: absent namespace, unreachable engine, missing privilege — typed, never empty', async () => {
    expect(await writer.namespaceStatus(D)).toBe('absent');
    expect(await writer.namespaceStatus(A)).toBe('present');
    expect(await failureOf(writer.traverse(D, { start: { label: NODE, key: 'n-1' }, edge: LINK, direction: 'outbound', maxHops: 1 }))).toBe('namespace_absent');
    expect(await failureOf(writer.upsertVertex(D, { vertex: { label: NODE, key: 'n-1' } }))).toBe('namespace_absent');
    const dead = pool(W, v('WRITER_PASSWORD'), 1);
    try {
      expect(await failureOf(new AgeGraphClient(dead, TEST_VOCABULARY).traverse(A, { start: { label: NODE, key: 'n-1' }, edge: LINK, direction: 'outbound', maxHops: 1 }))).toBe(
        'graph_unavailable',
      );
    } finally {
      await dead.end();
    }
    expect(await failureOf(reader.upsertVertex(A, { vertex: { label: NODE, key: 'reader-write' } }))).toBe('graph_misconfigured');
    await writer.upsertVertex(A, { vertex: { label: NODE, key: 'lonely' } });
    expect(await writer.traverse(A, { start: { label: NODE, key: 'lonely' }, edge: LINK, direction: 'outbound', maxHops: 5 })).toEqual({
      startFound: true,
      vertices: [],
      truncated: false,
    });
  });

  it('RLS-DIRECT-SQL: under A context, B label tables read empty and refuse direct writes; no context sees nothing', async () => {
    const tables = ['_ag_label_vertex', '_ag_label_edge', 'S12g1ProofNode', 'S12G1_PROOF_LINK'];
    const bBefore = await count(B, 'S12g1ProofNode');
    for (const t of tables) {
      const crossed = await attempt(writerPool, A, `SELECT count(*)::int AS n FROM "${NS(B)}"."${t}"`);
      expect(crossed).toMatchObject({ ok: true });
      expect(crossed.rows[0]!['n']).toBe(0);
      const own = await attempt(writerPool, B, `SELECT count(*)::int AS n FROM "${NS(B)}"."${t}"`);
      expect(own.rows[0]!['n']).toBeGreaterThan(0);
      const none = await attempt(writerPool, null, `SELECT count(*)::int AS n FROM "${NS(B)}"."${t}"`);
      expect(none.rows[0]!['n']).toBe(0);
    }
    const insert = await attempt(writerPool, A, `INSERT INTO "${NS(B)}"."S12g1ProofNode" (properties) VALUES ($1::ag_catalog.agtype)`, [
      JSON.stringify({ organization_id: B, key: 'evil-sql' }),
    ]);
    expect(insert).toMatchObject({ ok: false, code: '42501' });
    expect(await attempt(writerPool, A, `UPDATE "${NS(B)}"."S12g1ProofNode" SET properties = properties`)).toMatchObject({ ok: true, rowCount: 0 });
    expect(await attempt(writerPool, A, `DELETE FROM "${NS(B)}"."_ag_label_vertex"`)).toMatchObject({ ok: true, rowCount: 0 });
    expect(await count(B, 'S12g1ProofNode')).toBe(bBefore);
  });

  it('RLS-CYPHER: a Cypher session in A context cannot read, change, delete or create anything in B', async () => {
    const p = JSON.stringify({ a: A, b: B });
    const bNodes = await count(B, 'S12g1ProofNode');
    const bEdges = await count(B, 'S12G1_PROOF_LINK');
    expect((await attempt(writerPool, A, cypher(B, 'MATCH (n) RETURN count(n)'), [p])).rows[0]!['r']).toBe('0');
    expect((await attempt(writerPool, A, cypher(B, 'MATCH (s)-[*1..5]->(m) RETURN count(m)'), [p])).rows[0]!['r']).toBe('0');
    expect(await attempt(writerPool, A, cypher(B, 'MATCH (n) SET n.proof_tag = $a RETURN n'), [p])).toMatchObject({ ok: true, rowCount: 0 });
    expect(await attempt(writerPool, A, cypher(B, 'MATCH (n) DETACH DELETE n RETURN 1'), [p])).toMatchObject({ ok: true, rowCount: 0 });
    // AGE's CREATE / MERGE bypass the RLS WITH CHECK clause; the org-stamp CHECK constraint is what refuses them.
    // (AGE 1.6.0 reports some CHECK violations as XX000 "invalid perminfoindex" while formatting the message.)
    for (const body of [
      "CREATE (:S12g1ProofNode {organization_id: $b, key: 'evil-1'})",
      "CREATE (:S12g1ProofNode {organization_id: $a, key: 'evil-2'})",
      "MERGE (:S12g1ProofNode {organization_id: $b, key: 'evil-3'})",
      "CREATE (:S12g1ProofNode {key: 'evil-4'})",
      "CREATE (:S12g1ProofNode {organization_id: $b, key: 'evil-5'})-[:S12G1_PROOF_LINK {organization_id: $b}]->(:S12g1ProofNode {organization_id: $b, key: 'evil-6'})",
    ]) {
      const r = await attempt(writerPool, A, cypher(B, body), [p]);
      expect(r.ok).toBe(false);
      expect(['23514', 'XX000']).toContain(r.code);
    }
    // anchoring a write on B's existing elements finds nothing under A context (RLS on the MATCH), so nothing is written
    const anchored = await attempt(
      writerPool,
      A,
      cypher(B, "MATCH (x:S12g1ProofNode {key: 'n-1'}) CREATE (x)-[:S12G1_PROOF_LINK {organization_id: $b}]->(:S12g1ProofNode {organization_id: $b, key: 'evil-7'}) RETURN 1"),
      [p],
    );
    expect(anchored).toMatchObject({ ok: true, rowCount: 0 });
    // a foreign stamp is refused even in the namespace's own context
    const own = await attempt(writerPool, B, cypher(B, "CREATE (:S12g1ProofNode {organization_id: $a, key: 'evil-8'})"), [p]);
    expect(own.ok).toBe(false);
    const flip = await attempt(writerPool, B, cypher(B, "MATCH (n:S12g1ProofNode {key: 'n-1'}) SET n.organization_id = $a RETURN n"), [p]);
    expect(flip.ok).toBe(false);
    expect(await count(B, 'S12g1ProofNode')).toBe(bNodes);
    expect(await count(B, 'S12G1_PROOF_LINK')).toBe(bEdges);
    // positive control: the same statement shape with the right context and stamp is accepted
    const good = await attempt(writerPool, B, cypher(B, "CREATE (:S12g1ProofNode {organization_id: $b, key: 'rls-positive'}) RETURN 1"), [p]);
    expect(good).toMatchObject({ ok: true, rowCount: 1 });
    expect(await count(B, 'S12g1ProofNode')).toBe(bNodes + 1);
  });

  it('AGE-CAVEAT-WITHCHECK (characterization): without the stamp CHECK, AGE CREATE writes past RLS WITH CHECK', async () => {
    await adminSql(`ALTER TABLE "${NS(X)}"."_ag_label_vertex" DROP CONSTRAINT orq_graph_org_stamp`);
    const p = JSON.stringify({ x: X });
    const before = await count(X, 'S12g1ProofNode');
    const r = await attempt(writerPool, A, cypher(X, "CREATE (:S12g1ProofNode {organization_id: $x, key: 'bypass'}) RETURN 1"), [p]);
    expect(r).toMatchObject({ ok: true, rowCount: 1 });
    expect(await count(X, 'S12g1ProofNode')).toBe(before + 1);
    // reads stay isolated: A still cannot see what it wrote into X
    expect((await attempt(writerPool, A, cypher(X, 'MATCH (n) RETURN count(n)'), [p])).rows[0]!['r']).toBe('0');
    expect(await provisioner.inspectNamespace(X)).toMatchObject({ isolationComplete: false });
  });

  it('AGE-CAVEAT-READER-WRITES (characterization): a SELECT-only role can SET / DELETE in its own tenant, never across', async () => {
    const p = JSON.stringify({ a: A });
    await writer.upsertVertex(A, { vertex: { label: NODE, key: 'caveat-r1' } });
    await writer.upsertVertex(A, { vertex: { label: NODE, key: 'caveat-r2' } });
    // AGE 1.6.0 checks only INSERT privilege: SELECT-only + Cypher SET / DELETE succeed, even in a READ ONLY transaction
    expect(await attempt(readerPool, A, cypher(A, "MATCH (n:S12g1ProofNode {key: 'caveat-r1'}) SET n.proof_tag = 'reader' RETURN n.proof_tag"), [p])).toMatchObject({
      ok: true,
      rowCount: 1,
    });
    expect(await attempt(readerPool, A, cypher(A, "MATCH (n:S12g1ProofNode {key: 'caveat-r2'}) DETACH DELETE n RETURN 1"), [p], true)).toMatchObject({
      ok: true,
      rowCount: 1,
    });
    // ...but RLS still confines it to the reader's tenant context: B is unreachable
    const bNodes = await count(B, 'S12g1ProofNode');
    expect(await attempt(readerPool, A, cypher(B, 'MATCH (n) SET n.proof_tag = $a RETURN n'), [p])).toMatchObject({ ok: true, rowCount: 0 });
    expect(await attempt(readerPool, A, cypher(B, 'MATCH (n) DETACH DELETE n RETURN 1'), [p], true)).toMatchObject({ ok: true, rowCount: 0 });
    expect(await count(B, 'S12g1ProofNode')).toBe(bNodes);
    // and INSERT privilege IS enforced: the reader cannot CREATE
    expect(await attempt(readerPool, A, cypher(A, "CREATE (:S12g1ProofNode {organization_id: $a, key: 'reader-create'})"), [p])).toMatchObject({ ok: false, code: '42501' });
  });
});

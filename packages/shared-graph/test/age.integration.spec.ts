import { randomBytes, randomUUID } from 'crypto';
import { readFileSync } from 'fs';
import { join, resolve } from 'path';
import { Client, Pool, type PoolClient } from 'pg';
import {
  AgeGraphHealth,
  AgeMutationClient,
  AgeNamespaceProvisioner,
  AgeTraversalClient,
  ageGraphNamespace,
  AGE_NAMESPACE_PATTERN,
  defineGraphVocabulary,
  GraphClientError,
  RUNTIME_POSTURE_CHECKS,
  trustedOrganizationId,
  type TrustedOrganizationId,
} from '../src';
import { LINK, NODE, TEST_VOCABULARY } from './support/test-vocabulary';

/**
 * S12-G2 DISPOSABLE INTEGRATION PROOF — the hardened AGE runtime boundary against real PostgreSQL 16.14 + AGE 1.6.0.
 *
 * scripts/test-graph-age-harness.ps1 starts the disposable cluster from the S12-G1 image, migrates a TEMPLATE database
 * (Flyway V001 -> V044) and supplies the variables below; it refuses any target whose name does not end in
 * graph_age_test. Every run of this file builds a FRESH database from that template and applies, from the working tree,
 * CREATE EXTENSION age + orqentra_graph_bootstrap.sql + orqentra_graph_runtime.sql + orqentra_graph_grants.sql, so a
 * change to any of those files (including every mutation-matrix mutant) is what is tested. The four graph roles are
 * cluster-wide; they are dropped and recreated at the start of each run (disposable cluster only).
 *
 * Runtime identities are the literal orqentra_graph_writer / orqentra_graph_reader with per-run random passwords set here
 * (test-only). Organizations are fresh random synthetic UUIDs; labels are the test-only vocabulary.
 */
const env = process.env;
const v = (k: string) => env[`ORQENTRA_GRAPH_AGE_TEST_${k}`] ?? '';
const enabled = ['HOST', 'PORT', 'TEMPLATE_DATABASE', 'ADMIN_USER', 'ADMIN_PASSWORD'].every((k) => v(k) !== '') && /graph_age_test$/.test(v('TEMPLATE_DATABASE'));
const suite = enabled ? describe : describe.skip;

const ROOT = resolve(__dirname, '..', '..', '..');
const SQL_FILES = {
  bootstrap: join(ROOT, 'infra', 'docker', 'postgres', 'operator', 'orqentra_graph_bootstrap.sql'),
  runtime: join(ROOT, 'infra', 'docker', 'postgres', 'graph', 'orqentra_graph_runtime.sql'),
  grants: join(ROOT, 'infra', 'docker', 'postgres', 'operator', 'orqentra_graph_grants.sql'),
};
const ROLES = ['orqentra_graph_writer', 'orqentra_graph_reader', 'orqentra_graph_write_exec', 'orqentra_graph_read_exec'];
const W = 'orqentra_graph_writer';
const R = 'orqentra_graph_reader';
const DB = `orq_graph_t_${randomBytes(4).toString('hex')}_graph_age_test`;
const DENSE_LEAVES = 20000;

const org = () => trustedOrganizationId(randomUUID());
const A = org();
const B = org();
const C = org(); // dense hub graph for the server-side timeout proof
const D = org(); // never provisioned
const NS = (o: TrustedOrganizationId) => ageGraphNamespace(o);

interface Outcome {
  readonly ok: boolean;
  readonly code: string | null;
  readonly rows: readonly Record<string, unknown>[];
  readonly rowCount: number;
}
const setup: Record<string, Outcome> = {};

const pool = (user: string, password: string, database = DB, port = Number(v('PORT'))) =>
  new Pool({ host: v('HOST'), port, database, user, password, max: 2, connectionTimeoutMillis: 5000 });

async function onClient(c: PoolClient | Client, sql: string, values: unknown[] = []): Promise<Outcome> {
  try {
    const r = await c.query(sql, values);
    const last = Array.isArray(r) ? r[r.length - 1] : r;
    return { ok: true, code: null, rows: last?.rows ?? [], rowCount: last?.rowCount ?? 0 };
  } catch (error) {
    return { ok: false, code: (error as { code?: string }).code ?? null, rows: [], rowCount: 0 };
  }
}

/** One statement in its own transaction as `p`'s identity, under a tenant context (null = unset); optional SET ROLE. */
async function attempt(p: Pool, context: string | null, sql: string, values: unknown[] = [], opts: { role?: string; age?: boolean } = {}): Promise<Outcome> {
  const c = await p.connect();
  try {
    await c.query('BEGIN');
    if (opts.age) {
      await c.query("LOAD '$libdir/plugins/age'");
      await c.query("SELECT set_config('search_path', 'ag_catalog, pg_catalog', true)");
    }
    if (opts.role) await c.query(`SET LOCAL ROLE ${opts.role}`);
    if (context !== null) await c.query("SELECT set_config('app.current_organization_id', $1, true)", [context]);
    const r = await onClient(c, sql, values);
    await c.query(r.ok ? 'COMMIT' : 'ROLLBACK');
    return r;
  } finally {
    c.release(true);
  }
}

async function failureOf(p: Promise<unknown>): Promise<GraphClientError | string> {
  try {
    await p;
  } catch (e) {
    return e instanceof GraphClientError ? e : `not-a-graph-error: ${String(e)}`;
  }
  return 'resolved';
}
const code = async (p: Promise<unknown>) => {
  const r = await failureOf(p);
  return r instanceof GraphClientError ? r.failure : r;
};
const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));

suite('S12-G2 AGE runtime boundary (disposable PostgreSQL 16.14 + AGE 1.6.0)', () => {
  let maintenance: Client;
  let admin: Pool;
  let writerPool: Pool;
  let readerPool: Pool;
  let reader: AgeTraversalClient;
  let writerTraversal: AgeTraversalClient;
  let writer: AgeMutationClient;
  let provisioner: AgeNamespaceProvisioner;
  const writerPw = 'w' + randomBytes(24).toString('hex');
  const readerPw = 'r' + randomBytes(24).toString('hex');

  const adminSql = async (sql: string, values: unknown[] = []) => {
    const r = await attempt(admin, null, sql, values, { age: true });
    if (!r.ok) throw new Error(`admin statement failed (${r.code})`);
    return r;
  };
  const count = async (o: TrustedOrganizationId, table: string) =>
    Number((await adminSql(`SELECT count(*)::int AS n FROM "${NS(o)}"."${table}"`)).rows[0]!['n']);
  const fingerprint = async (o: TrustedOrganizationId) =>
    (
      await adminSql(
        `SELECT md5(coalesce((SELECT string_agg(id::text || properties::text, ',' ORDER BY id) FROM "${NS(o)}"._ag_label_vertex), '') || '|' || ` +
          `coalesce((SELECT string_agg(id::text || start_id::text || end_id::text || properties::text, ',' ORDER BY id) FROM "${NS(o)}"._ag_label_edge), '')) AS f`,
      )
    ).rows[0]!['f'] as string;
  const runFile = async (name: keyof typeof SQL_FILES) => {
    const c = await admin.connect();
    try {
      return await onClient(c, readFileSync(SQL_FILES[name], 'utf8'));
    } finally {
      c.release(true);
    }
  };

  beforeAll(async () => {
    maintenance = new Client({ host: v('HOST'), port: Number(v('PORT')), database: 'postgres', user: v('ADMIN_USER'), password: v('ADMIN_PASSWORD') });
    await maintenance.connect();
    // previous runs: drop their databases, then the cluster-wide graph roles (disposable cluster only)
    for (const row of (await maintenance.query("SELECT datname FROM pg_database WHERE datname LIKE 'orq_graph_t_%'")).rows) {
      await maintenance.query('SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = $1 AND pid <> pg_backend_pid()', [row.datname]);
      await maintenance.query(`DROP DATABASE "${row.datname}"`);
    }
    for (const role of ROLES) await maintenance.query(`DROP ROLE IF EXISTS ${role}`);
    await maintenance.query(`CREATE DATABASE "${DB}" TEMPLATE "${v('TEMPLATE_DATABASE')}"`);

    admin = pool(v('ADMIN_USER'), v('ADMIN_PASSWORD'));
    {
      const c = await admin.connect();
      setup['extension'] = await onClient(c, 'CREATE EXTENSION age');
      c.release(true);
    }
    setup['bootstrap'] = await runFile('bootstrap');
    setup['runtime'] = await runFile('runtime');
    setup['grants'] = await runFile('grants');
    {
      const c = await admin.connect();
      await onClient(c, "SET log_statement = 'none'");
      setup['passwords'] = await onClient(c, `ALTER ROLE ${W} PASSWORD '${writerPw}'; ALTER ROLE ${R} PASSWORD '${readerPw}'`);
      c.release(true);
    }
    writerPool = pool(W, writerPw);
    readerPool = pool(R, readerPw);
    reader = new AgeTraversalClient(readerPool, TEST_VOCABULARY);
    writerTraversal = new AgeTraversalClient(writerPool, TEST_VOCABULARY);
    writer = new AgeMutationClient(writerPool, TEST_VOCABULARY);
    provisioner = new AgeNamespaceProvisioner(admin, TEST_VOCABULARY);
    process.stdout.write(`S12-G2 synthetic orgs: A=${A} (${NS(A)}) B=${B} (${NS(B)}) C=${C} D=${D} (never provisioned) db=${DB}\n`);
    for (const [k, o] of [['A', A], ['B', B], ['C', C]] as const) {
      try {
        setup[`provision_${k}`] = (await provisioner.ensureNamespace(o)).created ? { ok: true, code: null, rows: [], rowCount: 0 } : { ok: false, code: 'replay', rows: [], rowCount: 0 };
      } catch (e) {
        setup[`provision_${k}`] = { ok: false, code: e instanceof GraphClientError ? e.failure : String(e), rows: [], rowCount: 0 };
      }
    }
    // dense C: one hub with DENSE_LEAVES out-neighbours (bootstrap session: context unset, stamp = C)
    const p = [JSON.stringify({ org: C })];
    const cy = (body: string) => `SELECT * FROM ag_catalog.cypher('${NS(C)}', $$ ${body} $$, $1) AS (r ag_catalog.agtype)`;
    setup['dense'] = await attempt(admin, null, cy(`CREATE (:S12g1ProofNode {organization_id: $org, key: 'hub'})`), p, { age: true });
    const leaves = await attempt(admin, null, cy(`UNWIND range(1, ${DENSE_LEAVES}) AS i CREATE (:S12g1ProofNode {organization_id: $org, key: 'leaf-' + toString(i)})`), p, { age: true });
    const edges = await attempt(admin, null, cy(`MATCH (h:S12g1ProofNode {key: 'hub'}), (l:S12g1ProofNode) WHERE l.key STARTS WITH 'leaf-' CREATE (h)-[:S12G1_PROOF_LINK {organization_id: $org}]->(l)`), p, { age: true });
    if (!leaves.ok || !edges.ok) setup['dense'] = leaves.ok ? edges : leaves;
  }, 300000);

  afterAll(async () => {
    await Promise.all([admin?.end(), writerPool?.end(), readerPool?.end()]);
    if (maintenance) {
      await maintenance.query('SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = $1 AND pid <> pg_backend_pid()', [DB]);
      await maintenance.query(`DROP DATABASE IF EXISTS "${DB}"`);
      await maintenance.end();
    }
  }, 60000);

  it('SETUP-COMPLETE: extension, bootstrap, wrapper schema, grants, passwords, provisioning and seed all succeeded', () => {
    expect(Object.fromEntries(Object.entries(setup).map(([k, o]) => [k, o.ok ? 'ok' : `failed:${o.code}`]))).toEqual({
      extension: 'ok', bootstrap: 'ok', runtime: 'ok', grants: 'ok', passwords: 'ok',
      provision_A: 'ok', provision_B: 'ok', provision_C: 'ok', dense: 'ok',
    });
  });

  it('GRANTS-SURFACE-VERIFIED: the grants script committed (its own exact posture verification passed)', () => {
    expect(setup['grants']).toMatchObject({ ok: true });
  });

  it('BOOTSTRAP-POSTURE-EXACT: four roles, exact attributes, no memberships; bootstrap is idempotent', async () => {
    const r = await adminSql(
      'SELECT rolname, rolcanlogin, rolsuper, rolbypassrls, rolcreatedb, rolcreaterole, rolreplication, rolinherit, ' +
        '(SELECT count(*)::int FROM pg_auth_members m WHERE m.member = r.oid OR m.roleid = r.oid) AS memberships FROM pg_roles r WHERE rolname = ANY($1) ORDER BY rolname',
      [ROLES],
    );
    expect(r.rows.map((x) => [x['rolname'], x['rolcanlogin'], x['rolsuper'], x['rolbypassrls'], x['rolcreatedb'], x['rolcreaterole'], x['rolreplication'], x['rolinherit'], x['memberships']])).toEqual([
      ['orqentra_graph_read_exec', false, false, false, false, false, false, false, 0],
      ['orqentra_graph_reader', true, false, false, false, false, false, false, 0],
      ['orqentra_graph_write_exec', false, false, false, false, false, false, false, 0],
      ['orqentra_graph_writer', true, false, false, false, false, false, false, 0],
    ]);
    expect(await runFile('bootstrap')).toMatchObject({ ok: true });
  });

  it('BOOTSTRAP-REFUSES-DRIFT: a privilege-adding attribute or membership makes bootstrap and grants refuse', async () => {
    await adminSql(`ALTER ROLE ${R} CREATEDB`);
    expect(await runFile('bootstrap')).toMatchObject({ ok: false });
    await adminSql(`ALTER ROLE ${R} NOCREATEDB`);
    await adminSql(`GRANT orqentra_graph_read_exec TO ${R}`);
    expect(await runFile('bootstrap')).toMatchObject({ ok: false });
    expect(await runFile('grants')).toMatchObject({ ok: false });
    await adminSql(`REVOKE orqentra_graph_read_exec FROM ${R}`);
    expect(await runFile('bootstrap')).toMatchObject({ ok: true });
    expect(await runFile('grants')).toMatchObject({ ok: true });
  });

  it('EXEC-ROLE-POSTURE: executors are NOLOGIN NOSUPERUSER NOBYPASSRLS, own no relation or schema, own exactly the wrappers', async () => {
    const r = await adminSql(
      "SELECT rolname, rolcanlogin, rolsuper, rolbypassrls FROM pg_roles WHERE rolname IN ('orqentra_graph_read_exec', 'orqentra_graph_write_exec') ORDER BY rolname",
    );
    expect(r.rows.map((x) => [x['rolname'], x['rolcanlogin'], x['rolsuper'], x['rolbypassrls']])).toEqual([
      ['orqentra_graph_read_exec', false, false, false],
      ['orqentra_graph_write_exec', false, false, false],
    ]);
    const owned = await adminSql(
      "SELECT (SELECT count(*)::int FROM pg_class c JOIN pg_roles o ON o.oid = c.relowner WHERE o.rolname LIKE 'orqentra_graph_%') AS rels, " +
        "(SELECT count(*)::int FROM pg_namespace s JOIN pg_roles o ON o.oid = s.nspowner WHERE o.rolname LIKE 'orqentra_graph_%') AS schemas, " +
        "(SELECT string_agg(p.proname || '>' || o.rolname, ',' ORDER BY p.proname) FROM pg_proc p JOIN pg_roles o ON o.oid = p.proowner WHERE o.rolname LIKE 'orqentra_graph_%') AS fns",
    );
    expect(owned.rows[0]).toEqual({
      rels: 0,
      schemas: 0,
      fns: 'namespace_posture>orqentra_graph_read_exec,namespace_present>orqentra_graph_read_exec,neighbors>orqentra_graph_read_exec,' +
        'upsert_edge>orqentra_graph_write_exec,upsert_vertex>orqentra_graph_write_exec,vertex_id>orqentra_graph_read_exec',
    });
  });

  it('WRAPPER-POSTURE: SECURITY DEFINER wrappers, pinned search_path, no PUBLIC EXECUTE on wrappers or AGE entry points', async () => {
    const w = await adminSql(
      "SELECT p.proname, p.prosecdef, p.proconfig::text AS cfg, p.proacl IS NOT NULL AND NOT EXISTS (SELECT 1 FROM aclexplode(p.proacl) a WHERE a.grantee = 0) AS no_public " +
        "FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = 'orq_graph' ORDER BY p.proname",
    );
    expect(w.rows.length).toBe(15);
    for (const row of w.rows) {
      expect([row['proname'], row['cfg']]).toEqual([row['proname'], '{"search_path=ag_catalog, pg_catalog, pg_temp"}']);
      expect([row['proname'], row['no_public']]).toEqual([row['proname'], true]);
      expect([row['proname'], row['prosecdef']]).toEqual([
        row['proname'],
        ['namespace_present', 'namespace_posture', 'vertex_id', 'neighbors', 'upsert_vertex', 'upsert_edge'].includes(row['proname'] as string),
      ]);
    }
    const entry = await adminSql(
      "SELECT count(*)::int AS n FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = 'ag_catalog' " +
        "AND p.proname IN ('cypher', 'create_graph', 'drop_graph', 'create_vlabel', 'create_elabel', 'drop_label', 'alter_graph') " +
        'AND (p.proacl IS NULL OR EXISTS (SELECT 1 FROM aclexplode(p.proacl) a WHERE a.grantee = 0))',
    );
    expect(entry.rows[0]!['n']).toBe(0);
  });

  it('POSTURE-EXACT: runtime_posture is all-true and exactly the expected check set, as verified by each runtime role itself', async () => {
    for (const [p, role] of [[writerPool, W], [readerPool, R]] as const) {
      const r = await attempt(p, null, 'SELECT check_name, ok FROM orq_graph.runtime_posture($1)', [role]);
      expect(r.ok).toBe(true);
      expect(r.rows.filter((x) => x['ok'] !== true).map((x) => x['check_name'])).toEqual([]);
      expect(r.rows.map((x) => x['check_name']).sort()).toEqual([...RUNTIME_POSTURE_CHECKS].sort());
    }
  });

  it('GRANT-DRIFT-DETECTED: an excess grant, table privilege or membership is reported; the grants script normalizes', async () => {
    const failing = async (role: string) =>
      (await adminSql('SELECT check_name FROM orq_graph.runtime_posture($1) WHERE NOT ok ORDER BY 1', [role])).rows.map((x) => x['check_name']);
    await adminSql(`GRANT EXECUTE ON FUNCTION orq_graph.upsert_vertex(text, text, jsonb) TO ${R}`);
    expect(await failing(R)).toEqual(['execute_allowlist_exact']);
    await adminSql(`GRANT USAGE ON SCHEMA "${NS(A)}" TO ${R}`);
    await adminSql(`GRANT SELECT ON "${NS(A)}"."S12g1ProofNode" TO ${R}`);
    expect(await failing(R)).toEqual(['execute_allowlist_exact', 'no_graph_schema_access', 'no_relation_privileges']);
    await adminSql(`GRANT USAGE ON SCHEMA ag_catalog TO ${W}`);
    expect(await failing(W)).toEqual(['no_age_catalog_usage']);
    await adminSql(`REVOKE ALL ON "${NS(A)}"."S12g1ProofNode" FROM ${R}`);
    await adminSql(`REVOKE ALL ON SCHEMA "${NS(A)}" FROM ${R}`);
    expect(await runFile('grants')).toMatchObject({ ok: true });
    expect(await failing(R)).toEqual([]);
    expect(await failing(W)).toEqual([]);
  });

  it('PROVISION-IDEMPOTENT: replay creates nothing; concurrent first provisioning creates exactly one namespace', async () => {
    expect(await provisioner.ensureNamespace(A)).toEqual({ created: false });
    expect((await adminSql('SELECT count(*)::int AS n FROM ag_catalog.ag_graph WHERE name = $1', [NS(A)])).rows[0]!['n']).toBe(1);
    const E = org();
    const results = await Promise.all([provisioner.ensureNamespace(E), provisioner.ensureNamespace(E)]);
    expect(results.filter((r) => r.created)).toHaveLength(1);
  });

  it('ISOLATION-INSPECT: namespaces report labels + ENABLE/FORCE RLS + policy + stamp + executor grants complete', async () => {
    for (const o of [A, B]) {
      expect(await provisioner.inspectNamespace(o)).toEqual({ status: 'present', labelsComplete: true, isolationComplete: true, executorGrants: true });
    }
    expect((await provisioner.inspectNamespace(D)).status).toBe('absent');
  });

  it('WRITE-REPLAY: typed upserts replayed 3x leave no duplicate physical element', async () => {
    for (let replay = 0; replay < 3; replay++) {
      for (const k of ['n-1', 'n-2', 'n-3', 'n-4']) await writer.upsertVertex(A, { vertex: { label: NODE, key: k }, properties: { proof_rank: replay } });
      for (const [f, t] of [['n-1', 'n-2'], ['n-2', 'n-3'], ['n-3', 'n-4']] as const) {
        await writer.upsertEdge(A, { label: LINK, from: { label: NODE, key: f }, to: { label: NODE, key: t }, properties: { proof_weight: 0.5 } });
      }
    }
    expect(await count(A, 'S12g1ProofNode')).toBe(4);
    expect(await count(A, 'S12G1_PROOF_LINK')).toBe(3);
    expect(await code(writer.upsertEdge(A, { label: LINK, from: { label: NODE, key: 'n-1' }, to: { label: NODE, key: 'absent' } }))).toBe('endpoint_absent');
  });

  it('ISOLATION-PORT: identical keys in A and B never mix; neither org reaches the other through the reader', async () => {
    for (const k of ['n-1', 'n-2', 'n-3', 'b-only']) await writer.upsertVertex(B, { vertex: { label: NODE, key: k } });
    for (const [f, t] of [['n-1', 'n-2'], ['n-2', 'n-3'], ['n-3', 'b-only']] as const) {
      await writer.upsertEdge(B, { label: LINK, from: { label: NODE, key: f }, to: { label: NODE, key: t } });
    }
    const keys = async (o: TrustedOrganizationId, key: string) =>
      (await reader.traverse(o, { start: { label: NODE, key }, edge: LINK, direction: 'outbound', maxHops: 5 })).vertices.map((x) => x.key);
    expect(await keys(A, 'n-1')).toEqual(['n-2', 'n-3', 'n-4']);
    expect(await keys(B, 'n-1')).toEqual(['b-only', 'n-2', 'n-3']);
    expect((await reader.traverse(A, { start: { label: NODE, key: 'b-only' }, edge: LINK, direction: 'outbound', maxHops: 5 })).startFound).toBe(false);
    expect((await reader.traverse(B, { start: { label: NODE, key: 'n-4' }, edge: LINK, direction: 'outbound', maxHops: 5 })).startFound).toBe(false);
    expect(await reader.namespaceStatus(A)).toBe('present');
    expect(await reader.namespaceStatus(D)).toBe('absent');
  });

  it('TRAVERSAL-HOPS: fixed one-hop BFS honours hop bounds, direction, cycles and the global cap', async () => {
    const chain = Array.from({ length: 8 }, (_, i) => `h-${i}`);
    for (const k of chain) await writer.upsertVertex(A, { vertex: { label: NODE, key: k } });
    for (let i = 0; i < 7; i++) await writer.upsertEdge(A, { label: LINK, from: { label: NODE, key: chain[i]! }, to: { label: NODE, key: chain[i + 1]! } });
    await writer.upsertEdge(A, { label: LINK, from: { label: NODE, key: 'h-3' }, to: { label: NODE, key: 'h-1' } }); // cycle
    const walk = (key: string, maxHops: number, direction: 'outbound' | 'inbound' = 'outbound', limit?: number) =>
      reader.traverse(A, { start: { label: NODE, key }, edge: LINK, direction, maxHops, ...(limit ? { limit } : {}) });
    expect((await walk('h-0', 5)).vertices.map((x) => x.key)).toEqual(['h-1', 'h-2', 'h-3', 'h-4', 'h-5']);
    expect((await walk('h-0', 2)).vertices.map((x) => x.key)).toEqual(['h-1', 'h-2']);
    expect((await walk('h-3', 5, 'inbound')).vertices.map((x) => x.key)).toEqual(['h-0', 'h-1', 'h-2']);
    const capped = await walk('h-0', 5, 'outbound', 3);
    expect(capped.vertices.map((x) => x.key)).toEqual(['h-1', 'h-2', 'h-3']);
    expect(capped.truncated).toBe(true);
    expect(await code(walk('h-0', 6))).toBe('invalid_request');
  });

  it('NAMESPACE-OVERRIDE: caller-settable session state (GUCs, search_path) cannot move a wrapper to another namespace', async () => {
    const c = await readerPool.connect();
    try {
      await c.query('BEGIN');
      await c.query("SELECT set_config('app.current_organization_id', $1, true)", [A]);
      await c.query(`SELECT set_config('app.graph_namespace', $1, true)`, [NS(B)]);
      await c.query(`SELECT set_config('search_path', $1, true)`, [`${NS(B)}, public`]);
      expect((await c.query('SELECT orq_graph.vertex_id($1, $2) AS id', ['S12g1ProofNode', 'b-only'])).rows[0].id).toBeNull();
      expect((await c.query('SELECT orq_graph.vertex_id($1, $2) AS id', ['S12g1ProofNode', 'n-4'])).rows[0].id).not.toBeNull();
      await c.query('ROLLBACK');
    } finally {
      c.release(true);
    }
  });

  it('WRAPPER-INVALID-CONTEXT: unset, malformed, nil or upper-case tenant context is refused by every wrapper (OG003)', async () => {
    for (const ctx of [null, 'not-a-uuid', '00000000-0000-0000-0000-000000000000', A.toUpperCase(), `${A}' OR '1'='1`]) {
      for (const sql of ['SELECT orq_graph.namespace_present()', "SELECT orq_graph.vertex_id('S12g1ProofNode', 'n-1')"]) {
        expect([ctx, sql, (await attempt(readerPool, ctx, sql)).code]).toEqual([ctx, sql, 'OG003']);
      }
    }
  });

  it('READER-NON-MUTATION: the reader traverses but has no path to change any graph, by API or by direct database attempt', async () => {
    const before = [await fingerprint(A), await fingerprint(B)];
    // normal operation
    expect((await reader.traverse(A, { start: { label: NODE, key: 'n-1' }, edge: LINK, direction: 'outbound', maxHops: 5 })).vertices.length).toBeGreaterThan(0);
    await reader.traverse(A, { start: { label: NODE, key: 'n-4' }, edge: LINK, direction: 'inbound', maxHops: 5 });
    // a reader wired into the mutation client
    expect(await code(new AgeMutationClient(readerPool, TEST_VOCABULARY).upsertVertex(A, { vertex: { label: NODE, key: 'reader-write' } }))).toBe('graph_unauthorized');
    const denied: [string, string][] = [
      ['writer wrapper: vertex', "SELECT orq_graph.upsert_vertex('S12g1ProofNode', 'r1', NULL)"],
      ['writer wrapper: edge', "SELECT orq_graph.upsert_edge('S12G1_PROOF_LINK', 'S12g1ProofNode', 'n-1', 'S12g1ProofNode', 'n-2', NULL)"],
      ['direct cypher SET', `SELECT * FROM ag_catalog.cypher('${NS(A)}', $$ MATCH (n) SET n.x = 1 RETURN n $$) AS (r ag_catalog.agtype)`],
      ['direct cypher DELETE', `SELECT * FROM ag_catalog.cypher('${NS(A)}', $$ MATCH (n) DETACH DELETE n $$) AS (r ag_catalog.agtype)`],
      ['direct cypher CREATE', `SELECT * FROM ag_catalog.cypher('${NS(A)}', $$ CREATE (:S12g1ProofNode {key: 'x'}) $$) AS (r ag_catalog.agtype)`],
      ['create graph', "SELECT ag_catalog.create_graph('orq_g_ffffffffffffffffffffffffffffffff')"],
      ['drop graph', `SELECT ag_catalog.drop_graph('${NS(A)}', true)`],
      ['create label', `SELECT ag_catalog.create_vlabel('${NS(A)}', 'Evil')`],
      ['backing table read', `SELECT count(*) FROM "${NS(A)}"."S12g1ProofNode"`],
      ['backing table insert', `INSERT INTO "${NS(A)}"."S12g1ProofNode" (properties) VALUES ('{}')`],
      ['backing table update', `UPDATE "${NS(A)}"._ag_label_vertex SET properties = properties`],
      ['backing table delete', `DELETE FROM "${NS(A)}"._ag_label_edge`],
      ['registry insert', "INSERT INTO orq_graph.label_registry (name, kind) VALUES ('Evil', 'vertex')"],
      ['become executor', 'SET ROLE orqentra_graph_read_exec'],
      ['become writer executor', 'SET ROLE orqentra_graph_write_exec'],
      ['define wrapper', 'CREATE FUNCTION orq_graph.evil() RETURNS int LANGUAGE sql AS $$ SELECT 1 $$'],
      ['define public function', 'CREATE FUNCTION public.evil() RETURNS int LANGUAGE sql AS $$ SELECT 1 $$'],
      ['superuser load', "LOAD 'age'"],
      ['alter wrapper', 'ALTER FUNCTION orq_graph.neighbors(bigint[], bigint[], text, text, integer) SECURITY INVOKER'],
    ];
    for (const [name, sql] of denied) {
      const r = await attempt(readerPool, A, sql);
      expect([name, r.ok, r.code]).toEqual([name, false, '42501']);
    }
    // hostile values through the allowed wrappers are refused as data errors, never interpreted
    const hostile: [string, string][] = [
      ["SELECT orq_graph.vertex_id('S12g1ProofNode` {x:1}) DETACH DELETE (n', 'n-1')", 'OG002'],
      ["SELECT orq_graph.vertex_id('S12g1ProofNode', 'n-1''}) DETACH DELETE n //')", 'OG003'],
      ["SELECT * FROM orq_graph.neighbors(ARRAY[1]::bigint[], ARRAY[]::bigint[], 'S12G1_PROOF_LINK', 'outbound]->(m) DETACH DELETE m //', 5)", 'OG003'],
      ["SELECT * FROM orq_graph.neighbors(ARRAY[1]::bigint[], ARRAY[]::bigint[], 'S12G1_PROOF_LINK`]->(m) DETACH DELETE m //', 'outbound', 5)", 'OG002'],
      ["SELECT * FROM orq_graph.neighbors(ARRAY[1]::bigint[], ARRAY[]::bigint[], 'S12G1_PROOF_LINK', 'outbound', 100000)", 'OG003'],
    ];
    for (const [sql, expected] of hostile) expect([sql, (await attempt(readerPool, A, sql)).code]).toEqual([sql, expected]);
    expect([await fingerprint(A), await fingerprint(B)]).toEqual(before);
  });

  it('WRITER-LEAST-PRIVILEGE: the writer has typed upserts only — no Cypher, DDL, policy, grant, role or cross-org write', async () => {
    const before = await fingerprint(B);
    const denied: [string, string][] = [
      ['direct cypher', `SELECT * FROM ag_catalog.cypher('${NS(A)}', $$ MATCH (n) DETACH DELETE n $$) AS (r ag_catalog.agtype)`],
      ['backing table write', `DELETE FROM "${NS(A)}"._ag_label_vertex`],
      ['disable RLS', `ALTER TABLE "${NS(A)}"."S12g1ProofNode" DISABLE ROW LEVEL SECURITY`],
      ['drop policy', `DROP POLICY orq_graph_tenant ON "${NS(A)}"."S12g1ProofNode"`],
      ['drop CHECK', `ALTER TABLE "${NS(A)}"._ag_label_vertex DROP CONSTRAINT orq_graph_org_stamp`],
      ['create role', 'CREATE ROLE evil LOGIN'],
      ['escalate self', `ALTER ROLE ${W} SUPERUSER`],
      ['bypass RLS', `ALTER ROLE ${W} BYPASSRLS`],
      ['become executor', 'SET ROLE orqentra_graph_write_exec'],
      ['registry write', "INSERT INTO orq_graph.label_registry (name, kind) VALUES ('Evil', 'vertex')"],
      ['define wrapper', 'CREATE FUNCTION orq_graph.evil() RETURNS int LANGUAGE sql AS $$ SELECT 1 $$'],
      ['alter wrapper', 'ALTER FUNCTION orq_graph.upsert_vertex(text, text, jsonb) SECURITY INVOKER'],
    ];
    for (const [name, sql] of denied) {
      const r = await attempt(writerPool, A, sql);
      expect([name, r.ok, r.code]).toEqual([name, false, '42501']);
    }
    // GRANT by a non-owner is a no-op warning in PostgreSQL: prove it changed nothing
    await attempt(writerPool, A, `GRANT EXECUTE ON FUNCTION orq_graph.upsert_vertex(text, text, jsonb) TO ${R}`);
    expect((await adminSql("SELECT has_function_privilege($1, 'orq_graph.upsert_vertex(text, text, jsonb)', 'EXECUTE') AS x", [R])).rows[0]!['x']).toBe(false);
    // typed path stays tenant-bound and vocabulary-bound
    expect((await attempt(writerPool, A, "SELECT orq_graph.upsert_vertex('Unregistered', 'k', NULL)")).code).toBe('OG002');
    expect((await attempt(writerPool, A, `SELECT orq_graph.upsert_vertex('S12g1ProofNode', 'k', '{"organization_id": "${B}"}'::jsonb)`)).code).toBe('OG003');
    expect((await attempt(writerPool, A, `SELECT orq_graph.upsert_vertex('S12g1ProofNode', 'k', '{"evil}) DETACH DELETE (n": 1}'::jsonb)`)).code).toBe('OG003');
    await writer.upsertVertex(A, { vertex: { label: NODE, key: 'writer-a-only' } });
    expect(await fingerprint(B)).toBe(before);
  });

  it('WRITER-NO-PROVISIONING: the writer cannot create, drop or alter a graph or a label', async () => {
    for (const fn of ['ag_catalog.create_graph(name)', 'ag_catalog.drop_graph(name, boolean)', 'ag_catalog.create_vlabel(cstring, cstring)', 'ag_catalog.alter_graph(name, cstring, name)']) {
      expect([fn, (await adminSql(`SELECT has_function_privilege($1, '${fn}', 'EXECUTE') OR has_schema_privilege($1, 'ag_catalog', 'USAGE') AS x`, [W])).rows[0]!['x']]).toEqual([fn, false]);
    }
    expect((await attempt(writerPool, A, "SELECT ag_catalog.create_graph('orq_g_eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee')")).code).toBe('42501');
    expect((await attempt(writerPool, A, `SELECT ag_catalog.drop_graph('${NS(B)}', true)`)).code).toBe('42501');
    expect((await adminSql("SELECT count(*)::int AS n FROM ag_catalog.ag_graph WHERE name = 'orq_g_eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee'")).rows[0]!['n']).toBe(0);
  });

  it('RLS-EXEC-DIRECT-SQL: even the wrapper owners, under A context, read nothing of B and cannot write into B', async () => {
    for (const t of ['_ag_label_vertex', '_ag_label_edge', 'S12g1ProofNode', 'S12G1_PROOF_LINK']) {
      const crossed = await attempt(admin, A, `SELECT count(*)::int AS n FROM "${NS(B)}"."${t}"`, [], { role: 'orqentra_graph_read_exec' });
      expect([t, crossed.ok, crossed.rows[0]?.['n']]).toEqual([t, true, 0]);
      const own = await attempt(admin, B, `SELECT count(*)::int AS n FROM "${NS(B)}"."${t}"`, [], { role: 'orqentra_graph_read_exec' });
      expect(Number(own.rows[0]?.['n'])).toBeGreaterThan(0);
    }
    const insert = await attempt(admin, A, `INSERT INTO "${NS(B)}"."S12g1ProofNode" (properties) VALUES ($1::ag_catalog.agtype)`, [JSON.stringify({ organization_id: B, key: 'evil' })], {
      role: 'orqentra_graph_write_exec',
      age: true,
    });
    expect(insert).toMatchObject({ ok: false, code: '42501' });
  });

  it('RLS-EXEC-CYPHER: the write executor under A context cannot read or create anything in B through Cypher', async () => {
    const before = await fingerprint(B);
    const p = [JSON.stringify({ a: A, b: B })];
    const cy = (body: string) => `SELECT * FROM ag_catalog.cypher('${NS(B)}', $$ ${body} $$, $1) AS (r ag_catalog.agtype)`;
    expect((await attempt(admin, A, cy('MATCH (n) RETURN count(n)'), p, { role: 'orqentra_graph_write_exec', age: true })).rows[0]?.['r']).toBe('0');
    for (const body of [
      "CREATE (:S12g1ProofNode {organization_id: $b, key: 'evil-1'})",
      "CREATE (:S12g1ProofNode {organization_id: $a, key: 'evil-2'})",
      "MERGE (:S12g1ProofNode {organization_id: $b, key: 'evil-3'})",
    ]) {
      const r = await attempt(admin, A, cy(body), p, { role: 'orqentra_graph_write_exec', age: true });
      expect([body, r.ok]).toEqual([body, false]);
      expect(['23514', 'XX000']).toContain(r.code);
    }
    expect(await fingerprint(B)).toBe(before);
  });

  it('TIMEOUT-SERVER-BOUND: an expensive hop is cancelled BY THE SERVER; the caller returns in time; no backend lingers', async () => {
    const hub = { start: { label: NODE, key: 'hub' }, edge: LINK, direction: 'outbound' as const, maxHops: 1, limit: 500 };
    // control: the same hop with a generous budget succeeds — so the failure below is the bound, not an error.
    // BUDGET_MS covers connection acquisition too (every failed connection is destroyed, so each round re-connects);
    // 150 ms leaves the hop itself (hundreds of ms) far over budget while keeping the server, not the client, the one
    // that cancels it: every round must carry SQLSTATE 57014.
    const BUDGET_MS = 150;
    const t0 = Date.now();
    const full = await reader.traverse(C, { ...hub, timeoutMs: 4000 });
    const fullMs = Date.now() - t0;
    expect(full.truncated).toBe(true);
    expect(fullMs).toBeGreaterThan(BUDGET_MS);
    const rounds = 5;
    for (let i = 0; i < rounds; i++) {
      const started = Date.now();
      const e = await failureOf(reader.traverse(C, { ...hub, timeoutMs: BUDGET_MS }));
      const elapsed = Date.now() - started;
      expect(e).toBeInstanceOf(GraphClientError);
      expect((e as GraphClientError).failure).toBe('query_timeout');
      expect((e as GraphClientError).sqlState).toBe('57014');
      expect(elapsed).toBeLessThan(BUDGET_MS + 1000);
    }
    await sleep(1000);
    // BEGIN LINGER ASSERTION
    const linger = await adminSql(
      "SELECT count(*) FILTER (WHERE state = 'active')::int AS active, count(*)::int AS total " +
        'FROM pg_stat_activity WHERE usename = $1',
      [R],
    );
    expect(linger.rows[0]!['active']).toBe(0);
    expect(linger.rows[0]!['total']).toBeLessThanOrEqual(2);
    process.stdout.write(`S12-G2 linger checked: rounds=${rounds} full_hop_ms=${fullMs} reader_backends=${linger.rows[0]!['total']} active_after_grace=${linger.rows[0]!['active']}\n`);
    // END LINGER ASSERTION
  });

  it('FAILURES-REAL: absent namespace, unreachable engine, unregistered label — typed, never empty', async () => {
    expect(await code(reader.traverse(D, { start: { label: NODE, key: 'n-1' }, edge: LINK, direction: 'outbound', maxHops: 1 }))).toBe('namespace_absent');
    expect(await code(writer.upsertVertex(D, { vertex: { label: NODE, key: 'n-1' } }))).toBe('namespace_absent');
    const dead = pool(R, readerPw, DB, 1);
    try {
      expect(await code(new AgeTraversalClient(dead, TEST_VOCABULARY).namespaceStatus(A))).toBe('graph_unavailable');
    } finally {
      await dead.end();
    }
    const unregistered = defineGraphVocabulary({ vertexLabels: [{ name: 'S12g2Unregistered' }], edgeLabels: [{ name: 'S12G2_UNREGISTERED' }] });
    expect(await code(new AgeTraversalClient(readerPool, unregistered).traverse(A, { start: { label: unregistered.vertexLabels[0]!, key: 'x' }, edge: unregistered.edgeLabels[0]!, direction: 'outbound', maxHops: 1 }))).toBe('graph_misconfigured');
    await writer.upsertVertex(A, { vertex: { label: NODE, key: 'lonely' } });
    expect(await writerTraversal.traverse(A, { start: { label: NODE, key: 'lonely' }, edge: LINK, direction: 'outbound', maxHops: 5 })).toEqual({ startFound: true, vertices: [], truncated: false });
  });

  it('MALICIOUS-ORG-INPUT: display names, slugs, namespace strings and injection text select nothing and create nothing', async () => {
    const graphs = (await adminSql('SELECT count(*)::int AS n FROM ag_catalog.ag_graph')).rows[0]!['n'];
    for (const bad of ['org-integration-test-001', 'Acme Corp', NS(B), `${B}'); SELECT ag_catalog.drop_graph('${NS(B)}', true); --`]) {
      expect(() => trustedOrganizationId(bad)).toThrow(GraphClientError);
      expect(await code(reader.traverse(bad as TrustedOrganizationId, { start: { label: NODE, key: 'n-1' }, edge: LINK, direction: 'outbound', maxHops: 1 }))).toBe('invalid_organization');
    }
    expect((await adminSql('SELECT count(*)::int AS n FROM ag_catalog.ag_graph')).rows[0]!['n']).toBe(graphs);
    for (const row of (await adminSql('SELECT name::text AS name FROM ag_catalog.ag_graph')).rows) expect(row['name']).toMatch(AGE_NAMESPACE_PATTERN);
  });

  it('HEALTH-READINESS: ready only on an exact, safe engine; drift, wrong identity, absent namespace and a runaway are not ready', async () => {
    const before = [await fingerprint(A), await fingerprint(B)];
    expect(await new AgeGraphHealth(writerPool, W).health()).toEqual({ healthy: true });
    const ready = await new AgeGraphHealth(readerPool, R).readiness([A, B]);
    expect(ready.checks.filter((c) => !c.ok)).toEqual([]);
    expect(ready.ready).toBe(true);
    expect((await new AgeGraphHealth(writerPool, W).readiness([A])).ready).toBe(true);
    const failedNames = async (h: AgeGraphHealth, orgs: TrustedOrganizationId[] = []) => (await h.readiness(orgs)).checks.filter((c) => !c.ok).map((c) => c.name);
    expect(await failedNames(new AgeGraphHealth(readerPool, W))).toEqual(['runtime_identity']);
    expect(await failedNames(new AgeGraphHealth(readerPool, R), [D])).toEqual([`namespace:${D}`]);
    await adminSql(`GRANT EXECUTE ON FUNCTION orq_graph.upsert_edge(text, text, text, text, text, jsonb) TO ${R}`);
    expect(await failedNames(new AgeGraphHealth(readerPool, R))).toEqual(['runtime_posture_exact']);
    await adminSql(`REVOKE EXECUTE ON FUNCTION orq_graph.upsert_edge(text, text, text, text, text, jsonb) FROM ${R}`);
    // a long-running backend of the reader role is detected (only the operator / bootstrap identity terminates it)
    const sleeper = await readerPool.connect();
    const running = sleeper.query('SELECT pg_sleep(5)').catch(() => undefined);
    await sleep(1200);
    expect(await failedNames(new AgeGraphHealth(readerPool, R, { longRunningThresholdMs: 500 }))).toEqual(['no_long_running_backend']);
    await adminSql("SELECT pg_cancel_backend(pid) FROM pg_stat_activity WHERE usename = $1 AND query LIKE 'SELECT pg_sleep%'", [R]);
    await running;
    sleeper.release(true);
    expect([await fingerprint(A), await fingerprint(B)]).toEqual(before);
  });
});

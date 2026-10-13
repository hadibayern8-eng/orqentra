import { spawnSync } from 'child_process';
import { randomBytes, randomUUID } from 'crypto';
import neo4j, { type Driver } from 'neo4j-driver';
import {
  AgeTraversalClient,
  connectNeo4jOperator,
  connectNeo4jRuntime,
  deriveNeo4jCredentialReference,
  GraphClientError,
  GraphEngineSelector,
  graphRouteFromRecord,
  GraphRoutingError,
  Neo4jAuthorityBootstrap,
  Neo4jGraphHealth,
  Neo4jInstanceProvisioner,
  Neo4jMutationClient,
  neo4jRoleModel,
  Neo4jTraversalClient,
  trustedOrganizationId,
  type AgePool,
  type GraphRoute,
  type GraphTraversalClient,
  type Neo4jCredential,
  type Neo4jCredentialProvider,
  type Neo4jCredentialReference,
  type Neo4jGraphConnection,
} from '../src';
import { installDisposableDns } from './support/disposable-dns';
import { LINK, NODE, TEST_VOCABULARY } from './support/test-vocabulary';

/**
 * BUILD ORDER STEP 12, S12-G4 — the Neo4j adapter against ONE disposable, digest-pinned Neo4j 5.26.31 Enterprise
 * (Evaluation Agreement, operator-approved) over TLS with an ephemeral CA (scripts/test-graph-neo4j-harness.ps1). Skipped
 * unless the harness provides the endpoint port and the bootstrap admin password. Every value is synthetic; no password is
 * printed; nothing is contacted but the disposable instance.
 */
const PORT = process.env['ORQENTRA_NEO4J_TEST_PORT'];
const ADMIN_PASSWORD = process.env['ORQENTRA_NEO4J_TEST_ADMIN_PASSWORD'];
const enabled = typeof PORT === 'string' && /^[0-9]{4,5}$/.test(PORT) && typeof ADMIN_PASSWORD === 'string' && ADMIN_PASSWORD.length >= 24;
const suite = enabled ? describe : describe.skip;

const ENDPOINT = `neo4j+s://tenant-a.graph.orqentra.test:${PORT}`;
const ORG_A = trustedOrganizationId(randomUUID());
const ORG_B = trustedOrganizationId(randomUUID());
const root = (org: string) => `vault:secret/orqentra/development/organizations/${org}/graph/neo4j`;
const pw = () => randomBytes(24).toString('base64url');
const PASSWORDS = { reader: pw(), writer: pw(), provisioner: pw() };

const route = (org: string, overrides: Record<string, unknown> = {}): GraphRoute =>
  graphRouteFromRecord(trustedOrganizationId(org), {
    organizationId: org, effectiveEngine: 'neo4j', routingState: 'ready', targetEngine: null, previousEngine: null, revision: 2,
    neo4jUri: ENDPOINT, neo4jCredentialRef: root(org), ...overrides,
  });

/** Disposable stand-in for the Vault reader: per derived reference, records every request. */
class DisposableProvider implements Neo4jCredentialProvider {
  readonly requested: string[] = [];
  constructor(private readonly map: Map<string, Neo4jCredential>) {}
  async resolve(reference: Neo4jCredentialReference): Promise<Neo4jCredential> {
    this.requested.push(reference.reference);
    const c = this.map.get(reference.reference);
    if (!c) throw new Error('no such reference');
    return c;
  }
}
const providerFor = (...orgs: string[]) => {
  const m = new Map<string, Neo4jCredential>();
  for (const org of orgs) {
    m.set(root(org) + '/reader', { username: 'orqentra_graph_reader', password: PASSWORDS.reader });
    m.set(root(org) + '/writer', { username: 'orqentra_graph_writer', password: PASSWORDS.writer });
  }
  return new DisposableProvider(m);
};

const code = async (p: Promise<unknown>): Promise<string> => {
  try {
    await p;
    return 'ok';
  } catch (e) {
    if (e instanceof GraphClientError || e instanceof GraphRoutingError) return e.failure;
    return `raw:${(e as { code?: string }).code}`;
  }
};

suite('S12-G4 Neo4j adapter (disposable Neo4j 5.26.31 Enterprise over TLS)', () => {
  let admin: Driver;
  const raws: Driver[] = [];
  const conns: Neo4jGraphConnection[] = [];
  const raw = (user: string, password: string, url = ENDPOINT) => {
    const d = neo4j.driver(url, neo4j.auth.basic(user, password), { disableLosslessIntegers: true, maxTransactionRetryTime: 0, connectionTimeout: 5000 });
    raws.push(d);
    return d;
  };
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const run = async (d: Driver, cypher: string, params: Record<string, unknown> = {}, database = 'neo4j'): Promise<any[]> => {
    const s = d.session({ database });
    try {
      return (await s.run(cypher, params)).records.map((r) => r.toObject());
    } finally {
      await s.close();
    }
  };
  const rawCode = async (d: Driver, cypher: string, database = 'neo4j') => {
    try {
      await run(d, cypher, {}, database);
      return 'ok';
    } catch (e) {
      return String((e as { code?: string }).code);
    }
  };
  const counts = async () => (await run(admin,
    'MATCH (n:S12g1ProofNode) WITH count(n) AS v OPTIONAL MATCH ()-[r:S12G1_PROOF_LINK]->() RETURN v, count(r) AS e'))[0];
  const conn = async (org: string, role: 'reader' | 'writer', provider = providerFor(ORG_A, ORG_B)) => {
    const c = await connectNeo4jRuntime(route(org), role, provider);
    conns.push(c);
    return c;
  };
  let provisioner: Neo4jInstanceProvisioner;
  let bootstrap: Neo4jAuthorityBootstrap;

  beforeAll(async () => {
    installDisposableDns();
    admin = raw('neo4j', ADMIN_PASSWORD as string);
    for (let i = 0; i < 60; i++) {
      try {
        await admin.verifyConnectivity();
        break;
      } catch {
        await new Promise((r) => setTimeout(r, 1000));
      }
    }
    // Disposable instance only (synthetic *.graph.orqentra.test name): reset to a fresh-install state so the spec can
    // replay — Orqentra principals and data removed, PUBLIC's DEFAULT grants restored (the bootstrap must harden them).
    if (!new URL(ENDPOINT.replace('neo4j+s:', 'https:')).hostname.endsWith('.graph.orqentra.test')) throw new Error('not disposable');
    for (const name of ['orqentra_graph_reader', 'orqentra_graph_writer', 'orqentra_graph_provisioner']) {
      await run(admin, `DROP USER ${name} IF EXISTS`, {}, 'system');
      await run(admin, `DROP ROLE ${name} IF EXISTS`, {}, 'system');
    }
    for (const g of ['GRANT EXECUTE PROCEDURE * ON DBMS TO PUBLIC', 'GRANT EXECUTE USER DEFINED FUNCTION * ON DBMS TO PUBLIC', 'GRANT LOAD ON ALL DATA TO PUBLIC']) {
      await run(admin, g, {}, 'system');
    }
    // a fresh graph database (data, constraints, indexes) — users / roles live in `system` and were reset above
    await run(admin, 'CREATE OR REPLACE DATABASE neo4j WAIT', {}, 'system');
    for (let i = 0; i < 60; i++) {
      try {
        await run(admin, 'RETURN 1');
        break;
      } catch {
        await new Promise((r) => setTimeout(r, 1000));
      }
    }
    const b = connectNeo4jOperator('bootstrap', ENDPOINT, { username: 'neo4j', password: ADMIN_PASSWORD as string });
    conns.push(b);
    bootstrap = new Neo4jAuthorityBootstrap(b, TEST_VOCABULARY);
    await bootstrap.apply(PASSWORDS);
    const p = connectNeo4jOperator('provisioner', ENDPOINT, { username: 'orqentra_graph_provisioner', password: PASSWORDS.provisioner });
    conns.push(p);
    provisioner = new Neo4jInstanceProvisioner(p, TEST_VOCABULARY);
  }, 120_000);

  afterAll(async () => {
    for (const c of conns) await c.close();
    for (const d of raws) await d.close().catch(() => undefined);
  });

  it('N4J-VERSION: the pinned server is Neo4j 5.26.31 Enterprise and the pinned driver speaks Bolt 5.x to it over TLS', async () => {
    const [c] = await run(admin, 'CALL dbms.components() YIELD name, versions, edition RETURN name, versions, edition');
    expect(c).toEqual({ name: 'Neo4j Kernel', versions: ['5.26.31'], edition: 'enterprise' });
    const info = await admin.getServerInfo();
    expect((info.protocolVersion as unknown as { major: number }).major).toBe(5);
    expect(require('neo4j-driver/package.json').version).toBe('6.2.0');
  });

  it('TLS-HOSTNAME: a certificate valid for another DNS name is refused (chain AND hostname are verified)', async () => {
    const wrong = raw('neo4j', ADMIN_PASSWORD as string, `neo4j+s://tenant-b.graph.orqentra.test:${PORT}`);
    expect(await rawCode(wrong, 'RETURN 1')).toBe('ServiceUnavailable');
  });

  it('TLS-ADAPTER-HOSTNAME: the production adapter refuses an instance whose certificate does not name the endpoint', async () => {
    const c = connectNeo4jOperator('bootstrap', `neo4j+s://tenant-b.graph.orqentra.test:${PORT}`, { username: 'neo4j', password: ADMIN_PASSWORD as string });
    conns.push(c);
    const pc = connectNeo4jOperator('provisioner', `neo4j+s://tenant-b.graph.orqentra.test:${PORT}`, { username: 'orqentra_graph_provisioner', password: PASSWORDS.provisioner });
    conns.push(pc);
    const p = new Neo4jInstanceProvisioner(pc, TEST_VOCABULARY);
    expect(await code(p.inspectNamespace(ORG_A))).toBe('graph_unavailable');
    expect(await code(new Neo4jAuthorityBootstrap(c, TEST_VOCABULARY).rolePrivileges('orqentra_graph_reader'))).toBe('graph_unavailable');
  });

  it('TLS-UNTRUSTED-CA: a process that does not trust the ephemeral CA cannot connect', () => {
    const script = [
      "const dns=require('dns');const real=dns.lookup;dns.lookup=(h,o,cb)=>{if(typeof o==='function'){cb=o;o={}}",
      "if(/graph[.]orqentra[.]test$/.test(h))return o&&o.all?cb(null,[{address:'127.0.0.1',family:4}]):cb(null,'127.0.0.1',4);return real(h,o,cb)};",
      "const n=require('neo4j-driver');const d=n.driver(process.argv[1],n.auth.basic('neo4j',process.env.P));",
      "d.verifyConnectivity().then(()=>{console.log('CONNECTED');process.exit(0)}).catch(e=>{console.log('REFUSED '+e.code);process.exit(3)});",
    ].join('');
    const env: NodeJS.ProcessEnv = { ...process.env, P: ADMIN_PASSWORD };
    delete env['NODE_EXTRA_CA_CERTS'];
    const r = spawnSync(process.execPath, ['-e', script, ENDPOINT], { env, encoding: 'utf8', timeout: 30_000, cwd: __dirname });
    expect(r.status).toBe(3);
    expect(r.stdout).toContain('REFUSED');
    expect(r.stdout).not.toContain('CONNECTED');
  });

  it('TLS-PLAINTEXT-REFUSED: the server refuses an unencrypted Bolt connection (TLS REQUIRED)', async () => {
    expect(await rawCode(raw('neo4j', ADMIN_PASSWORD as string, `bolt://127.0.0.1:${PORT}`), 'RETURN 1')).not.toBe('ok');
  });

  it('AUTHORITY-EXACT: every role holds exactly its model; PUBLIC keeps home access only; each user holds only its role', async () => {
    for (const role of ['orqentra_graph_reader', 'orqentra_graph_writer', 'orqentra_graph_provisioner'] as const) {
      const reported = (await bootstrap.rolePrivileges(role)).sort();
      expect([role, reported]).toEqual([role, neo4jRoleModel(role, TEST_VOCABULARY).map((c) => `${c} TO \u0060${role}\u0060`).sort()]);
    }
    expect((await run(admin, 'SHOW ROLE PUBLIC PRIVILEGES AS COMMANDS', {}, 'system')).map((r) => r.command)).toEqual(['GRANT ACCESS ON HOME DATABASE TO `PUBLIC`']);
    const users = await run(admin, 'SHOW USERS YIELD user, roles RETURN user, roles', {}, 'system');
    for (const u of ['orqentra_graph_reader', 'orqentra_graph_writer', 'orqentra_graph_provisioner']) {
      expect([u, (users.find((x) => x.user === u)?.roles as string[]).sort()]).toEqual([u, ['PUBLIC', u].sort()]);
    }
    expect((users.find((x) => x.user === 'neo4j')?.roles as string[])).toContain('admin');
  });

  it('AUTHORITY-NORMALIZES: replay is idempotent and an excess grant / extra role is removed', async () => {
    await run(admin, 'GRANT DELETE ON GRAPH neo4j NODES * TO orqentra_graph_writer', {}, 'system');
    await run(admin, 'GRANT ROLE orqentra_graph_writer TO orqentra_graph_reader', {}, 'system');
    await bootstrap.apply();
    await bootstrap.apply();
    expect((await bootstrap.rolePrivileges('orqentra_graph_writer')).some((c) => c.includes('DELETE'))).toBe(false);
    const users = await run(admin, 'SHOW USERS YIELD user, roles RETURN user, roles', {}, 'system');
    expect((users.find((x) => x.user === 'orqentra_graph_reader')?.roles as string[]).sort()).toEqual(['PUBLIC', 'orqentra_graph_reader']);
  });

  it('PRINCIPAL-SEPARATION: reader / writer credentials cannot authenticate as another principal', async () => {
    expect(await rawCode(raw('orqentra_graph_writer', PASSWORDS.reader), 'RETURN 1')).toBe('Neo.ClientError.Security.Unauthorized');
    expect(await rawCode(raw('orqentra_graph_provisioner', PASSWORDS.writer), 'RETURN 1')).toBe('Neo.ClientError.Security.Unauthorized');
    expect(await rawCode(raw('orqentra_graph_provisioner', PASSWORDS.reader), 'RETURN 1')).toBe('Neo.ClientError.Security.Unauthorized');
    expect(await rawCode(raw('neo4j', PASSWORDS.provisioner), 'RETURN 1')).toBe('Neo.ClientError.Security.Unauthorized');
  });

  it('PROVISION-BIND: the instance is bound to Org A; replay creates nothing; inspection complete', async () => {
    expect(await provisioner.ensureNamespace(ORG_A)).toEqual({ created: true });
    const constraintsBefore = (await run(admin, 'SHOW CONSTRAINTS')).length;
    expect(await provisioner.ensureNamespace(ORG_A)).toEqual({ created: false });
    expect((await run(admin, 'SHOW CONSTRAINTS')).length).toBe(constraintsBefore);
    expect(await provisioner.inspectNamespace(ORG_A)).toEqual({ status: 'present', labelsComplete: true, isolationComplete: true, executorGrants: true });
    expect(await run(admin, 'MATCH (b:OrqentraInstanceBinding) RETURN b.organization_id AS o')).toEqual([{ o: ORG_A }]);
  });

  it('PROVISION-REBIND-REFUSED: binding the same instance to Org B is refused and changes nothing', async () => {
    const constraints = (await run(admin, 'SHOW CONSTRAINTS')).length;
    expect(await code(provisioner.ensureNamespace(ORG_B))).toBe('tenant_binding_mismatch');
    expect(await code(provisioner.inspectNamespace(ORG_B))).toBe('tenant_binding_mismatch');
    expect(await run(admin, 'MATCH (b:OrqentraInstanceBinding) RETURN b.organization_id AS o')).toEqual([{ o: ORG_A }]);
    expect((await run(admin, 'SHOW CONSTRAINTS')).length).toBe(constraints);
  });

  it('BINDING-UNIQUE: a second binding node cannot exist, and a binding must name an organization (DB constraints)', async () => {
    expect(await rawCode(admin, `CREATE (:OrqentraInstanceBinding {singleton: 'orqentra', organization_id: '${ORG_B}'})`)).toBe('Neo.ClientError.Schema.ConstraintValidationFailed');
    expect(await rawCode(admin, "CREATE (:OrqentraInstanceBinding {singleton: 'second'})")).toBe('Neo.ClientError.Schema.ConstraintValidationFailed');
  });

  it('WRITER-UPSERT-IDEMPOTENT: typed upserts replayed 3x leave exactly 4 vertices and 3 edges', async () => {
    const writer = new Neo4jMutationClient(await conn(ORG_A, 'writer'), TEST_VOCABULARY);
    for (let i = 0; i < 3; i++) {
      for (const k of ['a', 'b', 'c', 'd']) await writer.upsertVertex(ORG_A, { vertex: { label: NODE, key: k }, properties: { proof_rank: 1, proof_tag: 'synthetic' } });
      for (const [f, t] of [['a', 'b'], ['b', 'c'], ['c', 'd']]) {
        await writer.upsertEdge(ORG_A, { label: LINK, from: { label: NODE, key: f! }, to: { label: NODE, key: t! }, properties: { proof_weight: 1 } });
      }
    }
    expect(await counts()).toEqual({ v: 4, e: 3 });
    expect(await code(writer.upsertEdge(ORG_A, { label: LINK, from: { label: NODE, key: 'a' }, to: { label: NODE, key: 'nope' } }))).toBe('endpoint_absent');
  });

  it('READER-TRAVERSE: bounded BFS — hops, inbound, truncation, absent start, legitimate empty', async () => {
    const reader = new Neo4jTraversalClient(await conn(ORG_A, 'reader'), TEST_VOCABULARY);
    const t = (key: string, maxHops: number, extra: Record<string, unknown> = {}) =>
      reader.traverse(ORG_A, { start: { label: NODE, key }, edge: LINK, direction: 'outbound', maxHops, ...extra });
    expect((await t('a', 1)).vertices.map((v) => v.key)).toEqual(['b']);
    expect((await t('a', 3)).vertices.map((v) => v.key)).toEqual(['b', 'c', 'd']);
    expect((await t('a', 5, { limit: 2 }))).toEqual({ startFound: true, vertices: [{ label: 'S12g1ProofNode', key: 'b' }, { label: 'S12g1ProofNode', key: 'c' }], truncated: true });
    expect((await t('d', 3, { direction: 'inbound' })).vertices.map((v) => v.key)).toEqual(['a', 'b', 'c']);
    expect(await t('absent', 2)).toEqual({ startFound: false, vertices: [], truncated: false });
    expect(await t('d', 2)).toEqual({ startFound: true, vertices: [], truncated: false });
    expect(await code(t('a', 6))).toBe('invalid_request');
    expect(await code(t('a', 2, { limit: 501 }))).toBe('invalid_request');
    expect(await reader.namespaceStatus(ORG_A)).toBe('present');
  });

  it('READER-CYCLES: a cycle never re-expands (each vertex at most once)', async () => {
    const writer = new Neo4jMutationClient(await conn(ORG_A, 'writer'), TEST_VOCABULARY);
    await writer.upsertEdge(ORG_A, { label: LINK, from: { label: NODE, key: 'd' }, to: { label: NODE, key: 'a' } });
    const reader = new Neo4jTraversalClient(await conn(ORG_A, 'reader'), TEST_VOCABULARY);
    expect((await reader.traverse(ORG_A, { start: { label: NODE, key: 'a' }, edge: LINK, direction: 'outbound', maxHops: 5 })).vertices.map((v) => v.key)).toEqual(['b', 'c', 'd']);
  });

  it('READER-DENIED: the reader principal is technically unable to mutate, change schema or administer', async () => {
    const r = raw('orqentra_graph_reader', PASSWORDS.reader);
    const forbidden = 'Neo.ClientError.Security.Forbidden';
    for (const cypher of [
      "CREATE (:S12g1ProofNode {organization_id: 'x', key: 'r1'})",
      `MERGE (:S12g1ProofNode {organization_id: '${ORG_A}', key: 'r2'})`,
      "MATCH (a:S12g1ProofNode {key: 'a'}), (b:S12g1ProofNode {key: 'b'}) CREATE (a)-[:S12G1_PROOF_LINK]->(b)",
      "MATCH (a:S12g1ProofNode {key: 'a'}), (b:S12g1ProofNode {key: 'c'}) MERGE (a)-[:S12G1_PROOF_LINK]->(b)",
      "MATCH (n:S12g1ProofNode {key: 'a'}) SET n.proof_rank = 9",
      "MATCH (n:S12g1ProofNode {key: 'a'}) REMOVE n.proof_tag",
      "MATCH (n:S12g1ProofNode {key: 'a'}) DETACH DELETE n",
      "MATCH ()-[e:S12G1_PROOF_LINK]->() DELETE e",
      'CREATE CONSTRAINT reader_c FOR (n:S12g1ProofNode) REQUIRE n.proof_tag IS UNIQUE',
      'DROP CONSTRAINT orq_key_S12g1ProofNode',
      'CREATE INDEX reader_i FOR (n:S12g1ProofNode) ON (n.proof_tag)',
      "CALL db.createProperty('reader_prop')",
      "MATCH (b:OrqentraInstanceBinding) SET b.organization_id = 'x'",
    ]) expect([cypher, await rawCode(r, cypher)]).toEqual([cypher, forbidden]);
    for (const cypher of [
      "CREATE USER reader_u SET PASSWORD 'abcdefghij1234567890abcd'",
      "ALTER USER orqentra_graph_writer SET PASSWORD 'abcdefghij1234567890abcd'",
      'CREATE ROLE reader_r', 'RENAME ROLE orqentra_graph_writer TO x', 'GRANT ROLE admin TO orqentra_graph_reader',
      'GRANT DELETE ON GRAPH neo4j NODES * TO orqentra_graph_reader', 'DENY MATCH {*} ON GRAPH neo4j NODES * TO orqentra_graph_writer',
      'CREATE DATABASE reader_db',
    ]) expect([cypher, await rawCode(r, cypher, 'system')]).toEqual([cypher, forbidden]);
    await run(admin, 'CREATE INDEX orq_probe_index IF NOT EXISTS FOR (n:S12g1ProofNode) ON (n.proof_tag)');
    expect(await rawCode(r, 'DROP INDEX orq_probe_index')).toBe(forbidden);
    expect(await rawCode(raw('orqentra_graph_writer', PASSWORDS.writer), 'DROP INDEX orq_probe_index')).toBe(forbidden);
    await run(admin, 'DROP INDEX orq_probe_index');
    expect(await rawCode(r, "LOAD CSV FROM 'file:///etc/passwd' AS l RETURN l")).toBe(forbidden);
    const readerConn = await conn(ORG_A, 'reader');
    expect(() => new Neo4jMutationClient(readerConn, TEST_VOCABULARY)).toThrow(GraphClientError);
    expect(() => new Neo4jInstanceProvisioner(readerConn, TEST_VOCABULARY)).toThrow(GraphClientError);
    expect(await counts()).toEqual({ v: 4, e: 4 });
  });

  it('WRITER-DENIED: the writer has typed DML only — no delete, label change, new token, schema, admin, database or rebind', async () => {
    const w = raw('orqentra_graph_writer', PASSWORDS.writer);
    const forbidden = 'Neo.ClientError.Security.Forbidden';
    for (const cypher of [
      "MATCH (n:S12g1ProofNode {key: 'd'}) DETACH DELETE n",
      "MATCH ()-[e:S12G1_PROOF_LINK]->() DELETE e",
      "MATCH (n:S12g1ProofNode {key: 'a'}) SET n:Promoted",
      "MATCH (n:S12g1ProofNode {key: 'a'}) REMOVE n:S12g1ProofNode",
      "CREATE (:UnregisteredLabel {key: 'x'})",
      "MATCH (n:S12g1ProofNode {key: 'a'}) SET n.unregistered_property = 1",
      'CREATE CONSTRAINT writer_c FOR (n:S12g1ProofNode) REQUIRE n.proof_tag IS UNIQUE',
      'DROP CONSTRAINT orq_key_S12g1ProofNode',
      'CREATE INDEX writer_i FOR (n:S12g1ProofNode) ON (n.proof_tag)',
      "CALL db.createProperty('writer_prop')",
      `MATCH (b:OrqentraInstanceBinding) SET b.organization_id = '${ORG_B}'`,
      'MATCH (b:OrqentraInstanceBinding) DELETE b',
      `CREATE (:OrqentraInstanceBinding {singleton: 'w', organization_id: '${ORG_B}'})`,
      "LOAD CSV FROM 'file:///etc/passwd' AS l RETURN l",
    ]) expect([cypher, await rawCode(w, cypher)]).toEqual([cypher, forbidden]);
    for (const cypher of [
      "CREATE USER writer_u SET PASSWORD 'abcdefghij1234567890abcd'", 'CREATE ROLE writer_r',
      'GRANT ROLE admin TO orqentra_graph_writer', 'GRANT DELETE ON GRAPH neo4j NODES * TO orqentra_graph_writer',
      'CREATE DATABASE writer_db', 'STOP DATABASE neo4j',
    ]) expect([cypher, await rawCode(w, cypher, 'system')]).toEqual([cypher, forbidden]);
    expect(() => new Neo4jInstanceProvisioner(conns.find((c) => c.authority === 'writer') as Neo4jGraphConnection, TEST_VOCABULARY)).toThrow(GraphClientError);
    expect(await run(admin, 'MATCH (b:OrqentraInstanceBinding) RETURN b.organization_id AS o')).toEqual([{ o: ORG_A }]);
    expect(await counts()).toEqual({ v: 4, e: 4 });
  });

  it('TENANT-MISMATCH: an Org B route aimed at Org A\u2019s instance fails closed before any graph work', async () => {
    const readerB = new Neo4jTraversalClient(await conn(ORG_B, 'reader'), TEST_VOCABULARY);
    const writerB = new Neo4jMutationClient(await conn(ORG_B, 'writer'), TEST_VOCABULARY);
    expect(await code(readerB.traverse(ORG_B, { start: { label: NODE, key: 'a' }, edge: LINK, direction: 'outbound', maxHops: 3 }))).toBe('tenant_binding_mismatch');
    expect(await code(readerB.namespaceStatus(ORG_B))).toBe('tenant_binding_mismatch');
    expect(await code(writerB.upsertVertex(ORG_B, { vertex: { label: NODE, key: 'b-owned' } }))).toBe('tenant_binding_mismatch');
    const readerA = new Neo4jTraversalClient(await conn(ORG_A, 'reader'), TEST_VOCABULARY);
    expect(await code(readerA.traverse(ORG_B, { start: { label: NODE, key: 'a' }, edge: LINK, direction: 'outbound', maxHops: 3 }))).toBe('tenant_binding_mismatch');
    expect(await counts()).toEqual({ v: 4, e: 4 });
    expect(await run(admin, `MATCH (n) WHERE n.organization_id = '${ORG_B}' RETURN count(n) AS c`)).toEqual([{ c: 0 }]);
  });

  it('SELECTOR: a ready Neo4j route selects the Neo4j adapter; AGE stays AGE; not-ready / missing adapter fail closed; no fallback', async () => {
    const untouched: AgePool = { connect: jest.fn(() => Promise.reject(new Error('never'))) } as unknown as AgePool;
    const age = new AgeTraversalClient(untouched, TEST_VOCABULARY);
    const neo = new Neo4jTraversalClient(await conn(ORG_A, 'reader'), TEST_VOCABULARY);
    const selector = new GraphEngineSelector<GraphTraversalClient>({ age, neo4j: neo });
    const selected = selector.select(ORG_A, route(ORG_A));
    expect(selected).toBe(neo);
    expect((await selected.traverse(ORG_A, { start: { label: NODE, key: 'a' }, edge: LINK, direction: 'outbound', maxHops: 1 })).vertices).toHaveLength(1);
    const ageRoute = graphRouteFromRecord(ORG_A, { organizationId: ORG_A, effectiveEngine: 'age', routingState: 'ready', targetEngine: null, previousEngine: null, revision: 2, neo4jUri: null, neo4jCredentialRef: null });
    expect(selector.select(ORG_A, ageRoute)).toBe(age);
    const unprovisioned = graphRouteFromRecord(ORG_A, { organizationId: ORG_A, effectiveEngine: 'neo4j', routingState: 'unprovisioned', targetEngine: null, previousEngine: null, revision: 1, neo4jUri: null, neo4jCredentialRef: null });
    expect(await code(Promise.resolve().then(() => selector.select(ORG_A, unprovisioned)))).toBe('route_not_ready');
    const ageOnly = new GraphEngineSelector<GraphTraversalClient>({ age });
    expect(await code(Promise.resolve().then(() => ageOnly.select(ORG_A, route(ORG_A))))).toBe('engine_unavailable');
    expect(untouched.connect).not.toHaveBeenCalled();
  });

  it('CREDENTIAL-ROOT: runtime references are derived <root>/<role> from the route; a provider cannot swap principals', async () => {
    const provider = providerFor(ORG_A, ORG_B);
    conns.push(await connectNeo4jRuntime(route(ORG_A), 'reader', provider), await connectNeo4jRuntime(route(ORG_A), 'writer', provider));
    conns.push(await connectNeo4jRuntime(route(ORG_B), 'reader', provider));
    expect(provider.requested).toEqual([root(ORG_A) + '/reader', root(ORG_A) + '/writer', root(ORG_B) + '/reader']);
    expect(deriveNeo4jCredentialReference(route(ORG_A), 'reader').reference).toBe(root(ORG_A) + '/reader');
    const swapped = new DisposableProvider(new Map([[root(ORG_A) + '/reader', { username: 'orqentra_graph_writer', password: PASSWORDS.writer }]]));
    expect(await code(connectNeo4jRuntime(route(ORG_A), 'reader', swapped))).toBe('graph_misconfigured');
    expect(await code(connectNeo4jRuntime(route(ORG_A), 'provisioner' as never, provider))).toBe('invalid_request');
  });

  it('HEALTH-READY: reader and writer are healthy and ready for Org A; readiness writes nothing', async () => {
    const before = await counts();
    for (const role of ['reader', 'writer'] as const) {
      const h = new Neo4jGraphHealth(await conn(ORG_A, role), TEST_VOCABULARY);
      expect(await h.health()).toEqual({ healthy: true });
      const r = await h.readiness(ORG_A);
      expect([role, r.checks.filter((c) => !c.ok)]).toEqual([role, []]);
      expect(r.ready).toBe(true);
      expect(r.checks.map((c) => c.name)).toEqual(['server_version', 'tls', 'tenant_binding', 'identity', 'privileges_exact', 'constraints', 'bounds', 'no_long_running']);
    }
    expect(await counts()).toEqual(before);
  });

  it('NOT-READY-TENANT: an Org B identity on Org A\u2019s instance is NOT READY (tenant binding)', async () => {
    const r = await new Neo4jGraphHealth(await conn(ORG_B, 'reader'), TEST_VOCABULARY).readiness(ORG_B);
    expect(r.ready).toBe(false);
    expect(r.checks.find((c) => c.name === 'tenant_binding')).toEqual({ name: 'tenant_binding', ok: false, failure: 'tenant_binding_mismatch' });
  });

  it('NOT-READY-EXCESS: an excess privilege on the writer, or PUBLIC LOAD, is NOT READY until the bootstrap normalizes it', async () => {
    const writer = new Neo4jGraphHealth(await conn(ORG_A, 'writer'), TEST_VOCABULARY);
    const reader = new Neo4jGraphHealth(await conn(ORG_A, 'reader'), TEST_VOCABULARY);
    await run(admin, 'GRANT DELETE ON GRAPH neo4j NODES * TO orqentra_graph_writer', {}, 'system');
    await run(admin, 'GRANT LOAD ON ALL DATA TO PUBLIC', {}, 'system');
    expect((await writer.readiness(ORG_A)).checks.find((c) => c.name === 'privileges_exact')?.ok).toBe(false);
    expect((await reader.readiness(ORG_A)).checks.find((c) => c.name === 'privileges_exact')?.ok).toBe(false);
    expect((await provisioner.inspectNamespace(ORG_A)).executorGrants).toBe(false);
    await bootstrap.apply();
    expect((await writer.readiness(ORG_A)).ready).toBe(true);
    expect((await reader.readiness(ORG_A)).ready).toBe(true);
  });

  it('NOT-READY-WRONG-ROLE: a reader holding the writer role is NOT READY (identity)', async () => {
    const reader = new Neo4jGraphHealth(await conn(ORG_A, 'reader'), TEST_VOCABULARY);
    await run(admin, 'GRANT ROLE orqentra_graph_writer TO orqentra_graph_reader', {}, 'system');
    const r = await reader.readiness(ORG_A);
    expect(r.checks.find((c) => c.name === 'identity')?.ok).toBe(false);
    await bootstrap.apply();
    expect((await reader.readiness(ORG_A)).ready).toBe(true);
  });

  it('NOT-READY-CONSTRAINT: a dropped NODE KEY constraint is NOT READY until provisioning replays', async () => {
    const reader = new Neo4jGraphHealth(await conn(ORG_A, 'reader'), TEST_VOCABULARY);
    await run(admin, 'DROP CONSTRAINT orq_key_S12g1ProofNode');
    expect((await reader.readiness(ORG_A)).checks.find((c) => c.name === 'constraints')?.ok).toBe(false);
    expect((await provisioner.inspectNamespace(ORG_A)).labelsComplete).toBe(false);
    expect(await provisioner.ensureNamespace(ORG_A)).toEqual({ created: false });
    expect((await reader.readiness(ORG_A)).ready).toBe(true);
  });

  it('FAILURES: unavailable, unauthorized and not-ready are typed — never an empty result', async () => {
    const down = await connectNeo4jRuntime(route(ORG_A, { neo4jUri: 'neo4j+s://tenant-a.graph.orqentra.test:1' }), 'reader', providerFor(ORG_A));
    conns.push(down);
    expect(await new Neo4jGraphHealth(down, TEST_VOCABULARY).health()).toEqual({ healthy: false, failure: 'graph_unavailable' });
    expect(await code(new Neo4jTraversalClient(down, TEST_VOCABULARY).traverse(ORG_A, { start: { label: NODE, key: 'a' }, edge: LINK, direction: 'outbound', maxHops: 1 }))).toBe('graph_unavailable');
    const bad = await connectNeo4jRuntime(route(ORG_A), 'reader', new DisposableProvider(new Map([[root(ORG_A) + '/reader', { username: 'orqentra_graph_reader', password: 'wrong-' + pw() }]])));
    conns.push(bad);
    expect(await code(new Neo4jTraversalClient(bad, TEST_VOCABULARY).traverse(ORG_A, { start: { label: NODE, key: 'a' }, edge: LINK, direction: 'outbound', maxHops: 1 }))).toBe('graph_unauthorized');
    const unprovisioned = graphRouteFromRecord(ORG_A, { organizationId: ORG_A, effectiveEngine: 'neo4j', routingState: 'unprovisioned', targetEngine: null, previousEngine: null, revision: 1, neo4jUri: null, neo4jCredentialRef: null });
    expect(await code(connectNeo4jRuntime(unprovisioned, 'reader', providerFor(ORG_A)))).toBe('route_not_ready');
  });

  it('TIMEOUT-SERVER-BOUND: a heavy hop is cancelled by the SERVER within budget; no transaction of the reader lingers', async () => {
    // 1 start, 500 frontier vertices, 800 DISTINCT sinks per frontier vertex (400 000), 500 + 400 000 edges — synthetic,
    // organization-stamped, created by the bootstrap admin (test setup only). The second hop must de-duplicate 400 000
    // candidates: heavy enough that even a warm server cannot finish it inside a 100 ms budget.
    await run(admin, `CREATE (:S12g1ProofNode {organization_id: $o, key: 'tq-start'})`, { o: ORG_A });
    await run(admin, `UNWIND range(1, 500) AS i CREATE (:S12g1ProofNode {organization_id: $o, key: 'tq-f-' + i})`, { o: ORG_A });
    await run(admin, `MATCH (s:S12g1ProofNode {organization_id: $o, key: 'tq-start'}) MATCH (f:S12g1ProofNode {organization_id: $o}) WHERE f.key STARTS WITH 'tq-f-' CREATE (s)-[:S12G1_PROOF_LINK {organization_id: $o}]->(f)`, { o: ORG_A });
    for (let b = 0; b < 25; b++) {
      await run(admin, `UNWIND range($from, $to) AS i MATCH (f:S12g1ProofNode {organization_id: $o, key: 'tq-f-' + i}) UNWIND range(1, 800) AS j CREATE (f)-[:S12G1_PROOF_LINK {organization_id: $o}]->(:S12g1ProofNode {organization_id: $o, key: 'tq-s-' + i + '-' + j})`,
        { o: ORG_A, from: neo4j.int(b * 20 + 1), to: neo4j.int(b * 20 + 20) });
    }
    const reader = new Neo4jTraversalClient(await conn(ORG_A, 'reader'), TEST_VOCABULARY);
    const q = (timeoutMs: number) => reader.traverse(ORG_A, { start: { label: NODE, key: 'tq-start' }, edge: LINK, direction: 'outbound', maxHops: 2, limit: 500, timeoutMs });
    const t0 = Date.now();
    const control = await q(4000).then(() => 'ok', (e) => (e as GraphClientError).failure);
    const controlMs = Date.now() - t0;
    const rounds: number[] = [];
    const codes: string[] = [];
    for (let i = 0; i < 5; i++) {
      const s = Date.now();
      codes.push(await code(q(100)));
      rounds.push(Date.now() - s);
    }
    await new Promise((r) => setTimeout(r, 1000));
    const active = await run(admin, "SHOW TRANSACTIONS YIELD username, status WHERE username = 'orqentra_graph_reader' RETURN count(*) AS c", {}, 'neo4j');
    process.stdout.write(`S12-G4 timeout checked: control=${control} control_ms=${controlMs} codes=${[...new Set(codes)].join(',')} rounds=${rounds.length} max_round_ms=${Math.max(...rounds)} active_after_grace=${active[0]?.c}\n`);
    expect(controlMs).toBeGreaterThan(300);
    expect(codes).toEqual(['query_timeout', 'query_timeout', 'query_timeout', 'query_timeout', 'query_timeout']);
    // well BEFORE the client deadline (budget + 1000 ms): the server itself cancelled every round
    for (const ms of rounds) expect(ms).toBeLessThan(600);
    expect(active).toEqual([{ c: 0 }]);
  }, 300_000);

  it('NO-LINGER: no transaction of any runtime principal remains open', async () => {
    const rows = await run(admin, "SHOW TRANSACTIONS YIELD username WHERE username STARTS WITH 'orqentra_graph_' RETURN count(*) AS c");
    expect(rows).toEqual([{ c: 0 }]);
  });
});

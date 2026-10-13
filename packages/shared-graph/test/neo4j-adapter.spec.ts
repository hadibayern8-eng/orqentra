import { randomUUID } from 'crypto';
import {
  connectNeo4jOperator,
  connectNeo4jRuntime,
  deriveNeo4jCredentialReference,
  defineGraphVocabulary,
  GraphClientError,
  graphRouteFromRecord,
  GraphRoutingError,
  Neo4jAuthorityBootstrap,
  Neo4jInstanceProvisioner,
  Neo4jMutationClient,
  neo4jRoleModel,
  Neo4jTraversalClient,
  trustedOrganizationId,
  type Neo4jCredentialProvider,
  type Neo4jGraphConnection,
} from '../src';
import { classifyNeo4jFailure } from '../src/neo4j/neo4j-failure';
import { neo4jNeighbors, neo4jStartVertex, neo4jUpsertEdge, neo4jUpsertVertex, NEO4J_STATEMENTS } from '../src/neo4j/neo4j-statements';
import { LINK, NODE, TEST_VOCABULARY } from './support/test-vocabulary';

/** S12-G4 — the Neo4j adapter's server-free contract (the disposable harness proves the rest against Neo4j). */

const A = trustedOrganizationId(randomUUID());
const B = trustedOrganizationId(randomUUID());
const ENDPOINT = 'neo4j+s://unit-a.graph.orqentra.test:7687';
const root = (org: string) => `vault:secret/orqentra/development/organizations/${org}/graph/neo4j`;
const record = (org: string, o: Record<string, unknown> = {}) => ({
  organizationId: org, effectiveEngine: 'neo4j', routingState: 'ready', targetEngine: null, previousEngine: null, revision: 2,
  neo4jUri: ENDPOINT, neo4jCredentialRef: root(org), ...o,
});
const route = (org: string, o: Record<string, unknown> = {}) => graphRouteFromRecord(trustedOrganizationId(org), record(org, o));
const provider: Neo4jCredentialProvider = {
  resolve: async (r) => ({ username: r.role === 'reader' ? 'orqentra_graph_reader' : 'orqentra_graph_writer', password: 'unit-' + r.role + '-not-a-real-secret' }),
};
const failureOf = async (fn: () => unknown): Promise<string> => {
  try {
    await fn();
    return 'ok';
  } catch (e) {
    if (e instanceof GraphClientError || e instanceof GraphRoutingError) return e.failure;
    throw e;
  }
};
const opened: Neo4jGraphConnection[] = [];
afterAll(async () => {
  for (const c of opened) await c.close();
});
const keep = <T extends Neo4jGraphConnection>(c: T) => (opened.push(c), c);

describe('NEO4J-STATEMENTS: fixed templates, parameters only, closed tokens', () => {
  it('STMT-PARAMS: every value is a $parameter; labels / types are back-quoted vocabulary tokens; no variable length', () => {
    const texts = [neo4jStartVertex(NODE), neo4jNeighbors(LINK, 'outbound'), neo4jNeighbors(LINK, 'inbound'), neo4jUpsertVertex(NODE),
      neo4jUpsertEdge(LINK, NODE, NODE), NEO4J_STATEMENTS.binding, NEO4J_STATEMENTS.bind].map((s) => s.text);
    for (const t of texts) {
      expect(t).not.toMatch(/[*][0-9.]|[*]\s*[\]]/);
      expect(t).not.toMatch(/organization_id: '|key: '/);
    }
    expect(neo4jStartVertex(NODE).text).toBe('MATCH (s:`S12g1ProofNode` {organization_id: $organization_id, key: $key}) RETURN elementId(s) AS id');
    expect(neo4jNeighbors(LINK, 'outbound').text).toContain('(s)-[e:`S12G1_PROOF_LINK`]->(m)');
    expect(neo4jNeighbors(LINK, 'inbound').text).toContain('(s)<-[e:`S12G1_PROOF_LINK`]-(m)');
    expect(neo4jNeighbors(LINK, 'outbound').text).toContain('NOT elementId(m) IN $visited');
    expect(neo4jNeighbors(LINK, 'outbound').text).toContain('LIMIT $needed');
    expect(neo4jUpsertVertex(NODE).text).toBe('MERGE (n:`S12g1ProofNode` {organization_id: $organization_id, key: $key}) SET n += $properties');
  });

  it('STMT-CLOSED-TOKENS: a forged label / type or an unknown direction is refused before any statement exists', () => {
    expect(() => neo4jStartVertex({ kind: 'vertex', name: 'X`) DETACH DELETE (n', properties: [] })).toThrow(GraphClientError);
    expect(() => neo4jNeighbors({ kind: 'edge', name: 'A]->() DELETE e //', properties: [] }, 'outbound')).toThrow(GraphClientError);
    expect(() => neo4jNeighbors(LINK, 'both' as never)).toThrow(GraphClientError);
  });
});

describe('ENDPOINT-CONTRACT: neo4j+s://<dns name>[:port] only', () => {
  const credential = { username: 'neo4j', password: 'unit-bootstrap-not-real' };
  it.each([
    'neo4j://unit-a.graph.orqentra.test:7687',
    'bolt://unit-a.graph.orqentra.test:7687',
    'bolt+s://unit-a.graph.orqentra.test:7687',
    'neo4j+ssc://unit-a.graph.orqentra.test:7687',
    'http://unit-a.graph.orqentra.test:7474',
    'https://unit-a.graph.orqentra.test:7473',
    'file:///etc/passwd',
    'neo4j+s://neo4j:hunter2@unit-a.graph.orqentra.test:7687',
    'neo4j+s://neo4j@unit-a.graph.orqentra.test',
    'neo4j+s://unit-a.graph.orqentra.test:7687?password=x',
    'neo4j+s://unit-a.graph.orqentra.test:7687#token',
    'neo4j+s://unit-a.graph.orqentra.test:7687/db',
    'neo4j+s://localhost:7687',
    'neo4j+s://127.0.0.1:7687',
  ])('ENDPOINT-REFUSED %p', async (endpoint) => {
    expect(await failureOf(() => connectNeo4jOperator('bootstrap', endpoint, credential))).toBe('route_invalid');
  });

  it('ENDPOINT-ACCEPTED: a TLS DNS endpoint is accepted without contacting it', () => {
    keep(connectNeo4jOperator('bootstrap', ENDPOINT, credential));
  });
});

describe('CREDENTIAL-ROOT: V045 neo4j_credential_ref is a root; runtime references are <root>/<role>', () => {
  it('CRED-DERIVE: reader and writer references are deterministic and organization-bound', () => {
    expect(deriveNeo4jCredentialReference(route(A), 'reader')).toEqual({ organizationId: A, role: 'reader', reference: root(A) + '/reader' });
    expect(deriveNeo4jCredentialReference(route(A), 'writer').reference).toBe(root(A) + '/writer');
    expect(deriveNeo4jCredentialReference(route(B), 'reader').reference).toBe(root(B) + '/reader');
  });

  it.each(['provisioner', 'bootstrap', 'reader/../writer', '../writer', 'reader/x', ''])('CRED-ROLE-CLOSED %p', async (role) => {
    expect(await failureOf(() => deriveNeo4jCredentialReference(route(A), role as never))).toBe('invalid_request');
  });

  it.each([
    root(A) + '/../writer', root(A) + '/reader', root(A).replace('/graph/neo4j', '/graph/neo4j%2f..'), root(B),
    'vault:secret/orqentra/development/organizations/' + A + '/connectors/odoo',
  ])('CRED-ROOT-ESCAPE refused by the route itself %p', async (ref) => {
    expect(await failureOf(() => route(A, { neo4jCredentialRef: ref }))).toBe('route_invalid');
  });

  it('CRED-ROUTE-STATE: an AGE route, an unprovisioned route or a forged route yields no Neo4j reference', async () => {
    const age = graphRouteFromRecord(A, record(A, { effectiveEngine: 'age', neo4jUri: null, neo4jCredentialRef: null }));
    const unprovisioned = graphRouteFromRecord(A, record(A, { routingState: 'unprovisioned', neo4jUri: null, neo4jCredentialRef: null }));
    expect(await failureOf(() => deriveNeo4jCredentialReference(age, 'reader'))).toBe('engine_unavailable');
    expect(await failureOf(() => deriveNeo4jCredentialReference(unprovisioned, 'reader'))).toBe('route_not_ready');
    expect(await failureOf(() => deriveNeo4jCredentialReference({ ...route(A) }, 'reader'))).toBe('route_invalid');
  });

  it('CRED-PRINCIPAL: a provider cannot hand a role another principal; an operator provisioner must be the provisioner', async () => {
    const swap: Neo4jCredentialProvider = { resolve: async () => ({ username: 'orqentra_graph_writer', password: 'x-not-real' }) };
    expect(await failureOf(() => connectNeo4jRuntime(route(A), 'reader', swap))).toBe('graph_misconfigured');
    const failing: Neo4jCredentialProvider = { resolve: async () => { throw new Error('vault said: secret/data/... 403 token s.abc'); } };
    const e = await connectNeo4jRuntime(route(A), 'reader', failing).catch((x) => x);
    expect(e).toBeInstanceOf(GraphClientError);
    expect(JSON.stringify(e) + e.message).not.toMatch(/vault said|s[.]abc|403/);
    expect(await failureOf(() => connectNeo4jOperator('provisioner', ENDPOINT, { username: 'neo4j', password: 'x-not-real' }))).toBe('graph_misconfigured');
  });
});

describe('CAPABILITY-SPLIT + validation before any engine contact', () => {
  let reader: Neo4jGraphConnection;
  let writer: Neo4jGraphConnection;
  beforeAll(async () => {
    // an endpoint nothing listens on: any contact would fail as graph_unavailable, so a different code proves no contact
    reader = keep(await connectNeo4jRuntime(route(A, { neo4jUri: 'neo4j+s://unit-dead.graph.orqentra.test:1' }), 'reader', provider));
    writer = keep(await connectNeo4jRuntime(route(A, { neo4jUri: 'neo4j+s://unit-dead.graph.orqentra.test:1' }), 'writer', provider));
  });

  it('CAPABILITY-SPLIT: traversal needs a reader, mutation a writer, provisioning / bootstrap their operator authority', () => {
    expect(() => new Neo4jTraversalClient(writer, TEST_VOCABULARY)).toThrow(GraphClientError);
    expect(() => new Neo4jMutationClient(reader, TEST_VOCABULARY)).toThrow(GraphClientError);
    expect(() => new Neo4jInstanceProvisioner(writer, TEST_VOCABULARY)).toThrow(GraphClientError);
    expect(() => new Neo4jAuthorityBootstrap(writer, TEST_VOCABULARY)).toThrow(GraphClientError);
    expect(() => new Neo4jTraversalClient({} as Neo4jGraphConnection, TEST_VOCABULARY)).toThrow(GraphClientError);
  });

  it.each([
    ['hops 6', { maxHops: 6 }], ['hops 0', { maxHops: 0 }], ['limit 501', { limit: 501 }], ['timeout 4001', { timeoutMs: 4001 }],
    ['timeout 49', { timeoutMs: 49 }], ['fractional hops', { maxHops: 1.5 }], ['bad key', { start: { label: NODE, key: "a') DETACH DELETE (n" } }],
  ])('BOUNDS-BEFORE-ENGINE: %s → invalid_request, nothing sent', async (_l, change) => {
    const t = new Neo4jTraversalClient(reader, TEST_VOCABULARY);
    const started = Date.now();
    expect(await failureOf(() => t.traverse(A, { start: { label: NODE, key: 'a' }, edge: LINK, direction: 'outbound', maxHops: 2, ...change } as never))).toBe('invalid_request');
    expect(Date.now() - started).toBeLessThan(500);
  });

  it('ORG-BEFORE-ENGINE: a connection for Org A refuses Org B before any engine contact', async () => {
    const t = new Neo4jTraversalClient(reader, TEST_VOCABULARY);
    const m = new Neo4jMutationClient(writer, TEST_VOCABULARY);
    expect(await failureOf(() => t.traverse(B, { start: { label: NODE, key: 'a' }, edge: LINK, direction: 'outbound', maxHops: 1 }))).toBe('tenant_binding_mismatch');
    expect(await failureOf(() => m.upsertVertex(B, { vertex: { label: NODE, key: 'a' } }))).toBe('tenant_binding_mismatch');
  });

  it('LABELS-CLOSED: a label from another vocabulary or an undeclared property is refused', async () => {
    const other = defineGraphVocabulary({ vertexLabels: [{ name: 'OtherNode' }], edgeLabels: [{ name: 'OTHER_LINK' }] });
    const m = new Neo4jMutationClient(writer, TEST_VOCABULARY);
    expect(await failureOf(() => m.upsertVertex(A, { vertex: { label: other.vertexLabels[0]!, key: 'a' } }))).toBe('invalid_request');
    expect(await failureOf(() => m.upsertVertex(A, { vertex: { label: NODE, key: 'a' }, properties: { password: 'x' } as never }))).toBe('invalid_request');
  });

  it('UNAVAILABLE: a dead endpoint is graph_unavailable — never an empty result', async () => {
    const t = new Neo4jTraversalClient(reader, TEST_VOCABULARY);
    expect(await failureOf(() => t.traverse(A, { start: { label: NODE, key: 'a' }, edge: LINK, direction: 'outbound', maxHops: 1 }))).toBe('graph_unavailable');
  }, 20_000);
});

describe('FAILURE-MAP and AUTHORITY-MODEL', () => {
  it.each([
    ['Neo.ClientError.Transaction.TransactionTimedOutClientConfiguration', 'query_timeout'],
    ['Neo.ClientError.Transaction.TransactionTimedOut', 'query_timeout'],
    ['Neo.ClientError.Security.Forbidden', 'graph_unauthorized'],
    ['Neo.ClientError.Security.Unauthorized', 'graph_unauthorized'],
    ['ServiceUnavailable', 'graph_unavailable'],
    ['SessionExpired', 'graph_unavailable'],
    ['Neo.ClientError.Database.DatabaseNotFound', 'graph_misconfigured'],
    ['Neo.ClientError.Statement.SyntaxError', 'query_failed'],
    ['Neo.ClientError.Schema.ConstraintValidationFailed', 'query_failed'],
  ])('FAILURE-MAP %s → %s; no driver text survives', (c, expected) => {
    const e = classifyNeo4jFailure(Object.assign(new Error('MATCH (n {password: "hunter2"}) neo4j+s://x'), { code: c }));
    expect(e.failure).toBe(expected);
    expect(e.message + JSON.stringify(e)).not.toMatch(/hunter2|MATCH|neo4j[+]s/);
  });

  it('AUTHORITY-MODEL: reader reads; writer has typed DML only; provisioner has schema + binding only', () => {
    const reader = neo4jRoleModel('orqentra_graph_reader', TEST_VOCABULARY);
    const writer = neo4jRoleModel('orqentra_graph_writer', TEST_VOCABULARY);
    const provisioner = neo4jRoleModel('orqentra_graph_provisioner', TEST_VOCABULARY);
    expect(reader).toEqual([
      'GRANT ACCESS ON DATABASE `neo4j`', 'GRANT EXECUTE PROCEDURE dbms.components ON DBMS', 'GRANT MATCH {*} ON GRAPH `neo4j` NODE *',
      'GRANT MATCH {*} ON GRAPH `neo4j` RELATIONSHIP *', 'GRANT SHOW CONSTRAINT ON DATABASE `neo4j`',
    ].sort());
    for (const model of [reader, writer]) {
      expect(model.join('|')).not.toMatch(/DELETE|REMOVE|SET LABEL|MANAGEMENT|CREATE NEW|CONSTRAINT ON DATABASE `neo4j`(?<!SHOW CONSTRAINT ON DATABASE `neo4j`)|USER|ROLE|DBMS(?<!dbms[.]components ON DBMS)|ALL|LOAD|OrqentraInstanceBinding|\{[*]\} ON GRAPH `neo4j` NODE [A-Z](?!.*MATCH)/);
      expect(model.filter((c) => /CREATE CONSTRAINT|DROP|ADMIN|IMPERSONATE|TERMINATE/.test(c))).toEqual([]);
    }
    expect(writer.filter((c) => c.startsWith('GRANT CREATE'))).toEqual(['GRANT CREATE ON GRAPH `neo4j` NODE S12g1ProofNode', 'GRANT CREATE ON GRAPH `neo4j` RELATIONSHIP S12G1_PROOF_LINK']);
    expect(provisioner.filter((c) => /MATCH/.test(c))).toEqual(['GRANT MATCH {*} ON GRAPH `neo4j` NODE OrqentraInstanceBinding']);
    expect(provisioner.filter((c) => /DROP|DELETE|USER|ROLE MANAGEMENT|CREATE ROLE|ADMIN|PRIVILEGE MANAGEMENT|DATABASE MANAGEMENT/.test(c))).toEqual([]);
  });
});

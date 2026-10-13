import { readFileSync } from 'fs';
import { join } from 'path';
import {
  AgeTraversalClient,
  GRAPH_ENGINES,
  GRAPH_ROUTING_STATES,
  GraphEngineSelector,
  graphRouteFromRecord,
  GraphRouteRecord,
  GraphRoutingError,
  GraphTraversalClient,
  RoutedGraphClientProvider,
  SERVE_READY_STATES,
  trustedOrganizationId,
  type AgePool,
} from '../src';
import { ORG_A, ORG_B, TEST_VOCABULARY } from './support/test-vocabulary';

/**
 * S12-G3 — engine selection through the authoritative route. The AGE adapter is the REAL AgeTraversalClient (never
 * contacted: selection happens before any engine call). The "neo4j" client is a TEST-ONLY fake proving the selector is
 * engine-neutral; no production Neo4j adapter exists (S12-G4).
 */

const A = trustedOrganizationId(ORG_A);
const B = trustedOrganizationId(ORG_B);
const V045 = join(__dirname, '..', '..', '..', 'migrations', 'postgresql', 'V045__organization_graph_routing_authority.sql');
const REF_A = `vault:secret/orqentra/development/organizations/${ORG_A}/graph/neo4j`;

const untouchedPool: AgePool = { connect: jest.fn(() => Promise.reject(new Error('the engine must not be contacted'))) } as unknown as AgePool;
const age = new AgeTraversalClient(untouchedPool, TEST_VOCABULARY);
const fakeNeo4j = { namespaceStatus: jest.fn(), traverse: jest.fn() } as unknown as GraphTraversalClient;

const record = (overrides: Partial<Record<keyof GraphRouteRecord, unknown>> = {}): GraphRouteRecord => ({
  organizationId: ORG_A, effectiveEngine: 'age', routingState: 'ready', targetEngine: null, previousEngine: null,
  revision: 2, neo4jUri: null, neo4jCredentialRef: null, ...overrides,
});
const neo4jReady = (overrides: Partial<Record<keyof GraphRouteRecord, unknown>> = {}) =>
  record({ effectiveEngine: 'neo4j', neo4jUri: 'neo4j+s://tenant-a.graph.example.com:7687', neo4jCredentialRef: REF_A, ...overrides });
const code = (fn: () => unknown): string | undefined => {
  try {
    fn();
  } catch (e) {
    expect(e).toBeInstanceOf(GraphRoutingError);
    return (e as GraphRoutingError).failure;
  }
  return undefined;
};

describe('S12-G3 vocabulary pinned to V045', () => {
  const sql = readFileSync(V045, 'utf8');
  it('engines and states equal the V045 CHECKs; unprovisioned is the only non-serving state', () => {
    expect(sql).toContain(`CHECK (effective_engine IN (${GRAPH_ENGINES.map((e) => `'${e}'`).join(', ')}))`);
    expect(sql).toContain(`CHECK (routing_state IN (${GRAPH_ROUTING_STATES.map((s) => `'${s}'`).join(', ')}))`);
    expect(GRAPH_ROUTING_STATES.filter((s) => !SERVE_READY_STATES.has(s))).toEqual(['unprovisioned']);
  });
});

describe('GraphEngineSelector — production registration (AGE only)', () => {
  const selector = new GraphEngineSelector<GraphTraversalClient>({ age });

  it('a ready AGE route selects the AGE adapter, without contacting the engine', () => {
    expect(selector.select(A, graphRouteFromRecord(A, record()))).toBe(age);
    expect(untouchedPool.connect).not.toHaveBeenCalled();
  });

  it.each(['target_provisioning', 'dual_write'])('an AGE route in %s (target neo4j) still serves from AGE', (state) => {
    const route = graphRouteFromRecord(A, record({ routingState: state, targetEngine: 'neo4j',
      neo4jUri: 'neo4j+s://tenant-a.graph.example.com', neo4jCredentialRef: REF_A }));
    expect(selector.select(A, route)).toBe(age);
  });

  it('a ready Neo4j route with no Neo4j adapter → engine_unavailable — NEVER the AGE adapter', () => {
    expect(code(() => selector.select(A, graphRouteFromRecord(A, neo4jReady())))).toBe('engine_unavailable');
  });

  it('missing route → route_missing (never AGE)', () => {
    expect(code(() => selector.select(A, null))).toBe('route_missing');
  });

  it.each(['age', 'neo4j'])('an unprovisioned %s route → route_not_ready (never AGE)', (engine) => {
    expect(code(() => selector.select(A, graphRouteFromRecord(A, record({ effectiveEngine: engine, routingState: 'unprovisioned' }))))).toBe('route_not_ready');
  });

  it("another organization's route → route_unauthorized", () => {
    const routeB = graphRouteFromRecord(B, record({ organizationId: ORG_B }));
    expect(code(() => selector.select(A, routeB))).toBe('route_unauthorized');
  });

  it('a hand-built or mutated route object is refused (route state cannot be forged past validation)', () => {
    const forged = { organizationId: A, engine: 'age', state: 'ready', targetEngine: null, previousEngine: null, revision: 1, neo4j: null } as const;
    expect(code(() => selector.select(A, forged))).toBe('route_invalid');
    const unprovisioned = graphRouteFromRecord(A, record({ routingState: 'unprovisioned' }));
    expect(code(() => selector.select(A, { ...unprovisioned, state: 'ready' }))).toBe('route_invalid');
    expect(Object.isFrozen(unprovisioned)).toBe(true);
  });

  it('a cast organization string is refused (TrustedOrganizationId only)', () => {
    expect(() => selector.select(ORG_A.toUpperCase() as never, graphRouteFromRecord(A, record()))).toThrow();
  });

  it('an adapter for an unknown engine cannot be registered', () => {
    expect(code(() => new GraphEngineSelector({ janusgraph: age } as never))).toBe('engine_unsupported');
  });
});

describe('GraphEngineSelector — engine-neutral (test-only fake Neo4j client)', () => {
  const selector = new GraphEngineSelector<GraphTraversalClient>({ age, neo4j: fakeNeo4j });

  it('a ready Neo4j route selects the Neo4j client; a ready AGE route the AGE client — the route decides', () => {
    expect(selector.select(A, graphRouteFromRecord(A, neo4jReady()))).toBe(fakeNeo4j);
    expect(selector.select(A, graphRouteFromRecord(A, record()))).toBe(age);
  });

  it('after the cutover (rollback_window, previous = age) the new engine serves', () => {
    const route = graphRouteFromRecord(A, neo4jReady({ routingState: 'rollback_window', previousEngine: 'age' }));
    expect(selector.select(A, route)).toBe(fakeNeo4j);
  });
});

describe('graphRouteFromRecord — the V045 constraints, mirrored', () => {
  it.each<[string, Partial<Record<keyof GraphRouteRecord, unknown>>, string]>([
    ['unknown engine', { effectiveEngine: 'janusgraph' }, 'engine_unsupported'],
    ['unknown state', { routingState: 'migrating' }, 'route_invalid'],
    ['row of another organization', { organizationId: ORG_B }, 'route_unauthorized'],
    ['revision 0', { revision: 0 }, 'route_invalid'],
    ['target outside a migration', { targetEngine: 'neo4j' }, 'route_invalid'],
    ['migration without a target', { routingState: 'dual_write' }, 'route_invalid'],
    ['target == effective', { routingState: 'dual_write', targetEngine: 'age' }, 'route_invalid'],
    ['previous outside the rollback window', { previousEngine: 'neo4j' }, 'route_invalid'],
    ['an AGE route carrying a Neo4j binding', { neo4jUri: 'neo4j+s://a.example.com', neo4jCredentialRef: REF_A }, 'route_invalid'],
    ['half a binding', { effectiveEngine: 'neo4j', neo4jUri: 'neo4j+s://a.example.com' }, 'route_invalid'],
    ['a ready Neo4j route without a binding', { effectiveEngine: 'neo4j' }, 'route_invalid'],
  ])('%s → %s', (_label, change, failure) => {
    expect(code(() => graphRouteFromRecord(A, record(change)))).toBe(failure);
  });

  it.each([
    'neo4j://tenant-a.graph.example.com',                  // no TLS
    'bolt://tenant-a.graph.example.com',
    'neo4j+s://user:password@tenant-a.graph.example.com',  // user info / password
    'neo4j+s://user@tenant-a.graph.example.com',
    'neo4j+s://tenant-a.graph.example.com/db?token=abc',   // path + query
    'neo4j+s://tenant-a.graph.example.com#secret',         // fragment
    'neo4j+s://tenant-a.graph.example.com?password=x',
    'file:///etc/passwd',
    'neo4j+s://localhost',                                  // not a DNS name with a domain
    'NEO4J+S://TENANT-A.GRAPH.EXAMPLE.COM',
  ])('endpoint %p is refused', (uri) => {
    expect(code(() => graphRouteFromRecord(A, neo4jReady({ neo4jUri: uri })))).toBe('route_invalid');
  });

  it.each([
    'p4ssw0rd-plaintext',
    `vault:secret/orqentra/development/organizations/${ORG_B}/graph/neo4j`,        // another organization's reference
    `vault:secret/orqentra/development/organizations/${ORG_A}/graph/neo4j?token=x`,
    `secret/orqentra/development/organizations/${ORG_A}/graph/neo4j`,
    `vault:secret/orqentra/development/organizations/${ORG_A}/connectors/odoo`,
    'bolt+s://neo4j:password@host',
  ])('credential reference %p is refused (references only, bound to the organization)', (ref) => {
    expect(code(() => graphRouteFromRecord(A, neo4jReady({ neo4jCredentialRef: ref })))).toBe('route_invalid');
  });

  it('a valid Neo4j binding is carried inside the route, never in an error message', () => {
    const route = graphRouteFromRecord(A, neo4jReady());
    expect(route.neo4j).toEqual({ endpoint: 'neo4j+s://tenant-a.graph.example.com:7687', credentialReference: REF_A });
    const error = new GraphRoutingError('engine_unavailable');
    expect(error.message).toBe('Graph routing failed: engine_unavailable.');
    expect(JSON.stringify(error)).not.toMatch(/vault|neo4j\+s/);
  });
});

describe('RoutedGraphClientProvider — reads the authoritative route on every call', () => {
  it('route record → client; missing record → route_missing; no caller-supplied engine or endpoint exists', async () => {
    const readRoute = jest.fn().mockResolvedValueOnce(record()).mockResolvedValueOnce(null).mockResolvedValueOnce(neo4jReady());
    const provider = new RoutedGraphClientProvider({ readRoute }, new GraphEngineSelector<GraphTraversalClient>({ age }));
    await expect(provider.clientFor(A)).resolves.toBe(age);
    await expect(provider.clientFor(A)).rejects.toMatchObject({ failure: 'route_missing' });
    await expect(provider.clientFor(A)).rejects.toMatchObject({ failure: 'engine_unavailable' });
    expect(readRoute).toHaveBeenCalledTimes(3);
    expect(readRoute).toHaveBeenCalledWith(A);
    expect(provider.clientFor.length).toBe(1);
  });
});

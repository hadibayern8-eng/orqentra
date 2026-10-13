import { readFileSync } from 'fs';
import { resolve } from 'path';
import {
  GRAPH_ENGINES,
  GRAPH_ROUTING_STATES,
  GraphRoutingError,
  SERVE_READY_STATES,
  servingRouteFromRows,
} from './graph-route';

/** S12-G3 — the pure fail-closed route decision, and its vocabulary pinned to the V045 source. */

const ORG_A = '5a12c300-0000-4000-8000-0000000000a1';
const ORG_B = '5a12c300-0000-4000-8000-0000000000b2';
const V045 = resolve(__dirname, '../../../../migrations/postgresql/V045__organization_graph_routing_authority.sql');

const row = (overrides: Record<string, unknown> = {}) => ({
  organization_id: ORG_A, effective_engine: 'age', routing_state: 'ready', ...overrides,
});
const failure = (fn: () => unknown): string | undefined => {
  try {
    fn();
  } catch (error) {
    expect(error).toBeInstanceOf(GraphRoutingError);
    return (error as GraphRoutingError).failure;
  }
  return undefined;
};

describe('the V045 vocabulary', () => {
  const sql = readFileSync(V045, 'utf8');

  it('engines equal organization_graph_routing_effective_engine_check exactly', () => {
    expect(sql).toContain(`CHECK (effective_engine IN (${GRAPH_ENGINES.map((e) => `'${e}'`).join(', ')}))`);
    expect([...GRAPH_ENGINES]).toEqual(['age', 'neo4j']);
  });

  it('states equal organization_graph_routing_state_check exactly', () => {
    expect(sql).toContain(`CHECK (routing_state IN (${GRAPH_ROUTING_STATES.map((s) => `'${s}'`).join(', ')}))`);
  });

  it('unprovisioned is the only state that is not serve-ready', () => {
    expect(GRAPH_ROUTING_STATES.filter((s) => !SERVE_READY_STATES.has(s))).toEqual(['unprovisioned']);
  });
});

describe('servingRouteFromRows', () => {
  it.each([
    ['age', 'ready'],
    ['neo4j', 'ready'],
    ['age', 'target_provisioning'],
    ['age', 'dual_write'],
    ['neo4j', 'rollback_window'],
  ])('%s / %s → the route engine, nothing else', (engine, state) => {
    const route = servingRouteFromRows(ORG_A, [row({ effective_engine: engine, routing_state: state })]);
    expect(route).toEqual({ organizationId: ORG_A, engine });
    expect(Object.isFrozen(route)).toBe(true);
  });

  it('no row → route_missing (never a default engine)', () => {
    expect(failure(() => servingRouteFromRows(ORG_A, []))).toBe('route_missing');
  });

  it('two rows → route_invalid', () => {
    expect(failure(() => servingRouteFromRows(ORG_A, [row(), row()]))).toBe('route_invalid');
  });

  it("another organization's row → route_unauthorized", () => {
    expect(failure(() => servingRouteFromRows(ORG_A, [row({ organization_id: ORG_B })]))).toBe('route_unauthorized');
  });

  it.each(['provisioning', 'READY', '', null, undefined, 1])('state %p → route_invalid', (state) => {
    expect(failure(() => servingRouteFromRows(ORG_A, [row({ routing_state: state })]))).toBe('route_invalid');
  });

  it.each(['janusgraph', 'AGE', 'Neo4j', '', null, undefined])('engine %p → engine_unsupported', (engine) => {
    expect(failure(() => servingRouteFromRows(ORG_A, [row({ effective_engine: engine })]))).toBe('engine_unsupported');
  });

  it.each(['age', 'neo4j'])('an unprovisioned %s route → route_not_ready (its engine serves nothing yet)', (engine) => {
    expect(failure(() => servingRouteFromRows(ORG_A, [row({ effective_engine: engine, routing_state: 'unprovisioned' })]))).toBe('route_not_ready');
  });

  it('the failure carries only its closed code and an optional SQLSTATE — no row value', () => {
    const error = new GraphRoutingError('route_store_unavailable', { code: '08006', message: 'neo4j+s://secret-host vault:secret/x' });
    expect(error.message).toBe('Graph routing failed: route_store_unavailable.');
    expect(error.sqlState).toBe('08006');
    expect(JSON.stringify(error)).not.toMatch(/secret|neo4j\+s|vault:/);
  });
});

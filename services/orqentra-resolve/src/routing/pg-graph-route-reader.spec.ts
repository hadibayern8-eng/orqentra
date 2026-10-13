import type { PoolClient } from 'pg';
import { GraphRoutingError } from './graph-route';
import { GRAPH_ROUTE_SQL, PgGraphRouteReader } from './pg-graph-route-reader';

/** S12-G3 — the route read protocol, driven without a server (the disposable harness proves it against PostgreSQL). */

const ORG_A = '5a12c300-0000-4000-8000-0000000000a1';
const ORG_B = '5a12c300-0000-4000-8000-0000000000b2';

type Responder = (text: string, values?: unknown[]) => { rows: Array<Record<string, unknown>> } | Error;

function harness(respond: Responder) {
  const calls: string[] = [];
  const release = jest.fn();
  const client = {
    query: jest.fn(async (text: string, values?: unknown[]) => {
      calls.push(text);
      const out = respond(text, values);
      if (out instanceof Error) throw out;
      return out;
    }),
    release,
  };
  const pool = { connect: jest.fn().mockResolvedValue(client as unknown as PoolClient) };
  return { reader: new PgGraphRouteReader(pool), pool, client, calls, release };
}

const ok = (route: Record<string, unknown> | null = { organization_id: ORG_A, effective_engine: 'age', routing_state: 'ready' }): Responder =>
  (text, values) => {
    if (text === GRAPH_ROUTE_SQL.setTenant) return { rows: [{ organization_id: values?.[0] }] };
    if (text === GRAPH_ROUTE_SQL.readRoute) return { rows: route ? [route] : [] };
    return { rows: [] };
  };
const pgError = (code: string) => Object.assign(new Error(`server text ${code}`), { code });
const failureOf = async (p: Promise<unknown>) => {
  const error = await p.catch((e) => e);
  expect(error).toBeInstanceOf(GraphRoutingError);
  return (error as GraphRoutingError).failure;
};

describe('PgGraphRouteReader', () => {
  it('one READ ONLY transaction: BEGIN → tenant context → route read → COMMIT, then the client is returned', async () => {
    const h = harness(ok());
    await expect(h.reader.readServingRoute(ORG_A)).resolves.toEqual({ organizationId: ORG_A, engine: 'age' });
    expect(h.calls).toEqual([GRAPH_ROUTE_SQL.begin, GRAPH_ROUTE_SQL.setTenant, GRAPH_ROUTE_SQL.readRoute, GRAPH_ROUTE_SQL.commit]);
    expect(h.client.query).toHaveBeenCalledWith(GRAPH_ROUTE_SQL.setTenant, [ORG_A]);
    expect(h.client.query).toHaveBeenCalledWith(GRAPH_ROUTE_SQL.readRoute, [ORG_A]);
    expect(h.release).toHaveBeenCalledWith(false);
  });

  it('the statements: READ ONLY, transaction-local context, three columns of the route table, nothing else', () => {
    expect(GRAPH_ROUTE_SQL.begin).toBe('BEGIN READ ONLY');
    expect(GRAPH_ROUTE_SQL.setTenant).toContain("set_config('app.current_organization_id', $1, true)");
    expect(GRAPH_ROUTE_SQL.readRoute).toBe(
      'SELECT organization_id::text AS organization_id, effective_engine, routing_state ' +
        'FROM public.organization_graph_routing WHERE organization_id = $1::uuid',
    );
    const all = Object.values(GRAPH_ROUTE_SQL).join(' ');
    expect(all).not.toMatch(/tenant_plans|neo4j_uri|neo4j_credential_ref|target_engine|previous_engine|\b(INSERT|UPDATE|DELETE)\b/);
  });

  it('a neo4j route is returned as neo4j — never AGE', async () => {
    const h = harness(ok({ organization_id: ORG_A, effective_engine: 'neo4j', routing_state: 'ready' }));
    await expect(h.reader.readServingRoute(ORG_A)).resolves.toEqual({ organizationId: ORG_A, engine: 'neo4j' });
  });

  it('no visible row → route_missing, after a COMMIT (the client is healthy)', async () => {
    const h = harness(ok(null));
    expect(await failureOf(h.reader.readServingRoute(ORG_A))).toBe('route_missing');
    expect(h.release).toHaveBeenCalledWith(false);
  });

  it('an unprovisioned route → route_not_ready', async () => {
    const h = harness(ok({ organization_id: ORG_A, effective_engine: 'age', routing_state: 'unprovisioned' }));
    expect(await failureOf(h.reader.readServingRoute(ORG_A))).toBe('route_not_ready');
  });

  it("a row for another organization → route_unauthorized", async () => {
    const h = harness(ok({ organization_id: ORG_B, effective_engine: 'age', routing_state: 'ready' }));
    expect(await failureOf(h.reader.readServingRoute(ORG_A))).toBe('route_unauthorized');
  });

  it('a tenant context that does not echo → route_unauthorized, rolled back, no route read', async () => {
    const h = harness((text) => (text === GRAPH_ROUTE_SQL.setTenant ? { rows: [{ organization_id: ORG_B }] } : { rows: [] }));
    expect(await failureOf(h.reader.readServingRoute(ORG_A))).toBe('route_unauthorized');
    expect(h.calls).not.toContain(GRAPH_ROUTE_SQL.readRoute);
    expect(h.calls).toContain(GRAPH_ROUTE_SQL.rollback);
  });

  it.each(['', 'org-test-001', ORG_A.toUpperCase(), `${ORG_A} `, "x' OR '1'='1"])(
    'a non-canonical organization %p → route_unauthorized before any connection',
    async (org) => {
      const h = harness(ok());
      expect(await failureOf(h.reader.readServingRoute(org))).toBe('route_unauthorized');
      expect(h.pool.connect).not.toHaveBeenCalled();
    },
  );

  it('a privilege refusal (42501) → route_unauthorized; no driver text survives', async () => {
    const h = harness((text) => (text === GRAPH_ROUTE_SQL.readRoute ? pgError('42501') : ok()(text, [ORG_A])));
    const error = await h.reader.readServingRoute(ORG_A).catch((e) => e);
    expect(error.failure).toBe('route_unauthorized');
    expect(error.sqlState).toBe('42501');
    expect(error.message).not.toContain('server text');
  });

  it('any other statement failure → route_store_unavailable; rolled back and released', async () => {
    const h = harness((text) => (text === GRAPH_ROUTE_SQL.readRoute ? pgError('57014') : ok()(text, [ORG_A])));
    expect(await failureOf(h.reader.readServingRoute(ORG_A))).toBe('route_store_unavailable');
    expect(h.calls.at(-1)).toBe(GRAPH_ROUTE_SQL.rollback);
    expect(h.release).toHaveBeenCalledWith(false);
  });

  it('a failed ROLLBACK destroys the client (its tenant context is not provably cleared)', async () => {
    const h = harness((text) =>
      text === GRAPH_ROUTE_SQL.readRoute || text === GRAPH_ROUTE_SQL.rollback ? pgError('08006') : ok()(text, [ORG_A]));
    expect(await failureOf(h.reader.readServingRoute(ORG_A))).toBe('route_store_unavailable');
    expect(h.release).toHaveBeenCalledWith(true);
  });

  it('no connection → route_store_unavailable', async () => {
    const reader = new PgGraphRouteReader({ connect: jest.fn().mockRejectedValue(pgError('08001')) });
    expect(await failureOf(reader.readServingRoute(ORG_A))).toBe('route_store_unavailable');
  });
});

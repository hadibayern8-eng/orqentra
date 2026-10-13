import type { PoolClient } from 'pg';
import { GraphRouteReader, GraphRoutingError, ServingGraphRoute, servingRouteFromRows } from './graph-route';

/**
 * BUILD ORDER STEP 12, S12-G3 — the authoritative route read, on the posture-checked orqentra_resolve pool.
 *
 * ONE client, ONE `BEGIN READ ONLY` transaction: transaction-local tenant context (echo-compared) → the route SELECT →
 * COMMIT. Tenant isolation is PostgreSQL's: organization_graph_routing FORCEs row level security, so under the event's
 * organization the role can see that organization's row and no other (the WHERE clause is not the isolation). The
 * role holds SELECT on organization_id, effective_engine and routing_state only.
 *
 * PESSIMISTIC: the client is destroyed unless COMMIT or ROLLBACK is observed to end the transaction. Nothing is logged
 * here; a failure carries only its closed code.
 */
export const GRAPH_ROUTE_SQL = Object.freeze({
  begin: 'BEGIN READ ONLY',
  commit: 'COMMIT',
  rollback: 'ROLLBACK',
  // `true`: TRANSACTION-LOCAL, so COMMIT / ROLLBACK clears it before the connection returns to the pool.
  setTenant: "SELECT set_config('app.current_organization_id', $1, true) AS organization_id",
  readRoute:
    'SELECT organization_id::text AS organization_id, effective_engine, routing_state ' +
    'FROM public.organization_graph_routing WHERE organization_id = $1::uuid',
});

const CANONICAL_ORGANIZATION = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

export interface RoutePool {
  connect(): Promise<PoolClient>;
}

export class PgGraphRouteReader implements GraphRouteReader {
  constructor(private readonly pool: RoutePool) {}

  async readServingRoute(organizationId: string): Promise<ServingGraphRoute> {
    if (typeof organizationId !== 'string' || !CANONICAL_ORGANIZATION.test(organizationId)) {
      throw new GraphRoutingError('route_unauthorized');
    }

    let client: PoolClient;
    try {
      client = await this.pool.connect();
    } catch (error) {
      throw new GraphRoutingError('route_store_unavailable', error);
    }

    let destroy = true;
    try {
      let rows: Array<Record<string, unknown>>;
      try {
        await client.query(GRAPH_ROUTE_SQL.begin);
        const context = await client.query(GRAPH_ROUTE_SQL.setTenant, [organizationId]);
        if (context.rows.length !== 1 || context.rows[0].organization_id !== organizationId) {
          throw new GraphRoutingError('route_unauthorized');
        }
        ({ rows } = await client.query(GRAPH_ROUTE_SQL.readRoute, [organizationId]));
        await client.query(GRAPH_ROUTE_SQL.commit);
      } catch (error) {
        try {
          await client.query(GRAPH_ROUTE_SQL.rollback);
          destroy = false;
        } catch {
          // the client stays marked for destruction
        }
        if (error instanceof GraphRoutingError) throw error;
        const code = (error as { code?: unknown } | null)?.code;
        throw new GraphRoutingError(code === '42501' ? 'route_unauthorized' : 'route_store_unavailable', error);
      }
      destroy = false;
      return servingRouteFromRows(organizationId, rows);
    } finally {
      client.release(destroy);
    }
  }
}

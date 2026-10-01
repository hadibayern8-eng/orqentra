import type { PoolClient } from 'pg';
import type { BoundConnectorRow, ConnectorBindingLookup } from './connector-binding';
import { isCanonicalGeneration } from '../events/event-type-fence';

/**
 * THE BINDING SQL — every statement the lookup runs, and nothing else. Exported so a test can pin
 * the exact text; the values are always bound parameters and never part of the text.
 *
 * - `BEGIN READ ONLY`: the role holds SELECT on connectors and nothing else, and the transaction
 *   says so as well.
 * - `set_config(..., true)`: the third argument makes the tenant context TRANSACTION-LOCAL, so
 *   COMMIT or ROLLBACK removes it before the connection returns to the pool. `false` would make it
 *   a SESSION setting that the next borrower of this physical connection inherits.
 * - The SELECT keeps an explicit `organization_id` predicate on the SAME authenticated value as
 *   defence in depth. RLS is the tenant boundary (connectors is FORCE ROW LEVEL SECURITY); the
 *   predicate means a policy regression would still not return a foreign row.
 */
export const CONNECTOR_BINDING_SQL = Object.freeze({
  begin: 'BEGIN READ ONLY',
  setTenant: "SELECT set_config('app.current_organization_id', $1, true)",
  // H1c-F4: the current fence generation rides in the SAME statement, as exact text (BIGINT may exceed
  // Number.MAX_SAFE_INTEGER, so it is never materialized as a JavaScript number). No second query, no cache.
  selectConnector:
    'SELECT enabled, source_system, event_type_fence_generation::text AS event_type_fence_generation FROM connectors WHERE id = $1 AND organization_id = $2',
  commit: 'COMMIT',
  rollback: 'ROLLBACK',
});

/** The one thing this lookup needs from a pool: a way to check out a single client. */
export interface ConnectorBindingPool {
  connect(): Promise<PoolClient>;
}

/**
 * Reads one connector through the `orqentra_ingest` runtime role, under RLS (Item 12, S3b).
 *
 * <p>
 * ONE checked-out client, ONE transaction: BEGIN → transaction-local tenant context → the
 * connector SELECT → COMMIT. Every failure after BEGIN is rolled back on that same client. The
 * client goes back to the pool only after COMMIT or a successful ROLLBACK has ended the
 * transaction — which is also what clears the tenant context. If ROLLBACK itself fails, the
 * transaction state of that physical connection is unknown, so the client is DESTROYED rather
 * than returned.
 * </p>
 *
 * <p>
 * The pool is supplied by the caller. S3b builds none and reads no configuration: the connection
 * settings are S5's decision, made when the boundary is mounted.
 * </p>
 */
export class PgConnectorBindingLookup implements ConnectorBindingLookup {
  constructor(private readonly pool: ConnectorBindingPool) {}

  async findConnector(organizationId: string, connectorId: string): Promise<BoundConnectorRow | null> {
    const client = await this.pool.connect();
    // PESSIMISTIC: the physical connection is destroyed unless COMMIT or ROLLBACK is observed to
    // have ended the transaction. Only then is it provably free of this request's tenant context.
    let destroy = true;
    try {
      await client.query(CONNECTOR_BINDING_SQL.begin);
      try {
        await client.query(CONNECTOR_BINDING_SQL.setTenant, [organizationId]);
        const result = await client.query(CONNECTOR_BINDING_SQL.selectConnector, [
          connectorId,
          organizationId,
        ]);
        const row = toRow(result.rows);
        await client.query(CONNECTOR_BINDING_SQL.commit);
        destroy = false;
        return row;
      } catch {
        await client.query(CONNECTOR_BINDING_SQL.rollback);
        destroy = false;
        throw new ConnectorBindingLookupFailed();
      }
    } catch {
      // A failed BEGIN, or a failed ROLLBACK: `destroy` is still true.
      throw new ConnectorBindingLookupFailed();
    } finally {
      client.release(destroy);
    }
  }
}

/** Thrown for every lookup failure. Fixed text: no SQL, no parameter, no server message. */
export class ConnectorBindingLookupFailed extends Error {
  constructor() {
    super('Connector binding lookup failed.');
    this.name = 'ConnectorBindingLookupFailed';
  }
}

/** The SELECT answered with something that is not one well-typed row or none. */
class ConnectorRowShapeError extends Error {}

function toRow(rows: ReadonlyArray<Record<string, unknown>>): BoundConnectorRow | null {
  if (rows.length === 0) {
    return null;
  }
  const [row] = rows;
  // A generation that is not a canonical positive BIGINT is corrupt persisted state (V042 forbids it): a lookup
  // FAILURE (503), never a fence answer.
  if (
    rows.length !== 1 ||
    typeof row.enabled !== 'boolean' ||
    typeof row.source_system !== 'string' ||
    !isCanonicalGeneration(row.event_type_fence_generation)
  ) {
    throw new ConnectorRowShapeError('Unexpected connector row shape.');
  }
  return {
    enabled: row.enabled,
    sourceSystem: row.source_system,
    eventTypeFenceGeneration: row.event_type_fence_generation,
  };
}

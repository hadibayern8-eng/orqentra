import type { PoolClient } from 'pg';
import {
  CONTRACT_NOT_FOUND,
  ConnectorContractLookup,
  ConnectorContractLookupResult,
  contractFromRow,
  generationUnknown,
} from './connector-event-contract';
import { isCanonicalFenceGeneration } from '../validation/raw-envelope';

/**
 * RUNTIME EVENT-TYPE ENFORCEMENT, E2 / H1c-F5 — the PostgreSQL GENERATION-BOUND connector-contract lookup, as the
 * `orqentra_validate` role. Mounted by ContractDatabaseModule (E3) over the posture-checked pool.
 */

/**
 * THE CONTRACT SQL — every statement the lookup runs, and nothing else. Exported so a test pins the exact text; every
 * value is a bound parameter, never part of the text.
 *
 * - `BEGIN READ ONLY`: the role can only read seven columns of two tables, and the transaction says so too.
 * - `set_config(..., true)`: the third argument makes the tenant context TRANSACTION-LOCAL, so COMMIT or ROLLBACK
 *   clears it before the connection goes back to the pool. `false` would be a SESSION setting inherited by the next
 *   borrower of the physical connection.
 * - ONE statement answers everything (H1c-F5): the tenant-bound connector row, LEFT JOINed to the immutable
 *   declaration history row of EXACTLY the event's fencing generation ($3). It reads the connector's authoritative
 *   `source_system` and the HISTORY row's `event_type_definitions` — never `connectors.event_type_definitions` (the
 *   current declaration) and never `connectors.event_type_fence_generation` (the current generation). A superseded
 *   generation is as valid as the current one: an event ingest accepted under G stays judged under G.
 * - LEFT JOIN, so one round trip distinguishes the three outcomes without a second query: no row (connector missing,
 *   foreign or hidden — one value), a connector row without a history declaration (it has no generation $3), and a
 *   connector row with one. The connector row must exist for a history row to count: history alone proves nothing.
 * - Explicit `organization_id = $2` predicates on BOTH tables repeat the RLS tenant boundary (both are FORCE ROW
 *   LEVEL SECURITY) as defence in depth, so a policy regression still cannot return a foreign row. Every column it
 *   touches is inside the F5 column grant — connectors (id, organization_id, source_system) and history
 *   (organization_id, connector_id, fence_generation, event_type_definitions); anything else is refused (42501).
 * - `$3` is bound as the generation's canonical decimal TEXT; PostgreSQL types it BIGINT from the column, so it never
 *   passes through a JavaScript Number.
 * - `h.event_type_definitions::text`: the declaration arrives as the server's canonical JSON TEXT and is parsed
 *   here. node-postgres' jsonb type parser is process-global and replaceable; reading text keeps what the declaration
 *   parser sees independent of it, and a value that is not JSON is then a row-shape fault, never a declaration.
 */
export const CONNECTOR_CONTRACT_SQL = Object.freeze({
  begin: 'BEGIN READ ONLY',
  setTenant: "SELECT set_config('app.current_organization_id', $1, true)",
  selectContract:
    'SELECT c.source_system, h.event_type_definitions::text AS event_type_definitions ' +
    'FROM connectors c ' +
    'LEFT JOIN connector_event_type_declaration_generations h ' +
    'ON h.organization_id = $2 AND h.connector_id = c.id AND h.fence_generation = $3 ' +
    'WHERE c.id = $1 AND c.organization_id = $2',
  commit: 'COMMIT',
  rollback: 'ROLLBACK',
});

/** The one thing the lookup needs from a pool: a way to check out a single client. */
export interface ConnectorContractPool {
  connect(): Promise<PoolClient>;
}

/** Canonical lowercase UUID text: what envelope verification accepts and what ingest's binding writes. */
const CANONICAL_UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

/** Where a lookup failed — a closed code for closed logs. Never SQL, a parameter or a driver/server message. */
export type ConnectorContractLookupFailure =
  | 'organization_not_canonical'
  | 'generation_not_canonical'
  | 'connect'
  | 'begin'
  | 'statement'
  | 'row_shape'
  | 'rollback';

/**
 * Thrown for EVERY lookup failure. It is not a lookup result and cannot be one: the closed result union has no
 * error member, so infrastructure failure can never be confused with NotFound, Unusable or a declaration refusal.
 * Fixed message; the driver error is neither wrapped nor chained.
 */
export class ConnectorContractLookupFailed extends Error {
  constructor(readonly failure: ConnectorContractLookupFailure) {
    super('Connector contract lookup failed.');
    this.name = 'ConnectorContractLookupFailed';
  }
}

/**
 * Reads one connector's event contract under RLS: verified organization + body connector id + the event's verified
 * fencing generation.
 *
 * ONE checked-out client, ONE transaction: BEGIN READ ONLY → transaction-local tenant context → the contract SELECT →
 * COMMIT. Every failure after BEGIN is rolled back on that same client. The client returns to the pool only after
 * COMMIT or a successful ROLLBACK has ended the transaction — which is also what clears the tenant context. If BEGIN
 * or ROLLBACK fails, the connection's transaction state is unknown, so the client is DESTROYED rather than returned.
 *
 * Inputs:
 * - the organization must already be VERIFIED (header = body) and canonical, and the generation must be the canonical
 *   decimal the envelope verified. A non-canonical value of either is a caller defect and throws before any
 *   connection is taken — it is never read as an unknown generation.
 * - a `connectorId` that is not a canonical UUID cannot name a connector ingest bound, so it is `NotFound` without a
 *   round trip — the same value as any other NotFound, and never a 22P02 the consumer would redeliver forever.
 */
export class PgConnectorContractLookup implements ConnectorContractLookup {
  constructor(private readonly pool: ConnectorContractPool) {}

  async lookup(
    verifiedOrganizationId: string,
    connectorId: string,
    fenceGeneration: string,
  ): Promise<ConnectorContractLookupResult> {
    if (typeof verifiedOrganizationId !== 'string' || !CANONICAL_UUID.test(verifiedOrganizationId)) {
      throw new ConnectorContractLookupFailed('organization_not_canonical');
    }
    if (!isCanonicalFenceGeneration(fenceGeneration)) {
      throw new ConnectorContractLookupFailed('generation_not_canonical');
    }
    if (typeof connectorId !== 'string' || !CANONICAL_UUID.test(connectorId)) return CONTRACT_NOT_FOUND;

    let client: PoolClient;
    try {
      client = await this.pool.connect();
    } catch {
      throw new ConnectorContractLookupFailed('connect');
    }

    // PESSIMISTIC: destroyed unless COMMIT or ROLLBACK is observed to have ended the transaction. Only then is the
    // physical connection provably free of this lookup's tenant context.
    let destroy = true;
    try {
      try {
        await client.query(CONNECTOR_CONTRACT_SQL.begin);
      } catch {
        throw new ConnectorContractLookupFailed('begin');
      }

      let failure: ConnectorContractLookupFailure = 'statement';
      try {
        await client.query(CONNECTOR_CONTRACT_SQL.setTenant, [verifiedOrganizationId]);
        const result = await client.query(CONNECTOR_CONTRACT_SQL.selectContract, [
          connectorId,
          verifiedOrganizationId,
          fenceGeneration,
        ]);
        failure = 'row_shape';
        const outcome = toResult(result.rows);
        failure = 'statement';
        await client.query(CONNECTOR_CONTRACT_SQL.commit);
        destroy = false;
        return outcome;
      } catch {
        try {
          await client.query(CONNECTOR_CONTRACT_SQL.rollback);
        } catch {
          throw new ConnectorContractLookupFailed('rollback');
        }
        destroy = false;
        throw new ConnectorContractLookupFailed(failure);
      }
    } finally {
      client.release(destroy);
    }
  }
}

/**
 * Zero rows → NotFound. Exactly one row with a string `source_system` and a NULL history declaration →
 * GenerationUnknown (the history column is NOT NULL, so NULL here can only mean "no row for that generation"). Exactly
 * one row whose history declaration is a string that is valid JSON → the parsed contract (Found or Unusable). Anything
 * else is a code/schema incompatibility and THROWS: it must never be read as a declaration fact.
 */
function toResult(rows: ReadonlyArray<Record<string, unknown>>): ConnectorContractLookupResult {
  if (rows.length === 0) return CONTRACT_NOT_FOUND;
  if (rows.length !== 1) throw new Error('row shape');
  const [row] = rows;
  if (typeof row.source_system !== 'string') throw new Error('row shape');
  if (row.event_type_definitions === null) return generationUnknown(row.source_system);
  if (typeof row.event_type_definitions !== 'string') throw new Error('row shape');
  return contractFromRow(row.source_system, JSON.parse(row.event_type_definitions) as unknown);
}

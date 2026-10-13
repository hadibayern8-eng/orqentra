/**
 * BUILD ORDER STEP 12, S12-G1 — THE GRAPH PORT'S ONE FAILURE TYPE. NOT MOUNTED.
 *
 * Every graph operation either returns a typed result or THROWS this. A failure is never an empty result: the result
 * types carry no error member, so "the engine is down" can never read as "this entity has no dependencies".
 *
 * Fixed message. The driver error is neither wrapped nor chained (its text can carry Cypher, parameters, property
 * values or server names); only the closed failure code and, for a server error, its five-character SQLSTATE survive.
 */
export type GraphFailureCode =
  /** the organization id is not a canonical, non-nil UUID (nothing was sent to the engine) */
  | 'invalid_organization'
  /** a bound, label, key or property failed validation before execution (nothing was sent to the engine) */
  | 'invalid_request'
  /** the engine could not be reached, or the connection was lost */
  | 'graph_unavailable'
  /** the engine is reachable but not usable as configured: extension / plugin / wrapper schema absent, label unregistered */
  | 'graph_misconfigured'
  /** the database identity is not permitted to do this (SQLSTATE 42501): a grant / authority failure, never data */
  | 'graph_unauthorized'
  /** the organization's graph namespace does not exist (never provisioned, or removed); for a dedicated Neo4j instance:
   *  the instance carries no tenant binding yet */
  | 'namespace_absent'
  /** S12-G4: a dedicated Neo4j instance is bound to a DIFFERENT organization than the one named (nothing was run) */
  | 'tenant_binding_mismatch'
  /** the per-query timeout fired */
  | 'query_timeout'
  /** an edge upsert named an endpoint vertex that does not exist in the organization's namespace */
  | 'endpoint_absent'
  /** any other execution failure */
  | 'query_failed';

const SQLSTATE = /^[0-9A-Z]{5}$/;

export class GraphClientError extends Error {
  readonly sqlState: string | null;

  constructor(
    readonly failure: GraphFailureCode,
    cause?: unknown,
  ) {
    super(`Graph operation failed: ${failure}.`);
    this.name = 'GraphClientError';
    const code = (cause as { code?: unknown } | null | undefined)?.code;
    this.sqlState = typeof code === 'string' && SQLSTATE.test(code) ? code : null;
  }
}

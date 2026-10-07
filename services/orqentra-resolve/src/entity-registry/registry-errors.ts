/**
 * BUILD ORDER STEP 13, S13-3 — THE ENTITY REGISTRY'S ONE FAILURE TYPE (D-S13-9). NOT MOUNTED.
 *
 * Every infrastructure or invariant failure THROWS this. It is not a registry result and cannot become one: the result
 * union has no error member, so a failed lookup can never read as "not found", and a canonical is never created
 * because a query failed. The future mount (S13-4) lets it propagate, so the offset stays uncommitted and Kafka
 * redelivers; it is never DLQ'd.
 *
 * Fixed message. The driver error is neither wrapped nor chained (its text can carry SQL, parameters or server
 * names); only the closed failure code and, for a server error, its five-character SQLSTATE survive.
 */
export type EntityRegistryFailureCode =
  /** the caller passed a subject that did not come from the carrier reader (non-canonical org / connector / type) */
  | 'subject_not_canonical'
  | 'connect'
  | 'begin'
  /** set_config('app.current_organization_id', …, true) failed or did not echo the organization */
  | 'tenant_context'
  | 'statement'
  /** a row that is not the shape the frozen V044 contract guarantees */
  | 'row_shape'
  /** a state V044 forbids or the protocol cannot have produced (e.g. a merged canonical without an active survivor) */
  | 'invalid_state'
  | 'commit'
  | 'rollback'
  /** the alias identity UNIQUE was lost twice: the single retry through exact lookup did not converge */
  | 'alias_conflict_unresolved';

const SQLSTATE = /^[0-9A-Z]{5}$/;

export class EntityRegistryFailure extends Error {
  readonly sqlState: string | null;

  constructor(
    readonly failure: EntityRegistryFailureCode,
    cause?: unknown,
  ) {
    super('Entity registry operation failed.');
    this.name = 'EntityRegistryFailure';
    const code = (cause as { code?: unknown } | null | undefined)?.code;
    this.sqlState = typeof code === 'string' && SQLSTATE.test(code) ? code : null;
  }
}

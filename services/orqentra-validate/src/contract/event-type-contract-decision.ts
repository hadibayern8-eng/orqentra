import type { ConnectorContractLookupResult } from './connector-event-contract';
import type { SourceEventTypeCarrier } from './source-event-type-carrier';

/**
 * RUNTIME EVENT-TYPE ENFORCEMENT, E2 / H1c-F5 — the PURE declaration decision.
 *
 * Consumes only facts that were already read: the event body's source system, the carrier read, and the contract
 * lookup result. It performs no SQL, Kafka, Redis, logging, DLQ publication or offset commit, and it never throws
 * for a well-typed input.
 *
 * Infrastructure failure is NOT an input and NOT an output. A lookup that could not ask the database throws before
 * this function is reached; E3's consumer lets that throw propagate (no DLQ, no commit, redelivery). An input that
 * is not one of the closed lookup results (an Error, undefined, an unknown kind) makes this THROW a fixed error
 * rather than return any decision — it can never be silently turned into a terminal refusal.
 *
 * PRECEDENCE — permanent, pinned by event-type-contract-decision.spec.ts. The first rule that applies decides:
 *
 *   1. connector not found under RLS              → refused / connector_contract  (connector_not_found)
 *   2. stored source_system ≠ body source_system  → refused / body.source_system  (source_system_mismatch)
 *   3. no declaration history for the event's
 *      fencing generation (H1c-F5)                → refused / connector_contract  (fence_generation_unknown)
 *   4. that generation's declaration unusable     → refused / connector_contract  (declaration_unusable)
 *   5. carrier unreadable (payload not an object,
 *      missing, not a string, empty)              → refused / event_type_contract (carrier_*)
 *   6. carrier not a declared member              → refused / event_type_contract (event_type_undeclared)
 *   7. otherwise                                  → allowed
 *
 * Connector facts come before event facts (the approved design order: connector → source system → declaration
 * usable → carrier and membership). So an event aimed at a connector that is missing, mis-sourced or broken is
 * classified by that connector problem regardless of its own carrier, and the carrier is judged only against a
 * contract that exists, matches and is usable. H1c-F5 adds exactly one connector fact (rule 3) and changes only
 * WHICH declaration is supplied: the immutable history row of the event's own generation. Nothing here compares a
 * generation to the connector's current one — a superseded generation is as valid as the current one.
 *
 * Every refusal shares the one canonical external code. Results carry only closed values: never the event type,
 * the payload, `source_raw`, the stored declaration, the source systems or any identifier.
 */

/** The canonical external code of every declaration refusal (contracts/error-codes.md). */
export const CONNECTOR_UNKNOWN_EVENT_TYPE = 'CONNECTOR_UNKNOWN_EVENT_TYPE' as const;

/**
 * The future DLQ detail categories. `connector_contract` and `body.source_system` already exist in validate's closed
 * detail vocabulary; `event_type_contract` is the one additive entry E3 introduces to the runtime DLQ. Defined here
 * only as an internal constant — E2 changes no runtime DLQ output.
 */
export const EVENT_TYPE_CONTRACT_DETAIL = Object.freeze({
  connectorContract: 'connector_contract',
  sourceSystem: 'body.source_system',
  eventTypeContract: 'event_type_contract',
} as const);

export type EventTypeContractRefusalDetail =
  (typeof EVENT_TYPE_CONTRACT_DETAIL)[keyof typeof EVENT_TYPE_CONTRACT_DETAIL];

export type ConnectorContractRefusalCause = 'connector_not_found' | 'fence_generation_unknown' | 'declaration_unusable';
export type EventTypeRefusalCause =
  | 'carrier_payload_not_object'
  | 'carrier_missing'
  | 'carrier_not_string'
  | 'carrier_empty'
  | 'event_type_undeclared';

export type EventTypeContractDecision =
  | { readonly outcome: 'allowed' }
  | {
      readonly outcome: 'refused';
      readonly code: typeof CONNECTOR_UNKNOWN_EVENT_TYPE;
      readonly detail: 'connector_contract';
      readonly cause: ConnectorContractRefusalCause;
    }
  | {
      readonly outcome: 'refused';
      readonly code: typeof CONNECTOR_UNKNOWN_EVENT_TYPE;
      readonly detail: 'body.source_system';
      readonly cause: 'source_system_mismatch';
    }
  | {
      readonly outcome: 'refused';
      readonly code: typeof CONNECTOR_UNKNOWN_EVENT_TYPE;
      readonly detail: 'event_type_contract';
      readonly cause: EventTypeRefusalCause;
    };

export interface EventTypeContractFacts {
  /** The event BODY's `source_system`, as received (validate's schema stage has already required it). */
  readonly eventSourceSystem: string;
  readonly carrier: SourceEventTypeCarrier;
  readonly contract: ConnectorContractLookupResult;
}

/** Thrown only for an input outside the closed fact types — a programming error, never a decision. */
export class EventTypeContractInputRejected extends Error {
  constructor() {
    super('Event-type contract decision received an input outside its closed fact types.');
    this.name = 'EventTypeContractInputRejected';
  }
}

const ALLOWED: EventTypeContractDecision = Object.freeze({ outcome: 'allowed' });

const refuse = <D extends EventTypeContractDecision & { outcome: 'refused' }>(detail: D['detail'], cause: D['cause']) =>
  Object.freeze({ outcome: 'refused', code: CONNECTOR_UNKNOWN_EVENT_TYPE, detail, cause }) as EventTypeContractDecision;

const CARRIER_REFUSAL: Readonly<Record<Exclude<SourceEventTypeCarrier['status'], 'present'>, EventTypeRefusalCause>> =
  Object.freeze({
    payload_not_object: 'carrier_payload_not_object',
    missing: 'carrier_missing',
    not_string: 'carrier_not_string',
    empty: 'carrier_empty',
  });

export function decideEventTypeContract(facts: EventTypeContractFacts): EventTypeContractDecision {
  const contract = facts?.contract;
  const carrier = facts?.carrier;

  // Validate the closed shapes FIRST, so a foreign input (e.g. a caught Error) throws whatever else is wrong.
  const kind = typeof contract === 'object' && contract !== null ? (contract as { kind?: unknown }).kind : undefined;
  if (kind !== 'Found' && kind !== 'Unusable' && kind !== 'GenerationUnknown' && kind !== 'NotFound') {
    throw new EventTypeContractInputRejected();
  }
  const status = typeof carrier === 'object' && carrier !== null ? (carrier as { status?: unknown }).status : undefined;
  if (status !== 'present' && !(typeof status === 'string' && Object.prototype.hasOwnProperty.call(CARRIER_REFUSAL, status))) {
    throw new EventTypeContractInputRejected();
  }

  // 1. Connector visible in the verified organization.
  if (contract.kind === 'NotFound') return refuse('connector_contract', 'connector_not_found');

  // 2. Exact ordinal source-system equality. Never inferred from a topic, connector name or payload.
  const storedSourceSystem = contract.kind === 'Found' ? contract.contract.sourceSystem : contract.sourceSystem;
  if (typeof storedSourceSystem !== 'string' || storedSourceSystem !== facts.eventSourceSystem) {
    return refuse('body.source_system', 'source_system_mismatch');
  }

  // 3. A declaration history row for the event's own fencing generation. No current-declaration rescue.
  if (contract.kind === 'GenerationUnknown') return refuse('connector_contract', 'fence_generation_unknown');

  // 4. A usable declaration for that generation.
  if (contract.kind === 'Unusable') return refuse('connector_contract', 'declaration_unusable');

  // 5. A readable carrier.
  if (carrier.status !== 'present') return refuse('event_type_contract', CARRIER_REFUSAL[carrier.status]);

  // 6. Ordinal membership — Set.has is exact code-unit equality.
  if (!contract.contract.declaredEventTypes.has(carrier.eventType)) {
    return refuse('event_type_contract', 'event_type_undeclared');
  }

  return ALLOWED;
}

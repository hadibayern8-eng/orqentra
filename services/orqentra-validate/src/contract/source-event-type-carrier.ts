/**
 * RUNTIME EVENT-TYPE ENFORCEMENT, E2 — the ONE reader of a raw event's source event type inside orqentra-validate.
 * NOT MOUNTED (see contract-not-mounted.spec.ts).
 *
 * The raw ingest contract has no event-type field. Every connector adapter stamps the type as
 * `payload._source_event_type`; ingest passes the payload through untouched. That is the ONLY place this reads.
 * `source_raw` is a raw-source record reference or display label (it can carry tenant- or customer-facing text) and
 * is NEVER an event type; nor are Kafka headers, event names or display names. There is no fallback of any kind.
 *
 * The value is returned VERBATIM: no trim, no case folding, no Unicode normalization. A whitespace-only string is a
 * present, non-empty literal: it is returned as such and simply matches no usable declaration (a declaration with a
 * blank identifier is itself unusable — see parseStoredDeclaration).
 *
 * The present value exists only so the pure decision can test membership. The decision result never carries it,
 * and nothing in this directory logs it.
 */
export const SOURCE_EVENT_TYPE_KEY = '_source_event_type';

export type SourceEventTypeCarrier =
  | { readonly status: 'present'; readonly eventType: string }
  | { readonly status: 'payload_not_object' }
  | { readonly status: 'missing' }
  | { readonly status: 'not_string' }
  | { readonly status: 'empty' };

const PAYLOAD_NOT_OBJECT: SourceEventTypeCarrier = Object.freeze({ status: 'payload_not_object' });
const MISSING: SourceEventTypeCarrier = Object.freeze({ status: 'missing' });
const NOT_STRING: SourceEventTypeCarrier = Object.freeze({ status: 'not_string' });
const EMPTY: SourceEventTypeCarrier = Object.freeze({ status: 'empty' });

const isPlainObject = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

/**
 * Reads `event.payload._source_event_type` from a raw event body. Takes the BODY, not the payload, so the only path
 * from body to event type is visibly this one.
 *
 * - body or `payload` not a JSON object (missing, null, array, scalar) → `payload_not_object`
 * - `_source_event_type` not an OWN property of the payload           → `missing`
 * - present but not a string (null, number, boolean, array, object)    → `not_string`
 * - the empty string                                                   → `empty`
 * - any other string, verbatim                                         → `present`
 */
export function readSourceEventTypeCarrier(event: unknown): SourceEventTypeCarrier {
  if (!isPlainObject(event)) return PAYLOAD_NOT_OBJECT;
  if (!Object.prototype.hasOwnProperty.call(event, 'payload')) return PAYLOAD_NOT_OBJECT;
  const payload = event['payload'];
  if (!isPlainObject(payload)) return PAYLOAD_NOT_OBJECT;
  if (!Object.prototype.hasOwnProperty.call(payload, SOURCE_EVENT_TYPE_KEY)) return MISSING;
  const value = payload[SOURCE_EVENT_TYPE_KEY];
  if (typeof value !== 'string') return NOT_STRING;
  if (value.length === 0) return EMPTY;
  return Object.freeze({ status: 'present' as const, eventType: value });
}

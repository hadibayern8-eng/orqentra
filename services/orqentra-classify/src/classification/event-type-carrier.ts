/**
 * The ONE reader of a raw connector event's source event type inside orqentra-classify.
 *
 * The raw ingest contract has no event-type field. Every connector adapter carries the type as
 * `payload._source_event_type`, the ingest boundary passes the payload through untouched, and every
 * pipeline stage preserves it. `source_raw` is NOT an event type: it is a raw-source record reference
 * or display label (it can hold tenant- or customer-facing text), so event-contract logic must never
 * read it.
 *
 * Returns the value VERBATIM - no trimming, no case folding, no normalization - because declarations
 * are matched ordinally. Returns null when the payload is not an object, the key is absent, the value
 * is not a string, or it is empty. There is no fallback to any other field.
 */
export const SOURCE_EVENT_TYPE_KEY = '_source_event_type';

export function readSourceEventType(payload: unknown): string | null {
  if (typeof payload !== 'object' || payload === null || Array.isArray(payload)) return null;
  const value = (payload as Record<string, unknown>)[SOURCE_EVENT_TYPE_KEY];
  return typeof value === 'string' && value.length > 0 ? value : null;
}

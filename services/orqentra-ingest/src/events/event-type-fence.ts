import { ConflictException, HttpException } from '@nestjs/common';

/**
 * RUNTIME EVENT-TYPE H1c-F4 — INGEST FENCE ENFORCEMENT.
 *
 * orqentra-api freezes ONE event-type fence per connector run (the connector's V042
 * `event_type_fence_generation`, read with the declaration that run was admitted against) and sends it on every
 * event as exactly one {@link EVENT_TYPE_FENCE_REQUEST_HEADER}. Ingest — only AFTER the request is authenticated
 * and bound to the tenant's connector — compares it with the connector's CURRENT generation, read in the SAME
 * binding statement, and:
 *
 *   - equal      → the event is published, stamped with the VERIFIED (persisted) generation as the raw Kafka header
 *                  {@link RAW_EVENT_TYPE_FENCE_HEADER};
 *   - anything else (missing, repeated, malformed, stale, future) → one fixed 409, BEFORE any Kafka call.
 *
 * 409 ON POST /v1/events IS RESERVED FOR THIS REFUSAL (a permanent guard pins that nothing else answers 409 here):
 * orqentra-api classifies it as FenceRejected / DefinitelyNotSent, which is truthful only because nothing is
 * published first.
 *
 * EXACT INTEGERS ONLY. A generation is a PostgreSQL BIGINT and may exceed Number.MAX_SAFE_INTEGER, so it never passes
 * through a JavaScript number: it is a canonical decimal string, range-checked with BigInt, compared as a string
 * (two canonical decimals are equal exactly when the integers are).
 *
 * NEVER LOGGED, NEVER ECHOED. Neither the requested nor the persisted generation appears in a response, a log line
 * or an error; the only fence-value transport after ingest is the raw Kafka header.
 */

/** The API → ingest request header (DF-6). Matched case-insensitively, as HTTP field names are. */
export const EVENT_TYPE_FENCE_REQUEST_HEADER = 'X-Orqentra-Event-Type-Fence';

/** The raw-hop Kafka header ingest stamps after verification (DF-6). Not the request header's name. */
export const RAW_EVENT_TYPE_FENCE_HEADER = 'event_type_fence_generation';

/** Canonical positive decimal: no sign, no leading zero, no whitespace, ASCII digits only, at most 19 digits. */
const CANONICAL_GENERATION = /^[1-9][0-9]{0,18}$/;

/** PostgreSQL BIGINT maximum. */
const BIGINT_MAX = 9223372036854775807n;

/** A canonical positive BIGINT decimal — the only form a generation takes anywhere in ingest. */
export function isCanonicalGeneration(value: unknown): value is string {
  return typeof value === 'string' && CANONICAL_GENERATION.test(value) && BigInt(value) <= BIGINT_MAX;
}

/**
 * Why a fence was refused — a CLOSED internal category for logs only. Stale and future are deliberately the
 * same category (`mismatch`) and nothing outside this process ever sees which one it was.
 */
export type EventTypeFenceDefect = 'missing' | 'repeated' | 'malformed' | 'mismatch';

declare const verified: unique symbol;

/**
 * A fence ingest has VERIFIED against the connector's current generation. Its {@link generation} is the PERSISTED
 * value (equal to the request's), never the raw request bytes. Only {@link verifyEventTypeFence} makes one; the
 * events service requires one to publish, so an unverified event cannot reach Kafka.
 */
export interface VerifiedEventTypeFence {
  readonly generation: string;
  readonly [verified]: true;
}

export type EventTypeFenceVerdict =
  | { readonly ok: true; readonly fence: VerifiedEventTypeFence }
  | { readonly ok: false; readonly defect: EventTypeFenceDefect };

/**
 * Reads the request fence from Node's RAW header list (name, value, name, value, ...), which — unlike the
 * normalized header object — keeps every occurrence: two headers in any letter case are `repeated`, never "first"
 * or "last"; a proxy-joined `a, b` value is `repeated` too. Optional whitespace around a field value is not part of
 * the value (RFC 9110 §5.5) and Node's parser has already removed it; anything left that is not canonical is
 * `malformed`.
 */
export function readEventTypeFence(
  rawHeaders: readonly string[],
): { readonly ok: true; readonly generation: string } | { readonly ok: false; readonly defect: EventTypeFenceDefect } {
  const name = EVENT_TYPE_FENCE_REQUEST_HEADER.toLowerCase();
  const values: string[] = [];
  for (let i = 0; i + 1 < rawHeaders.length; i += 2) {
    if (typeof rawHeaders[i] === 'string' && rawHeaders[i].toLowerCase() === name) values.push(rawHeaders[i + 1]);
  }
  if (values.length === 0) return { ok: false, defect: 'missing' };
  if (values.length > 1) return { ok: false, defect: 'repeated' };
  const [value] = values;
  if (typeof value === 'string' && value.includes(',')) return { ok: false, defect: 'repeated' };
  if (!isCanonicalGeneration(value)) return { ok: false, defect: 'malformed' };
  return { ok: true, generation: value };
}

/**
 * THE FENCE CHECK — called only with a SUCCESSFUL connector binding, whose `persistedGeneration` came from the same
 * statement that proved the connector exists, is enabled and has the claimed source system in the authenticated
 * tenant. Equality of canonical decimals is exact integer equality.
 */
export function verifyEventTypeFence(
  rawHeaders: readonly string[],
  persistedGeneration: string,
): EventTypeFenceVerdict {
  const requested = readEventTypeFence(rawHeaders);
  if (!requested.ok) return requested;
  if (!isCanonicalGeneration(persistedGeneration) || requested.generation !== persistedGeneration) {
    return { ok: false, defect: 'mismatch' };
  }
  return { ok: true, fence: Object.freeze({ generation: persistedGeneration }) as VerifiedEventTypeFence };
}

/** The ONE public answer to every fence defect: fixed body, no generation, no hint of stale vs future. */
export function eventTypeFenceRejection(): HttpException {
  return new ConflictException({ statusCode: 409, message: 'Conflict', error: 'event_type_fence_rejected' });
}

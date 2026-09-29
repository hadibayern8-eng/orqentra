import { randomUUID } from 'crypto';

/**
 * THE CANONICAL REQUEST-ID FORMAT: a bounded, opaque, ASCII token. The SAME rule, character for character, as
 * orqentra-api's `RequestIdFormat.Pattern`; scripts/test-request-id-format.ps1 pins the two together.
 *
 * A request id is TRACING METADATA ONLY — never authentication, authorization, tenant or connector authority,
 * event identity or idempotency. See contracts/kafka-message-headers.md.
 */
export const REQUEST_ID_PATTERN = /^[A-Za-z0-9._:-]{1,128}$/;

/**
 * The request id this ingest request publishes under, from the raw `X-Request-Id` value Express exposes.
 *
 * A canonical string is returned VERBATIM — never trimmed, never case-folded. Everything else gets ONE newly
 * minted UUID: absent, empty, whitespace (which Node already reduces to ""), an array, two headers that Node
 * joined into "A, B", more than 128 characters, a tab, non-ASCII, anything that is not a string. It is never a
 * reason to refuse the request: a tracing defect must not fail an event.
 */
export function canonicalRequestId(header: unknown): string {
  return typeof header === 'string' && REQUEST_ID_PATTERN.test(header) ? header : randomUUID();
}

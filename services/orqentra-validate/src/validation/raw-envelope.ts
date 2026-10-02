import type { IHeaders } from 'kafkajs';

/**
 * THE RAW-INGRESS KAFKA ENVELOPE, VERIFIED (contracts/kafka-message-headers.md).
 *
 * orqentra-validate is the first consumer after orqentra-ingest, so it is where a broken envelope must be
 * caught rather than carried forward. This module is PURE: it reads exactly the six mandatory header keys and
 * nothing else — never the message body, never `payload` — and it never throws for input. A value is either
 * already canonical, and returned verbatim, or it is refused with a closed reason. Nothing is normalized,
 * trimmed, case-folded, defaulted or filled in from the body.
 *
 * `service_name` must be `orqentra-ingest`, the only producer of the raw topics. That is an INTEGRITY and
 * MISROUTING assertion, not producer authentication: anyone permitted to write the raw topic can set any header.
 *
 * RUNTIME EVENT-TYPE H1c-F5. `event_type_fence_generation` is the sixth mandatory RAW-HOP header: the connector's
 * event-type fencing generation that orqentra-ingest verified and stamped (H1c-F4). It names the immutable
 * declaration history row the event is judged against. There is no default and no fallback: an unfenced record is a
 * structural refusal (missing), never "generation 1" or "the current declaration" — either would reopen the race the
 * generation history closes. It is consumed here and never forwarded to a later hop.
 */

export const MANDATORY_HEADERS = [
  'schema_version',
  'organization_id',
  'request_id',
  'service_name',
  'produced_at',
  'event_type_fence_generation',
] as const;

export type MandatoryHeader = (typeof MANDATORY_HEADERS)[number];

/** The only envelope version this service accepts. The UES BODY version ("1.0.0") is a different thing. */
export const ENVELOPE_VERSION = '1';

/** The only producer of `orqentra.raw.events.*`. */
export const RAW_EVENT_PRODUCER = 'orqentra-ingest';

/** The canonical request-id rule, shared character for character with orqentra-api and orqentra-ingest. */
export const REQUEST_ID_PATTERN = /^[A-Za-z0-9._:-]{1,128}$/;

/** Canonical lowercase UUID text — exactly what orqentra-ingest's binding writes. */
export const ORGANIZATION_ID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

/** The producer's `new Date().toISOString()` form, and nothing looser. */
const PRODUCED_AT_PATTERN = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/;

/**
 * The fence generation: a canonical positive BIGINT decimal — ASCII digits, no sign, no leading zero, no whitespace,
 * no decimal point or exponent — at most 19 digits and at most PostgreSQL's BIGINT maximum. The range is checked with
 * BigInt and the value is carried as this exact string: never through a JavaScript Number, which would round
 * 9007199254740993 to 9007199254740992.
 */
const FENCE_GENERATION_PATTERN = /^[1-9][0-9]{0,18}$/;
export const FENCE_GENERATION_MAX = 9223372036854775807n;

/** True only for the canonical decimal text of an integer in [1, BIGINT max]. Pure; never throws. */
export function isCanonicalFenceGeneration(value: unknown): value is string {
  return typeof value === 'string' && FENCE_GENERATION_PATTERN.test(value) && BigInt(value) <= FENCE_GENERATION_MAX;
}

/** A well-formed version token: digits and dots only. Well-formed but not "1" is UNSUPPORTED, not malformed. */
const VERSION_TOKEN = /^[0-9]+(\.[0-9]+)*$/;

/** A well-formed service token. Well-formed but not orqentra-ingest is UNEXPECTED, not malformed. */
const SERVICE_TOKEN = /^[A-Za-z0-9._-]{1,64}$/;

export type EnvelopeRefusal =
  | 'ENVELOPE_HEADER_MISSING'
  | 'ENVELOPE_HEADER_MALFORMED'
  | 'ENVELOPE_VERSION_UNSUPPORTED'
  | 'ENVELOPE_PRODUCER_UNEXPECTED';

export interface RawEnvelope {
  readonly schemaVersion: typeof ENVELOPE_VERSION;
  readonly organizationId: string;
  readonly requestId: string;
  readonly serviceName: typeof RAW_EVENT_PRODUCER;
  readonly producedAt: string;
  /** The verified fencing generation, as its canonical decimal text (see isCanonicalFenceGeneration). */
  readonly fenceGeneration: string;
}

export type EnvelopeVerdict =
  | { readonly ok: true; readonly envelope: RawEnvelope }
  | { readonly ok: false; readonly reason: EnvelopeRefusal; readonly header: MandatoryHeader };

const STRICT_UTF8 = new TextDecoder('utf-8', { fatal: true });

type Decoded =
  | { readonly kind: 'value'; readonly text: string }
  | { readonly kind: 'missing' }
  | { readonly kind: 'malformed' };

/**
 * One header's text, decoded strictly. Missing means the key is absent. A repeated key (KafkaJS folds it into an
 * array), a null value, a non-UTF-8 Buffer or any type other than Buffer/string is MALFORMED — never coerced with
 * String() or Array#toString(), which would turn two values into "A,B".
 */
function decodeHeader(headers: IHeaders | undefined, name: MandatoryHeader): Decoded {
  if (headers === undefined || headers === null || !Object.prototype.hasOwnProperty.call(headers, name)) {
    return { kind: 'missing' };
  }
  const value: unknown = headers[name];
  if (value === undefined) return { kind: 'missing' };
  if (typeof value === 'string') return { kind: 'value', text: value };
  if (Buffer.isBuffer(value)) {
    try {
      return { kind: 'value', text: STRICT_UTF8.decode(value) };
    } catch {
      return { kind: 'malformed' };
    }
  }
  return { kind: 'malformed' };
}

/** The inbound request id, ONLY if its header alone is present and canonical; otherwise null. Never minted. */
export function canonicalInboundRequestId(headers: IHeaders | undefined): string | null {
  const decoded = decodeHeader(headers, 'request_id');
  return decoded.kind === 'value' && REQUEST_ID_PATTERN.test(decoded.text) ? decoded.text : null;
}

/** Verifies the six mandatory headers, in a fixed order; the first refusal is returned. Never throws. */
export function verifyRawEnvelope(headers: IHeaders | undefined): EnvelopeVerdict {
  const text: Partial<Record<MandatoryHeader, string>> = {};
  for (const name of MANDATORY_HEADERS) {
    const decoded = decodeHeader(headers, name);
    if (decoded.kind === 'missing') return { ok: false, reason: 'ENVELOPE_HEADER_MISSING', header: name };
    if (decoded.kind === 'malformed') return { ok: false, reason: 'ENVELOPE_HEADER_MALFORMED', header: name };
    text[name] = decoded.text;
  }

  const version = text.schema_version!;
  if (!VERSION_TOKEN.test(version)) return refuse('ENVELOPE_HEADER_MALFORMED', 'schema_version');
  if (version !== ENVELOPE_VERSION) return refuse('ENVELOPE_VERSION_UNSUPPORTED', 'schema_version');

  const organizationId = text.organization_id!;
  if (!ORGANIZATION_ID_PATTERN.test(organizationId)) return refuse('ENVELOPE_HEADER_MALFORMED', 'organization_id');

  const requestId = text.request_id!;
  if (!REQUEST_ID_PATTERN.test(requestId)) return refuse('ENVELOPE_HEADER_MALFORMED', 'request_id');

  const serviceName = text.service_name!;
  if (!SERVICE_TOKEN.test(serviceName)) return refuse('ENVELOPE_HEADER_MALFORMED', 'service_name');
  if (serviceName !== RAW_EVENT_PRODUCER) return refuse('ENVELOPE_PRODUCER_UNEXPECTED', 'service_name');

  const producedAt = text.produced_at!;
  if (!isCanonicalInstant(producedAt)) return refuse('ENVELOPE_HEADER_MALFORMED', 'produced_at');

  const fenceGeneration = text.event_type_fence_generation!;
  if (!isCanonicalFenceGeneration(fenceGeneration)) return refuse('ENVELOPE_HEADER_MALFORMED', 'event_type_fence_generation');

  return {
    ok: true,
    envelope: {
      schemaVersion: ENVELOPE_VERSION,
      organizationId,
      requestId,
      serviceName: RAW_EVENT_PRODUCER,
      producedAt,
      fenceGeneration,
    },
  };
}

function refuse(reason: EnvelopeRefusal, header: MandatoryHeader): EnvelopeVerdict {
  return { ok: false, reason, header };
}

/** Exactly `YYYY-MM-DDTHH:mm:ss.sssZ` AND a real instant: 2026-02-30 does not survive the round trip. */
function isCanonicalInstant(value: string): boolean {
  if (!PRODUCED_AT_PATTERN.test(value)) return false;
  const instant = new Date(value);
  return !Number.isNaN(instant.getTime()) && instant.toISOString() === value;
}

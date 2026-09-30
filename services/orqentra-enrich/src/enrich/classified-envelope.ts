import type { IHeaders } from 'kafkajs';

/**
 * THE CLASSIFIED-RECORD KAFKA ENVELOPE, VERIFIED (contracts/kafka-message-headers.md).
 *
 * orqentra-enrich consumes orqentra.pipeline.classified, whose only producer is orqentra-classify. A broken envelope
 * is refused here rather than carried forward. This module is PURE: it reads exactly the five mandatory header keys
 * and nothing else — never the message body, never `payload` — and it never throws for input. A value is either
 * already canonical, and returned verbatim, or it is refused with a closed reason. Nothing is normalized, trimmed,
 * case-folded, defaulted or filled in from the body.
 *
 * `service_name` must be `orqentra-classify`, the only producer of the classified topic. That is an INTEGRITY and
 * MISROUTING assertion, not producer authentication: anyone permitted to write the topic can set any header.
 *
 * Deliberately a service-local implementation of the same rules orqentra-validate, orqentra-resolve and
 * orqentra-classify apply, not a shared runtime import: the shared truth is the contract, pinned by the contract
 * guards.
 */

export const MANDATORY_HEADERS = [
  'schema_version',
  'organization_id',
  'request_id',
  'service_name',
  'produced_at',
] as const;

export type MandatoryHeader = (typeof MANDATORY_HEADERS)[number];

/** The only envelope version this service accepts. The UES BODY version ("1.0.0") is a different thing. */
export const ENVELOPE_VERSION = '1';

/** The only producer of `orqentra.pipeline.classified`. */
export const CLASSIFIED_EVENT_PRODUCER = 'orqentra-classify';

/** The canonical request-id rule, shared character for character across the platform. */
export const REQUEST_ID_PATTERN = /^[A-Za-z0-9._:-]{1,128}$/;

/** Canonical lowercase UUID text — exactly what the pipeline carries as organization_id. */
export const ORGANIZATION_ID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

/** The producer's `new Date().toISOString()` form, and nothing looser. */
const PRODUCED_AT_PATTERN = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/;

/** A well-formed version token: digits and dots only. Well-formed but not "1" is UNSUPPORTED, not malformed. */
const VERSION_TOKEN = /^[0-9]+(\.[0-9]+)*$/;

/** A well-formed service token. Well-formed but not orqentra-classify is UNEXPECTED, not malformed. */
const SERVICE_TOKEN = /^[A-Za-z0-9._-]{1,64}$/;

export type EnvelopeRefusal =
  | 'ENVELOPE_HEADER_MISSING'
  | 'ENVELOPE_HEADER_MALFORMED'
  | 'ENVELOPE_VERSION_UNSUPPORTED'
  | 'ENVELOPE_PRODUCER_UNEXPECTED';

export interface ClassifiedEnvelope {
  readonly schemaVersion: typeof ENVELOPE_VERSION;
  readonly organizationId: string;
  readonly requestId: string;
  readonly serviceName: typeof CLASSIFIED_EVENT_PRODUCER;
  readonly producedAt: string;
}

export type EnvelopeVerdict =
  | { readonly ok: true; readonly envelope: ClassifiedEnvelope }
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

/** Verifies the five mandatory headers, in a fixed order; the first refusal is returned. Never throws. */
export function verifyClassifiedEnvelope(headers: IHeaders | undefined): EnvelopeVerdict {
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
  if (serviceName !== CLASSIFIED_EVENT_PRODUCER) return refuse('ENVELOPE_PRODUCER_UNEXPECTED', 'service_name');

  const producedAt = text.produced_at!;
  if (!isCanonicalInstant(producedAt)) return refuse('ENVELOPE_HEADER_MALFORMED', 'produced_at');

  return {
    ok: true,
    envelope: {
      schemaVersion: ENVELOPE_VERSION,
      organizationId,
      requestId,
      serviceName: CLASSIFIED_EVENT_PRODUCER,
      producedAt,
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

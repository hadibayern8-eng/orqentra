import { v4 as uuidv4 } from 'uuid';
import {
  DlqFailureDetailCode,
  DlqFailureReason,
  PipelineDlqRecord,
} from './interfaces/dlq-event.interface';
import { ENVELOPE_VERSION, ORGANIZATION_ID_PATTERN, REQUEST_ID_PATTERN } from './resolved-envelope';

/**
 * THE CANONICAL PIPELINE-DLQ PUBLICATION, BUILT PURELY (contracts/pipeline-dlq-record.schema.json) — classify's
 * service-local builder; the same contract orqentra-validate and orqentra-resolve build to, not a shared runtime
 * import.
 *
 * This module decides what a DLQ record may say; it never publishes. Everything it emits is either closed
 * vocabulary, a broker coordinate, or a value that has ALREADY been verified — and even then it is re-checked
 * against its canonical form, so an unverified or malformed value becomes null instead of being promoted.
 *
 * KAFKA ENVELOPE of a DLQ record (the documented DLQ exception to the five-header data-record rule):
 *   schema_version  "1"                    — the one Kafka envelope version
 *   request_id      THIS record's id       — the source's canonical id, else one minted here
 *   service_name    orqentra-classify      — the service that produced this DLQ record, never the source's
 *   produced_at     THIS publication time
 *   failure_reason  the closed reason      — an optional filter header
 *   organization_id ONLY when verified     — omitted otherwise; never "unknown", never either side of a conflict
 *
 * KEY: `${source_topic}:${source_partition}:${source_offset}` — no tenant claim, and every bounded duplicate of
 * the same refusal lands on the same key.
 */

export const DLQ_SCHEMA_VERSION = 1 as const;
export const DLQ_PRODUCER = 'orqentra-classify' as const;

/** Where a resolved record came from. It is how a refused record is found again, since its bytes are never copied. */
export interface SourceCoordinates {
  readonly topic: string;
  readonly partition: number;
  /** Exactly as KafkaJS delivers it: a decimal string. */
  readonly offset: string;
}

/** Body metadata that is only ever supplied once the source body passed its schema and its organization agreed. */
export interface VerifiedEventMetadata {
  readonly connectorId: unknown;
  readonly eventId: unknown;
  readonly idempotencyKey: unknown;
}

export interface DlqRefusal {
  readonly reason: DlqFailureReason;
  readonly detailCode: DlqFailureDetailCode | null;
  readonly source: SourceCoordinates;
  /** The inbound request id — kept only if canonical, never repaired. */
  readonly sourceRequestId: string | null;
  /** The organization ONLY when the body passed its schema and header and body agreed; otherwise null. */
  readonly verifiedOrganizationId: string | null;
  readonly verifiedEventMetadata: VerifiedEventMetadata | null;
}

export interface DlqPublication {
  readonly key: string;
  readonly value: PipelineDlqRecord;
  readonly headers: Record<string, string>;
}

const CANONICAL_UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const IDEMPOTENCY_KEY = /^[0-9a-f]{64}$/;

const canonical = (value: unknown, pattern: RegExp): string | null =>
  typeof value === 'string' && pattern.test(value) ? value : null;

/** The DLQ Kafka key: the source coordinates, nothing tenant-shaped. */
export function dlqKey(source: SourceCoordinates): string {
  return `${source.topic}:${source.partition}:${source.offset}`;
}

export function buildDlqPublication(
  refusal: DlqRefusal,
  now: () => Date = () => new Date(),
  mintId: () => string = uuidv4,
): DlqPublication {
  const sourceRequestId = canonical(refusal.sourceRequestId, REQUEST_ID_PATTERN);
  const organizationId = canonical(refusal.verifiedOrganizationId, ORGANIZATION_ID_PATTERN);
  // Metadata is never carried without a verified organization (the schema forbids it, and so does this builder).
  const meta = organizationId === null ? null : refusal.verifiedEventMetadata;
  const refusedAt = now().toISOString();

  const value: PipelineDlqRecord = {
    dlq_schema_version: DLQ_SCHEMA_VERSION,
    dlq_event_id: mintId(),
    refused_by: DLQ_PRODUCER,
    failure_reason: refusal.reason,
    failure_detail_code: refusal.detailCode,
    source_topic: refusal.source.topic,
    source_partition: refusal.source.partition,
    source_offset: refusal.source.offset,
    // The source record's Kafka key is not verified by classify, so it is never asserted (a deliberate choice).
    source_key: null,
    source_request_id: sourceRequestId,
    organization_id: organizationId,
    organization_verified: organizationId !== null,
    connector_id: meta === null ? null : canonical(meta.connectorId, CANONICAL_UUID),
    source_event_id: meta === null ? null : canonical(meta.eventId, CANONICAL_UUID),
    source_idempotency_key: meta === null ? null : canonical(meta.idempotencyKey, IDEMPOTENCY_KEY),
    refused_at: refusedAt,
  };

  const headers: Record<string, string> = {
    schema_version: ENVELOPE_VERSION,
    request_id: sourceRequestId ?? mintId(),
    service_name: DLQ_PRODUCER,
    produced_at: refusedAt,
    failure_reason: refusal.reason,
  };
  if (organizationId !== null) headers.organization_id = organizationId;

  return { key: dlqKey(refusal.source), value, headers };
}

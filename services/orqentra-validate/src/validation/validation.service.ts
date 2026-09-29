import { Injectable, Logger } from '@nestjs/common';
import type { IHeaders } from 'kafkajs';
import { v4 as uuidv4 } from 'uuid';
import { KafkaProducerService } from '../kafka/kafka.producer';
import { RedisService } from '../redis/redis.service';
import { ConnectorContractService } from '../connector/connector-contract.service';
import {
  RawEvent,
  RAW_EVENT_REQUIRED_FIELDS,
} from './interfaces/raw-event.interface';
import { ValidatedEvent } from './interfaces/validated-event.interface';
import { DlqEvent, DlqFailureReason } from './interfaces/dlq-event.interface';
import {
  canonicalInboundRequestId,
  MandatoryHeader,
  RawEnvelope,
  verifyRawEnvelope,
} from './raw-envelope';

/** Where a raw record came from. It is how a refused record is found again, since its bytes are not copied. */
export interface SourceCoordinates {
  readonly topic: string;
  readonly partition: number;
  readonly offset: string;
}

/** One raw Kafka record exactly as the consumer received it — nothing parsed, nothing defaulted. */
export interface RawKafkaRecord extends SourceCoordinates {
  readonly value: Buffer | null;
  readonly headers: IHeaders | undefined;
}

type StructuralReason = Extract<
  DlqFailureReason,
  | 'MESSAGE_VALUE_MISSING'
  | 'MESSAGE_NOT_JSON'
  | 'ENVELOPE_HEADER_MISSING'
  | 'ENVELOPE_HEADER_MALFORMED'
  | 'ENVELOPE_VERSION_UNSUPPORTED'
  | 'ENVELOPE_PRODUCER_UNEXPECTED'
  | 'ENVELOPE_ORGANIZATION_MISMATCH'
>;

/** Closed text for every structural refusal. No submitted value — header, body or bytes — is ever included. */
const STRUCTURAL_DETAIL: Record<StructuralReason, string> = {
  MESSAGE_VALUE_MISSING: 'message value is null',
  MESSAGE_NOT_JSON: 'message value is not UTF-8 JSON',
  ENVELOPE_HEADER_MISSING: 'missing header',
  ENVELOPE_HEADER_MALFORMED: 'malformed header',
  ENVELOPE_VERSION_UNSUPPORTED: 'unsupported envelope version',
  ENVELOPE_PRODUCER_UNEXPECTED: 'unexpected producer',
  ENVELOPE_ORGANIZATION_MISMATCH: 'header organization_id differs from body organization_id',
};

const STRICT_UTF8 = new TextDecoder('utf-8', { fatal: true });

@Injectable()
export class ValidationService {
  private readonly logger = new Logger(ValidationService.name);

  private readonly lateArrivalThresholdSec: number;
  private readonly dedupTtlSec: number;
  private readonly validatedTopic: string;
  private readonly dlqTopic: string;

  constructor(
    private readonly kafka: KafkaProducerService,
    private readonly redis: RedisService,
    private readonly contracts: ConnectorContractService,
  ) {
    this.lateArrivalThresholdSec = parseInt(
      process.env.LATE_ARRIVAL_THRESHOLD_SEC ?? '300',
      10,
    );
    this.dedupTtlSec = parseInt(process.env.DEDUP_TTL_SEC ?? '3600', 10);
    this.validatedTopic =
      process.env.KAFKA_VALIDATED_TOPIC ?? 'orqentra.pipeline.validated';
    this.dlqTopic = process.env.KAFKA_DLQ_TOPIC ?? 'orqentra.dlq.pipeline';
  }

  /**
   * THE RAW-INGRESS BOUNDARY: one Kafka record, verified STRUCTURALLY before anything reads its body.
   *
   * A null value, a value that is not UTF-8 JSON, or an envelope that fails the five-header contract is REFUSED:
   * published to the DLQ with a closed reason, awaited, and only then does this return — so the offset commits
   * only once the refusal is durable. If that DLQ publish fails it THROWS, the offset stays uncommitted and
   * Kafka redelivers: a refusal is never a silent loss. A refused record reaches no dedup check, no contract
   * lookup, no validated publication and no dedup mark.
   */
  async handleRecord(record: RawKafkaRecord): Promise<void> {
    const source: SourceCoordinates = { topic: record.topic, partition: record.partition, offset: record.offset };

    if (record.value === null) {
      await this.refuseStructurally('MESSAGE_VALUE_MISSING', null, null, this.dlqRequestId(record.headers), source);
      return;
    }

    let raw: unknown;
    try {
      raw = JSON.parse(STRICT_UTF8.decode(record.value));
    } catch {
      // The text is neither logged nor copied: the source coordinates are how it is found again.
      await this.refuseStructurally('MESSAGE_NOT_JSON', null, null, this.dlqRequestId(record.headers), source);
      return;
    }

    const verdict = verifyRawEnvelope(record.headers);
    if (!verdict.ok) {
      await this.refuseStructurally(verdict.reason, verdict.header, raw, this.dlqRequestId(record.headers), source);
      return;
    }

    await this.validate(raw, verdict.envelope, source);
  }

  /**
   * The body stage, for a record whose envelope is already verified. The request id is the envelope's — this
   * service never mints one for an event.
   */
  async validate(raw: unknown, envelope: RawEnvelope, source: SourceCoordinates): Promise<void> {
    const requestId = envelope.requestId;

    // ── 1. Schema validation ────────────────────────────────────────────────
    const schemaResult = this.checkSchema(raw);
    if (!schemaResult.valid) {
      await this.publishToDlq(
        raw,
        requestId,
        'SCHEMA_VALIDATION_FAILED',
        schemaResult.reason,
        null,
        null,
        null,
        null,
      );
      return;
    }

    const event = raw as RawEvent;

    // ── 1b. Header and body name the SAME organization ───────────────────────
    // Two real identities that disagree: neither is chosen. Refused before dedup, before the contract lookup
    // and before any tenant-scoped work, and the DLQ record asserts neither organization.
    if (event.organization_id !== envelope.organizationId) {
      await this.refuseStructurally('ENVELOPE_ORGANIZATION_MISMATCH', 'organization_id', raw, requestId, source);
      return;
    }

    // ── 2. Deduplication: has this idempotency key already been HANDED OFF? ──
    // The key means "successfully published to the next durable Kafka destination", never
    // "validation started". It is written only after that publish succeeds (markHandedOff
    // below). Every failure before then propagates, the source offset stays uncommitted, and
    // Kafka redelivers the SAME record - which must not be mistaken for a duplicate.
    //
    // Consequence, accepted on purpose: if a publish is ambiguous (a producer timeout that
    // may have written) or the mark itself fails, the redelivery publishes again. That copy
    // carries the SAME event_id, because validate never mints one. A bounded same-event_id
    // duplicate is preferred over silent loss; this is at-least-once, not exactly-once.
    const dedupKey = `dedup:${event.source_idempotency_key}`;
    if (await this.redis.exists(dedupKey)) {
      this.logger.log(
        JSON.stringify({
          msg: 'Duplicate event skipped',
          event_id: event.event_id,
          source_idempotency_key: event.source_idempotency_key,
          organization_id: event.organization_id,
          connector_id: event.connector_id,
          request_id: requestId,
        }),
      );
      return;
    }

    // ── 3. Connector contract lookup ────────────────────────────────────────
    const contract = await this.contracts.lookup(
      event.connector_id,
      event.organization_id,
    );
    if (!contract) {
      await this.publishToDlq(
        event,
        requestId,
        'CONNECTOR_UNKNOWN_EVENT_TYPE',
        `No registered contract found for connector_id='${event.connector_id}' org='${event.organization_id}'`,
        event.organization_id,
        event.connector_id,
        event.event_id,
        event.source_idempotency_key,
      );
      await this.markHandedOff(dedupKey);
      return;
    }

    // ── 4. Allowed source_system check ──────────────────────────────────────
    if (
      contract.allowed_source_systems.length > 0 &&
      !contract.allowed_source_systems.includes(event.source_system)
    ) {
      await this.publishToDlq(
        event,
        requestId,
        'CONNECTOR_UNKNOWN_EVENT_TYPE',
        `source_system '${event.source_system}' is not in the allowed list for connector '${event.connector_id}'`,
        event.organization_id,
        event.connector_id,
        event.event_id,
        event.source_idempotency_key,
      );
      await this.markHandedOff(dedupKey);
      return;
    }

    // ── 5. Late arrival detection ────────────────────────────────────────────
    const isLateArrival = event.arrival_lag_sec > this.lateArrivalThresholdSec;

    const validatedEvent: ValidatedEvent = {
      ...event,
      is_late_arrival: isLateArrival,
      validation_time: new Date().toISOString(),
    };

    // ── 6. Publish to validated topic (Kafka before any DB write) ───────────
    await this.kafka.publish({
      topic: this.validatedTopic,
      key: `${event.organization_id}:${event.connector_id}`,
      value: validatedEvent,
      // The five-header pipeline envelope (contracts/kafka-message-headers.md): this service, this record.
      headers: {
        schema_version: '1',
        organization_id: event.organization_id,
        request_id: requestId,
        service_name: 'orqentra-validate',
        produced_at: new Date().toISOString(),
        event_id: event.event_id,
      },
    });

    // ── 7. Only now is the handoff complete ─────────────────────────────────
    await this.markHandedOff(dedupKey);

    this.logger.log(
      JSON.stringify({
        msg: 'Event validated and published',
        event_id: event.event_id,
        organization_id: event.organization_id,
        connector_id: event.connector_id,
        is_late_arrival: isLateArrival,
        arrival_lag_sec: event.arrival_lag_sec,
        request_id: requestId,
        topic: this.validatedTopic,
      }),
    );
  }

  /**
   * Marks the dedup key AFTER a successful publish (validated topic or DLQ), with the
   * dedup TTL starting now. A failure here propagates so the record is redelivered and
   * republished - a bounded same-event_id duplicate, never a loss.
   */
  private async markHandedOff(dedupKey: string): Promise<void> {
    await this.redis.markProcessed(dedupKey, this.dedupTtlSec);
  }

  private checkSchema(raw: unknown): { valid: true } | { valid: false; reason: string } {
    if (typeof raw !== 'object' || raw === null || Array.isArray(raw)) {
      return { valid: false, reason: 'Event is not an object' };
    }

    const obj = raw as Record<string, unknown>;
    const missing = RAW_EVENT_REQUIRED_FIELDS.filter(
      (field) => obj[field] === undefined || obj[field] === null,
    );

    if (missing.length > 0) {
      return {
        valid: false,
        reason: `Missing required fields: ${missing.join(', ')}`,
      };
    }

    if (typeof obj['arrival_lag_sec'] !== 'number') {
      return { valid: false, reason: 'arrival_lag_sec must be a number' };
    }

    // Compared with the header organization next; a present non-string is a body defect, not a "mismatch".
    if (typeof obj['organization_id'] !== 'string') {
      return { valid: false, reason: 'organization_id must be a string' };
    }

    return { valid: true };
  }

  /**
   * The request id for a structural refusal's OWN DLQ publication: the inbound one when its header alone is
   * canonical, otherwise a fresh id minted for the DLQ record only. It never repairs the refused event.
   */
  private dlqRequestId(headers: IHeaders | undefined): string {
    return canonicalInboundRequestId(headers) ?? uuidv4();
  }

  /**
   * A structural refusal: an awaited DLQ publication with a closed reason, the closed header name when there is
   * one, and the source coordinates. No organization is asserted — not even a header or body one that looks
   * valid — and nothing is marked handed off. A publish failure propagates.
   */
  private async refuseStructurally(
    reason: StructuralReason,
    header: MandatoryHeader | null,
    rawEvent: unknown,
    requestId: string,
    source: SourceCoordinates,
  ): Promise<void> {
    const details =
      `${STRUCTURAL_DETAIL[reason]}${header === null ? '' : `: ${header}`}` +
      ` (source ${source.topic}/${source.partition}/${source.offset})`;
    await this.publishToDlq(rawEvent, requestId, reason, details, null, null, null, null);
  }

  private async publishToDlq(
    rawEvent: unknown,
    requestId: string,
    reason: DlqFailureReason,
    details: string,
    organizationId: string | null,
    connectorId: string | null,
    sourceEventId: string | null,
    sourceIdempotencyKey: string | null,
  ): Promise<void> {
    const dlqEventId = uuidv4();
    const dlqEvent: DlqEvent = {
      dlq_event_id: dlqEventId,
      failure_reason: reason,
      failure_details: details,
      organization_id: organizationId,
      connector_id: connectorId,
      source_event_id: sourceEventId,
      source_idempotency_key: sourceIdempotencyKey,
      dlq_time: new Date().toISOString(),
      raw_event: rawEvent,
    };

    await this.kafka.publish({
      topic: this.dlqTopic,
      key: organizationId ?? 'unknown',
      value: dlqEvent,
      headers: {
        schema_version: '1',
        organization_id: organizationId ?? 'unknown',
        request_id: requestId,
        failure_reason: reason,
      },
    });

    this.logger.warn(
      JSON.stringify({
        msg: 'Event rejected to DLQ',
        dlq_event_id: dlqEventId,
        failure_reason: reason,
        failure_details: details,
        organization_id: organizationId,
        connector_id: connectorId,
        source_event_id: sourceEventId,
        request_id: requestId,
        topic: this.dlqTopic,
      }),
    );
  }
}

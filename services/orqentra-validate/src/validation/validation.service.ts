import { Inject, Injectable, Logger } from '@nestjs/common';
import type { IHeaders } from 'kafkajs';
import { KafkaProducerService } from '../kafka/kafka.producer';
import { RedisService } from '../redis/redis.service';
import { CONNECTOR_CONTRACT_LOOKUP } from '../database/contract-database.module';
import type { ConnectorContractLookup, ConnectorContractLookupResult } from '../contract/connector-event-contract';
import { ConnectorContractLookupFailed } from '../contract/pg-connector-contract-lookup';
import { readSourceEventTypeCarrier } from '../contract/source-event-type-carrier';
import { decideEventTypeContract } from '../contract/event-type-contract-decision';
import {
  RawEvent,
  RAW_EVENT_REQUIRED_FIELDS,
} from './interfaces/raw-event.interface';
import { ValidatedEvent } from './interfaces/validated-event.interface';
import { DlqFailureDetailCode } from './interfaces/dlq-event.interface';
import {
  canonicalInboundRequestId,
  RawEnvelope,
  verifyRawEnvelope,
} from './raw-envelope';
import { buildDlqPublication, DlqRefusal, SourceCoordinates } from './dlq-record';

export type { SourceCoordinates } from './dlq-record';

/** One raw Kafka record exactly as the consumer received it — nothing parsed, nothing defaulted. */
export interface RawKafkaRecord extends SourceCoordinates {
  readonly value: Buffer | null;
  readonly headers: IHeaders | undefined;
}

const STRICT_UTF8 = new TextDecoder('utf-8', { fatal: true });

/** Canonical lowercase UUID text — the only connector id a log line may carry. */
const CANONICAL_UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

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
    @Inject(CONNECTOR_CONTRACT_LOOKUP) private readonly contracts: ConnectorContractLookup,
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
   * A null value, a value that is not UTF-8 JSON, or an envelope that fails the six-header raw contract (including
   * the H1c-F5 fencing generation — missing, repeated or not a canonical BIGINT) is REFUSED:
   * published to the DLQ with a closed reason, awaited, and only then does this return — so the offset commits
   * only once the refusal is durable. If that DLQ publish fails it THROWS, the offset stays uncommitted and
   * Kafka redelivers: a refusal is never a silent loss. A refused record reaches no dedup check, no contract
   * lookup, no validated publication and no dedup mark.
   */
  async handleRecord(record: RawKafkaRecord): Promise<void> {
    const source: SourceCoordinates = { topic: record.topic, partition: record.partition, offset: record.offset };

    // A structural refusal asserts no organization and no body metadata: nothing about the record is verified.
    const refuse = (reason: DlqRefusal['reason'], detailCode: DlqFailureDetailCode | null) =>
      this.publishToDlq({
        reason,
        detailCode,
        source,
        sourceRequestId: canonicalInboundRequestId(record.headers),
        verifiedOrganizationId: null,
        verifiedEventMetadata: null,
      });

    if (record.value === null) {
      await refuse('MESSAGE_VALUE_MISSING', null);
      return;
    }

    let raw: unknown;
    try {
      raw = JSON.parse(STRICT_UTF8.decode(record.value));
    } catch {
      // The text is neither logged nor copied: the source coordinates are how it is found again.
      await refuse('MESSAGE_NOT_JSON', null);
      return;
    }

    const verdict = verifyRawEnvelope(record.headers);
    if (!verdict.ok) {
      await refuse(verdict.reason, verdict.header);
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
      // The organization is VERIFIED only when the body names exactly the verified header organization; the
      // body failed its schema, so none of its other values are carried.
      const bodyOrganization = (raw as { organization_id?: unknown } | null)?.organization_id;
      await this.publishToDlq({
        reason: 'SCHEMA_VALIDATION_FAILED',
        detailCode: schemaResult.code,
        source,
        sourceRequestId: requestId,
        verifiedOrganizationId: bodyOrganization === envelope.organizationId ? envelope.organizationId : null,
        verifiedEventMetadata: null,
      });
      return;
    }

    const event = raw as RawEvent;

    // ── 1b. Header and body name the SAME organization ───────────────────────
    // Two real identities that disagree: neither is chosen. Refused before dedup, before the contract lookup
    // and before any tenant-scoped work, and the DLQ record asserts neither organization.
    if (event.organization_id !== envelope.organizationId) {
      await this.publishToDlq({
        reason: 'ENVELOPE_ORGANIZATION_MISMATCH',
        detailCode: 'organization_id',
        source,
        sourceRequestId: requestId,
        verifiedOrganizationId: null,
        verifiedEventMetadata: null,
      });
      return;
    }

    // From here the envelope, the body schema and the organization are all verified.
    const verified = (detailCode: DlqFailureDetailCode): DlqRefusal => ({
      reason: 'CONNECTOR_UNKNOWN_EVENT_TYPE',
      detailCode,
      source,
      sourceRequestId: requestId,
      verifiedOrganizationId: event.organization_id,
      verifiedEventMetadata: {
        connectorId: event.connector_id,
        eventId: event.event_id,
        idempotencyKey: event.source_idempotency_key,
      },
    });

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

    // ── 3. Event-type contract enforcement (runtime event-type enforcement, E3 / H1c-F5) ──
    // The ONE declaration decision point. The lookup reads, under the VERIFIED organization's RLS context, the
    // connector's source system and the immutable declaration of EXACTLY the generation ingest stamped on this record
    // (never the current declaration, never a comparison with the current generation). It THROWS on any database
    // failure, which propagates: no validated publish, no DLQ record, no dedup mark, no offset commit — the record is
    // redelivered. Only a terminal decision is refused.
    const contract = await this.lookupContract(event, requestId, envelope.fenceGeneration);
    const decision = decideEventTypeContract({
      eventSourceSystem: event.source_system,
      carrier: readSourceEventTypeCarrier(event),
      contract,
    });
    if (decision.outcome === 'refused') {
      await this.publishToDlq(verified(decision.detail));
      await this.markHandedOff(dedupKey);
      // Closed vocabulary only: never the event type, payload, source_raw, declaration or a database message.
      this.logger.warn(
        JSON.stringify({
          msg: 'Event refused by the connector event-type contract',
          failure_reason: decision.code,
          failure_detail_code: decision.detail,
          refusal_cause: decision.cause,
          organization_id: event.organization_id,
          connector_id: canonicalConnectorId(event.connector_id),
          request_id: requestId,
        }),
      );
      return;
    }

    // ── 4. Late arrival detection ────────────────────────────────────────────
    const isLateArrival = event.arrival_lag_sec > this.lateArrivalThresholdSec;

    const validatedEvent: ValidatedEvent = {
      ...event,
      is_late_arrival: isLateArrival,
      validation_time: new Date().toISOString(),
    };

    // ── 5. Publish to validated topic (Kafka before any DB write) ───────────
    await this.kafka.publish({
      topic: this.validatedTopic,
      key: `${event.organization_id}:${event.connector_id}`,
      value: validatedEvent,
      // The five-header pipeline envelope (contracts/kafka-message-headers.md): this service, this record. The raw-hop
      // event_type_fence_generation was consumed by the contract check above and is deliberately NOT forwarded.
      headers: {
        schema_version: '1',
        organization_id: event.organization_id,
        request_id: requestId,
        service_name: 'orqentra-validate',
        produced_at: new Date().toISOString(),
        event_id: event.event_id,
      },
    });

    // ── 6. Only now is the handoff complete ─────────────────────────────────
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
   * The contract lookup, with ONE closed log line on failure. The error is RETHROWN unchanged — never converted to a
   * NotFound, a refusal or a successful return. The log carries a closed failure code, never the driver's text.
   */
  private async lookupContract(
    event: RawEvent,
    requestId: string,
    fenceGeneration: string,
  ): Promise<ConnectorContractLookupResult> {
    try {
      // The generation is a lookup INPUT only: it is never logged, put in a DLQ record or forwarded downstream.
      return await this.contracts.lookup(event.organization_id, event.connector_id, fenceGeneration);
    } catch (error) {
      this.logger.error(
        JSON.stringify({
          msg: 'Connector contract lookup failed; record left uncommitted for redelivery',
          lookup_failure: error instanceof ConnectorContractLookupFailed ? error.failure : 'unexpected',
          organization_id: event.organization_id,
          connector_id: canonicalConnectorId(event.connector_id),
          request_id: requestId,
        }),
      );
      throw error;
    }
  }

  /**
   * Marks the dedup key AFTER a successful publish (validated topic or DLQ), with the
   * dedup TTL starting now. A failure here propagates so the record is redelivered and
   * republished - a bounded same-event_id duplicate, never a loss.
   */
  private async markHandedOff(dedupKey: string): Promise<void> {
    await this.redis.markProcessed(dedupKey, this.dedupTtlSec);
  }

  /** The body schema. A failure names the FIRST offending field as a closed code — never a value. */
  private checkSchema(raw: unknown): { valid: true } | { valid: false; code: DlqFailureDetailCode } {
    if (typeof raw !== 'object' || raw === null || Array.isArray(raw)) {
      return { valid: false, code: 'body' };
    }

    const obj = raw as Record<string, unknown>;
    const missing = RAW_EVENT_REQUIRED_FIELDS.find(
      (field) => obj[field] === undefined || obj[field] === null,
    );
    if (missing !== undefined) {
      // Every required field has a closed code (pinned by dlq-record.spec.ts).
      return { valid: false, code: `body.${missing}` as DlqFailureDetailCode };
    }

    if (typeof obj['arrival_lag_sec'] !== 'number') {
      return { valid: false, code: 'body.arrival_lag_sec' };
    }

    // Compared with the header organization next; a present non-string is a body defect, not a "mismatch".
    if (typeof obj['organization_id'] !== 'string') {
      return { valid: false, code: 'body.organization_id' };
    }

    return { valid: true };
  }

  /**
   * THE ONE DLQ PUBLICATION PATH: the canonical record (contracts/pipeline-dlq-record.schema.json), awaited.
   * Only when it resolves may the caller return — and only then does the source offset commit. A publish failure
   * PROPAGATES, so the source record is redelivered: a refusal is never a silent loss. A bounded duplicate DLQ
   * record (published, then a crash before the commit) is accepted; it carries the same source coordinates and
   * therefore the same key.
   */
  private async publishToDlq(refusal: DlqRefusal): Promise<void> {
    const dlq = buildDlqPublication(refusal);

    await this.kafka.publish({ topic: this.dlqTopic, key: dlq.key, value: dlq.value, headers: dlq.headers });

    // Closed metadata only: no payload, no submitted value, no organization unless verified.
    this.logger.warn(
      JSON.stringify({
        msg: 'Event rejected to DLQ',
        dlq_event_id: dlq.value.dlq_event_id,
        failure_reason: dlq.value.failure_reason,
        failure_detail_code: dlq.value.failure_detail_code,
        source_topic: dlq.value.source_topic,
        source_partition: dlq.value.source_partition,
        source_offset: dlq.value.source_offset,
        organization_id: dlq.value.organization_id,
        request_id: dlq.headers.request_id,
        topic: this.dlqTopic,
      }),
    );
  }
}

function canonicalConnectorId(value: unknown): string | null {
  return typeof value === 'string' && CANONICAL_UUID.test(value) ? value : null;
}

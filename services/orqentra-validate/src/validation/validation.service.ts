import { Injectable, Logger } from '@nestjs/common';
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

  async validate(raw: unknown, requestId: string): Promise<void> {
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

    // ── 2. Deduplication via Redis SETNX ────────────────────────────────────
    const isNew = await this.redis.setNxEx(
      `dedup:${event.source_idempotency_key}`,
      this.dedupTtlSec,
    );
    if (!isNew) {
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
      headers: {
        schema_version: '1',
        organization_id: event.organization_id,
        request_id: requestId,
        event_id: event.event_id,
      },
    });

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

    return { valid: true };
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

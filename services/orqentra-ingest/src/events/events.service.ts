import { Injectable, Logger } from '@nestjs/common';
import { v4 as uuidv4 } from 'uuid';
import { KafkaProducerService } from '../kafka/kafka.producer';
import { generateIdempotencyKey } from '../common/idempotency.util';
import { resolveRawEventTopic } from '../common/topic-routing';
import { IngestEventDto } from './dto/ingest-event.dto';
import type { ConnectorBinding } from '../auth/connector-binding';
import { RawEvent } from './interfaces/raw-event.interface';
import { RAW_EVENT_TYPE_FENCE_HEADER, VerifiedEventTypeFence } from './event-type-fence';

export interface IngestResult {
  event_id: string;
  source_idempotency_key: string;
}

@Injectable()
export class EventsService {
  private readonly logger = new Logger(EventsService.name);
  private readonly topicPrefix: string;

  constructor(private readonly kafka: KafkaProducerService) {
    this.topicPrefix =
      process.env.KAFKA_RAW_EVENTS_TOPIC_PREFIX ?? 'orqentra.raw.events';
  }

  /**
   * Item 12 S5a: called only with a SUCCESSFUL S3b binding. The three identity values — organization,
   * connector and source system — come from the BINDING (the token's organization, the bound connector,
   * the persisted source system), never re-read from the DTO. They are byte-equal to the request's by the
   * time a binding succeeds, so the wire, the idempotency key, the partition key and the headers are
   * unchanged; the binding is simply the authority.
   */
  async ingest(
    binding: ConnectorBinding,
    dto: IngestEventDto,
    requestId: string,
    fence: VerifiedEventTypeFence,
  ): Promise<IngestResult> {
    const now = new Date();
    const processingTime = now.toISOString();

    const eventTime = new Date(dto.event_time);
    const arrivalLagSec = Math.round(
      (now.getTime() - eventTime.getTime()) / 1000,
    );

    const topic = resolveRawEventTopic(dto.source_category, this.topicPrefix);

    const eventId = uuidv4();
    const sourceIdempotencyKey = generateIdempotencyKey(
      binding.sourceSystem,
      binding.connectorId,
      dto.event_time,
      dto.payload,
    );

    const rawEvent: RawEvent = {
      event_id: eventId,
      source_idempotency_key: sourceIdempotencyKey,
      processing_time: processingTime,
      arrival_lag_sec: arrivalLagSec,
      organization_id: binding.organizationId,
      connector_id: binding.connectorId,
      event_time: dto.event_time,
      source_category: dto.source_category,
      source_system: binding.sourceSystem,
      source_raw: dto.source_raw,
      payload: dto.payload,
      ...(dto.department !== undefined && { department: dto.department }),
      ...(dto.location !== undefined && { location: dto.location }),
      ...(dto.correlation_id !== undefined && {
        correlation_id: dto.correlation_id,
      }),
    };

    this.logger.log(
      JSON.stringify({
        msg: 'Publishing raw event',
        event_id: eventId,
        organization_id: binding.organizationId,
        connector_id: binding.connectorId,
        source_system: binding.sourceSystem,
        source_category: dto.source_category,
        arrival_lag_sec: arrivalLagSec,
        request_id: requestId,
        topic,
      }),
    );

    await this.kafka.publish({
      topic,
      // Partition key: org + connector ensures all events from the same connector
      // land on the same partition (ordering guarantee per connector).
      key: `${binding.organizationId}:${binding.connectorId}`,
      value: rawEvent,
      // The five-header pipeline envelope plus event_id and (H1c-F4) the verified fence (contracts/kafka-message-headers.md). schema_version is the
      // Kafka ENVELOPE version "1", distinct from the final UES body version "1.0.0".
      headers: {
        schema_version: '1',
        organization_id: binding.organizationId,
        request_id: requestId,
        service_name: 'orqentra-ingest',
        produced_at: new Date().toISOString(),
        event_id: eventId,
        // RUNTIME EVENT-TYPE H1c-F4 — the generation ingest VERIFIED (the persisted value, equal to the request's),
        // as canonical decimal text. Never re-read here: an event verified at G1 is published at G1 even if the
        // declaration advanced meanwhile; validate (H1c-F5) judges it against G1's history.
        [RAW_EVENT_TYPE_FENCE_HEADER]: fence.generation,
      },
    });

    // Connector last-seen TRACE. Log-only, and deliberately staying that way.
    //
    // THIS SERVICE OWNS NO connectors HEALTH COLUMN. An earlier rule assigned runtime connector
    // health to orqentra-ingest; that was corrected because it is the wrong vantage point. Ingest
    // sees events ARRIVING, so it never observes an authentication refusal, and a clean sync with no
    // upstream changes is indistinguishable from a total credential failure from here. Health
    // describes whether a SOURCE answered, which only the code that dialled the source knows, so
    // orqentra-api connector execution owns it via IConnectorHealthWriter.
    //
    // The column this once named, connectors.last_seen_at, exists in no migration. Do not add a
    // PostgreSQL data layer here to write it — see docs/06_CONNECTOR_FRAMEWORK.md for the
    // field-level ownership table.
    this.traceConnectorLastSeen(
      binding.connectorId,
      binding.organizationId,
      now,
    );

    return { event_id: eventId, source_idempotency_key: sourceIdempotencyKey };
  }

  private traceConnectorLastSeen(
    connectorId: string,
    organizationId: string,
    lastSeen: Date,
  ): void {
    this.logger.debug(
      JSON.stringify({
        msg: 'Connector last-seen trace (log only; ingest persists no connector health)',
        connector_id: connectorId,
        organization_id: organizationId,
        last_seen: lastSeen.toISOString(),
      }),
    );
  }
}

import { Injectable, Logger } from '@nestjs/common';
import { v4 as uuidv4 } from 'uuid';
import { KafkaProducerService } from '../kafka/kafka.producer';
import { generateIdempotencyKey } from '../common/idempotency.util';
import { resolveRawEventTopic } from '../common/topic-routing';
import { IngestEventDto } from './dto/ingest-event.dto';
import { RawEvent } from './interfaces/raw-event.interface';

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

  async ingest(dto: IngestEventDto, requestId: string): Promise<IngestResult> {
    const now = new Date();
    const processingTime = now.toISOString();

    const eventTime = new Date(dto.event_time);
    const arrivalLagSec = Math.round(
      (now.getTime() - eventTime.getTime()) / 1000,
    );

    const topic = resolveRawEventTopic(dto.source_category, this.topicPrefix);

    const eventId = uuidv4();
    const sourceIdempotencyKey = generateIdempotencyKey(
      dto.source_system,
      dto.connector_id,
      dto.event_time,
      dto.payload,
    );

    const rawEvent: RawEvent = {
      event_id: eventId,
      source_idempotency_key: sourceIdempotencyKey,
      processing_time: processingTime,
      arrival_lag_sec: arrivalLagSec,
      organization_id: dto.organization_id,
      connector_id: dto.connector_id,
      event_time: dto.event_time,
      source_category: dto.source_category,
      source_system: dto.source_system,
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
        organization_id: dto.organization_id,
        connector_id: dto.connector_id,
        source_system: dto.source_system,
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
      key: `${dto.organization_id}:${dto.connector_id}`,
      value: rawEvent,
      headers: {
        schema_version: '1',
        organization_id: dto.organization_id,
        request_id: requestId,
        event_id: eventId,
      },
    });

    // Connector status update placeholder.
    // When orqentra-ingest is wired to PostgreSQL, this will update
    // connectors.last_seen_at and connectors.health_status in the connector registry.
    this.updateConnectorStatusPlaceholder(
      dto.connector_id,
      dto.organization_id,
      now,
    );

    return { event_id: eventId, source_idempotency_key: sourceIdempotencyKey };
  }

  private updateConnectorStatusPlaceholder(
    connectorId: string,
    organizationId: string,
    lastSeen: Date,
  ): void {
    this.logger.debug(
      JSON.stringify({
        msg: 'Connector status update placeholder (no DB write yet)',
        connector_id: connectorId,
        organization_id: organizationId,
        last_seen: lastSeen.toISOString(),
      }),
    );
  }
}

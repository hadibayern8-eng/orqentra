import { Injectable, Logger } from '@nestjs/common';
import { v4 as uuidv4 } from 'uuid';
import { KafkaProducerService } from '../kafka/kafka.producer';
import { EventTypeContractService } from '../contract/event-type-contract.service';
import { RuleEngineService } from '../rules/rule-engine.service';
import {
  ResolvedEvent,
  RESOLVED_EVENT_REQUIRED_FIELDS,
} from './interfaces/resolved-event.interface';
import { ClassifiedEvent } from './interfaces/classified-event.interface';
import { readSourceEventType } from './event-type-carrier';
import { PreliminarySeverity } from '../rules/classification-rule.interface';

const PRIORITY_SEVERITIES = new Set<PreliminarySeverity>(['critical', 'high', 'warning']);

@Injectable()
export class ClassificationService {
  private readonly logger = new Logger(ClassificationService.name);

  private readonly classifiedTopic: string;
  private readonly dlqTopic: string;

  constructor(
    private readonly kafka: KafkaProducerService,
    private readonly contractService: EventTypeContractService,
    private readonly ruleEngine: RuleEngineService,
  ) {
    this.classifiedTopic =
      process.env.KAFKA_CLASSIFIED_TOPIC ?? 'orqentra.pipeline.classified';
    this.dlqTopic = process.env.KAFKA_DLQ_TOPIC ?? 'orqentra.dlq.pipeline';
  }

  async classify(raw: unknown, requestId: string): Promise<void> {
    // ── 1. Schema check ─────────────────────────────────────────────────────
    const schemaResult = this.checkSchema(raw);
    if (!schemaResult.valid) {
      this.logger.warn(
        JSON.stringify({
          msg: 'Resolved event failed schema check in classify stage — skipping',
          reason: schemaResult.reason,
          request_id: requestId,
        }),
      );
      return;
    }

    const event = raw as ResolvedEvent;

    // ── 2. Connector event type contract enforcement ─────────────────────────
    // The source event type is the canonical carrier payload._source_event_type - never source_raw,
    // which is a record reference/display label. The lookup is still a permissive placeholder.
    const eventType = readSourceEventType(event.payload);
    const isDeclared = await this.contractService.isEventTypeDeclared(
      event.connector_id,
      event.organization_id,
      eventType,
    );

    if (!isDeclared) {
      await this.publishContractViolationToDlq(event, eventType, requestId);
      return;
    }

    // ── 3. Rule engine ───────────────────────────────────────────────────────
    const classification = this.ruleEngine.evaluate({
      source_category: event.source_category,
      source_system: event.source_system,
      source_raw: event.source_raw,
      payload: event.payload,
    });

    // ── 4. Priority routing decision ─────────────────────────────────────────
    const route = this.resolveRoute(
      classification.preliminary_severity,
      event.routing_config.kafka_topic_mode,
    );

    const topic = this.classifiedTopic;

    // ── 5. Compose classified event ──────────────────────────────────────────
    const classifiedEvent: ClassifiedEvent = {
      ...event,
      category: classification.category,
      subcategory: classification.subcategory,
      preliminary_severity: classification.preliminary_severity,
      ai_tags: classification.ai_tags,
      classification_time: new Date().toISOString(),
      classification_rule_id: classification.rule_id,
      classified_route: route,
    };

    // ── 6. Publish (Kafka before any DB write) ───────────────────────────────
    await this.kafka.publish({
      topic,
      key: `${event.organization_id}:${event.connector_id}`,
      value: classifiedEvent,
      // The five-header pipeline envelope (contracts/kafka-message-headers.md): this service, this record.
      headers: {
        schema_version: '1',
        organization_id: event.organization_id,
        request_id: requestId,
        service_name: 'orqentra-classify',
        produced_at: new Date().toISOString(),
        event_id: event.event_id,
        preliminary_severity: classification.preliminary_severity,
        classified_route: route,
      },
    });

    this.logger.log(
      JSON.stringify({
        msg: 'Event classified and published',
        event_id: event.event_id,
        organization_id: event.organization_id,
        connector_id: event.connector_id,
        category: classification.category,
        subcategory: classification.subcategory,
        preliminary_severity: classification.preliminary_severity,
        rule_id: classification.rule_id,
        classified_route: route,
        topic,
        request_id: requestId,
      }),
    );
  }

  private resolveRoute(
    severity: PreliminarySeverity,
    topicMode: 'priority' | 'bulk',
  ): 'priority' | 'bulk' {
    // Org-level override: if org is configured for priority mode, all events go priority
    if (topicMode === 'priority') return 'priority';

    // Severity-based routing: critical/high/warning → priority; info/resolved → bulk
    return PRIORITY_SEVERITIES.has(severity) ? 'priority' : 'bulk';
  }

  private async publishContractViolationToDlq(
    event: ResolvedEvent,
    eventType: string | null,
    requestId: string,
  ): Promise<void> {
    // Names the event TYPE (an adapter-defined identifier), never source_raw, which can carry
    // customer- or vendor-facing text.
    const typeText = eventType === null ? 'no source event type' : `event type '${eventType}'`;
    const dlqPayload = {
      dlq_event_id: uuidv4(),
      failure_reason: 'CONNECTOR_UNDECLARED_EVENT_TYPE',
      failure_details: `${typeText} is not in the declared event types for connector '${event.connector_id}'`,
      organization_id: event.organization_id,
      connector_id: event.connector_id,
      source_event_id: event.event_id,
      source_idempotency_key: event.source_idempotency_key,
      dlq_time: new Date().toISOString(),
      raw_event: event,
    };

    await this.kafka.publish({
      topic: this.dlqTopic,
      key: event.organization_id,
      value: dlqPayload,
      headers: {
        schema_version: '1',
        organization_id: event.organization_id,
        request_id: requestId,
        failure_reason: 'CONNECTOR_UNDECLARED_EVENT_TYPE',
      },
    });

    this.logger.warn(
      JSON.stringify({
        msg: 'Event rejected to DLQ — undeclared event type',
        event_id: event.event_id,
        organization_id: event.organization_id,
        connector_id: event.connector_id,
        event_type: eventType,
        request_id: requestId,
      }),
    );
  }

  private checkSchema(raw: unknown): { valid: true } | { valid: false; reason: string } {
    if (typeof raw !== 'object' || raw === null || Array.isArray(raw)) {
      return { valid: false, reason: 'Event is not an object' };
    }

    const obj = raw as Record<string, unknown>;
    const missing = RESOLVED_EVENT_REQUIRED_FIELDS.filter(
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
}

import { Injectable, Logger } from '@nestjs/common';
import { v4 as uuidv4 } from 'uuid';
import { KafkaProducerService } from '../kafka/kafka.producer';
import { GraphTraversalService } from './graph/graph-traversal.service';
import { UesValidatorService } from './ues/ues-validator.service';
import {
  ClassifiedEvent,
  CLASSIFIED_EVENT_REQUIRED_FIELDS,
} from './interfaces/classified-event.interface';
import { NormalizedEvent, UesEntity } from './interfaces/normalized-event.interface';
import {
  normalizeEventTime,
  DateNormalizationResult,
} from './utils/date-normalizer.util';

@Injectable()
export class EnrichService {
  private readonly logger = new Logger(EnrichService.name);

  private readonly normalizedTopic: string;
  private readonly dlqTopic: string;

  constructor(
    private readonly kafka: KafkaProducerService,
    private readonly graphTraversal: GraphTraversalService,
    private readonly uesValidator: UesValidatorService,
  ) {
    this.normalizedTopic =
      process.env.KAFKA_NORMALIZED_TOPIC ?? 'orqentra.normalized.events';
    this.dlqTopic = process.env.KAFKA_DLQ_TOPIC ?? 'orqentra.dlq.pipeline';
  }

  async enrich(raw: unknown, requestId: string): Promise<void> {
    // ── 1. Input schema guard ────────────────────────────────────────────────
    const schemaResult = this.checkInputSchema(raw);
    if (!schemaResult.valid) {
      this.logger.warn(
        JSON.stringify({
          msg: 'Classified event failed input schema check — skipping',
          reason: schemaResult.reason,
          request_id: requestId,
        }),
      );
      return;
    }

    const event = raw as ClassifiedEvent;
    const route = event.classified_route;

    // ── 2. Graph traversal (priority lane only) ──────────────────────────────
    const downstreamEntities: string[] =
      route === 'priority'
        ? await this.graphTraversal.getDownstreamEntities(event)
        : [];

    // ── 3. Defensive event_time normalization ────────────────────────────────
    // The primary normalization happens in the connector (C#), but Odoo or other
    // ERP connectors may still send non-RFC-3339 strings. Normalize defensively
    // so that no event is ever DLQ'd solely because of a date format issue.
    const normResult = normalizeEventTime(event.event_time, {
      fallback: event.processing_time,
    });

    if (normResult.fallbackUsed) {
      this.logger.warn(
        JSON.stringify({
          msg: 'event_time fallback used — using processing_time instead',
          event_id:          event.event_id,
          organization_id:   event.organization_id,
          connector_id:      event.connector_id,
          original_value:    normResult.originalValue,
          parser_used:       normResult.parserUsed,
          fallback_used:     true,
          request_id:        requestId,
        }),
      );
    } else if (normResult.parserUsed !== 'iso8601_with_timezone') {
      this.logger.log(
        JSON.stringify({
          msg: 'event_time normalized from non-RFC-3339 format',
          event_id:          event.event_id,
          organization_id:   event.organization_id,
          connector_id:      event.connector_id,
          original_value:    normResult.originalValue,
          parser_used:       normResult.parserUsed,
          assumed_timezone:  normResult.assumedTimezone,
          fallback_used:     false,
          request_id:        requestId,
        }),
      );
    }

    // ── 4. Assemble UES-compliant normalized event ───────────────────────────
    const normalized = this.assembleNormalizedEvent(
      event, downstreamEntities, normResult,
    );

    // ── 5. UES validation ────────────────────────────────────────────────────
    const validationResult = this.uesValidator.check(normalized);
    if (!validationResult.valid) {
      await this.publishValidationFailureToDlq(event, requestId, validationResult.errors);
      return;
    }

    // ── 6. Publish to normalized stream (Kafka before any DB write) ──────────
    await this.kafka.publish({
      topic: this.normalizedTopic,
      key: `${event.organization_id}:${event.connector_id}`,
      value: normalized,
      headers: {
        schema_version: '1',
        organization_id: event.organization_id,
        request_id: requestId,
        event_id: event.event_id,
        preliminary_severity: event.preliminary_severity,
        classified_route: route,
        service_name: 'orqentra-enrich',
        produced_at: new Date().toISOString(),
      },
    });

    this.logger.log(
      JSON.stringify({
        msg: 'Event enriched and published to normalized stream',
        event_id: event.event_id,
        organization_id: event.organization_id,
        connector_id: event.connector_id,
        classified_route: route,
        downstream_entities_count: downstreamEntities.length,
        topic: this.normalizedTopic,
        request_id: requestId,
      }),
    );
  }

  private assembleNormalizedEvent(
    event: ClassifiedEvent,
    downstreamEntities: string[],
    eventTimeNorm: DateNormalizationResult,
  ): NormalizedEvent {
    // Strip pipeline-internal fields; map entities to UES shape (no resolution_method/similarity)
    const entities: UesEntity[] = event.entities.map((e) => ({
      type: e.type,
      canonical_id: e.canonical_id,
      name: e.name,
      role: e.role,
    }));

    // Merge normalization diagnostics into payload (only when non-trivial)
    const enrichedPayload =
      eventTimeNorm.parserUsed === 'iso8601_with_timezone'
        ? event.payload
        : {
            ...(event.payload as Record<string, unknown>),
            _raw_event_time: eventTimeNorm.originalValue,
            _event_time_normalization: {
              original_value:   eventTimeNorm.originalValue,
              normalized_value: eventTimeNorm.normalizedValue,
              assumed_timezone: eventTimeNorm.assumedTimezone,
              parser_used:      eventTimeNorm.parserUsed,
              fallback_used:    eventTimeNorm.fallbackUsed,
            },
          };

    return {
      event_id: event.event_id,
      schema_version: '1.0.0',
      raw_event_id: null,
      correlation_id: event.correlation_id ?? null,
      source_idempotency_key: event.source_idempotency_key,
      organization_id: event.organization_id,
      event_time: eventTimeNorm.normalizedValue,
      processing_time: event.processing_time,
      arrival_lag_sec: event.arrival_lag_sec,
      is_late_arrival: event.is_late_arrival,
      source_system: event.source_system,
      source_raw: event.source_raw,
      source_category: event.source_category,
      connector_id: event.connector_id,
      department: event.department ?? null,
      location: event.location ?? null,
      category: event.category,
      subcategory: event.subcategory,
      preliminary_severity: event.preliminary_severity,
      final_severity: null,
      severity_score: null,
      entities,
      entity_resolution_status: event.entity_resolution_status,
      payload: enrichedPayload,
      business_impact: {
        affected_services: [],
        downstream_entities: downstreamEntities,
        estimated_cost_usd: null,
        sla_breach_risk: false,
        customers_at_risk: [],
      },
      related_event_ids: [],
      parent_event_id: null,
      causal_chain_id: null,
      ai_tags: event.ai_tags,
      anomaly_score: null,
      embedding_stored: false,
      embedding_decided_at: null,
      embedding_score_at_decision: null,
      forecast_model_ids: [],
      resolution: {
        status: 'open',
        assigned_to: null,
        resolved_at: null,
        resolution: null,
        time_to_detect_sec: null,
        time_to_resolve_sec: null,
      },
    };
  }

  private checkInputSchema(
    raw: unknown,
  ): { valid: true } | { valid: false; reason: string } {
    if (typeof raw !== 'object' || raw === null || Array.isArray(raw)) {
      return { valid: false, reason: 'Event is not an object' };
    }
    const obj = raw as Record<string, unknown>;
    const missing = CLASSIFIED_EVENT_REQUIRED_FIELDS.filter(
      (f) => obj[f] === undefined || obj[f] === null,
    );
    if (missing.length > 0) {
      return { valid: false, reason: `Missing required fields: ${missing.join(', ')}` };
    }
    return { valid: true };
  }

  private async publishValidationFailureToDlq(
    event: ClassifiedEvent,
    requestId: string,
    errors: string[],
  ): Promise<void> {
    const dlqPayload = {
      dlq_event_id: uuidv4(),
      failure_reason: 'UES_VALIDATION_FAILURE',
      failure_details: errors.join('; '),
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
        failure_reason: 'UES_VALIDATION_FAILURE',
      },
    });

    this.logger.warn(
      JSON.stringify({
        msg: 'Event rejected to DLQ — UES validation failure',
        event_id: event.event_id,
        organization_id: event.organization_id,
        errors,
        request_id: requestId,
      }),
    );
  }
}

import { Injectable, Logger } from '@nestjs/common';
import type { IHeaders } from 'kafkajs';
import { KafkaProducerService } from '../kafka/kafka.producer';
import { GraphTraversalService } from './graph/graph-traversal.service';
import { UesValidatorService } from './ues/ues-validator.service';
import {
  ClassifiedEvent,
  CLASSIFIED_EVENT_REQUIRED_FIELDS,
} from './interfaces/classified-event.interface';
import { NormalizedEvent, UesEntity } from './interfaces/normalized-event.interface';
import {
  DlqFailureDetailCode,
  DlqFailureReason,
  UES_TOP_LEVEL_PROPERTIES,
} from './interfaces/dlq-event.interface';
import {
  normalizeEventTime,
  DateNormalizationResult,
} from './utils/date-normalizer.util';
import {
  canonicalInboundRequestId,
  ClassifiedEnvelope,
  verifyClassifiedEnvelope,
} from './classified-envelope';
import { buildDlqPublication, DlqRefusal, SourceCoordinates } from './dlq-record';

export type { SourceCoordinates } from './dlq-record';

/** One classified Kafka record exactly as the consumer received it — nothing parsed, nothing defaulted. */
export interface ClassifiedKafkaRecord extends SourceCoordinates {
  readonly value: Buffer | null;
  readonly headers: IHeaders | undefined;
}

const ROUTES: ReadonlySet<unknown> = new Set(['priority', 'bulk']);
const UES_PROPERTIES: ReadonlySet<string> = new Set(UES_TOP_LEVEL_PROPERTIES);

const STRICT_UTF8 = new TextDecoder('utf-8', { fatal: true });

const isPlainObject = (value: unknown): boolean =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

/**
 * The closed detail code of a final-UES refusal: the FIRST validator error's top-level property, and only when it
 * is a known UES property — otherwise `ues`. The validator's text, deeper path segments and any value are dropped.
 */
function uesDetailCode(errors: string[]): DlqFailureDetailCode {
  const first = /^\/([a-z_]+)(?:\/|\s|$)/.exec(errors[0] ?? '');
  return first !== null && UES_PROPERTIES.has(first[1]) ? (`ues.${first[1]}` as DlqFailureDetailCode) : 'ues';
}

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

  /**
   * THE CLASSIFIED-TOPIC BOUNDARY: one Kafka record, verified STRUCTURALLY before anything reads its body and before
   * the graph enrichment step.
   *
   * A TERMINAL defect — a null value, a value that is not UTF-8 JSON, a broken five-header envelope, a body that
   * fails its ingress schema, a header/body organization mismatch, or a final Universal Event that fails the UES
   * schema — is REFUSED: the canonical pipeline DLQ record is published and awaited, and only then does this return,
   * so the offset commits only once the refusal is durable. A failed DLQ publish THROWS and Kafka redelivers. A
   * TRANSIENT failure (the graph step throwing or returning a malformed result, the normalized publish) is never
   * DLQ'd: it throws, the offset stays uncommitted and Kafka redelivers.
   */
  async handleRecord(record: ClassifiedKafkaRecord): Promise<void> {
    const source: SourceCoordinates = { topic: record.topic, partition: record.partition, offset: record.offset };

    // A structural refusal asserts no organization and no body metadata: nothing about the record is verified.
    const refuse = (reason: DlqFailureReason, detailCode: DlqFailureDetailCode | null) =>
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

    const verdict = verifyClassifiedEnvelope(record.headers);
    if (!verdict.ok) {
      await refuse(verdict.reason, verdict.header);
      return;
    }

    await this.enrich(raw, verdict.envelope, source);
  }

  /**
   * The body stage, for a record whose envelope is already verified. The request id is the envelope's — enrich
   * never mints one for an event.
   */
  async enrich(raw: unknown, envelope: ClassifiedEnvelope, source: SourceCoordinates): Promise<void> {
    const requestId = envelope.requestId;

    // ── 1. Input schema guard ────────────────────────────────────────────────
    // The organization is not yet verified: a body that fails its ingress schema carries no organization.
    const schemaResult = this.checkInputSchema(raw);
    if (!schemaResult.valid) {
      await this.publishToDlq({
        reason: 'SCHEMA_VALIDATION_FAILED',
        detailCode: schemaResult.code,
        source,
        sourceRequestId: requestId,
        verifiedOrganizationId: null,
        verifiedEventMetadata: null,
      });
      return;
    }

    const event = raw as ClassifiedEvent;

    // ── 1b. Header and body name the SAME organization ───────────────────────
    // Two real identities that disagree: neither is chosen. Refused BEFORE the graph step, so no tenant-aware
    // enrichment ever runs under an unverified organization.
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

    // The body's classified_route is the route authority (checked to be exactly priority or bulk).
    const route = event.classified_route;

    // ── 2. Graph traversal (priority lane only) ──────────────────────────────
    // Graph output is enrich's own dependency output, not source input: a malformed result is an INTERNAL failure
    // that throws and redelivers - it is never blamed on the source record as a UES refusal.
    const downstreamEntities: string[] =
      route === 'priority'
        ? this.checkGraphResult(await this.graphTraversal.getDownstreamEntities(event))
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
      // Ingress passed and the organization agreed: it is verified, and so are the identifiers the builder
      // re-checks. Only a closed code for the first failing top-level UES property is recorded - no validator text.
      await this.publishToDlq({
        reason: 'UES_VALIDATION_FAILURE',
        detailCode: uesDetailCode(validationResult.errors),
        source,
        sourceRequestId: requestId,
        verifiedOrganizationId: envelope.organizationId,
        verifiedEventMetadata: {
          connectorId: event.connector_id,
          eventId: event.event_id,
          idempotencyKey: event.source_idempotency_key,
        },
      });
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

  /**
   * The ingress body schema. A failure names the FIRST offending field as a closed code - never a value. The
   * required-field set is unchanged; the type checks cover only the tenant authority, the route, and the two
   * structures the assembly walks (entities, payload). Everything else is checked by the final UES validation.
   */
  private checkInputSchema(raw: unknown): { valid: true } | { valid: false; code: DlqFailureDetailCode } {
    if (!isPlainObject(raw)) {
      return { valid: false, code: 'body' };
    }
    const obj = raw as Record<string, unknown>;
    const missing = CLASSIFIED_EVENT_REQUIRED_FIELDS.find(
      (f) => obj[f] === undefined || obj[f] === null,
    );
    if (missing !== undefined) {
      // Every required field has a closed code (pinned by dlq-record.spec.ts).
      return { valid: false, code: `body.${missing}` as DlqFailureDetailCode };
    }
    // A present non-string organization is a body defect, not a "mismatch".
    if (typeof obj['organization_id'] !== 'string') {
      return { valid: false, code: 'body.organization_id' };
    }
    if (!ROUTES.has(obj['classified_route'])) {
      return { valid: false, code: 'body.classified_route' };
    }
    const entities = obj['entities'];
    if (!Array.isArray(entities) || !entities.every(isPlainObject)) {
      return { valid: false, code: 'body.entities' };
    }
    if (!isPlainObject(obj['payload'])) {
      return { valid: false, code: 'body.payload' };
    }
    return { valid: true };
  }

  /** The graph step's result must be an array of strings; anything else is an internal failure, thrown. */
  private checkGraphResult(result: unknown): string[] {
    if (!Array.isArray(result) || !result.every((id) => typeof id === 'string')) {
      throw new Error('Graph traversal returned a malformed result');
    }
    return result;
  }

  /**
   * THE ONE DLQ PUBLICATION PATH: the canonical record (contracts/pipeline-dlq-record.schema.json), awaited. Only
   * when it resolves may the caller return - and only then does the source offset commit. A publish failure
   * PROPAGATES, so the source record is redelivered: a refusal is never a silent loss. A bounded duplicate DLQ record
   * (published, then a crash before the commit) carries the same source coordinates and therefore the same key.
   */
  private async publishToDlq(refusal: DlqRefusal): Promise<void> {
    const dlq = buildDlqPublication(refusal);

    await this.kafka.publish({ topic: this.dlqTopic, key: dlq.key, value: dlq.value, headers: dlq.headers });

    // Closed metadata only: no payload, no source_raw, no entities, no validator text, no submitted value, no
    // organization unless verified.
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

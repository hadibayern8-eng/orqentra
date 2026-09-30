import { Injectable, Logger } from '@nestjs/common';
import type { IHeaders } from 'kafkajs';
import { KafkaProducerService } from '../kafka/kafka.producer';
import { EventTypeContractService } from '../contract/event-type-contract.service';
import { RuleEngineService } from '../rules/rule-engine.service';
import {
  ResolvedEvent,
  RESOLVED_EVENT_REQUIRED_FIELDS,
} from './interfaces/resolved-event.interface';
import { ClassifiedEvent } from './interfaces/classified-event.interface';
import { DlqFailureDetailCode, DlqFailureReason } from './interfaces/dlq-event.interface';
import { readSourceEventType } from './event-type-carrier';
import { PreliminarySeverity } from '../rules/classification-rule.interface';
import {
  canonicalInboundRequestId,
  ResolvedEnvelope,
  verifyResolvedEnvelope,
} from './resolved-envelope';
import { buildDlqPublication, DlqRefusal, SourceCoordinates } from './dlq-record';

export type { SourceCoordinates } from './dlq-record';

/** One resolved Kafka record exactly as the consumer received it — nothing parsed, nothing defaulted. */
export interface ResolvedKafkaRecord extends SourceCoordinates {
  readonly value: Buffer | null;
  readonly headers: IHeaders | undefined;
}

const PRIORITY_SEVERITIES = new Set<PreliminarySeverity>(['critical', 'high', 'warning']);

/** Body fields that must be strings: the tenant and output key, the emitted event_id, and the current rule inputs. */
const STRING_FIELDS = [
  'organization_id',
  'connector_id',
  'event_id',
  'source_raw',
  'source_system',
  'source_category',
] as const;

const TOPIC_MODES: ReadonlySet<unknown> = new Set(['priority', 'bulk']);

const STRICT_UTF8 = new TextDecoder('utf-8', { fatal: true });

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

  /**
   * THE RESOLVED-TOPIC BOUNDARY: one Kafka record, verified STRUCTURALLY before anything reads its body and before
   * the event-type contract check or the rule engine.
   *
   * A TERMINAL defect — a null value, a value that is not UTF-8 JSON, a broken five-header envelope, a body that
   * fails its schema, a header/body organization mismatch, or an event type the contract check says is undeclared —
   * is REFUSED: the canonical pipeline DLQ record is published and awaited, and only then does this return, so the
   * offset commits only once the refusal is durable. A failed DLQ publish THROWS and Kafka redelivers. A TRANSIENT
   * failure (the rule engine throwing, the classified publish) is never DLQ'd: it throws, the offset stays
   * uncommitted and Kafka redelivers.
   */
  async handleRecord(record: ResolvedKafkaRecord): Promise<void> {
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

    const verdict = verifyResolvedEnvelope(record.headers);
    if (!verdict.ok) {
      await refuse(verdict.reason, verdict.header);
      return;
    }

    await this.classify(raw, verdict.envelope, source);
  }

  /**
   * The body stage, for a record whose envelope is already verified. The request id is the envelope's — classify
   * never mints one for an event.
   */
  async classify(raw: unknown, envelope: ResolvedEnvelope, source: SourceCoordinates): Promise<void> {
    const requestId = envelope.requestId;

    // ── 1. Schema check ─────────────────────────────────────────────────────
    // The organization is not yet verified: a body that fails its schema carries no organization and no metadata.
    const schemaResult = this.checkSchema(raw);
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

    const event = raw as ResolvedEvent;

    // ── 1b. Header and body name the SAME organization ───────────────────────
    // Two real identities that disagree: neither is chosen. Refused BEFORE the contract check and the rule engine,
    // so no tenant-aware work ever runs under an unverified organization.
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

    // ── 2. Connector event type contract check ──────────────────────────────
    // The source event type is the canonical carrier payload._source_event_type - never source_raw, which is a
    // record reference/display label. The lookup is still a permissive placeholder: global enforcement is OFF.
    const eventType = readSourceEventType(event.payload);
    const isDeclared = await this.contractService.isEventTypeDeclared(
      event.connector_id,
      envelope.organizationId,
      eventType,
    );

    if (!isDeclared) {
      // Schema passed and the organization agreed: the organization and the event identifiers are verified. The
      // event type itself is never written - the source coordinates locate the record.
      await this.publishToDlq({
        reason: 'CONNECTOR_UNDECLARED_EVENT_TYPE',
        detailCode: 'event_type_contract',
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

  /**
   * The body schema. A failure names the FIRST offending field as a closed code — never a value. The required-field
   * set is unchanged; the type checks cover only what classify uses as a tenant/output key, emits as Kafka metadata,
   * feeds to the current rules, or routes on. Not full UES validation.
   */
  private checkSchema(raw: unknown): { valid: true } | { valid: false; code: DlqFailureDetailCode } {
    if (typeof raw !== 'object' || raw === null || Array.isArray(raw)) {
      return { valid: false, code: 'body' };
    }

    const obj = raw as Record<string, unknown>;
    const missing = RESOLVED_EVENT_REQUIRED_FIELDS.find(
      (field) => obj[field] === undefined || obj[field] === null,
    );
    if (missing !== undefined) {
      // Every required field has a closed code (pinned by dlq-record.spec.ts).
      return { valid: false, code: `body.${missing}` as DlqFailureDetailCode };
    }

    if (typeof obj['arrival_lag_sec'] !== 'number') {
      return { valid: false, code: 'body.arrival_lag_sec' };
    }

    // A present non-string organization is a body defect, not a "mismatch".
    for (const field of STRING_FIELDS) {
      if (typeof obj[field] !== 'string') {
        return { valid: false, code: `body.${field}` };
      }
    }

    const routing = obj['routing_config'];
    if (typeof routing !== 'object' || routing === null || Array.isArray(routing)) {
      return { valid: false, code: 'body.routing_config' };
    }
    if (!TOPIC_MODES.has((routing as Record<string, unknown>)['kafka_topic_mode'])) {
      return { valid: false, code: 'body.routing_config' };
    }

    return { valid: true };
  }

  /**
   * THE ONE DLQ PUBLICATION PATH: the canonical record (contracts/pipeline-dlq-record.schema.json), awaited. Only
   * when it resolves may the caller return — and only then does the source offset commit. A publish failure
   * PROPAGATES, so the source record is redelivered: a refusal is never a silent loss. A bounded duplicate DLQ record
   * (published, then a crash before the commit) carries the same source coordinates and therefore the same key.
   */
  private async publishToDlq(refusal: DlqRefusal): Promise<void> {
    const dlq = buildDlqPublication(refusal);

    await this.kafka.publish({ topic: this.dlqTopic, key: dlq.key, value: dlq.value, headers: dlq.headers });

    // Closed metadata only: no payload, no source_raw, no event type, no submitted value, no organization unless
    // verified.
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

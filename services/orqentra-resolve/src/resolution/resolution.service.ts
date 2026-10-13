import { Inject, Injectable, Logger, Optional } from '@nestjs/common';
import type { IHeaders } from 'kafkajs';
import { v4 as uuidv4 } from 'uuid';
import { KafkaProducerService } from '../kafka/kafka.producer';
import { EntityRegistryService, EntityLookupResult } from '../entity/entity-registry.service';
import { RoutingConfigService } from '../routing/routing-config.service';
import {
  ValidatedEvent,
  VALIDATED_EVENT_REQUIRED_FIELDS,
} from './interfaces/validated-event.interface';
import {
  ResolvedEvent,
  EntityResolutionStatus,
} from './interfaces/resolved-event.interface';
import { ResolvedEntity } from './interfaces/resolved-entity.interface';
import { DlqFailureDetailCode, DlqFailureReason } from './interfaces/dlq-event.interface';
import {
  canonicalInboundRequestId,
  ValidatedEnvelope,
  verifyValidatedEnvelope,
} from './validated-envelope';
import { buildDlqPublication, DlqRefusal, SourceCoordinates } from './dlq-record';
import { PERSISTENT_ENTITY_RESOLVER } from '../entity-mount/entity-mount.module';
import type { PersistentEntityResolver } from '../entity-mount/persistent-entity-resolver';
import { readEntitySubject } from '../entity-registry/subject-carrier';
import type { EntityRegistryResolution } from '../entity-registry/registry-result';

export type { SourceCoordinates } from './dlq-record';

/** One validated Kafka record exactly as the consumer received it — nothing parsed, nothing defaulted. */
export interface ValidatedKafkaRecord extends SourceCoordinates {
  readonly value: Buffer | null;
  readonly headers: IHeaders | undefined;
}

const STRICT_UTF8 = new TextDecoder('utf-8', { fatal: true });

@Injectable()
export class ResolutionService {
  private readonly logger = new Logger(ResolutionService.name);

  private readonly resolvedTopic: string;
  private readonly dlqTopic: string;
  private readonly autoLinkThreshold: number;
  private readonly mergeProposalThreshold: number;

  constructor(
    private readonly kafka: KafkaProducerService,
    private readonly entityRegistry: EntityRegistryService,
    private readonly routingConfig: RoutingConfigService,
    // S13-4: the mounted persistent entity registry, or null when the activation gate is off (the default).
    @Optional() @Inject(PERSISTENT_ENTITY_RESOLVER)
    private readonly persistentResolver: PersistentEntityResolver | null = null,
  ) {
    this.resolvedTopic =
      process.env.KAFKA_RESOLVED_TOPIC ?? 'orqentra.pipeline.resolved';
    this.dlqTopic = process.env.KAFKA_DLQ_TOPIC ?? 'orqentra.dlq.pipeline';
    this.autoLinkThreshold = parseFloat(
      process.env.FUZZY_AUTO_LINK_THRESHOLD ?? '0.92',
    );
    this.mergeProposalThreshold = parseFloat(
      process.env.FUZZY_MERGE_PROPOSAL_THRESHOLD ?? '0.75',
    );
  }

  /**
   * THE VALIDATED-TOPIC BOUNDARY: one Kafka record, verified STRUCTURALLY before anything reads its body and before
   * ANY Redis call.
   *
   * A TERMINAL defect — a null value, a value that is not UTF-8 JSON, a broken five-header envelope, a body that
   * fails its schema, or a header/body organization mismatch — is REFUSED: the canonical pipeline DLQ record is
   * published and awaited, and only then does this return, so the offset commits only once the refusal is durable.
   * A failed DLQ publish THROWS and Kafka redelivers. A TRANSIENT failure (Redis, the registry, the graph route —
   * including a missing, invalid or unprovisioned route — the resolved publish) is never DLQ'd: it throws, the offset
   * stays uncommitted and Kafka redelivers.
   */
  async handleRecord(record: ValidatedKafkaRecord): Promise<void> {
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

    const verdict = verifyValidatedEnvelope(record.headers);
    if (!verdict.ok) {
      await refuse(verdict.reason, verdict.header);
      return;
    }

    await this.resolve(raw, verdict.envelope, source);
  }

  /**
   * The body stage, for a record whose envelope is already verified. The request id is the envelope's — resolve
   * never mints one for an event.
   */
  async resolve(raw: unknown, envelope: ValidatedEnvelope, source: SourceCoordinates): Promise<void> {
    const requestId = envelope.requestId;

    // ── 1. Schema check ─────────────────────────────────────────────────────
    const schemaResult = this.checkSchema(raw);
    if (!schemaResult.valid) {
      // The organization is VERIFIED only when the body names exactly the verified header organization; the body
      // failed its schema, so none of its other values are carried.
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

    const event = raw as ValidatedEvent;

    // ── 1b. Header and body name the SAME organization ───────────────────────
    // Two real identities that disagree: neither is chosen. Refused BEFORE the routing and entity-registry lookups,
    // so no tenant-scoped PostgreSQL or Redis read or write ever runs under an unverified organization.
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

    // ── 2. Graph routing (S12-G3) ────────────────────────────────────────────
    // The authoritative per-organization route (V045), read under the VERIFIED organization's own tenant context and
    // BEFORE any entity-registry write: an event whose route is missing, invalid, unsupported or unprovisioned throws
    // GraphRoutingError here — nothing is written, nothing is published, Kafka redelivers. No default engine exists.
    const routing = await this.routingConfig.lookup(event.organization_id);

    // ── 3. Entity resolution ─────────────────────────────────────────────────
    // S13-4: with the persistent registry ENABLED, an event carrying a VALID approved entity subject is resolved by
    // PostgreSQL (the S13-3 core) under its verified organization. Any persistent failure THROWS — the record is
    // redelivered; it never falls back to the legacy placeholder. Every other event (persistent registry disabled,
    // no subject carriers, invalid carriers) takes the legacy path below, unchanged.
    const subject = this.persistentResolver !== null ? readEntitySubject(event, envelope.organizationId) : null;
    let persistent: EntityRegistryResolution | null = null;
    let entities: ResolvedEntity[];
    let status: EntityResolutionStatus;
    if (subject !== null && subject.status === 'subject') {
      persistent = await (this.persistentResolver as PersistentEntityResolver).resolve(subject.subject);
      ({ entities, status } = this.persistentEntities(persistent));
    } else {
      const lookupResult = await this.entityRegistry.lookup(
        event.organization_id,
        event.source_system,
        event.source_raw,
      );
      ({ entities, status } = this.buildEntities(lookupResult, event));
    }

    // ── 4. Compose resolved event ────────────────────────────────────────────
    const resolvedEvent: ResolvedEvent = {
      ...event,
      entities,
      entity_resolution_status: status,
      routing_config: routing,
      resolution_time: new Date().toISOString(),
    };

    // ── 5. Publish to resolved topic ─────────────────────────────────────────
    // The legacy path writes nothing. On the persistent path the registry transaction COMMITTED in step 3, before this
    // publish (D-S13-10): the event carries the committed canonical, and an ambiguous publish replays to the same one.
    await this.kafka.publish({
      topic: this.resolvedTopic,
      key: `${event.organization_id}:${event.connector_id}`,
      value: resolvedEvent,
      // The five-header pipeline envelope (contracts/kafka-message-headers.md): this service, this record.
      headers: {
        schema_version: '1',
        organization_id: event.organization_id,
        request_id: requestId,
        service_name: 'orqentra-resolve',
        produced_at: new Date().toISOString(),
        event_id: event.event_id,
        entity_resolution_status: status,
      },
    });

    this.logger.log(
      JSON.stringify({
        msg: 'Event resolved and published',
        event_id: event.event_id,
        organization_id: event.organization_id,
        connector_id: event.connector_id,
        entity_resolution_status: status,
        entities_count: entities.length,
        request_id: requestId,
        topic: this.resolvedTopic,
        // Present only when the persistent registry is mounted: closed codes and the canonical id, never a name.
        ...(this.persistentResolver !== null
          ? {
              entity_resolution_path: persistent !== null ? 'persistent' : subject?.status ?? 'legacy',
              entity_decision: persistent?.decision ?? null,
              canonical_id: persistent?.canonicalId ?? null,
            }
          : {}),
      }),
    );
  }

  /** The persistent registry's committed decision, in the EXISTING resolved-entity shape — no new wire field. */
  private persistentEntities(resolution: EntityRegistryResolution): {
    entities: ResolvedEntity[];
    status: EntityResolutionStatus;
  } {
    return {
      entities: [
        {
          canonical_id: resolution.canonicalId,
          type: resolution.canonicalType,
          name: resolution.canonicalName,
          role: 'affected',
          resolution_method: resolution.method,
          ...(resolution.similarity !== undefined ? { similarity: resolution.similarity } : {}),
        },
      ],
      status: resolution.status,
    };
  }

  private buildEntities(
    lookupResult: EntityLookupResult | null,
    event: ValidatedEvent,
  ): { entities: ResolvedEntity[]; status: EntityResolutionStatus } {
    if (!lookupResult) {
      // No match at any similarity level — propose a new canonical entity
      const proposedId = `ent_proposed_${uuidv4()}`;
      return {
        entities: [
          {
            canonical_id: proposedId,
            type: 'unknown',
            name: event.source_raw,
            role: 'affected',
            resolution_method: 'proposed',
          },
        ],
        status: 'new',
      };
    }

    if (lookupResult.method === 'exact') {
      return {
        entities: [
          {
            canonical_id: lookupResult.canonical_id,
            type: lookupResult.type,
            name: lookupResult.name,
            role: 'affected',
            resolution_method: 'exact',
          },
        ],
        status: 'resolved',
      };
    }

    // Fuzzy match — status depends on similarity vs thresholds
    const sim = lookupResult.similarity ?? 0;
    const status: EntityResolutionStatus =
      sim >= this.autoLinkThreshold ? 'resolved' : 'unresolved';

    return {
      entities: [
        {
          canonical_id: lookupResult.canonical_id,
          type: lookupResult.type,
          name: lookupResult.name,
          role: 'affected',
          resolution_method: 'fuzzy',
          similarity: sim,
        },
      ],
      status,
    };
  }

  /** The body schema. A failure names the FIRST offending field as a closed code — never a value. */
  private checkSchema(raw: unknown): { valid: true } | { valid: false; code: DlqFailureDetailCode } {
    if (typeof raw !== 'object' || raw === null || Array.isArray(raw)) {
      return { valid: false, code: 'body' };
    }

    const obj = raw as Record<string, unknown>;
    const missing = VALIDATED_EVENT_REQUIRED_FIELDS.find(
      (field) => obj[field] === undefined || obj[field] === null,
    );
    if (missing !== undefined) {
      // Every required field has a closed code (pinned by dlq-record.spec.ts).
      return { valid: false, code: `body.${missing}` as DlqFailureDetailCode };
    }

    if (typeof obj['arrival_lag_sec'] !== 'number') {
      return { valid: false, code: 'body.arrival_lag_sec' };
    }

    // These three form the tenant and entity cache keys; a present non-string is a body defect, not a "mismatch".
    for (const field of ['organization_id', 'source_system', 'source_raw'] as const) {
      if (typeof obj[field] !== 'string') {
        return { valid: false, code: `body.${field}` };
      }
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

    // Closed metadata only: no payload, no source_raw, no submitted value, no organization unless verified.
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

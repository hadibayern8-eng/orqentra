import { Injectable, Logger } from '@nestjs/common';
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

@Injectable()
export class ResolutionService {
  private readonly logger = new Logger(ResolutionService.name);

  private readonly resolvedTopic: string;
  private readonly autoLinkThreshold: number;
  private readonly mergeProposalThreshold: number;

  constructor(
    private readonly kafka: KafkaProducerService,
    private readonly entityRegistry: EntityRegistryService,
    private readonly routingConfig: RoutingConfigService,
  ) {
    this.resolvedTopic =
      process.env.KAFKA_RESOLVED_TOPIC ?? 'orqentra.pipeline.resolved';
    this.autoLinkThreshold = parseFloat(
      process.env.FUZZY_AUTO_LINK_THRESHOLD ?? '0.92',
    );
    this.mergeProposalThreshold = parseFloat(
      process.env.FUZZY_MERGE_PROPOSAL_THRESHOLD ?? '0.75',
    );
  }

  async resolve(raw: unknown, requestId: string): Promise<void> {
    // ── 1. Schema check ─────────────────────────────────────────────────────
    const schemaResult = this.checkSchema(raw);
    if (!schemaResult.valid) {
      this.logger.warn(
        JSON.stringify({
          msg: 'Validated event failed schema check in resolve stage — skipping',
          reason: schemaResult.reason,
          request_id: requestId,
        }),
      );
      return;
    }

    const event = raw as ValidatedEvent;

    // ── 2. Entity resolution ─────────────────────────────────────────────────
    const lookupResult = await this.entityRegistry.lookup(
      event.organization_id,
      event.source_system,
      event.source_raw,
    );

    const { entities, status } = this.buildEntities(lookupResult, event);

    // ── 3. Routing config lookup ─────────────────────────────────────────────
    const routing = await this.routingConfig.lookup(event.organization_id);

    // ── 4. Compose resolved event ────────────────────────────────────────────
    const resolvedEvent: ResolvedEvent = {
      ...event,
      entities,
      entity_resolution_status: status,
      routing_config: routing,
      resolution_time: new Date().toISOString(),
    };

    // ── 5. Publish to resolved topic (Kafka before any DB write) ─────────────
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
      }),
    );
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

  private checkSchema(raw: unknown): { valid: true } | { valid: false; reason: string } {
    if (typeof raw !== 'object' || raw === null || Array.isArray(raw)) {
      return { valid: false, reason: 'Event is not an object' };
    }

    const obj = raw as Record<string, unknown>;
    const missing = VALIDATED_EVENT_REQUIRED_FIELDS.filter(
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

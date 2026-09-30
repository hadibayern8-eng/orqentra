import 'reflect-metadata';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import Ajv from 'ajv';
import { Test, TestingModule } from '@nestjs/testing';
import type { IHeaders } from 'kafkajs';
import { ClassificationService, ResolvedKafkaRecord } from './classification.service';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { EventTypeContractService } from '../contract/event-type-contract.service';
import { RuleEngineService } from '../rules/rule-engine.service';
import { ClassificationResult } from '../rules/classification-rule.interface';
import { ResolvedEvent, RESOLVED_EVENT_REQUIRED_FIELDS } from './interfaces/resolved-event.interface';

// ── Fixtures ──────────────────────────────────────────────────────────────────

const ORG = '0c1a0000-0000-4000-8000-0000000000a1';
const ORG_2 = '0c1a0000-0000-4000-8000-0000000000a2';
const ORG_B = '0c1a0000-0000-4000-8000-0000000000b2';
const CONNECTOR = '0c1a0000-0000-4000-8000-0000000000c1';
const CONNECTOR_2 = '0c1a0000-0000-4000-8000-0000000000c2';
const EVENT = '0c1a0000-0000-4000-8000-0000000000e1';
const SOURCE_TOPIC = 'orqentra.pipeline.resolved';
const SOURCE_OFFSET = '9007199254740993'; // above Number.MAX_SAFE_INTEGER: must survive as a string

// Every DLQ record this suite sees is checked against the CONTRACT itself, through classify's own ajv.
const conformsToContract = new Ajv({ allErrors: true, strict: true, allowUnionTypes: true }).compile(
  JSON.parse(readFileSync(join(__dirname, '..', '..', '..', '..', 'contracts', 'pipeline-dlq-record.schema.json'), 'utf8')),
);

/** The five-header envelope orqentra-resolve emits, as KafkaJS delivers it (Buffers). */
function envelopeHeaders(organizationId: string, requestId: string, overrides: Record<string, unknown> = {}): IHeaders {
  const h: Record<string, unknown> = {
    schema_version: '1',
    organization_id: organizationId,
    request_id: requestId,
    service_name: 'orqentra-resolve',
    produced_at: '2026-09-30T10:00:00.000Z',
    event_id: EVENT,
    entity_resolution_status: 'resolved',
    ...overrides,
  };
  for (const [k, v] of Object.entries(h)) {
    if (v === undefined) delete h[k];
    else if (typeof v === 'string') h[k] = Buffer.from(v, 'utf8');
  }
  return h as IHeaders;
}

function kafkaRecord(value: Buffer | null, headers: IHeaders): ResolvedKafkaRecord {
  return { topic: SOURCE_TOPIC, partition: 2, offset: SOURCE_OFFSET, value, headers };
}

function buildResolvedEvent(overrides: Partial<ResolvedEvent> = {}): ResolvedEvent {
  return {
    event_id: EVENT,
    source_idempotency_key: 'a'.repeat(64),
    processing_time: '2026-06-07T10:00:00.000Z',
    arrival_lag_sec: 60,
    is_late_arrival: false,
    validation_time: '2026-06-07T10:00:00.100Z',
    resolution_time: '2026-06-07T10:00:00.200Z',
    organization_id: ORG,
    connector_id: CONNECTOR,
    event_time: '2026-06-07T09:59:00.000Z',
    source_category: 'erp',
    source_system: 'sap',
    // source_raw is a record reference / display label and deliberately DIFFERS from the event type,
    // which travels as payload._source_event_type. A fixture where the two look alike masks the bug.
    source_raw: 'Customer: Acme',
    payload: { _source_event_type: 'customer_snapshot', order_id: 'ORD-001', amount: 9500 },
    entities: [
      {
        canonical_id: 'ent_machine_003',
        type: 'equipment',
        name: 'Machine 3',
        role: 'affected',
        resolution_method: 'exact',
      },
    ],
    entity_resolution_status: 'resolved',
    routing_config: { graph_engine: 'age', kafka_topic_mode: 'bulk' },
    ...overrides,
  };
}

const WARNING_RULE: ClassificationResult = {
  rule_id: 'operational.equipment_threshold.warning',
  category: 'operational',
  subcategory: 'equipment_threshold',
  preliminary_severity: 'warning',
  ai_tags: ['maintenance_risk'],
};

const INFO_RULE: ClassificationResult = {
  rule_id: 'operational.logistics.info',
  category: 'operational',
  subcategory: 'logistics',
  preliminary_severity: 'info',
  ai_tags: [],
};

const UNCLASSIFIED_RULE: ClassificationResult = {
  rule_id: 'system.unclassified',
  category: 'system',
  subcategory: 'unclassified',
  preliminary_severity: 'info',
  ai_tags: [],
};

// ── Test suite ────────────────────────────────────────────────────────────────

describe('ClassificationService', () => {
  let service: ClassificationService;
  let publishMock: jest.Mock;
  let contractMock: jest.Mock;
  let ruleEngineMock: jest.Mock;

  /**
   * One canonical resolved record through the REAL boundary (handleRecord): the header organization is the body's
   * (a canonical, agreeing pair) unless overridden.
   */
  const classify = (event: unknown, requestId = 'req-1', headerOverrides: Record<string, unknown> = {}) => {
    const bodyOrg = (event as { organization_id?: unknown } | null)?.organization_id;
    const headerOrg = typeof bodyOrg === 'string' ? bodyOrg : ORG;
    return service.handleRecord(
      kafkaRecord(Buffer.from(JSON.stringify(event), 'utf8'), envelopeHeaders(headerOrg, requestId, headerOverrides)),
    );
  };
  type Published = Omit<KafkaPublishOptions, 'value'> & { value: Record<string, any> };
  const publishedTo = (topic: string): Published[] =>
    publishMock.mock.calls.map((c) => c[0] as Published).filter((o) => o.topic === topic);
  const dlqCalls = () => publishedTo('orqentra.dlq.pipeline');
  const classifiedCalls = () => publishedTo('orqentra.pipeline.classified');

  beforeEach(async () => {
    publishMock = jest.fn().mockResolvedValue(undefined);
    contractMock = jest.fn().mockResolvedValue(true); // default: event type declared
    ruleEngineMock = jest.fn().mockReturnValue(WARNING_RULE); // default: warning match

    const module: TestingModule = await Test.createTestingModule({
      providers: [
        ClassificationService,
        { provide: KafkaProducerService, useValue: { publish: publishMock } },
        { provide: EventTypeContractService, useValue: { isEventTypeDeclared: contractMock } },
        { provide: RuleEngineService, useValue: { evaluate: ruleEngineMock } },
      ],
    }).compile();

    service = module.get<ClassificationService>(ClassificationService);
  });

  afterEach(() => jest.clearAllMocks());

  // ── Event classification ──────────────────────────────────────────────────

  describe('event classification', () => {
    it('assigns category from the matched rule', async () => {
      ruleEngineMock.mockReturnValue({
        ...WARNING_RULE,
        category: 'security',
        subcategory: 'auth_failure',
      });

      await classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).category).toBe('security');
    });

    it('assigns subcategory from the matched rule', async () => {
      ruleEngineMock.mockReturnValue({
        ...WARNING_RULE,
        subcategory: 'equipment_threshold',
      });

      await classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).subcategory).toBe('equipment_threshold');
    });

    it('assigns preliminary_severity from the matched rule', async () => {
      ruleEngineMock.mockReturnValue({ ...WARNING_RULE, preliminary_severity: 'critical' });

      await classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).preliminary_severity).toBe('critical');
    });

    it('assigns ai_tags from the matched rule', async () => {
      ruleEngineMock.mockReturnValue({
        ...WARNING_RULE,
        ai_tags: ['maintenance_risk', 'escalation_needed'],
      });

      await classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).ai_tags).toEqual(['maintenance_risk', 'escalation_needed']);
    });

    it('records classification_rule_id in the classified event', async () => {
      ruleEngineMock.mockReturnValue({
        ...WARNING_RULE,
        rule_id: 'security.auth_failure.critical',
      });

      await classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).classification_rule_id).toBe('security.auth_failure.critical');
    });

    it('adds classification_time as a valid ISO timestamp', async () => {
      await classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const ts: string = (opts.value as any).classification_time;
      expect(new Date(ts).toISOString()).toBe(ts);
    });

    it('preserves all resolved event fields in the classified event', async () => {
      const event = buildResolvedEvent({
        organization_id: ORG_2,
        is_late_arrival: true,
        entity_resolution_status: 'new',
      });

      await classify(event, 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).organization_id).toBe(ORG_2);
      expect((opts.value as any).is_late_arrival).toBe(true);
      expect((opts.value as any).entity_resolution_status).toBe('new');
      expect((opts.value as any).resolution_time).toBe('2026-06-07T10:00:00.200Z');
    });

    it('passes source fields to the rule engine for evaluation', async () => {
      const event = buildResolvedEvent({
        source_category: 'security',
        source_system: 'wazuh',
        source_raw: 'brute_force_detected',
      });

      await classify(event, 'req-1');

      expect(ruleEngineMock).toHaveBeenCalledWith({
        source_category: 'security',
        source_system: 'wazuh',
        source_raw: 'brute_force_detected',
        payload: event.payload,
      });
    });

    it('includes preliminary_severity in Kafka headers', async () => {
      ruleEngineMock.mockReturnValue({ ...WARNING_RULE, preliminary_severity: 'high' });

      await classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.preliminary_severity).toBe('high');
    });

    it('a schema failure is REFUSED to the canonical DLQ (never skipped), before the contract check and rules', async () => {
      await classify({ not: 'a valid event' }, 'req-1');

      expect(classifiedCalls()).toHaveLength(0);
      expect(dlqCalls()).toHaveLength(1);
      expect(dlqCalls()[0].value).toMatchObject({ failure_reason: 'SCHEMA_VALIDATION_FAILED', failure_detail_code: 'body.event_id' });
      expect(contractMock).not.toHaveBeenCalled();
      expect(ruleEngineMock).not.toHaveBeenCalled();
    });
  });

  // ── Unclassified event routing ────────────────────────────────────────────

  describe('unclassified event routing', () => {
    beforeEach(() => {
      ruleEngineMock.mockReturnValue(UNCLASSIFIED_RULE);
    });

    it('assigns system category when no rule matches', async () => {
      await classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).category).toBe('system');
    });

    it('assigns unclassified subcategory when no rule matches', async () => {
      await classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).subcategory).toBe('unclassified');
    });

    it('assigns info severity when unclassified', async () => {
      await classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).preliminary_severity).toBe('info');
    });

    it('publishes unclassified (info) events to orqentra.pipeline.classified', async () => {
      await classify(
        buildResolvedEvent({ routing_config: { graph_engine: 'age', kafka_topic_mode: 'bulk' } }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.classified');
    });

    it('still publishes unclassified events — they are not dropped', async () => {
      await classify(buildResolvedEvent(), 'req-1');

      expect(publishMock).toHaveBeenCalledTimes(1);
    });

    it('records system.unclassified as the rule_id', async () => {
      await classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).classification_rule_id).toBe('system.unclassified');
    });

    it('rejects event to DLQ when event type contract is not declared', async () => {
      contractMock.mockResolvedValue(false);

      await classify(buildResolvedEvent(), 'req-1');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.dlq.pipeline');
      expect((opts.value as any).failure_reason).toBe('CONNECTOR_UNDECLARED_EVENT_TYPE');
      expect((opts.value as any).failure_detail_code).toBe('event_type_contract');
    });

    it('does not call rule engine when contract enforcement rejects', async () => {
      contractMock.mockResolvedValue(false);

      await classify(buildResolvedEvent(), 'req-1');

      expect(ruleEngineMock).not.toHaveBeenCalled();
    });
  });

  // ── Priority lane (classified_route = "priority") ────────────────────────

  describe('priority lane routing (classified_route = "priority")', () => {
    it('publishes critical events to orqentra.pipeline.classified', async () => {
      ruleEngineMock.mockReturnValue({ ...WARNING_RULE, preliminary_severity: 'critical' });

      await classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.classified');
    });

    it('publishes high events to orqentra.pipeline.classified', async () => {
      ruleEngineMock.mockReturnValue({ ...WARNING_RULE, preliminary_severity: 'high' });

      await classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.classified');
    });

    it('publishes warning events to orqentra.pipeline.classified', async () => {
      ruleEngineMock.mockReturnValue({ ...WARNING_RULE, preliminary_severity: 'warning' });

      await classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.classified');
    });

    it('sets classified_route to "priority" in the event value', async () => {
      ruleEngineMock.mockReturnValue({ ...WARNING_RULE, preliminary_severity: 'critical' });

      await classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).classified_route).toBe('priority');
    });

    it('sets classified_route header to "priority"', async () => {
      ruleEngineMock.mockReturnValue({ ...WARNING_RULE, preliminary_severity: 'warning' });

      await classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.classified_route).toBe('priority');
    });

    it('sets classified_route to "priority" for info events when org kafka_topic_mode is "priority"', async () => {
      ruleEngineMock.mockReturnValue(INFO_RULE);

      await classify(
        buildResolvedEvent({
          routing_config: { graph_engine: 'age', kafka_topic_mode: 'priority' },
        }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.classified');
    });

    it('uses org_id:connector_id as the Kafka partition key', async () => {
      await classify(
        buildResolvedEvent({ organization_id: ORG_2, connector_id: CONNECTOR_2 }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.key).toBe(`${ORG_2}:${CONNECTOR_2}`);
    });
  });

  // ── Bulk lane (classified_route = "bulk") ────────────────────────────────

  describe('bulk lane routing (classified_route = "bulk")', () => {
    it('publishes info events to orqentra.pipeline.classified', async () => {
      ruleEngineMock.mockReturnValue(INFO_RULE);

      await classify(
        buildResolvedEvent({ routing_config: { graph_engine: 'age', kafka_topic_mode: 'bulk' } }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.classified');
    });

    it('publishes resolved events to orqentra.pipeline.classified', async () => {
      ruleEngineMock.mockReturnValue({
        ...INFO_RULE,
        preliminary_severity: 'resolved',
        rule_id: 'system.recovery.resolved',
      });

      await classify(
        buildResolvedEvent({ routing_config: { graph_engine: 'age', kafka_topic_mode: 'bulk' } }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.classified');
    });

    it('sets classified_route to "bulk" in the event value', async () => {
      ruleEngineMock.mockReturnValue(INFO_RULE);

      await classify(
        buildResolvedEvent({ routing_config: { graph_engine: 'age', kafka_topic_mode: 'bulk' } }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).classified_route).toBe('bulk');
    });

    it('sets classified_route header to "bulk"', async () => {
      ruleEngineMock.mockReturnValue(INFO_RULE);

      await classify(
        buildResolvedEvent({ routing_config: { graph_engine: 'age', kafka_topic_mode: 'bulk' } }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.classified_route).toBe('bulk');
    });

    it('bulk-lane events carry all classification fields', async () => {
      ruleEngineMock.mockReturnValue({
        ...INFO_RULE,
        rule_id: 'operational.logistics.info',
        ai_tags: [],
      });

      await classify(
        buildResolvedEvent({ routing_config: { graph_engine: 'age', kafka_topic_mode: 'bulk' } }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).category).toBe('operational');
      expect((opts.value as any).subcategory).toBe('logistics');
      expect((opts.value as any).classification_rule_id).toBe('operational.logistics.info');
      expect((opts.value as any).organization_id).toBe(ORG);
    });

    it('includes schema_version and organization_id headers on bulk-lane events', async () => {
      ruleEngineMock.mockReturnValue(INFO_RULE);

      await classify(
        buildResolvedEvent({
          organization_id: ORG_2,
          routing_config: { graph_engine: 'age', kafka_topic_mode: 'bulk' },
        }),
        'req-trace-99',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.schema_version).toBe('1');
      expect(opts.headers.organization_id).toBe(ORG_2);
      expect(opts.headers.request_id).toBe('req-trace-99');
    });
  });

  // ── Source event-type carrier: payload._source_event_type, never source_raw ───

  describe('source event-type carrier', () => {
    const lastLog = (spy: jest.SpyInstance) => spy.mock.calls.map((c) => String(c[0])).join('\n');

    it('passes payload._source_event_type - NOT source_raw - to the contract check', async () => {
      await classify(buildResolvedEvent(), 'req-1');
      expect(contractMock).toHaveBeenCalledWith(CONNECTOR, ORG, 'customer_snapshot');
      expect(contractMock.mock.calls[0][2]).not.toBe('Customer: Acme');
    });

    it('changing ONLY source_raw does not change the event type the contract sees', async () => {
      await classify(buildResolvedEvent({ source_raw: 'Customer: Acme' }), 'req-1');
      await classify(buildResolvedEvent({ source_raw: 'Vendor: Globex Holdings' }), 'req-2');
      expect(contractMock.mock.calls.map((c) => c[2])).toEqual(['customer_snapshot', 'customer_snapshot']);
    });

    it('a replayed/duplicate event keeps the same event type', async () => {
      const event = buildResolvedEvent();
      await classify(event, 'req-1');
      await classify({ ...event }, 'req-1-replay');
      expect(contractMock.mock.calls[0][2]).toBe(contractMock.mock.calls[1][2]);
    });

    it('Odoo-style: a display-label source_raw and a snake_case event type', async () => {
      await classify(buildResolvedEvent({
        source_system: 'odoo', source_raw: 'Sale Order: S00042',
        payload: { _source_event_type: 'sale_order_confirmed', _source_record_model: 'sale.order' },
      }), 'req-1');
      expect(contractMock.mock.calls[0][2]).toBe('sale_order_confirmed');
    });

    it('Business-Central-style: a record-reference source_raw and a fixed event family', async () => {
      await classify(buildResolvedEvent({
        source_system: 'dynamics365_business_central',
        source_raw: 'salesOrders/6f1b8c2e-0d4a-4d4e-9a1c-2b3c4d5e6f70',
        payload: { _source_event_type: 'sales_order_upserted' },
      }), 'req-1');
      expect(contractMock.mock.calls[0][2]).toBe('sales_order_upserted');
    });

    it('preserves exact casing (no normalization before the contract check)', async () => {
      await classify(buildResolvedEvent({ payload: { _source_event_type: 'Sales_Order_Upserted' } }), 'req-1');
      expect(contractMock.mock.calls[0][2]).toBe('Sales_Order_Upserted');
    });

    it('a missing carrier passes null to the contract layer - never source_raw', async () => {
      await classify(buildResolvedEvent({ payload: { order_id: 'ORD-001' } }), 'req-1');
      expect(contractMock.mock.calls[0][2]).toBeNull();
    });

    it('a contract violation carries a closed code only: never the event type, the connector in prose, or source_raw (DLQ and log)', async () => {
      contractMock.mockResolvedValue(false);
      const warn = jest.spyOn((service as unknown as { logger: { warn: (m: string) => void } }).logger, 'warn');
      await classify(buildResolvedEvent({ source_raw: 'Customer: Acme Private Person' }), 'req-1');

      const dlq = dlqCalls()[0];
      expect(dlq.value).toMatchObject({ failure_reason: 'CONNECTOR_UNDECLARED_EVENT_TYPE', failure_detail_code: 'event_type_contract' });
      for (const text of [JSON.stringify(dlq), lastLog(warn)]) {
        expect(text).not.toContain('customer_snapshot');
        expect(text).not.toContain('Acme');
        expect(text).not.toContain('is not in the declared event types');
      }
    });

    it('a contract violation with NO carrier is the same closed record, never source_raw', async () => {
      contractMock.mockResolvedValue(false);
      await classify(buildResolvedEvent({ source_raw: 'Customer: Acme', payload: {} }), 'req-1');
      const dlq = dlqCalls()[0];
      expect(dlq.value).toMatchObject({ failure_reason: 'CONNECTOR_UNDECLARED_EVENT_TYPE', failure_detail_code: 'event_type_contract' });
      expect(JSON.stringify(dlq)).not.toContain('Acme');
    });
  });

  // ── The five-header pipeline envelope (contracts/kafka-message-headers.md) ──

  describe('five-header Kafka envelope', () => {
    const ISO_UTC_MS = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/;

    it('emits exactly the mandatory five plus this hop’s optional headers, with exact values', async () => {
      const before = Date.now();
      await classify(buildResolvedEvent(), 'req-envelope-1');
      const after = Date.now();
      const opts = publishMock.mock.calls[0][0] as { key: string; value: Record<string, unknown>; headers: Record<string, string> };
      const h = opts.headers;

      expect(Object.keys(h).sort()).toEqual(['schema_version', 'organization_id', 'request_id', 'service_name', 'produced_at', 'event_id', 'preliminary_severity', 'classified_route'].sort());
      // The Kafka ENVELOPE version "1" - never "1.0", never the UES body version "1.0.0".
      expect(h.schema_version).toBe('1');
      expect(h.schema_version).not.toBe('1.0');
      expect(h.schema_version).not.toBe('1.0.0');
      expect(h.organization_id).toBe(ORG);
      expect(h.request_id).toBe('req-envelope-1');
      expect(h.service_name).toBe('orqentra-classify'); // this service, never the previous hop's
      expect(h.produced_at).toMatch(ISO_UTC_MS);
      const produced = Date.parse(h.produced_at);
      expect(produced).toBeGreaterThanOrEqual(before); // minted for THIS publication ...
      expect(produced).toBeLessThanOrEqual(after);     // ... not copied from event, processing or source time
      expect(opts.key).toBe(`${ORG}:${CONNECTOR}`);
    });

    it('keeps the envelope out of the message body', async () => {
      await classify(buildResolvedEvent(), 'req-envelope-1');
      const value = publishMock.mock.calls[0][0].value as Record<string, unknown>;
      expect(value).not.toHaveProperty('service_name');
      expect(value).not.toHaveProperty('produced_at');
      expect(value).not.toHaveProperty('schema_version');
    });
  });

  // ── Safe refusal at the resolved-topic boundary (canonical pipeline DLQ) ──

  /** The one refusal published, checked against the canonical contract and the unverified-organization rule. */
  const expectUnverifiedRefusal = (reason: string, detailCode: string | null) => {
    expect(classifiedCalls()).toHaveLength(0);
    expect(dlqCalls()).toHaveLength(1);
    const dlq = dlqCalls()[0];
    expect(conformsToContract(dlq.value)).toBe(true);
    expect(dlq.value).toMatchObject({
      refused_by: 'orqentra-classify', failure_reason: reason, failure_detail_code: detailCode,
      source_topic: SOURCE_TOPIC, source_partition: 2, source_offset: SOURCE_OFFSET, source_key: null,
      organization_id: null, organization_verified: false,
      connector_id: null, source_event_id: null, source_idempotency_key: null,
    });
    expect(dlq.key).toBe(`${SOURCE_TOPIC}:2:${SOURCE_OFFSET}`);
    expect(dlq.headers).not.toHaveProperty('organization_id');
    expect(dlq.headers).toMatchObject({ schema_version: '1', service_name: 'orqentra-classify', failure_reason: reason });
    expect(dlq.value).not.toHaveProperty('raw_event');
    expect(dlq.value).not.toHaveProperty('failure_details');
    // No tenant-aware work, no classification.
    expect(contractMock).not.toHaveBeenCalled();
    expect(ruleEngineMock).not.toHaveBeenCalled();
    return dlq;
  };

  describe('structural refusal: value and JSON', () => {
    it('a NULL value is MESSAGE_VALUE_MISSING — never read as {}', async () => {
      await service.handleRecord(kafkaRecord(null, envelopeHeaders(ORG, 'req-1')));
      expectUnverifiedRefusal('MESSAGE_VALUE_MISSING', null);
    });

    it('malformed UTF-8 inside otherwise valid JSON is MESSAGE_NOT_JSON — never replacement characters', async () => {
      const json = Buffer.from(JSON.stringify(buildResolvedEvent({ source_raw: 'XX' })), 'utf8');
      const at = json.indexOf(Buffer.from('XX'));
      json[at] = 0xc3; json[at + 1] = 0x28; // an invalid two-byte sequence
      await service.handleRecord(kafkaRecord(json, envelopeHeaders(ORG, 'req-1')));
      const dlq = expectUnverifiedRefusal('MESSAGE_NOT_JSON', null);
      expect(JSON.stringify(dlq)).not.toContain('�');
    });

    it.each([
      ['malformed JSON', '{"event_id": "not json'],
      ['an empty value', ''],
    ])('%s is MESSAGE_NOT_JSON, and the text is never copied', async (_label, text) => {
      await service.handleRecord(kafkaRecord(Buffer.from(text, 'utf8'), envelopeHeaders(ORG, 'req-1')));
      const dlq = expectUnverifiedRefusal('MESSAGE_NOT_JSON', null);
      expect(JSON.stringify(dlq)).not.toContain('not json');
    });

    it.each([['a number', '42'], ['a string', '"x"'], ['null JSON', 'null'], ['an array', '[{"event_id":"x"}]']])(
      'a JSON body that is %s is SCHEMA_VALIDATION_FAILED / body',
      async (_label, text) => {
        await service.handleRecord(kafkaRecord(Buffer.from(text, 'utf8'), envelopeHeaders(ORG, 'req-1')));
        expectUnverifiedRefusal('SCHEMA_VALIDATION_FAILED', 'body');
      },
    );
  });

  describe('structural refusal: body schema and the approved type refinements', () => {
    it.each(RESOLVED_EVENT_REQUIRED_FIELDS.map((f) => [f]))('an absent required field %s → body.%s', async (field) => {
      const event = buildResolvedEvent() as unknown as Record<string, unknown>;
      delete event[field];
      await classify(event, 'req-1', { organization_id: ORG });
      expectUnverifiedRefusal('SCHEMA_VALIDATION_FAILED', `body.${field}`);
    });

    it('a null required field is refused like an absent one', async () => {
      await classify(buildResolvedEvent({ resolution_time: null as unknown as string }));
      expectUnverifiedRefusal('SCHEMA_VALIDATION_FAILED', 'body.resolution_time');
    });

    it('a non-number arrival_lag_sec → body.arrival_lag_sec', async () => {
      await classify(buildResolvedEvent({ arrival_lag_sec: '60' as unknown as number }));
      expectUnverifiedRefusal('SCHEMA_VALIDATION_FAILED', 'body.arrival_lag_sec');
    });

    it.each(
      (['organization_id', 'connector_id', 'event_id', 'source_raw', 'source_system', 'source_category'] as const)
        .flatMap((f) => [[f, 42], [f, { x: 1 }], [f, ['a']], [f, true]] as Array<[string, unknown]>),
    )('a non-string %s (%p) → body.%s — the organization is NOT verified by a failing body', async (field, value) => {
      await classify(buildResolvedEvent({ [field]: value } as Partial<ResolvedEvent>), 'req-1', { organization_id: ORG });
      expectUnverifiedRefusal('SCHEMA_VALIDATION_FAILED', `body.${field}`);
    });

    it.each<[string, unknown]>([
      ['a primitive routing_config', 'priority'],
      ['an array routing_config', [{ kafka_topic_mode: 'priority' }]],
      ['a missing kafka_topic_mode', { graph_engine: 'age' }],
      ['an unknown kafka_topic_mode', { graph_engine: 'age', kafka_topic_mode: 'realtime' }],
      ['a wrong-case kafka_topic_mode', { graph_engine: 'age', kafka_topic_mode: 'Priority' }],
      ['a null kafka_topic_mode', { graph_engine: 'age', kafka_topic_mode: null }],
    ])('%s → body.routing_config (the nested path is never widened)', async (_label, routing) => {
      await classify(buildResolvedEvent({ routing_config: routing as ResolvedEvent['routing_config'] }));
      expectUnverifiedRefusal('SCHEMA_VALIDATION_FAILED', 'body.routing_config');
    });

    it('payload stays OPTIONAL: an event without payload is classified', async () => {
      const event = buildResolvedEvent() as unknown as Record<string, unknown>;
      delete event.payload;
      await classify(event);
      expect(dlqCalls()).toHaveLength(0);
      expect(classifiedCalls()).toHaveLength(1);
    });

    it('a body failure DLQ record copies no payload, source_raw or submitted value', async () => {
      await classify(buildResolvedEvent({
        arrival_lag_sec: 'late' as unknown as number, source_raw: 'CANARY-RAW', payload: { note: 'CANARY-PAYLOAD' },
      }));
      const dlq = expectUnverifiedRefusal('SCHEMA_VALIDATION_FAILED', 'body.arrival_lag_sec');
      expect(JSON.stringify(dlq)).not.toContain('CANARY');
      expect(JSON.stringify(dlq)).not.toContain('late');
    });
  });

  describe('structural refusal: the five-header envelope', () => {
    it.each(['schema_version', 'organization_id', 'request_id', 'service_name', 'produced_at'])(
      'a missing %s header → ENVELOPE_HEADER_MISSING',
      async (name) => {
        await classify(buildResolvedEvent(), 'req-1', { [name]: undefined });
        expectUnverifiedRefusal('ENVELOPE_HEADER_MISSING', name);
      },
    );

    it.each<[string, Record<string, unknown>, string, string]>([
      ['schema_version "1.0"', { schema_version: '1.0' }, 'ENVELOPE_VERSION_UNSUPPORTED', 'schema_version'],
      ['schema_version "1.0.0"', { schema_version: '1.0.0' }, 'ENVELOPE_VERSION_UNSUPPORTED', 'schema_version'],
      ['schema_version "2"', { schema_version: '2' }, 'ENVELOPE_VERSION_UNSUPPORTED', 'schema_version'],
      ['an uppercase organization header', { organization_id: ORG.toUpperCase() }, 'ENVELOPE_HEADER_MALFORMED', 'organization_id'],
      ['a repeated organization header', { organization_id: [Buffer.from(ORG), Buffer.from(ORG)] }, 'ENVELOPE_HEADER_MALFORMED', 'organization_id'],
      ['an invalid request id', { request_id: 'bad id, with spaces' }, 'ENVELOPE_HEADER_MALFORMED', 'request_id'],
      ['a 129-character request id', { request_id: 'a'.repeat(129) }, 'ENVELOPE_HEADER_MALFORMED', 'request_id'],
      ['a null request id', { request_id: null }, 'ENVELOPE_HEADER_MALFORMED', 'request_id'],
      ['the wrong producer', { service_name: 'orqentra-validate' }, 'ENVELOPE_PRODUCER_UNEXPECTED', 'service_name'],
      ['a wrong-case producer', { service_name: 'Orqentra-Resolve' }, 'ENVELOPE_PRODUCER_UNEXPECTED', 'service_name'],
      ['produced_at without milliseconds', { produced_at: '2026-09-30T10:00:00Z' }, 'ENVELOPE_HEADER_MALFORMED', 'produced_at'],
      ['produced_at with an offset', { produced_at: '2026-09-30T10:00:00.000+00:00' }, 'ENVELOPE_HEADER_MALFORMED', 'produced_at'],
      ['an impossible produced_at', { produced_at: '2026-02-30T10:00:00.000Z' }, 'ENVELOPE_HEADER_MALFORMED', 'produced_at'],
    ])('%s is refused (%s)', async (_label, overrides, reason, header) => {
      await classify(buildResolvedEvent(), 'req-1', overrides);
      expectUnverifiedRefusal(reason, header);
    });

    it('a broken envelope is refused even when the body is also broken (headers first, then body)', async () => {
      await service.handleRecord(kafkaRecord(Buffer.from('{}'), envelopeHeaders(ORG, 'req-1', { service_name: 'orqentra-ingest' })));
      expectUnverifiedRefusal('ENVELOPE_PRODUCER_UNEXPECTED', 'service_name');
    });
  });

  describe('organization authority: header Org A, body Org B', () => {
    it('is ENVELOPE_ORGANIZATION_MISMATCH before ANY contract check, rule evaluation or classified publication; neither side leaks', async () => {
      const warn = jest.spyOn((service as unknown as { logger: { warn: (m: string) => void } }).logger, 'warn');
      await classify(buildResolvedEvent({ organization_id: ORG_B }), 'req-1', { organization_id: ORG });

      const dlq = expectUnverifiedRefusal('ENVELOPE_ORGANIZATION_MISMATCH', 'organization_id');
      expect(dlq.value.source_request_id).toBe('req-1');
      const logged = warn.mock.calls.map((c) => String(c[0])).join('\n');
      for (const text of [JSON.stringify(dlq), logged]) {
        expect(text).not.toContain(ORG);
        expect(text).not.toContain(ORG_B);
        expect(text).not.toContain('unknown');
      }
    });

    it('an agreeing canonical pair is classified under that organization', async () => {
      await classify(buildResolvedEvent({ organization_id: ORG_2 }), 'req-1', { organization_id: ORG_2 });
      expect(classifiedCalls()[0].headers.organization_id).toBe(ORG_2);
      expect(contractMock).toHaveBeenCalledWith(CONNECTOR, ORG_2, 'customer_snapshot');
    });
  });

  describe('request_id: forwarded verbatim, never minted for an event', () => {
    it.each(['My-Trace.ID:42', '550e8400-e29b-41d4-a716-446655440000', 'a'.repeat(128)])(
      'a canonical request id %p reaches the classified record unchanged',
      async (id) => {
        await classify(buildResolvedEvent(), id);
        expect(classifiedCalls()[0].headers.request_id).toBe(id);
      },
    );

    it('a missing request id is a refusal: the DLQ record mints its OWN id and records no source id', async () => {
      await classify(buildResolvedEvent(), 'req-1', { request_id: undefined });
      const dlq = expectUnverifiedRefusal('ENVELOPE_HEADER_MISSING', 'request_id');
      expect(dlq.value.source_request_id).toBeNull();
      expect(dlq.headers.request_id).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/);
    });

    it('a malformed request id is never copied into the DLQ record', async () => {
      await classify(buildResolvedEvent(), 'req-1', { request_id: 'bad id, x' });
      const dlq = dlqCalls()[0];
      expect(dlq.value.source_request_id).toBeNull();
      expect(JSON.stringify(dlq)).not.toContain('bad id');
    });

    it('a canonical source request id is reused by a DLQ record (tracing only)', async () => {
      await classify(buildResolvedEvent(), 'req-trace-7', { service_name: 'orqentra-ingest' });
      expect(dlqCalls()[0].headers.request_id).toBe('req-trace-7');
      expect(dlqCalls()[0].value.source_request_id).toBe('req-trace-7');
    });
  });

  describe('the EXISTING undeclared-event branch (checker stubbed to false — NOT global enforcement)', () => {
    it('refuses to the canonical DLQ with a VERIFIED organization and verified identifiers, awaited, before rules', async () => {
      contractMock.mockResolvedValue(false);
      const event = buildResolvedEvent();
      await classify(event, 'req-u1');

      expect(ruleEngineMock).not.toHaveBeenCalled();
      expect(classifiedCalls()).toHaveLength(0);
      const dlq = dlqCalls()[0];
      expect(conformsToContract(dlq.value)).toBe(true);
      expect(dlq.headers.organization_id).toBe(ORG);
      expect(dlq.value).toMatchObject({
        refused_by: 'orqentra-classify',
        failure_reason: 'CONNECTOR_UNDECLARED_EVENT_TYPE',
        failure_detail_code: 'event_type_contract',
        organization_id: ORG, organization_verified: true,
        connector_id: CONNECTOR, source_event_id: EVENT, source_idempotency_key: 'a'.repeat(64),
        source_request_id: 'req-u1', source_key: null,
      });
      expect(dlq.key).toBe(`${SOURCE_TOPIC}:2:${SOURCE_OFFSET}`);
    });

    it('non-canonical identifiers are nulled even on the verified branch', async () => {
      contractMock.mockResolvedValue(false);
      await classify(buildResolvedEvent({ event_id: 'evt-1', connector_id: 'conn-1', source_idempotency_key: 'k' }));
      const dlq = dlqCalls()[0];
      expect(dlq.value).toMatchObject({ organization_verified: true, connector_id: null, source_event_id: null, source_idempotency_key: null });
      expect(conformsToContract(dlq.value)).toBe(true);
    });
  });

  describe('TRANSIENT failures throw, are never DLQ\'d, and leave the offset to Kafka', () => {
    it('a top-level rule-engine throw propagates: no DLQ, no classified record', async () => {
      ruleEngineMock.mockImplementation(() => { throw new Error('rule engine down'); });
      await expect(classify(buildResolvedEvent())).rejects.toThrow('rule engine down');
      expect(publishMock).not.toHaveBeenCalled();
    });

    it.each<[string, ClassificationResult, 'priority' | 'bulk']>([
      ['a PRIORITY-routed record', { ...WARNING_RULE, preliminary_severity: 'critical' }, 'priority'],
      ['a BULK-routed record', INFO_RULE, 'bulk'],
    ])('a classified publish failure for %s propagates and is never DLQ\'d', async (_label, rule, route) => {
      ruleEngineMock.mockReturnValue(rule);
      publishMock.mockRejectedValueOnce(new Error('classified topic unavailable'));
      await expect(classify(buildResolvedEvent())).rejects.toThrow('classified topic unavailable');
      expect(publishMock).toHaveBeenCalledTimes(1);
      expect(publishMock.mock.calls[0][0].topic).toBe('orqentra.pipeline.classified');
      expect(publishMock.mock.calls[0][0].headers.classified_route).toBe(route);
    });

    it('a DLQ publish failure propagates (the poison is redelivered, never skipped)', async () => {
      publishMock.mockRejectedValueOnce(new Error('dlq unavailable'));
      await expect(service.handleRecord(kafkaRecord(null, envelopeHeaders(ORG, 'req-1')))).rejects.toThrow('dlq unavailable');
    });

    it('a refusal returns only AFTER its DLQ publication resolves (awaited, never fire-and-forget)', async () => {
      let release!: () => void;
      publishMock.mockImplementationOnce(() => new Promise<void>((r) => { release = r; }));
      let settled = false;
      const pending = service.handleRecord(kafkaRecord(null, envelopeHeaders(ORG, 'req-1'))).then(() => { settled = true; });
      await new Promise((r) => setImmediate(r));
      expect(publishMock).toHaveBeenCalledTimes(1);
      expect(settled).toBe(false);
      release();
      await pending;
      expect(settled).toBe(true);
    });
  });

  describe('valid-traffic fence', () => {
    it('the classified value is exactly the resolved body plus the seven classification fields', async () => {
      const event = buildResolvedEvent();
      await classify(event, 'req-v1');
      const value = classifiedCalls()[0].value as Record<string, unknown>;
      const added = ['category', 'subcategory', 'preliminary_severity', 'ai_tags', 'classification_time', 'classification_rule_id', 'classified_route'];
      expect(Object.keys(value).sort()).toEqual([...Object.keys(event), ...added].sort());
      for (const [k, v] of Object.entries(event)) expect(value[k]).toEqual(v);
      expect((value.payload as Record<string, unknown>)._source_event_type).toBe('customer_snapshot');
    });
  });
});

// ── The REAL placeholder: global event-type enforcement stays OFF ─────────────

describe('ClassificationService with the REAL EventTypeContractService (permissive placeholder)', () => {
  it('any event type — declared-looking, unknown or absent — is classified, never refused as undeclared', async () => {
    const publish = jest.fn().mockResolvedValue(undefined);
    const module = await Test.createTestingModule({
      providers: [
        ClassificationService,
        EventTypeContractService,
        RuleEngineService,
        { provide: KafkaProducerService, useValue: { publish } },
      ],
    }).compile();
    const service = module.get(ClassificationService);

    for (const payload of [{ _source_event_type: 'never_declared_anywhere' }, {}, undefined]) {
      const event = { ...buildResolvedEvent(), payload } as unknown as Record<string, unknown>;
      await service.handleRecord(kafkaRecord(Buffer.from(JSON.stringify(event)), envelopeHeaders(ORG, 'req-real')));
    }
    expect(publish.mock.calls.map((c) => c[0].topic)).toEqual([
      'orqentra.pipeline.classified', 'orqentra.pipeline.classified', 'orqentra.pipeline.classified',
    ]);
    expect(await module.get(EventTypeContractService).isEventTypeDeclared(CONNECTOR, ORG, 'x')).toBe(true);
    expect(await module.get(EventTypeContractService).isEventTypeDeclared(CONNECTOR, ORG, null)).toBe(true);
  });
});

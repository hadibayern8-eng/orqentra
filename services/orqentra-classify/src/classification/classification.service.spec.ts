import 'reflect-metadata';
import { Test, TestingModule } from '@nestjs/testing';
import { ClassificationService } from './classification.service';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { EventTypeContractService } from '../contract/event-type-contract.service';
import { RuleEngineService } from '../rules/rule-engine.service';
import { ClassificationResult } from '../rules/classification-rule.interface';
import { ResolvedEvent } from './interfaces/resolved-event.interface';

// ── Fixtures ──────────────────────────────────────────────────────────────────

function buildResolvedEvent(overrides: Partial<ResolvedEvent> = {}): ResolvedEvent {
  return {
    event_id: 'evt-00000000-0000-4000-8000-000000000001',
    source_idempotency_key: 'a'.repeat(64),
    processing_time: '2026-06-07T10:00:00.000Z',
    arrival_lag_sec: 60,
    is_late_arrival: false,
    validation_time: '2026-06-07T10:00:00.100Z',
    resolution_time: '2026-06-07T10:00:00.200Z',
    organization_id: 'org-test-001',
    connector_id: 'conn-erp-001',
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

      await service.classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).category).toBe('security');
    });

    it('assigns subcategory from the matched rule', async () => {
      ruleEngineMock.mockReturnValue({
        ...WARNING_RULE,
        subcategory: 'equipment_threshold',
      });

      await service.classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).subcategory).toBe('equipment_threshold');
    });

    it('assigns preliminary_severity from the matched rule', async () => {
      ruleEngineMock.mockReturnValue({ ...WARNING_RULE, preliminary_severity: 'critical' });

      await service.classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).preliminary_severity).toBe('critical');
    });

    it('assigns ai_tags from the matched rule', async () => {
      ruleEngineMock.mockReturnValue({
        ...WARNING_RULE,
        ai_tags: ['maintenance_risk', 'escalation_needed'],
      });

      await service.classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).ai_tags).toEqual(['maintenance_risk', 'escalation_needed']);
    });

    it('records classification_rule_id in the classified event', async () => {
      ruleEngineMock.mockReturnValue({
        ...WARNING_RULE,
        rule_id: 'security.auth_failure.critical',
      });

      await service.classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).classification_rule_id).toBe('security.auth_failure.critical');
    });

    it('adds classification_time as a valid ISO timestamp', async () => {
      await service.classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const ts: string = (opts.value as any).classification_time;
      expect(new Date(ts).toISOString()).toBe(ts);
    });

    it('preserves all resolved event fields in the classified event', async () => {
      const event = buildResolvedEvent({
        organization_id: 'org-abc',
        is_late_arrival: true,
        entity_resolution_status: 'new',
      });

      await service.classify(event, 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).organization_id).toBe('org-abc');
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

      await service.classify(event, 'req-1');

      expect(ruleEngineMock).toHaveBeenCalledWith({
        source_category: 'security',
        source_system: 'wazuh',
        source_raw: 'brute_force_detected',
        payload: event.payload,
      });
    });

    it('includes preliminary_severity in Kafka headers', async () => {
      ruleEngineMock.mockReturnValue({ ...WARNING_RULE, preliminary_severity: 'high' });

      await service.classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.preliminary_severity).toBe('high');
    });

    it('skips processing and does not publish when schema check fails', async () => {
      await service.classify({ not: 'a valid event' }, 'req-1');

      expect(publishMock).not.toHaveBeenCalled();
      expect(ruleEngineMock).not.toHaveBeenCalled();
    });
  });

  // ── Unclassified event routing ────────────────────────────────────────────

  describe('unclassified event routing', () => {
    beforeEach(() => {
      ruleEngineMock.mockReturnValue(UNCLASSIFIED_RULE);
    });

    it('assigns system category when no rule matches', async () => {
      await service.classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).category).toBe('system');
    });

    it('assigns unclassified subcategory when no rule matches', async () => {
      await service.classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).subcategory).toBe('unclassified');
    });

    it('assigns info severity when unclassified', async () => {
      await service.classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).preliminary_severity).toBe('info');
    });

    it('publishes unclassified (info) events to orqentra.pipeline.classified', async () => {
      await service.classify(
        buildResolvedEvent({ routing_config: { graph_engine: 'age', kafka_topic_mode: 'bulk' } }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.classified');
    });

    it('still publishes unclassified events — they are not dropped', async () => {
      await service.classify(buildResolvedEvent(), 'req-1');

      expect(publishMock).toHaveBeenCalledTimes(1);
    });

    it('records system.unclassified as the rule_id', async () => {
      await service.classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).classification_rule_id).toBe('system.unclassified');
    });

    it('rejects event to DLQ when event type contract is not declared', async () => {
      contractMock.mockResolvedValue(false);

      await service.classify(buildResolvedEvent(), 'req-1');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.dlq.pipeline');
      expect((opts.value as any).failure_reason).toBe('CONNECTOR_UNDECLARED_EVENT_TYPE');
    });

    it('does not call rule engine when contract enforcement rejects', async () => {
      contractMock.mockResolvedValue(false);

      await service.classify(buildResolvedEvent(), 'req-1');

      expect(ruleEngineMock).not.toHaveBeenCalled();
    });
  });

  // ── Priority lane (classified_route = "priority") ────────────────────────

  describe('priority lane routing (classified_route = "priority")', () => {
    it('publishes critical events to orqentra.pipeline.classified', async () => {
      ruleEngineMock.mockReturnValue({ ...WARNING_RULE, preliminary_severity: 'critical' });

      await service.classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.classified');
    });

    it('publishes high events to orqentra.pipeline.classified', async () => {
      ruleEngineMock.mockReturnValue({ ...WARNING_RULE, preliminary_severity: 'high' });

      await service.classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.classified');
    });

    it('publishes warning events to orqentra.pipeline.classified', async () => {
      ruleEngineMock.mockReturnValue({ ...WARNING_RULE, preliminary_severity: 'warning' });

      await service.classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.classified');
    });

    it('sets classified_route to "priority" in the event value', async () => {
      ruleEngineMock.mockReturnValue({ ...WARNING_RULE, preliminary_severity: 'critical' });

      await service.classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).classified_route).toBe('priority');
    });

    it('sets classified_route header to "priority"', async () => {
      ruleEngineMock.mockReturnValue({ ...WARNING_RULE, preliminary_severity: 'warning' });

      await service.classify(buildResolvedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.classified_route).toBe('priority');
    });

    it('sets classified_route to "priority" for info events when org kafka_topic_mode is "priority"', async () => {
      ruleEngineMock.mockReturnValue(INFO_RULE);

      await service.classify(
        buildResolvedEvent({
          routing_config: { graph_engine: 'age', kafka_topic_mode: 'priority' },
        }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.classified');
    });

    it('uses org_id:connector_id as the Kafka partition key', async () => {
      await service.classify(
        buildResolvedEvent({ organization_id: 'org-X', connector_id: 'conn-Y' }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.key).toBe('org-X:conn-Y');
    });
  });

  // ── Bulk lane (classified_route = "bulk") ────────────────────────────────

  describe('bulk lane routing (classified_route = "bulk")', () => {
    it('publishes info events to orqentra.pipeline.classified', async () => {
      ruleEngineMock.mockReturnValue(INFO_RULE);

      await service.classify(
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

      await service.classify(
        buildResolvedEvent({ routing_config: { graph_engine: 'age', kafka_topic_mode: 'bulk' } }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.classified');
    });

    it('sets classified_route to "bulk" in the event value', async () => {
      ruleEngineMock.mockReturnValue(INFO_RULE);

      await service.classify(
        buildResolvedEvent({ routing_config: { graph_engine: 'age', kafka_topic_mode: 'bulk' } }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).classified_route).toBe('bulk');
    });

    it('sets classified_route header to "bulk"', async () => {
      ruleEngineMock.mockReturnValue(INFO_RULE);

      await service.classify(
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

      await service.classify(
        buildResolvedEvent({ routing_config: { graph_engine: 'age', kafka_topic_mode: 'bulk' } }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).category).toBe('operational');
      expect((opts.value as any).subcategory).toBe('logistics');
      expect((opts.value as any).classification_rule_id).toBe('operational.logistics.info');
      expect((opts.value as any).organization_id).toBe('org-test-001');
    });

    it('includes schema_version and organization_id headers on bulk-lane events', async () => {
      ruleEngineMock.mockReturnValue(INFO_RULE);

      await service.classify(
        buildResolvedEvent({
          organization_id: 'org-bulk-test',
          routing_config: { graph_engine: 'age', kafka_topic_mode: 'bulk' },
        }),
        'req-trace-99',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.schema_version).toBe('1');
      expect(opts.headers.organization_id).toBe('org-bulk-test');
      expect(opts.headers.request_id).toBe('req-trace-99');
    });
  });

  // ── Source event-type carrier: payload._source_event_type, never source_raw ───

  describe('source event-type carrier', () => {
    const lastLog = (spy: jest.SpyInstance) => spy.mock.calls.map((c) => String(c[0])).join('\n');

    it('passes payload._source_event_type - NOT source_raw - to the contract check', async () => {
      await service.classify(buildResolvedEvent(), 'req-1');
      expect(contractMock).toHaveBeenCalledWith('conn-erp-001', 'org-test-001', 'customer_snapshot');
      expect(contractMock.mock.calls[0][2]).not.toBe('Customer: Acme');
    });

    it('changing ONLY source_raw does not change the event type the contract sees', async () => {
      await service.classify(buildResolvedEvent({ source_raw: 'Customer: Acme' }), 'req-1');
      await service.classify(buildResolvedEvent({ source_raw: 'Vendor: Globex Holdings' }), 'req-2');
      expect(contractMock.mock.calls.map((c) => c[2])).toEqual(['customer_snapshot', 'customer_snapshot']);
    });

    it('a replayed/duplicate event keeps the same event type', async () => {
      const event = buildResolvedEvent();
      await service.classify(event, 'req-1');
      await service.classify({ ...event }, 'req-1-replay');
      expect(contractMock.mock.calls[0][2]).toBe(contractMock.mock.calls[1][2]);
    });

    it('Odoo-style: a display-label source_raw and a snake_case event type', async () => {
      await service.classify(buildResolvedEvent({
        source_system: 'odoo', source_raw: 'Sale Order: S00042',
        payload: { _source_event_type: 'sale_order_confirmed', _source_record_model: 'sale.order' },
      }), 'req-1');
      expect(contractMock.mock.calls[0][2]).toBe('sale_order_confirmed');
    });

    it('Business-Central-style: a record-reference source_raw and a fixed event family', async () => {
      await service.classify(buildResolvedEvent({
        source_system: 'dynamics365_business_central',
        source_raw: 'salesOrders/6f1b8c2e-0d4a-4d4e-9a1c-2b3c4d5e6f70',
        payload: { _source_event_type: 'sales_order_upserted' },
      }), 'req-1');
      expect(contractMock.mock.calls[0][2]).toBe('sales_order_upserted');
    });

    it('preserves exact casing (no normalization before the contract check)', async () => {
      await service.classify(buildResolvedEvent({ payload: { _source_event_type: 'Sales_Order_Upserted' } }), 'req-1');
      expect(contractMock.mock.calls[0][2]).toBe('Sales_Order_Upserted');
    });

    it('a missing carrier passes null to the contract layer - never source_raw', async () => {
      await service.classify(buildResolvedEvent({ payload: { order_id: 'ORD-001' } }), 'req-1');
      expect(contractMock.mock.calls[0][2]).toBeNull();
    });

    it('a contract violation names the EVENT TYPE and never echoes source_raw (DLQ details and log)', async () => {
      contractMock.mockResolvedValue(false);
      const warn = jest.spyOn((service as unknown as { logger: { warn: (m: string) => void } }).logger, 'warn');
      await service.classify(buildResolvedEvent({ source_raw: 'Customer: Acme Private Person' }), 'req-1');

      const dlq = publishMock.mock.calls[0][0].value as { failure_details: string };
      expect(dlq.failure_details).toContain("event type 'customer_snapshot'");
      expect(dlq.failure_details).not.toContain('Acme');
      expect(lastLog(warn)).toContain('customer_snapshot');
      expect(lastLog(warn)).not.toContain('Acme');
    });

    it('a contract violation with NO carrier uses structural wording, not source_raw', async () => {
      contractMock.mockResolvedValue(false);
      await service.classify(buildResolvedEvent({ source_raw: 'Customer: Acme', payload: {} }), 'req-1');
      const dlq = publishMock.mock.calls[0][0].value as { failure_details: string };
      expect(dlq.failure_details).toContain('no source event type');
      expect(dlq.failure_details).not.toContain('Acme');
    });
  });

  // ── The five-header pipeline envelope (contracts/kafka-message-headers.md) ──

  describe('five-header Kafka envelope', () => {
    const ISO_UTC_MS = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/;

    it('emits exactly the mandatory five plus this hop’s optional headers, with exact values', async () => {
      const before = Date.now();
      await service.classify(buildResolvedEvent(), 'req-envelope-1');
      const after = Date.now();
      const opts = publishMock.mock.calls[0][0] as { key: string; value: Record<string, unknown>; headers: Record<string, string> };
      const h = opts.headers;

      expect(Object.keys(h).sort()).toEqual(['schema_version', 'organization_id', 'request_id', 'service_name', 'produced_at', 'event_id', 'preliminary_severity', 'classified_route'].sort());
      // The Kafka ENVELOPE version "1" - never "1.0", never the UES body version "1.0.0".
      expect(h.schema_version).toBe('1');
      expect(h.schema_version).not.toBe('1.0');
      expect(h.schema_version).not.toBe('1.0.0');
      expect(h.organization_id).toBe('org-test-001');
      expect(h.request_id).toBe('req-envelope-1');
      expect(h.service_name).toBe('orqentra-classify'); // this service, never the previous hop's
      expect(h.produced_at).toMatch(ISO_UTC_MS);
      const produced = Date.parse(h.produced_at);
      expect(produced).toBeGreaterThanOrEqual(before); // minted for THIS publication ...
      expect(produced).toBeLessThanOrEqual(after);     // ... not copied from event, processing or source time
      expect(opts.key).toBe('org-test-001:conn-erp-001');
    });

    it('keeps the envelope out of the message body', async () => {
      await service.classify(buildResolvedEvent(), 'req-envelope-1');
      const value = publishMock.mock.calls[0][0].value as Record<string, unknown>;
      expect(value).not.toHaveProperty('service_name');
      expect(value).not.toHaveProperty('produced_at');
      expect(value).not.toHaveProperty('schema_version');
    });
  });
});

import 'reflect-metadata';
import { Logger } from '@nestjs/common';
import { Test } from '@nestjs/testing';
import { readFileSync } from 'fs';
import { join } from 'path';
import Ajv from 'ajv';
import { ResolutionService } from './resolution.service';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { EntityRegistryService } from '../entity/entity-registry.service';
import { RoutingConfigService } from '../routing/routing-config.service';
import { GraphRoutingError } from '../routing/graph-route';
import { PERSISTENT_ENTITY_RESOLVER } from '../entity-mount/entity-mount.module';
import { EntityRegistryFailure } from '../entity-registry/registry-errors';
import { EntityRegistryResolution } from '../entity-registry/registry-result';
import { ValidatedEnvelope } from './validated-envelope';

/**
 * S13-4 — ResolutionService with the persistent registry MOUNTED: which events take which path, what is emitted, and
 * that an eligible subject's infrastructure failure never degrades to the legacy placeholder.
 */

const ORG = '5e130000-0000-4000-8000-0000000000a1';
const CONNECTOR = '5e13c000-0000-4000-8000-0000000000a1';
const SUBJECT_ENT = 'ent_5e13e000-0000-4000-8000-0000000000a1';
const SOURCE = { topic: 'orqentra.pipeline.validated', partition: 0, offset: '7' };
const envelope: ValidatedEnvelope = {
  schemaVersion: '1', organizationId: ORG, requestId: '11111111-1111-4111-8111-111111111111',
  serviceName: 'orqentra-validate', producedAt: '2026-10-07T10:00:00.000Z',
};

const body = (payload: Record<string, unknown>, overrides: Record<string, unknown> = {}) => ({
  event_id: 'evt-1', source_idempotency_key: 'k'.repeat(64), processing_time: '2026-10-07T10:00:00.000Z', arrival_lag_sec: 1,
  is_late_arrival: false, validation_time: '2026-10-07T10:00:00.100Z', organization_id: ORG, connector_id: CONNECTOR,
  event_time: '2026-10-07T09:59:00.000Z', source_category: 'erp', source_system: 'odoo', source_raw: 'Customer: Acme Trading',
  payload, ...overrides,
});
const partner = {
  _source_event_type: 'customer_upserted', _source_record_model: 'res.partner', _source_record_id: '7',
  _source_entity_type: 'party', _source_entity_name: 'Acme Trading',
};

const resolution = (overrides: Partial<EntityRegistryResolution> = {}): EntityRegistryResolution => ({
  canonicalId: SUBJECT_ENT, canonicalType: 'party', canonicalName: 'Acme Trading', status: 'unresolved', method: 'proposed',
  decision: 'created_with_proposal', proposal: 'created', reevaluation: null, supersededPendingProposal: false,
  entityTypeDrift: false, ...overrides,
});

async function setup(persistent: { resolve: jest.Mock } | null) {
  const publish = jest.fn().mockResolvedValue(undefined);
  const legacy = jest.fn().mockResolvedValue(null);
  const routing = jest.fn().mockResolvedValue({ graph_engine: 'age', kafka_topic_mode: 'bulk' });
  const app = await Test.createTestingModule({
    providers: [
      ResolutionService,
      { provide: KafkaProducerService, useValue: { publish } },
      { provide: EntityRegistryService, useValue: { lookup: legacy } },
      { provide: RoutingConfigService, useValue: { lookup: routing } },
      { provide: PERSISTENT_ENTITY_RESOLVER, useValue: persistent },
    ],
  }).compile();
  const service = app.get(ResolutionService);
  const published = () => publish.mock.calls.map((c) => c[0] as KafkaPublishOptions);
  return { service, publish, legacy, routing, published };
}

describe('ResolutionService — persistent registry mounted', () => {
  it('S12-G3: an unprovisioned / missing route stops the event BEFORE the persistent registry writes anything', async () => {
    const persistent = { resolve: jest.fn().mockResolvedValue(resolution()) };
    const s = await setup(persistent);
    s.routing.mockRejectedValueOnce(new GraphRoutingError('route_not_ready'));
    await expect(s.service.resolve(body(partner), envelope, SOURCE)).rejects.toBeInstanceOf(GraphRoutingError);
    expect(persistent.resolve).not.toHaveBeenCalled();
    expect(s.publish).not.toHaveBeenCalled();
  });

  it('an eligible subject is resolved by the persistent registry with the VERIFIED organization and connector', async () => {
    const persistent = { resolve: jest.fn().mockResolvedValue(resolution()) };
    const s = await setup(persistent);
    await s.service.resolve(body(partner), envelope, SOURCE);

    expect(persistent.resolve).toHaveBeenCalledWith({
      organizationId: ORG, connectorId: CONNECTOR, sourceSystem: 'odoo', sourceModel: 'res.partner', sourceId: '7',
      entityType: 'party', subjectName: 'Acme Trading',
    });
    expect(s.legacy).not.toHaveBeenCalled();
    const [out] = s.published();
    const value = out.value as Record<string, unknown>;
    expect(value.entities).toEqual([
      { canonical_id: SUBJECT_ENT, type: 'party', name: 'Acme Trading', role: 'affected', resolution_method: 'proposed' },
    ]);
    expect(value.entity_resolution_status).toBe('unresolved');
    expect(out.headers.entity_resolution_status).toBe('unresolved');
  });

  it('the proposal-band event carries the NEW subject canonical — the proposed merge target never appears', async () => {
    const s = await setup({ resolve: jest.fn().mockResolvedValue(resolution()) });
    await s.service.resolve(body(partner), envelope, SOURCE);
    expect(JSON.stringify(s.published()[0].value)).not.toContain('ent_5e13e000-0000-4000-8000-0000000000c1');
  });

  it('an auto-link carries the linked canonical and its similarity; an exact hit carries no similarity', async () => {
    const auto = await setup({ resolve: jest.fn().mockResolvedValue(resolution({ status: 'resolved', method: 'fuzzy', decision: 'auto_linked', similarity: 0.94 })) });
    await auto.service.resolve(body(partner), envelope, SOURCE);
    expect((auto.published()[0].value as { entities: unknown[] }).entities[0]).toMatchObject({ resolution_method: 'fuzzy', similarity: 0.94 });

    const exact = await setup({ resolve: jest.fn().mockResolvedValue(resolution({ status: 'resolved', method: 'exact', decision: 'exact_db' })) });
    await exact.service.resolve(body(partner), envelope, SOURCE);
    expect((exact.published()[0].value as { entities: Record<string, unknown>[] }).entities[0]).not.toHaveProperty('similarity');
  });

  it.each([
    ['PostgreSQL unavailable', new EntityRegistryFailure('connect')],
    ['tenant / RLS context failure', new EntityRegistryFailure('tenant_context')],
    ['a statement failure', new EntityRegistryFailure('statement')],
    ['an unexpected error', new Error('boom')],
  ])('%s THROWS: no legacy fallback, no ent_proposed id, no publish of any kind (not even a DLQ)', async (_l, error) => {
    const s = await setup({ resolve: jest.fn().mockRejectedValue(error) });
    await expect(s.service.resolve(body(partner), envelope, SOURCE)).rejects.toBe(error);
    expect(s.legacy).not.toHaveBeenCalled();
    expect(s.publish).not.toHaveBeenCalled();
  });

  it.each([
    ['an ineligible Odoo model (sale.order)', { _source_event_type: 'sale_order_created', _source_record_model: 'sale.order', _source_record_id: '12' }, {}],
    ['a Business Central event', { _source_record_model: 'salesOrders', _source_record_id: 'abc' }, { source_system: 'dynamics365_business_central' }],
    ['no carriers at all', { order_id: 'X' }, {}],
    ['invalid carriers (half pair)', { ...partner, _source_entity_name: undefined }, {}],
  ])('%s keeps the LEGACY path even when enabled; the registry is never asked', async (_l, payload, overrides) => {
    const persistent = { resolve: jest.fn() };
    const s = await setup(persistent);
    await s.service.resolve(body(JSON.parse(JSON.stringify(payload)), overrides), envelope, SOURCE);
    expect(persistent.resolve).not.toHaveBeenCalled();
    expect(s.legacy).toHaveBeenCalledTimes(1);
    const entity = (s.published()[0].value as { entities: Array<Record<string, unknown>> }).entities[0];
    expect(entity.canonical_id).toMatch(/^ent_proposed_/);
    expect(entity.type).toBe('unknown');
  });

  it('disabled (null resolver): an event WITH carriers keeps the exact legacy behaviour', async () => {
    const s = await setup(null);
    await s.service.resolve(body(partner), envelope, SOURCE);
    expect(s.legacy).toHaveBeenCalledWith(ORG, 'odoo', 'Customer: Acme Trading');
    const value = s.published()[0].value as { entities: Array<Record<string, unknown>>; entity_resolution_status: string };
    expect(value.entities[0]).toMatchObject({ type: 'unknown', name: 'Customer: Acme Trading', resolution_method: 'proposed' });
    expect(value.entity_resolution_status).toBe('new');
  });

  it('logs closed codes and the canonical id only — never the subject name, source id or payload', async () => {
    const lines: string[] = [];
    const spy = jest.spyOn(Logger.prototype, 'log').mockImplementation((m: unknown) => void lines.push(String(m)));
    try {
      const s = await setup({ resolve: jest.fn().mockResolvedValue(resolution()) });
      await s.service.resolve(body(partner), envelope, SOURCE);
    } finally {
      spy.mockRestore();
    }
    const text = lines.join('\n');
    expect(text).toContain('"entity_resolution_path":"persistent"');
    expect(text).toContain('"entity_decision":"created_with_proposal"');
    expect(text).not.toMatch(/Acme|res\.partner|"7"|customer_upserted/);
  });

  it('the persistent resolved entity satisfies the UES entities / status contract enrich validates', async () => {
    const ues = JSON.parse(readFileSync(join(__dirname, '../../../../contracts/universal-event-schema.json'), 'utf8'));
    const validate = new Ajv({ strict: false }).compile({
      type: 'object',
      properties: { entities: ues.properties.entities, entity_resolution_status: ues.properties.entity_resolution_status },
      required: ['entities', 'entity_resolution_status'],
    });
    for (const r of [resolution(), resolution({ status: 'resolved', method: 'fuzzy', decision: 'auto_linked', similarity: 0.95 })]) {
      const s = await setup({ resolve: jest.fn().mockResolvedValue(r) });
      await s.service.resolve(body(partner), envelope, SOURCE);
      const value = s.published()[0].value as { entities: Array<Record<string, unknown>>; entity_resolution_status: string };
      // enrich strips resolution_method / similarity before UES validation (enrich.service.ts assembleNormalizedEvent)
      const ue = { entities: value.entities.map(({ type, canonical_id, name, role }) => ({ type, canonical_id, name, role })), entity_resolution_status: value.entity_resolution_status };
      expect(validate(ue)).toBe(true);
    }
  });
});

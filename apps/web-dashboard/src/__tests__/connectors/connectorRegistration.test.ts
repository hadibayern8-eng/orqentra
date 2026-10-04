import { describe, it, expect } from 'vitest';
import { buildRegistrationRequest, planRegistration } from '@/connectors/connectorRegistration';
import type { ConnectorType } from '@/types/connectorType';
import {
  FORBIDDEN_REQUEST_FIELDS, businessCentralLikeType, foreignType, odooLikeType,
} from '../fixtures/connectorCatalog';

/**
 * AF-2 — the catalog → POST translation. Everything in the request comes from the ONE selected catalog entry plus the
 * user's choice among its offered values; nothing is reconstructed, defaulted or invented in the frontend.
 */

const ALLOWED_FIELDS = [
  'auth_method', 'backfill_supported', 'connector_type', 'event_type_definitions', 'incremental_sync_supported',
  'polling_interval_sec', 'rate_limit_policy', 'retry_policy', 'source_system', 'transport_mode', 'ues_mapping', 'version',
];

function build(type: ConnectorType, authMethod: string, transportMode: string, optional: string[] = []) {
  return buildRegistrationRequest(type, planRegistration(type), {
    authMethod, transportMode, optionalEventTypes: new Set(optional),
  });
}

describe('planRegistration', () => {
  it('lists the initial declaration first (always included), then the remaining declarable types, without duplicates', () => {
    const plan = planRegistration(odooLikeType());
    expect(plan.problem).toBeNull();
    expect(plan.eventTypes.map(o => [o.definition.event_type, o.inclusion])).toEqual([
      ['sale_order_cancelled', 'initial'], ['sale_order_confirmed', 'initial'], ['sale_order_created', 'initial'],
      ['customer_snapshot', 'optional'], ['product_snapshot', 'optional'], ['opportunity_lost', 'optional'],
    ]);
  });

  it('marks required types as required', () => {
    expect(planRegistration(businessCentralLikeType()).eventTypes.map(o => o.inclusion)).toEqual(['required', 'required']);
    expect(planRegistration(foreignType()).eventTypes.map(o => [o.definition.event_type, o.inclusion])).toEqual([
      ['zz_pulse_recorded', 'initial'], ['zz_alarm_raised', 'required'], ['zz_extra_observed', 'optional'],
    ]);
  });

  it('refuses an entry with no auth method, no transport, or a required type it does not describe', () => {
    expect(planRegistration({ ...odooLikeType(), auth_methods: [] }).problem).toMatch(/no authentication method/);
    expect(planRegistration({ ...odooLikeType(), transport_modes: [] }).problem).toMatch(/no transport mode/);
    expect(planRegistration({ ...odooLikeType(), required_event_types: ['undescribed_type'] }).problem)
      .toMatch(/requires an event type it does not describe/);
  });
});

describe('buildRegistrationRequest', () => {
  it('Odoo-shaped entry → every field from the entry; the initial declaration as the exact catalog objects', () => {
    const type = odooLikeType();
    const draft = build(type, 'api_key', 'polling');
    expect(draft.ok).toBe(true);
    if (!draft.ok) return;
    expect(draft.request).toEqual({
      connector_type: 'erp', source_system: 'odoo', auth_method: 'api_key', transport_mode: 'polling',
      polling_interval_sec: 300,
      event_type_definitions: type.initial_event_type_definitions,
      ues_mapping: {}, retry_policy: type.registration_defaults.retry_policy,
      rate_limit_policy: type.registration_defaults.rate_limit_policy,
      version: '17.0', backfill_supported: true, incremental_sync_supported: true,
    });
    draft.request.event_type_definitions.forEach((d, i) => expect(d).toBe(type.initial_event_type_definitions[i]));
    // Not every declarable type: the safe minimum only.
    expect(draft.request.event_type_definitions).toHaveLength(3);
  });

  it('a foreign entry is translated verbatim — nothing production-shaped leaks in', () => {
    const type = foreignType();
    const draft = build(type, 'basic', 'polling', ['zz_extra_observed']);
    expect(draft.ok && draft.request).toEqual({
      connector_type: 'industrial', source_system: 'zeta_system', auth_method: 'basic', transport_mode: 'polling',
      polling_interval_sec: 917,
      event_type_definitions: [type.initial_event_type_definitions[0], type.initial_event_type_definitions[1], type.declarable_event_types[2]],
      ues_mapping: { zz_pulse_recorded: { entity_id: 'pulse.id' } },
      retry_policy: { max_retries: 7, backoff_strategy: 'linear', dlq_topic: 'zeta.dead.letters' },
      rate_limit_policy: { max_requests_per_minute: 13, burst_ceiling: 2 },
      version: 'zz-9.1', backfill_supported: false, incremental_sync_supported: false,
    });
  });

  it('sends no polling interval for a non-polling transport', () => {
    const draft = build(foreignType(), 'mtls', 'webhook');
    expect(draft.ok && 'polling_interval_sec' in draft.request).toBe(false);
  });

  it('carries only RegisterConnectorRequest fields — never credential_ref, organization, id, enabled or catalog extras', () => {
    for (const type of [odooLikeType(), businessCentralLikeType(), foreignType()]) {
      const draft = build(type, type.auth_methods[0], 'polling');
      expect(draft.ok).toBe(true);
      if (!draft.ok) continue;
      const keys = Object.keys(draft.request);
      keys.forEach(k => expect(ALLOWED_FIELDS).toContain(k));
      FORBIDDEN_REQUEST_FIELDS.forEach(f => expect(keys).not.toContain(f));
    }
  });

  it('refuses a value the entry does not offer, instead of sending it', () => {
    expect(build(odooLikeType(), 'oauth2', 'polling')).toEqual({ ok: false, problem: 'Choose an authentication method.' });
    expect(build(odooLikeType(), 'api_key', 'webhook')).toEqual({ ok: false, problem: 'Choose a transport mode.' });
    expect(build(odooLikeType(), '', '')).toMatchObject({ ok: false });
  });

  it('refuses polling when the entry provides no interval, rather than inventing one', () => {
    expect(build({ ...odooLikeType(), default_polling_interval_sec: null }, 'api_key', 'polling'))
      .toMatchObject({ ok: false, problem: expect.stringMatching(/no polling interval/) });
  });

  it('ignores an undeclarable or free-text event type, whatever the choices contain', () => {
    const draft = build(odooLikeType(), 'api_key', 'polling', ['not_a_catalog_type', 'customer_snapshot']);
    expect(draft.ok && draft.request.event_type_definitions.map(d => d.event_type)).toEqual([
      'sale_order_cancelled', 'sale_order_confirmed', 'sale_order_created', 'customer_snapshot',
    ]);
  });

  it('Business Central-shaped entry keeps its exact required declaration and backfill false', () => {
    const type = businessCentralLikeType();
    const draft = build(type, 'oauth2', 'polling');
    expect(draft.ok && draft.request.event_type_definitions).toEqual(type.initial_event_type_definitions);
    expect(draft.ok && draft.request.backfill_supported).toBe(false);
  });

  it('an empty declaration is refused (the server needs at least one)', () => {
    const type = { ...foreignType(), initial_event_type_definitions: [], required_event_types: [] };
    expect(build(type, 'basic', 'webhook')).toEqual({ ok: false, problem: 'Select at least one event type.' });
  });
});

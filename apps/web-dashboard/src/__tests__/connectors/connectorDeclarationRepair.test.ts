import { describe, it, expect } from 'vitest';
import { mergeAdditiveDeclaration, resolveMissingEventTypes } from '@/connectors/connectorDeclarationRepair';
import { odooLikeType } from '../fixtures/connectorCatalog';

/** AF-3 — missing types resolve to the catalog's own objects or fail closed; the merge is strictly additive. */
describe('connectorDeclarationRepair', () => {
  const type = odooLikeType();

  it('resolves missing identifiers to the exact catalog definition objects', () => {
    const r = resolveMissingEventTypes(['product_snapshot', 'customer_snapshot', 'product_snapshot'], type.declarable_event_types);
    expect(r.ok).toBe(true);
    if (!r.ok) return;
    expect(r.definitions).toHaveLength(2);
    expect(r.definitions[0]).toBe(type.declarable_event_types[1]);
    expect(r.definitions[1]).toBe(type.declarable_event_types[0]);
  });

  it('fails closed on any identifier the catalog does not describe — exact, case-sensitive identity', () => {
    expect(resolveMissingEventTypes(['customer_snapshot', 'made_up_type'], type.declarable_event_types))
      .toEqual({ ok: false, unknown: ['made_up_type'] });
    expect(resolveMissingEventTypes(['Customer_Snapshot'], type.declarable_event_types)).toEqual({ ok: false, unknown: ['Customer_Snapshot'] });
    expect(resolveMissingEventTypes([' customer_snapshot'], type.declarable_event_types)).toEqual({ ok: false, unknown: [' customer_snapshot'] });
  });

  it('keeps every current declaration exactly and in order, then appends only undeclared missing definitions', () => {
    const current = [...type.initial_event_type_definitions, type.declarable_event_types[5]];
    const missing = [type.declarable_event_types[0], type.declarable_event_types[5]];
    const merged = mergeAdditiveDeclaration(current, missing);
    expect(merged.definitions).toHaveLength(5);
    current.forEach((d, i) => expect(merged.definitions[i]).toBe(d));
    expect(merged.definitions[4]).toBe(type.declarable_event_types[0]);
    expect(merged.added).toEqual(['customer_snapshot']);
  });

  it('adds nothing when everything missing is already declared, and never removes anything', () => {
    const current = [...type.initial_event_type_definitions];
    const merged = mergeAdditiveDeclaration(current, [type.initial_event_type_definitions[0]]);
    expect(merged.definitions).toEqual(current);
    expect(merged.added).toEqual([]);
    expect(mergeAdditiveDeclaration(current, []).definitions).toEqual(current);
  });
});

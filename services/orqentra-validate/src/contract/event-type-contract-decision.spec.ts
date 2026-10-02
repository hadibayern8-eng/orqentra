import {
  CONTRACT_NOT_FOUND,
  ConnectorContractLookupResult,
  contractFromRow,
  generationUnknown,
} from './connector-event-contract';
import { readSourceEventTypeCarrier, SourceEventTypeCarrier } from './source-event-type-carrier';
import {
  CONNECTOR_UNKNOWN_EVENT_TYPE,
  decideEventTypeContract,
  EVENT_TYPE_CONTRACT_DETAIL,
  EventTypeContractDecision,
  EventTypeContractInputRejected,
} from './event-type-contract-decision';
import { ConnectorContractLookupFailed } from './pg-connector-contract-lookup';

/**
 * E2 / H1c-F5 — the pure declaration decision: closed results, ordinal semantics, and PERMANENT precedence.
 */

const DECLARED = 'sale_order_created';
const declaration = (...types: string[]) =>
  types.map((t) => ({ event_type: t, default_category: 'commercial', default_subcategory: 'sales', default_severity: 'info' }));

const found = (sourceSystem = 'odoo', ...types: string[]) =>
  contractFromRow(sourceSystem, declaration(...(types.length ? types : [DECLARED, 'invoice_paid'])));
const unusableEmpty = (sourceSystem = 'odoo') => contractFromRow(sourceSystem, []);
const unusableMalformed = (sourceSystem = 'odoo') => contractFromRow(sourceSystem, [{ event_type: '' }]);
const present = (eventType: string): SourceEventTypeCarrier => ({ status: 'present', eventType });

const decide = (contract: ConnectorContractLookupResult, carrier: SourceEventTypeCarrier, eventSourceSystem = 'odoo') =>
  decideEventTypeContract({ eventSourceSystem, carrier, contract });

const refused = (detail: string, cause: string) => ({ outcome: 'refused', code: CONNECTOR_UNKNOWN_EVENT_TYPE, detail, cause });

describe('decideEventTypeContract — the closed outcomes', () => {
  it('declared event on a found, matching, usable contract → allowed', () => {
    expect(decide(found(), present(DECLARED))).toEqual({ outcome: 'allowed' });
  });

  it('undeclared event → refused / event_type_contract', () => {
    expect(decide(found(), present('purchase_order_created'))).toEqual(
      refused('event_type_contract', 'event_type_undeclared'),
    );
  });

  it.each<[string, SourceEventTypeCarrier, string]>([
    ['payload not an object', { status: 'payload_not_object' }, 'carrier_payload_not_object'],
    ['carrier missing', { status: 'missing' }, 'carrier_missing'],
    ['carrier not a string', { status: 'not_string' }, 'carrier_not_string'],
    ['carrier empty', { status: 'empty' }, 'carrier_empty'],
  ])('%s → refused / event_type_contract', (_label, carrier, cause) => {
    expect(decide(found(), carrier)).toEqual(refused('event_type_contract', cause));
  });

  it('connector NotFound under RLS → refused / connector_contract', () => {
    expect(decide(CONTRACT_NOT_FOUND, present(DECLARED))).toEqual(refused('connector_contract', 'connector_not_found'));
  });

  it('H1c-F5: no history row for the event generation → refused / connector_contract (fence_generation_unknown)', () => {
    expect(decide(generationUnknown('odoo'), present(DECLARED))).toEqual(
      refused('connector_contract', 'fence_generation_unknown'),
    );
  });

  it('H1c-F5: an unknown generation is the canonical code, never a synonym, and carries no generation', () => {
    const d = decide(generationUnknown('odoo'), present(DECLARED));
    expect(d).toMatchObject({ code: 'CONNECTOR_UNKNOWN_EVENT_TYPE' });
    expect(Object.keys(d).sort()).toEqual(['cause', 'code', 'detail', 'outcome']);
    expect(JSON.stringify(d)).not.toMatch(/[0-9]/);
  });

  it.each([
    ['empty', unusableEmpty()],
    ['malformed', unusableMalformed()],
    ['the V007 object default', contractFromRow('odoo', {})],
  ])('stored declaration %s → refused / connector_contract — never "accept all"', (_label, contract) => {
    expect(decide(contract, present(DECLARED))).toEqual(refused('connector_contract', 'declaration_unusable'));
  });

  it('source mismatch → refused / body.source_system', () => {
    expect(decide(found('odoo'), present(DECLARED), 'dynamics365_business_central')).toEqual(
      refused('body.source_system', 'source_system_mismatch'),
    );
  });

  it.each([
    ['case', 'Odoo'],
    ['trailing space', 'odoo '],
    ['leading space', ' odoo'],
    ['look-alike', '\u043edoo'], // Cyrillic small o
    ['empty', ''],
  ])('source-system equality is EXACT: %s differs → body.source_system', (_label, eventSource) => {
    expect(decide(found('odoo'), present(DECLARED), eventSource)).toEqual(
      refused('body.source_system', 'source_system_mismatch'),
    );
  });

  it('the canonical code and detail categories are pinned', () => {
    expect(CONNECTOR_UNKNOWN_EVENT_TYPE).toBe('CONNECTOR_UNKNOWN_EVENT_TYPE');
    expect(EVENT_TYPE_CONTRACT_DETAIL).toEqual({
      connectorContract: 'connector_contract',
      sourceSystem: 'body.source_system',
      eventTypeContract: 'event_type_contract',
    });
    expect(Object.isFrozen(EVENT_TYPE_CONTRACT_DETAIL)).toBe(true);
  });
});

describe('decideEventTypeContract — ordinal membership (no trim, no case folding, no normalization)', () => {
  it.each([
    ['upper case', 'SALE_ORDER_CREATED'],
    ['title case', 'Sale_order_created'],
    ['leading space', ' sale_order_created'],
    ['trailing space', 'sale_order_created '],
    ['trailing newline', 'sale_order_created\n'],
    ['Cyrillic look-alike', 's\u0430le_order_created'],
    ['zero-width joiner', 'sale_order\u200d_created'],
  ])('%s of a declared type is UNDECLARED', (_label, near) => {
    expect(decide(found(), present(near))).toEqual(refused('event_type_contract', 'event_type_undeclared'));
  });

  it('NFC and NFD spellings are distinct identifiers', () => {
    const nfc = 'caf\u00e9_created';
    expect(decide(found('odoo', nfc), present(nfc))).toEqual({ outcome: 'allowed' });
    expect(decide(found('odoo', nfc), present(nfc.normalize('NFD')))).toEqual(
      refused('event_type_contract', 'event_type_undeclared'),
    );
  });

  it('PINNED: a whitespace-only carrier is a literal that matches nothing → event_type_undeclared', () => {
    expect(decide(found(), present('   '))).toEqual(refused('event_type_contract', 'event_type_undeclared'));
    // ...and no usable declaration can ever hold it.
    expect(contractFromRow('odoo', declaration('   ')).kind).toBe('Unusable');
  });

  it('a stored identifier with surrounding whitespace matches only itself, exactly', () => {
    const contract = found('odoo', ' sale_order_created');
    expect(decide(contract, present(' sale_order_created'))).toEqual({ outcome: 'allowed' });
    expect(decide(contract, present('sale_order_created'))).toEqual(
      refused('event_type_contract', 'event_type_undeclared'),
    );
  });

  it('a Found contract with an EMPTY declared set (direct input) refuses every event — never accept-all', () => {
    const emptyFound: ConnectorContractLookupResult = {
      kind: 'Found',
      contract: { sourceSystem: 'odoo', declaredEventTypes: new Set<string>() },
    };
    for (const eventType of [DECLARED, 'anything', '   ']) {
      expect(decide(emptyFound, present(eventType))).toEqual(refused('event_type_contract', 'event_type_undeclared'));
    }
  });

  it('duplicate stored entries behave as one member', () => {
    expect(decide(found('odoo', DECLARED, DECLARED), present(DECLARED))).toEqual({ outcome: 'allowed' });
  });
});

describe('decideEventTypeContract — from event body to decision (carrier reader + core)', () => {
  const event = (payload: unknown, sourceRaw = 'sale.order,42') => ({ source_system: 'odoo', source_raw: sourceRaw, payload });
  const fromBody = (body: ReturnType<typeof event>, contract = found()) =>
    decideEventTypeContract({ eventSourceSystem: body.source_system, carrier: readSourceEventTypeCarrier(body), contract });

  it('the canonical carrier is what is judged', () => {
    expect(fromBody(event({ _source_event_type: DECLARED }))).toEqual({ outcome: 'allowed' });
  });

  it('NO source_raw FALLBACK: a declared type placed only in source_raw is refused', () => {
    expect(fromBody(event({ amount: 1 }, DECLARED))).toEqual(refused('event_type_contract', 'carrier_missing'));
    expect(fromBody(event({ _source_event_type: '' }, DECLARED))).toEqual(refused('event_type_contract', 'carrier_empty'));
  });

  it('source_raw never rescues an undeclared carrier', () => {
    expect(fromBody(event({ _source_event_type: 'purchase_order_created' }, DECLARED))).toEqual(
      refused('event_type_contract', 'event_type_undeclared'),
    );
  });
});

describe('decideEventTypeContract — PERMANENT PRECEDENCE', () => {
  // The precedence, restated independently of the implementation: connector found → source matches →
  // declaration usable → carrier readable → declared member → allowed.
  type ContractCase = { name: string; contract: ConnectorContractLookupResult };
  type CarrierCase = { name: string; carrier: SourceEventTypeCarrier };

  const contracts: ContractCase[] = [
    { name: 'NotFound', contract: CONTRACT_NOT_FOUND },
    { name: 'GenerationUnknown', contract: generationUnknown('odoo') },
    { name: 'Unusable(empty)', contract: unusableEmpty() },
    { name: 'Unusable(malformed)', contract: unusableMalformed() },
    { name: 'Found', contract: found() },
  ];
  const carriers: CarrierCase[] = [
    { name: 'payload_not_object', carrier: { status: 'payload_not_object' } },
    { name: 'missing', carrier: { status: 'missing' } },
    { name: 'not_string', carrier: { status: 'not_string' } },
    { name: 'empty', carrier: { status: 'empty' } },
    { name: 'undeclared', carrier: present('purchase_order_created') },
    { name: 'declared', carrier: present(DECLARED) },
  ];
  const sources = [
    { name: 'source-match', eventSource: 'odoo' },
    { name: 'source-mismatch', eventSource: 'dynamics365_business_central' },
  ];

  const expected = (c: ContractCase, k: CarrierCase, matches: boolean): EventTypeContractDecision => {
    if (c.contract.kind === 'NotFound') return refused('connector_contract', 'connector_not_found') as EventTypeContractDecision;
    if (!matches) return refused('body.source_system', 'source_system_mismatch') as EventTypeContractDecision;
    if (c.contract.kind === 'GenerationUnknown') return refused('connector_contract', 'fence_generation_unknown') as EventTypeContractDecision;
    if (c.contract.kind === 'Unusable') return refused('connector_contract', 'declaration_unusable') as EventTypeContractDecision;
    const causes: Record<string, string> = {
      payload_not_object: 'carrier_payload_not_object',
      missing: 'carrier_missing',
      not_string: 'carrier_not_string',
      empty: 'carrier_empty',
      undeclared: 'event_type_undeclared',
    };
    return (k.name === 'declared' ? { outcome: 'allowed' } : refused('event_type_contract', causes[k.name])) as EventTypeContractDecision;
  };

  const matrix = contracts.flatMap((c) => carriers.flatMap((k) => sources.map((s) => [c, k, s] as const)));

  it('covers the full cross product (5 contracts × 6 carriers × 2 sources)', () => {
    expect(matrix).toHaveLength(60);
  });

  it.each(matrix.map(([c, k, s]) => [`${c.name} × ${k.name} × ${s.name}`, c, k, s] as const))(
    '%s',
    (_label, c, k, s) => {
      expect(decide(c.contract, k.carrier, s.eventSource)).toEqual(expected(c, k, s.eventSource === 'odoo'));
    },
  );

  it.each([
    ['NotFound beats a source mismatch and a broken carrier', CONTRACT_NOT_FOUND, { status: 'missing' }, 'x', 'connector_contract', 'connector_not_found'],
    ['source mismatch beats an unusable declaration', unusableEmpty(), present(DECLARED), 'x', 'body.source_system', 'source_system_mismatch'],
    ['source mismatch beats an unknown generation', generationUnknown('odoo'), present(DECLARED), 'x', 'body.source_system', 'source_system_mismatch'],
    ['an unknown generation beats a broken carrier', generationUnknown('odoo'), { status: 'missing' }, 'odoo', 'connector_contract', 'fence_generation_unknown'],
    ['source mismatch beats a broken carrier', found(), { status: 'payload_not_object' }, 'x', 'body.source_system', 'source_system_mismatch'],
    ['unusable declaration beats a broken carrier', unusableMalformed(), { status: 'empty' }, 'odoo', 'connector_contract', 'declaration_unusable'],
    ['a broken carrier is judged only against a usable contract', found(), { status: 'not_string' }, 'odoo', 'event_type_contract', 'carrier_not_string'],
  ] as const)('pinned: %s', (_label, contract, carrier, source, detail, cause) => {
    expect(decide(contract, carrier as SourceEventTypeCarrier, source)).toEqual(refused(detail, cause));
  });
});

describe('decideEventTypeContract — no sensitive outputs', () => {
  const CANARY_TYPE = 'CANARY_event_type_71b2';
  const CANARY_SOURCE = 'CANARY_source_c04e';

  it('no result carries the event type, payload, source systems or declaration', () => {
    const decisions = [
      decide(found(), present(CANARY_TYPE)),
      decide(found('odoo', CANARY_TYPE), present(CANARY_TYPE)),
      decide(found(CANARY_SOURCE, CANARY_TYPE), present(CANARY_TYPE), 'odoo'),
      decide(contractFromRow(CANARY_SOURCE, [{ event_type: CANARY_TYPE }, 'x']), present(CANARY_TYPE), CANARY_SOURCE),
      decide(CONTRACT_NOT_FOUND, present(CANARY_TYPE), CANARY_SOURCE),
      decide(generationUnknown(CANARY_SOURCE), present(CANARY_TYPE), CANARY_SOURCE),
    ];
    for (const d of decisions) {
      const text = JSON.stringify(d);
      expect(text).not.toContain(CANARY_TYPE);
      expect(text).not.toContain(CANARY_SOURCE);
      expect(Object.isFrozen(d)).toBe(true);
      expect(Object.keys(d).sort()).toEqual(d.outcome === 'allowed' ? ['outcome'] : ['cause', 'code', 'detail', 'outcome']);
    }
  });
});

describe('decideEventTypeContract — infrastructure failure cannot become a decision', () => {
  const failure = new ConnectorContractLookupFailed('statement');

  it.each([
    ['a caught lookup error in place of a result', failure],
    ['an arbitrary Error', new Error('connection refused')],
    ['undefined', undefined],
    ['null', null],
    ['an unknown kind', { kind: 'Error' }],
    ['a promise of a result', Promise.resolve(CONTRACT_NOT_FOUND)],
  ])('%s → throws a fixed input error; never refused, never allowed', (_label, contract) => {
    let decision: unknown = 'not reached';
    const run = () => {
      decision = decideEventTypeContract({
        eventSourceSystem: 'odoo',
        carrier: present(DECLARED),
        contract: contract as unknown as ConnectorContractLookupResult,
      });
    };
    expect(run).toThrow(EventTypeContractInputRejected);
    expect(decision).toBe('not reached');
  });

  it('a malformed carrier input also throws rather than refusing', () => {
    expect(() =>
      decideEventTypeContract({ eventSourceSystem: 'odoo', carrier: { status: 'bogus' } as never, contract: found() }),
    ).toThrow(EventTypeContractInputRejected);
    expect(() =>
      decideEventTypeContract({ eventSourceSystem: 'odoo', carrier: failure as never, contract: found() }),
    ).toThrow(EventTypeContractInputRejected);
  });

  it('the input error has a fixed message', () => {
    expect(new EventTypeContractInputRejected().message).toBe(
      'Event-type contract decision received an input outside its closed fact types.',
    );
  });

  it('TYPE-LEVEL: the lookup result union has no error member', () => {
    // @ts-expect-error — a lookup failure is not a ConnectorContractLookupResult
    const notAResult: ConnectorContractLookupResult = { kind: 'Failed' };
    expect(notAResult).toBeDefined();
  });

  it('the decision is pure: identical facts give identical results, and inputs are not mutated', () => {
    const contract = found();
    const carrier = present(DECLARED);
    if (contract.kind !== 'Found') throw new Error('fixture');
    const snapshot = () => JSON.stringify([contract, carrier, [...contract.contract.declaredEventTypes]]);
    const before = snapshot();
    expect(decide(contract, carrier)).toEqual(decide(contract, carrier));
    expect(snapshot()).toBe(before);
  });
});

import {
  CONTRACT_NOT_FOUND,
  contractFromRow,
  DeclarationDefect,
  parseStoredDeclaration,
} from './connector-event-contract';

/**
 * E2 — the stored-declaration parser. The database value is untrusted persisted state: anything short of a
 * non-empty array of objects with non-blank string `event_type`s is UNUSABLE, and identifiers are kept verbatim.
 */

const entry = (eventType: unknown, extra: Record<string, unknown> = {}) => ({
  event_type: eventType,
  default_category: 'commercial',
  default_subcategory: 'sales',
  default_severity: 'info',
  ...extra,
});

const usableSet = (stored: unknown): ReadonlySet<string> => {
  const parsed = parseStoredDeclaration(stored);
  if (!parsed.usable) throw new Error(`expected usable, got ${parsed.defect}`);
  return parsed.declaredEventTypes;
};

describe('parseStoredDeclaration — usable declarations', () => {
  it('a valid declaration yields exactly its event types', () => {
    expect([...usableSet([entry('sale_order_created'), entry('invoice_paid')])].sort()).toEqual([
      'invoice_paid',
      'sale_order_created',
    ]);
  });

  it('an entry needs only a non-blank string event_type; other properties are not the contract', () => {
    expect([...usableSet([{ event_type: 'sale_order_created' }])]).toEqual(['sale_order_created']);
  });

  it('duplicates collapse into one membership entry', () => {
    const set = usableSet([entry('sale_order_created'), entry('sale_order_created'), entry('invoice_paid')]);
    expect(set.size).toBe(2);
    expect(set.has('sale_order_created')).toBe(true);
  });

  it('case-distinct identifiers stay distinct — nothing is case-folded', () => {
    const set = usableSet([entry('sale_order_created'), entry('Sale_Order_Created')]);
    expect(set.size).toBe(2);
    expect(set.has('SALE_ORDER_CREATED')).toBe(false);
  });

  it('Unicode near-matches stay distinct — no normalization (NFC vs NFD, look-alikes)', () => {
    const nfc = 'caf\u00e9_created';
    const nfd = 'cafe\u0301_created';
    const cyrillic = 's\u0430le_order_created'; // Cyrillic small a
    const set = usableSet([entry(nfc)]);
    expect(set.has(nfc)).toBe(true);
    expect(set.has(nfd)).toBe(false);
    expect(set.has(nfc.normalize('NFD'))).toBe(false);
    expect(usableSet([entry('sale_order_created')]).has(cyrillic)).toBe(false);
  });

  it('identifiers are preserved exactly — a non-blank identifier with surrounding whitespace is NOT trimmed', () => {
    const set = usableSet([entry(' sale_order_created ')]);
    expect(set.has(' sale_order_created ')).toBe(true);
    expect(set.has('sale_order_created')).toBe(false);
  });

  it('the returned membership is frozen state from a fresh Set, not the stored array', () => {
    const stored = [entry('sale_order_created')];
    const parsed = parseStoredDeclaration(stored);
    expect(Object.isFrozen(parsed)).toBe(true);
    stored.push(entry('late_addition'));
    expect(usableSet(stored).has('late_addition')).toBe(true);
    expect((parsed as { declaredEventTypes: ReadonlySet<string> }).declaredEventTypes.has('late_addition')).toBe(false);
  });
});

describe('parseStoredDeclaration — unusable declarations (closed defect, never accept-all)', () => {
  it.each<[string, unknown, DeclarationDefect]>([
    ['the V007 column default (an object)', {}, 'not_array'],
    ['a populated object', { event_type: 'sale_order_created' }, 'not_array'],
    ['JSON null', null, 'not_array'],
    ['undefined', undefined, 'not_array'],
    ['a string', 'sale_order_created', 'not_array'],
    ['a number', 7, 'not_array'],
    ['a boolean', true, 'not_array'],
    ['an EMPTY array — no longer "accept all"', [], 'empty'],
    ['a string entry', ['sale_order_created'], 'entry_not_object'],
    ['a null entry', [null], 'entry_not_object'],
    ['an array entry', [['sale_order_created']], 'entry_not_object'],
    ['a number entry', [3], 'entry_not_object'],
    ['a missing event_type', [{ default_category: 'commercial' }], 'event_type_missing'],
    ['a misspelled key', [{ eventType: 'sale_order_created' }], 'event_type_missing'],
    ['a null event_type', [entry(null)], 'event_type_not_string'],
    ['a numeric event_type', [entry(42)], 'event_type_not_string'],
    ['an array event_type', [entry(['sale_order_created'])], 'event_type_not_string'],
    ['an object event_type', [entry({ name: 'sale_order_created' })], 'event_type_not_string'],
    ['an empty event_type', [entry('')], 'event_type_blank'],
    ['a whitespace-only event_type', [entry('   ')], 'event_type_blank'],
    ['a tab/newline event_type', [entry('\t\n')], 'event_type_blank'],
    ['a NBSP/ideographic-space event_type', [entry('\u00a0\u3000')], 'event_type_blank'],
    ['a NEL (U+0085) event_type — .NET whitespace', [entry('\u0085')], 'event_type_blank'],
  ])('%s → Unusable(%s)', (_label, stored, defect) => {
    expect(parseStoredDeclaration(stored)).toEqual({ usable: false, defect });
  });

  it('ONE invalid entry makes the whole declaration unusable, wherever it sits', () => {
    expect(parseStoredDeclaration([entry('sale_order_created'), entry('')])).toEqual({
      usable: false,
      defect: 'event_type_blank',
    });
    expect(parseStoredDeclaration([entry('sale_order_created'), 'invoice_paid'])).toEqual({
      usable: false,
      defect: 'entry_not_object',
    });
  });

  it('a BOM (U+FEFF) is not .NET whitespace: a U+FEFF identifier is non-blank, kept, and matches nothing else', () => {
    expect(usableSet([entry('\ufeff')]).has('\ufeff')).toBe(true);
  });

  it('an inherited event_type is not an own property → event_type_missing', () => {
    const inherited = Object.create({ event_type: 'sale_order_created' }) as object;
    expect(parseStoredDeclaration([inherited])).toEqual({ usable: false, defect: 'event_type_missing' });
  });

  it('a failure never carries the stored declaration or any part of it', () => {
    const CANARY = 'CANARY_declaration_9f3c';
    for (const stored of [
      [entry(CANARY), entry('')],
      [{ [CANARY]: CANARY }],
      { event_type: CANARY },
      [entry(CANARY), CANARY],
    ]) {
      const result = parseStoredDeclaration(stored);
      expect(result.usable).toBe(false);
      expect(JSON.stringify(result)).not.toContain(CANARY);
      expect(Object.keys(result).sort()).toEqual(['defect', 'usable']);
    }
  });
});

describe('contractFromRow — the lookup result for a visible connector', () => {
  it('a usable declaration → Found with the stored source system, verbatim', () => {
    const result = contractFromRow('odoo', [entry('sale_order_created')]);
    expect(result.kind).toBe('Found');
    if (result.kind !== 'Found') return;
    expect(result.contract.sourceSystem).toBe('odoo');
    expect([...result.contract.declaredEventTypes]).toEqual(['sale_order_created']);
    expect(Object.isFrozen(result) && Object.isFrozen(result.contract)).toBe(true);
  });

  it('an unusable declaration → Unusable, keeping the source system and a closed defect only', () => {
    expect(contractFromRow('odoo', [])).toEqual({ kind: 'Unusable', sourceSystem: 'odoo', defect: 'empty' });
  });

  it('NotFound is one frozen value with no detail', () => {
    expect(CONTRACT_NOT_FOUND).toEqual({ kind: 'NotFound' });
    expect(Object.keys(CONTRACT_NOT_FOUND)).toEqual(['kind']);
    expect(Object.isFrozen(CONTRACT_NOT_FOUND)).toBe(true);
  });
});

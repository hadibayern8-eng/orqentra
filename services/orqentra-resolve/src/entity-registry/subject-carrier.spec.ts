import { ENTITY_TYPES } from './entity-vocabulary';
import { EntityRegistryFailure } from './registry-errors';
import {
  ENTITY_NAME_MAX_CODE_POINTS,
  readEntitySubject,
  SOURCE_ID_MAX_CODE_POINTS,
  SOURCE_MODEL_MAX_CODE_POINTS,
} from './subject-carrier';

/**
 * S13-3 — the ONE entity subject reader. Exact identity is (organization, connector, source model, source id); the
 * entity carriers come only from the S13-1 payload keys; nothing ever falls back to source_raw, the event id, the
 * connector or the model name.
 */

const cp = (...points: number[]) => String.fromCodePoint(...points);
const ORG = '5e130000-0000-4000-8000-0000000000a1';
const CONNECTOR = '5e13c000-0000-4000-8000-0000000000a1';

function event(payload: Record<string, unknown> | unknown, overrides: Record<string, unknown> = {}) {
  return {
    event_id: 'evt-1',
    organization_id: ORG,
    connector_id: CONNECTOR,
    source_system: 'odoo',
    source_raw: 'Customer: Acme Trading',
    source_idempotency_key: 'k',
    payload,
    ...overrides,
  };
}

const partner = (extra: Record<string, unknown> = {}) => ({
  _source_event_type: 'customer_upserted',
  _source_record_model: 'res.partner',
  _source_record_id: '7',
  _source_entity_type: 'party',
  _source_entity_name: 'Acme Trading',
  ...extra,
});

function without(object: Record<string, unknown>, key: string) {
  const copy = { ...object };
  delete copy[key];
  return copy;
}

describe('readEntitySubject — eligible subjects', () => {
  it('reads a res.partner party subject from exactly the four carriers plus the trusted binding', () => {
    expect(readEntitySubject(event(partner()), ORG)).toEqual({
      status: 'subject',
      subject: {
        organizationId: ORG,
        connectorId: CONNECTOR,
        sourceSystem: 'odoo',
        sourceModel: 'res.partner',
        sourceId: '7',
        entityType: 'party',
        subjectName: 'Acme Trading',
      },
    });
  });

  it('reads a product.template product subject', () => {
    const read = readEntitySubject(
      event(partner({ _source_record_model: 'product.template', _source_entity_type: 'product', _source_entity_name: 'Steel Bracket' })),
      ORG,
    );
    expect(read).toMatchObject({ status: 'subject', subject: { sourceModel: 'product.template', entityType: 'product' } });
  });

  it('accepts every approved vocabulary literal', () => {
    for (const type of ENTITY_TYPES) {
      expect(readEntitySubject(event(partner({ _source_entity_type: type })), ORG).status).toBe('subject');
    }
  });

  it('transports every carrier VERBATIM: no trim, no case fold, no numeric parse, no normalization', () => {
    const read = readEntitySubject(
      event(partner({ _source_record_id: ' 007 ', _source_record_model: 'Res.Partner', _source_entity_name: '  ACME  Trading ' })),
      ORG,
    );
    expect(read).toMatchObject({
      status: 'subject',
      subject: { sourceId: ' 007 ', sourceModel: 'Res.Partner', subjectName: '  ACME  Trading ' },
    });
  });

  it('never reads identity or name from source_raw, the event id or the event type', () => {
    const read = readEntitySubject(event(partner(), { source_raw: 'Vendor: Something Else', event_id: 'evt-other' }), ORG);
    expect(read).toMatchObject({ status: 'subject', subject: { subjectName: 'Acme Trading', sourceId: '7' } });
    expect(JSON.stringify(read)).not.toContain('Something Else');
    expect(JSON.stringify(read)).not.toContain('evt-other');
    expect(JSON.stringify(read)).not.toContain('customer_upserted');
  });

  it('accepts the bounds exactly, counted in code points (an astral name of 256 symbols is 512 UTF-16 units)', () => {
    const astral = cp(0x1f600).repeat(ENTITY_NAME_MAX_CODE_POINTS);
    expect(astral.length).toBe(2 * ENTITY_NAME_MAX_CODE_POINTS);
    expect(readEntitySubject(event(partner({ _source_entity_name: astral })), ORG).status).toBe('subject');
    expect(
      readEntitySubject(
        event(partner({ _source_record_model: 'm'.repeat(SOURCE_MODEL_MAX_CODE_POINTS), _source_record_id: '9'.repeat(SOURCE_ID_MAX_CODE_POINTS) })),
        ORG,
      ).status,
    ).toBe('subject');
  });

  it('does not mutate the event or its payload', () => {
    const payload = Object.freeze(partner());
    const body = Object.freeze(event(payload));
    const before = JSON.stringify(body);
    readEntitySubject(body, ORG);
    expect(JSON.stringify(body)).toBe(before);
  });
});

describe('readEntitySubject — no entity subject', () => {
  it.each([
    ['carrier pair absent (an ineligible model such as sale.order)', partner({ _source_record_model: 'sale.order' })],
  ])('%s', (_label, payload) => {
    const p = without(without(payload as Record<string, unknown>, '_source_entity_type'), '_source_entity_name');
    expect(readEntitySubject(event(p), ORG)).toEqual({ status: 'no_entity_subject' });
  });

  it.each([
    ['payload missing', undefined],
    ['payload null', null],
    ['payload array', [partner()]],
    ['payload scalar', 'res.partner'],
  ])('%s → no_entity_subject', (_label, payload) => {
    const body = event(payload);
    if (payload === undefined) delete (body as Record<string, unknown>).payload;
    expect(readEntitySubject(body, ORG)).toEqual({ status: 'no_entity_subject' });
  });

  it('inherited carriers are not carriers (own properties only)', () => {
    const payload = Object.create(partner());
    expect(readEntitySubject(event(payload), ORG)).toEqual({ status: 'no_entity_subject' });
  });
});

describe('readEntitySubject — entity_subject_invalid (fail closed, nothing invented)', () => {
  const invalid = (payload: Record<string, unknown>, overrides: Record<string, unknown> = {}) =>
    expect(readEntitySubject(event(payload, overrides), ORG)).toEqual({ status: 'entity_subject_invalid' });

  it('a half carrier pair: type without name, name without type', () => {
    invalid(without(partner(), '_source_entity_name'));
    invalid(without(partner(), '_source_entity_type'));
  });

  it.each(['customer', 'vendor', 'company', 'inventory_item', 'unknown', 'Party', ' party', 'party ', 'PRODUCT', '', 'partner'])(
    'rejects the unsupported entity type %p',
    (type) => invalid(partner({ _source_entity_type: type })),
  );

  it.each([[7], [null], [true], [['party']], [{ type: 'party' }]])('rejects a non-string type %p', (type) =>
    invalid(partner({ _source_entity_type: type })),
  );

  it.each([
    ['empty', ''],
    ['spaces', '   '],
    ['tab and newline', '\t\n'],
    ['no-break space', cp(0xa0)],
    ['ideographic space', cp(0x3000)],
    ['byte order mark', cp(0xfeff)],
  ])('rejects a blank subject name (%s) — never a fallback to source_raw', (_label, name) =>
    invalid(partner({ _source_entity_name: name })),
  );

  it.each([[42], [null], [false], [['Acme']], [{ name: 'Acme' }]])('rejects a non-string subject name %p', (name) =>
    invalid(partner({ _source_entity_name: name })),
  );

  it('rejects an oversized subject name (257 code points)', () => {
    invalid(partner({ _source_entity_name: 'a'.repeat(ENTITY_NAME_MAX_CODE_POINTS + 1) }));
  });

  it('rejects a missing, non-string, empty or oversized source model', () => {
    invalid(without(partner(), '_source_record_model'));
    invalid(partner({ _source_record_model: 7 }));
    invalid(partner({ _source_record_model: '' }));
    invalid(partner({ _source_record_model: 'm'.repeat(SOURCE_MODEL_MAX_CODE_POINTS + 1) }));
  });

  it('rejects a missing, numeric, empty or oversized source id (no numeric parse, no event-id fallback)', () => {
    invalid(without(partner(), '_source_record_id'));
    invalid(partner({ _source_record_id: 7 }));
    invalid(partner({ _source_record_id: '' }));
    invalid(partner({ _source_record_id: '9'.repeat(SOURCE_ID_MAX_CODE_POINTS + 1) }));
  });

  it('rejects carriers PostgreSQL text cannot store: U+0000 and lone surrogates', () => {
    const nul = String.fromCharCode(0);
    const lone = String.fromCharCode(0xd800);
    invalid(partner({ _source_entity_name: `Acme${nul}` }));
    invalid(partner({ _source_record_id: `7${nul}` }));
    invalid(partner({ _source_record_model: `res${nul}partner` }));
    invalid(partner({ _source_entity_name: `Acme${lone}` }));
    invalid(partner({ _source_record_id: `${String.fromCharCode(0xdc00)}7` }));
  });

  it('rejects a connector id that is not a canonical lowercase UUID (it cannot be an ingest binding)', () => {
    invalid(partner(), { connector_id: CONNECTOR.toUpperCase() });
    invalid(partner(), { connector_id: 'odoo' });
    invalid(partner(), { connector_id: 7 });
  });
});

describe('readEntitySubject — caller defects throw, never become "no subject"', () => {
  it('a non-canonical verified organization', () => {
    expect(() => readEntitySubject(event(partner()), ORG.toUpperCase())).toThrow(EntityRegistryFailure);
    expect(() => readEntitySubject(event(partner()), 'org')).toThrow(EntityRegistryFailure);
  });

  it('a body organization that differs from the verified one', () => {
    expect(() =>
      readEntitySubject(event(partner(), { organization_id: '5e130000-0000-4000-8000-0000000000b2' }), ORG),
    ).toThrow(EntityRegistryFailure);
  });
});

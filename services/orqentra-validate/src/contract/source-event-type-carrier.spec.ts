import { readSourceEventTypeCarrier, SOURCE_EVENT_TYPE_KEY } from './source-event-type-carrier';

/**
 * E2 — the one strict reader of `payload._source_event_type`. Verbatim, no fallback, closed statuses.
 */

const body = (payload: unknown, extra: Record<string, unknown> = {}) => ({
  organization_id: 'f0e10000-0000-4000-8000-0000000000a1',
  connector_id: 'f0e1c000-0000-4000-8000-0000000000a1',
  source_system: 'odoo',
  source_raw: 'sale.order,42',
  payload,
  ...extra,
});

describe('readSourceEventTypeCarrier', () => {
  it('pins the canonical carrier key', () => {
    expect(SOURCE_EVENT_TYPE_KEY).toBe('_source_event_type');
  });

  it('a declared canonical string is returned verbatim', () => {
    expect(readSourceEventTypeCarrier(body({ _source_event_type: 'sale_order_created', amount: 1 }))).toEqual({
      status: 'present',
      eventType: 'sale_order_created',
    });
  });

  it.each([
    ['surrounding whitespace', ' sale_order_created '],
    ['upper case', 'SALE_ORDER_CREATED'],
    ['NFD form', 'cafe\u0301_created'],
  ])('is never normalized: %s is returned exactly', (_label, value) => {
    expect(readSourceEventTypeCarrier(body({ _source_event_type: value }))).toEqual({
      status: 'present',
      eventType: value,
    });
  });

  it('PINNED: a whitespace-only string is a present, non-empty literal — NOT trimmed, NOT "empty"', () => {
    // It can never be a declared member: a declaration holding a blank identifier is itself unusable.
    expect(readSourceEventTypeCarrier(body({ _source_event_type: '   ' }))).toEqual({
      status: 'present',
      eventType: '   ',
    });
  });

  it('missing key → missing', () => {
    expect(readSourceEventTypeCarrier(body({ amount: 1 }))).toEqual({ status: 'missing' });
  });

  it('an inherited key is not an own property → missing', () => {
    const payload = Object.create({ _source_event_type: 'sale_order_created' }) as object;
    expect(readSourceEventTypeCarrier(body(payload))).toEqual({ status: 'missing' });
  });

  it('empty string → empty', () => {
    expect(readSourceEventTypeCarrier(body({ _source_event_type: '' }))).toEqual({ status: 'empty' });
  });

  it.each([
    ['null', null],
    ['a number', 42],
    ['a boolean', true],
    ['an array', ['sale_order_created']],
    ['an object', { type: 'sale_order_created' }],
    ['undefined (present key)', undefined],
  ])('a present non-string (%s) → not_string', (_label, value) => {
    expect(readSourceEventTypeCarrier(body({ _source_event_type: value }))).toEqual({ status: 'not_string' });
  });

  it.each([
    ['null payload', null],
    ['array payload', [{ _source_event_type: 'sale_order_created' }]],
    ['string payload', 'sale_order_created'],
    ['number payload', 1],
  ])('a non-object payload (%s) → payload_not_object', (_label, payload) => {
    expect(readSourceEventTypeCarrier(body(payload))).toEqual({ status: 'payload_not_object' });
  });

  it.each([
    ['no payload key', { source_system: 'odoo' }],
    ['a null body', null],
    ['an array body', [{ payload: { _source_event_type: 'sale_order_created' } }]],
    ['a string body', 'sale_order_created'],
  ])('a body without an object payload (%s) → payload_not_object', (_label, event) => {
    expect(readSourceEventTypeCarrier(event)).toEqual({ status: 'payload_not_object' });
  });

  describe('NO FALLBACK — only payload._source_event_type is ever read', () => {
    it('a declared-looking value in source_raw alone is ignored → missing', () => {
      expect(readSourceEventTypeCarrier(body({ amount: 1 }, { source_raw: 'sale_order_created' }))).toEqual({
        status: 'missing',
      });
    });

    it.each([
      ['a body-level event_type', { event_type: 'sale_order_created' }],
      ['a body-level _source_event_type', { _source_event_type: 'sale_order_created' }],
      ['an event name', { event_name: 'sale_order_created' }],
      ['headers', { headers: { _source_event_type: 'sale_order_created' } }],
    ])('%s is ignored → missing', (_label, extra) => {
      expect(readSourceEventTypeCarrier(body({ amount: 1 }, extra))).toEqual({ status: 'missing' });
    });

    it.each([
      ['payload.event_type', { event_type: 'sale_order_created' }],
      ['payload.type', { type: 'sale_order_created' }],
      ['payload.display_name', { display_name: 'sale_order_created' }],
      ['payload.source_event_type (no underscore)', { source_event_type: 'sale_order_created' }],
    ])('another payload field (%s) is ignored → missing', (_label, payload) => {
      expect(readSourceEventTypeCarrier(body(payload))).toEqual({ status: 'missing' });
    });

    it('source_raw never overrides a present carrier, and is never consulted for an empty one', () => {
      expect(readSourceEventTypeCarrier(body({ _source_event_type: 'invoice_paid' }, { source_raw: 'x' }))).toEqual({
        status: 'present',
        eventType: 'invoice_paid',
      });
      expect(
        readSourceEventTypeCarrier(body({ _source_event_type: '' }, { source_raw: 'sale_order_created' })),
      ).toEqual({ status: 'empty' });
    });
  });

  it('every non-present status is a frozen closed value with no other field', () => {
    for (const event of [body(null), body({}), body({ _source_event_type: 1 }), body({ _source_event_type: '' })]) {
      const carrier = readSourceEventTypeCarrier(event);
      expect(Object.keys(carrier)).toEqual(['status']);
      expect(Object.isFrozen(carrier)).toBe(true);
    }
  });
});

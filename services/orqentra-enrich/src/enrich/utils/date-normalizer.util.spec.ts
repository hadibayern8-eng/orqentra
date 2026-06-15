import { normalizeEventTime } from './date-normalizer.util';

const FIXED_FALLBACK = '2026-06-01T00:00:00.000Z';

/** Returns true when the string is a valid RFC 3339 / ISO 8601 UTC date-time. */
function isRfc3339(s: string): boolean {
  return /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/.test(s) ||
         /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:\d{2})$/.test(s);
}

describe('normalizeEventTime', () => {

  // ── Odoo space-separated format ────────────────────────────────────────────

  it('"2026-01-15 10:00:00" becomes valid UTC date-time', () => {
    const r = normalizeEventTime('2026-01-15 10:00:00', { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(false);
    expect(r.parserUsed).toBe('yyyy-MM-dd_HH:mm:ss');
    expect(r.normalizedValue).toBe('2026-01-15T10:00:00.000Z');
    expect(isRfc3339(r.normalizedValue)).toBe(true);
  });

  it('"2026-01-15 10:00" (no seconds) becomes valid UTC date-time', () => {
    const r = normalizeEventTime('2026-01-15 10:00', { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(false);
    expect(r.normalizedValue).toBe('2026-01-15T10:00:00.000Z');
  });

  it('"2026-01-15" (date only) becomes midnight UTC', () => {
    const r = normalizeEventTime('2026-01-15', { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(false);
    expect(r.parserUsed).toBe('yyyy-MM-dd');
    expect(r.normalizedValue).toBe('2026-01-15T00:00:00.000Z');
    expect(isRfc3339(r.normalizedValue)).toBe(true);
  });

  // ── ISO 8601 with timezone ─────────────────────────────────────────────────

  it('ISO date-time with Z passes through as UTC', () => {
    const r = normalizeEventTime('2026-01-15T10:00:00.000Z', { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(false);
    expect(r.parserUsed).toBe('iso8601_with_timezone');
    expect(r.normalizedValue).toBe('2026-01-15T10:00:00.000Z');
  });

  it('ISO date-time with +02:00 converts correctly to UTC', () => {
    // 12:00+02:00 → 10:00 UTC
    const r = normalizeEventTime('2026-01-15T12:00:00+02:00', { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(false);
    expect(r.parserUsed).toBe('iso8601_with_timezone');
    expect(r.normalizedValue).toBe('2026-01-15T10:00:00.000Z');
    expect(isRfc3339(r.normalizedValue)).toBe(true);
  });

  it('ISO date-time with -05:00 converts correctly to UTC', () => {
    // 08:00-05:00 → 13:00 UTC
    const r = normalizeEventTime('2026-01-15T08:00:00-05:00', { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(false);
    expect(r.normalizedValue).toBe('2026-01-15T13:00:00.000Z');
  });

  it('ISO date-time T-separator without timezone assumed UTC', () => {
    const r = normalizeEventTime('2026-01-15T10:00:00', { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(false);
    expect(r.parserUsed).toBe('iso8601_no_timezone');
    expect(r.normalizedValue).toBe('2026-01-15T10:00:00.000Z');
    expect(isRfc3339(r.normalizedValue)).toBe(true);
  });

  // ── null / false / missing ─────────────────────────────────────────────────

  it('null falls back safely', () => {
    const r = normalizeEventTime(null, { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(true);
    expect(r.normalizedValue).toBe(FIXED_FALLBACK);
  });

  it('false falls back safely', () => {
    const r = normalizeEventTime(false, { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(true);
    expect(r.normalizedValue).toBe(FIXED_FALLBACK);
  });

  it('"false" string falls back safely', () => {
    const r = normalizeEventTime('false', { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(true);
    expect(r.normalizedValue).toBe(FIXED_FALLBACK);
  });

  it('empty string falls back safely', () => {
    const r = normalizeEventTime('', { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(true);
    expect(r.normalizedValue).toBe(FIXED_FALLBACK);
  });

  it('undefined falls back safely', () => {
    const r = normalizeEventTime(undefined, { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(true);
    expect(r.normalizedValue).toBe(FIXED_FALLBACK);
  });

  it('invalid date string falls back to processing_time', () => {
    const r = normalizeEventTime('not-a-date', { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(true);
    expect(r.normalizedValue).toBe(FIXED_FALLBACK);
    expect(r.originalValue).toBe('not-a-date');
  });

  // ── Slash formats (locale-dependent) ──────────────────────────────────────

  it('DD/MM/YYYY parses only when dateFormat=DMY', () => {
    const r = normalizeEventTime('15/01/2026', {
      fallback: FIXED_FALLBACK, dateFormat: 'DMY',
    });
    expect(r.fallbackUsed).toBe(false);
    expect(r.parserUsed).toBe('dd/MM/yyyy');
    expect(r.normalizedValue).toBe('2026-01-15T00:00:00.000Z');
  });

  it('MM/DD/YYYY parses only when dateFormat=MDY', () => {
    const r = normalizeEventTime('01/15/2026', {
      fallback: FIXED_FALLBACK, dateFormat: 'MDY',
    });
    expect(r.fallbackUsed).toBe(false);
    expect(r.parserUsed).toBe('MM/dd/yyyy');
    expect(r.normalizedValue).toBe('2026-01-15T00:00:00.000Z');
  });

  it('ambiguous slash date 01/02/2026 falls back when no locale hint', () => {
    const r = normalizeEventTime('01/02/2026', { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(true); // ambiguous without locale hint must fallback
    expect(r.normalizedValue).toBe(FIXED_FALLBACK);
  });

  it('unambiguous DD/MM/YYYY (day > 12) parses without hint', () => {
    // 15 > 12 → unambiguously day-first
    const r = normalizeEventTime('15/01/2026', { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(false);
    expect(r.normalizedValue).toBe('2026-01-15T00:00:00.000Z');
  });

  // ── DD-MM-YYYY dash format ─────────────────────────────────────────────────

  it('DD-MM-YYYY parses correctly', () => {
    const r = normalizeEventTime('15-01-2026', { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(false);
    expect(r.parserUsed).toBe('dd-MM-yyyy');
    expect(r.normalizedValue).toBe('2026-01-15T00:00:00.000Z');
  });

  // ── Original value preservation ───────────────────────────────────────────

  it('always preserves original value in diagnostics', () => {
    const r = normalizeEventTime('2026-01-15 10:00:00', { fallback: FIXED_FALLBACK });
    expect(r.originalValue).toBe('2026-01-15 10:00:00');
  });

  it('preserves original value even on fallback', () => {
    const r = normalizeEventTime('garbage', { fallback: FIXED_FALLBACK });
    expect(r.originalValue).toBe('garbage');
    expect(r.fallbackUsed).toBe(true);
  });

  // ── All known Odoo formats produce RFC 3339 output ────────────────────────

  it.each([
    ['2026-01-15 10:00:00'],
    ['2026-01-15 10:00'],
    ['2026-01-15'],
    ['2026-01-15T10:00:00'],
    ['2026-01-15T10:00:00Z'],
    ['2026-01-15T10:00:00.000Z'],
    ['2026-01-15T10:00:00+02:00'],
  ])('"%s" produces valid RFC 3339 output', (raw) => {
    const r = normalizeEventTime(raw, { fallback: FIXED_FALLBACK });
    expect(r.fallbackUsed).toBe(false);
    expect(isRfc3339(r.normalizedValue)).toBe(true); // `${raw}` must produce RFC 3339
  });

  // ── No secrets in diagnostics ─────────────────────────────────────────────

  it('result does not include any property resembling api_key or password', () => {
    const r = normalizeEventTime('2026-01-15 10:00:00', { fallback: FIXED_FALLBACK });
    const keys = Object.keys(r);
    expect(keys).not.toContain('api_key');
    expect(keys).not.toContain('password');
    expect(keys).not.toContain('secret');
    expect(keys).not.toContain('credential');
  });
});

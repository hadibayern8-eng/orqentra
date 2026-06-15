import { normalizeToClickHouseDateTime } from './timestamp.utils';

describe('normalizeToClickHouseDateTime', () => {
  // ── ISO 8601 formats ─────────────────────────────────────────────────────

  it('converts ISO string with Z suffix', () => {
    expect(normalizeToClickHouseDateTime('2026-06-12T07:18:49.002Z'))
      .toBe('2026-06-12 07:18:49.002');
  });

  it('converts ISO string with +00:00 offset (Odoo sync failing case)', () => {
    expect(normalizeToClickHouseDateTime('2026-06-12T07:18:49.002+00:00'))
      .toBe('2026-06-12 07:18:49.002');
  });

  it('converts ISO string with non-UTC offset to UTC', () => {
    // +02:00 → 09:18 local = 07:18 UTC
    expect(normalizeToClickHouseDateTime('2026-06-12T09:18:49.002+02:00'))
      .toBe('2026-06-12 07:18:49.002');
  });

  it('converts ISO string with negative offset to UTC', () => {
    // -05:00 → 02:18 local = 07:18 UTC
    expect(normalizeToClickHouseDateTime('2026-06-12T02:18:49.002-05:00'))
      .toBe('2026-06-12 07:18:49.002');
  });

  // ── Space-separated with offset (intermediate pipeline format) ───────────

  it('converts space-separated string with +00:00 offset', () => {
    expect(normalizeToClickHouseDateTime('2026-06-12 07:18:49.002+00:00'))
      .toBe('2026-06-12 07:18:49.002');
  });

  it('converts space-separated string with non-UTC offset to UTC', () => {
    expect(normalizeToClickHouseDateTime('2026-06-12 09:18:49.002+02:00'))
      .toBe('2026-06-12 07:18:49.002');
  });

  // ── Already-correct ClickHouse format — pass through ────────────────────

  it('passes through already-correct ClickHouse format with milliseconds', () => {
    expect(normalizeToClickHouseDateTime('2026-06-12 07:18:49.002'))
      .toBe('2026-06-12 07:18:49.002');
  });

  it('adds .000 when milliseconds are absent in ClickHouse-format string', () => {
    expect(normalizeToClickHouseDateTime('2026-06-12 07:18:49'))
      .toBe('2026-06-12 07:18:49.000');
  });

  it('pads single-digit fractional seconds to 3 places', () => {
    expect(normalizeToClickHouseDateTime('2026-06-12 07:18:49.1'))
      .toBe('2026-06-12 07:18:49.100');
  });

  it('truncates sub-millisecond precision to 3 places', () => {
    expect(normalizeToClickHouseDateTime('2026-06-12 07:18:49.002456'))
      .toBe('2026-06-12 07:18:49.002');
  });

  // ── Date objects ─────────────────────────────────────────────────────────

  it('accepts a Date object and formats as UTC', () => {
    const d = new Date('2026-06-12T07:18:49.002Z');
    expect(normalizeToClickHouseDateTime(d)).toBe('2026-06-12 07:18:49.002');
  });

  it('correctly formats midnight UTC from a Date object', () => {
    const d = new Date('2026-01-01T00:00:00.000Z');
    expect(normalizeToClickHouseDateTime(d)).toBe('2026-01-01 00:00:00.000');
  });

  it('pads single-digit month, day, and time components', () => {
    const d = new Date('2026-01-05T03:04:05.006Z');
    expect(normalizeToClickHouseDateTime(d)).toBe('2026-01-05 03:04:05.006');
  });

  // ── Error handling ────────────────────────────────────────────────────────

  it('throws for an unparseable string', () => {
    expect(() => normalizeToClickHouseDateTime('not-a-date')).toThrow(
      'Cannot parse timestamp for ClickHouse: "not-a-date"',
    );
  });

  it('throws for an empty string', () => {
    expect(() => normalizeToClickHouseDateTime('')).toThrow();
  });
});

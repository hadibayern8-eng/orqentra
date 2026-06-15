/**
 * Normalizes any timestamp representation to the format ClickHouse DateTime64(3) expects:
 *   'YYYY-MM-DD HH:mm:ss.SSS'  (space separator, no timezone suffix, 3 decimal places)
 *
 * Accepted inputs:
 *   Date objects
 *   ISO 8601 with Z:             '2026-06-12T07:18:49.002Z'
 *   ISO 8601 with UTC offset:    '2026-06-12T07:18:49.002+00:00'
 *   ISO 8601 with any offset:    '2026-06-12T09:18:49.002+02:00'
 *   Space-separated with offset: '2026-06-12 07:18:49.002+00:00'
 *   Already-correct ClickHouse:  '2026-06-12 07:18:49.002'
 */
export function normalizeToClickHouseDateTime(value: string | Date): string {
  if (value instanceof Date) {
    return formatUtcAsClickHouseDateTime(value);
  }

  const s = value.trim();

  // Already in the correct ClickHouse format: space-separated, no timezone suffix.
  // Regex matches: YYYY-MM-DD HH:mm:ss[.fractional]  — nothing after the seconds/ms.
  if (/^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}(\.\d{1,9})?$/.test(s)) {
    return padMilliseconds(s);
  }

  // Normalize space separator → T so Date can parse it reliably,
  // preserving any timezone offset that follows.
  const iso = /^\d{4}-\d{2}-\d{2} /.test(s) ? s.replace(' ', 'T') : s;

  const d = new Date(iso);
  if (isNaN(d.getTime())) {
    throw new Error(`Cannot parse timestamp for ClickHouse: "${value}"`);
  }

  return formatUtcAsClickHouseDateTime(d);
}

function formatUtcAsClickHouseDateTime(d: Date): string {
  const p2 = (n: number) => String(n).padStart(2, '0');
  const p3 = (n: number) => String(n).padStart(3, '0');
  return (
    `${d.getUTCFullYear()}-${p2(d.getUTCMonth() + 1)}-${p2(d.getUTCDate())} ` +
    `${p2(d.getUTCHours())}:${p2(d.getUTCMinutes())}:${p2(d.getUTCSeconds())}.${p3(d.getUTCMilliseconds())}`
  );
}

/** Ensures exactly 3 decimal places. '07:18:49' → '07:18:49.000'; '07:18:49.1' → '07:18:49.100'. */
function padMilliseconds(s: string): string {
  const dot = s.indexOf('.');
  if (dot === -1) return s + '.000';
  const frac = s.slice(dot + 1);
  return s.slice(0, dot + 1) + frac.padEnd(3, '0').slice(0, 3);
}

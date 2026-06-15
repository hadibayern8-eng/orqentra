/**
 * Reusable date/time normalization utility for ERP connector events.
 *
 * SaaS-safe: never throws — always returns a usable timestamp.
 * Different customers use different Odoo versions, hosting types, timezones,
 * and locale/date-format settings. This utility handles all known formats and
 * falls back gracefully when the value is unrecognisable.
 *
 * Timezone rules:
 * 1. Explicit offset (Z, +HH:mm) → respect it, convert to UTC.
 * 2. No offset → use connectorTimezone hint or UTC.
 * 3. NormalizedValue is always UTC ISO 8601 ("2026-01-15T10:00:00.000Z").
 * 4. OriginalValue is preserved in diagnostics; never log secrets.
 */

export interface DateNormalizationResult {
  originalValue: string;
  normalizedValue: string;
  assumedTimezone: string;
  parserUsed: string;
  fallbackUsed: boolean;
}

export interface DateNormalizerOptions {
  /** Fallback ISO string used when raw is invalid/missing. Defaults to Date.now(). */
  fallback?: string;
  /** Connector timezone hint (IANA). Only used when raw has no explicit offset. */
  connectorTimezone?: string;
  /** Locale hint: "DMY" (default) or "MDY" (US month-day-year). */
  dateFormat?: string;
}

// ── Patterns ─────────────────────────────────────────────────────────────────

/** Strict RFC 3339 / ISO 8601 — has T separator AND explicit timezone (Z or ±HH:mm). */
const ISO8601_WITH_TZ =
  /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:\d{2})$/;

/** ISO 8601 T-separator, NO timezone (e.g., custom Odoo module output). */
const ISO8601_NO_TZ = /^(\d{4}-\d{2}-\d{2})T(\d{2}:\d{2}(:\d{2})?)$/;

/** Odoo server-side datetime fields: "YYYY-MM-DD HH:mm:ss" or "YYYY-MM-DD HH:mm". */
const ODOO_SPACE_DATETIME =
  /^(\d{4}-\d{2}-\d{2}) (\d{2}:\d{2}(:\d{2})?)$/;

/** Odoo date-only field: "YYYY-MM-DD". */
const DATE_ONLY = /^\d{4}-\d{2}-\d{2}$/;

/** Slash format: "01/15/2026" or "15/01/2026" — ambiguous without locale hint. */
const SLASH_DATE = /^(\d{1,2})\/(\d{1,2})\/(\d{4})$/;

/** Slash datetime: "15/01/2026 10:00:00". */
const SLASH_DATETIME =
  /^(\d{1,2})\/(\d{1,2})\/(\d{4}) (\d{2}:\d{2}(:\d{2})?)$/;

/** Dash-separated DMY: "15-01-2026" (not ISO YYYY-MM-DD). */
const DASH_DMY = /^(\d{2})-(\d{2})-(\d{4})$/;

// ── Public API ────────────────────────────────────────────────────────────────

/**
 * Normalizes a raw date/time string (from any ERP source) to RFC 3339 UTC ISO 8601.
 * Returns a {@link DateNormalizationResult} with diagnostics — never throws.
 */
export function normalizeEventTime(
  raw: unknown,
  opts: DateNormalizerOptions = {},
): DateNormalizationResult {
  const fallback = opts.fallback ?? new Date().toISOString();
  const rawStr = typeof raw === 'string' ? raw.trim() : '';
  const rawDisplay = rawStr || '(empty)';

  // ── null / false / empty ────────────────────────────────────────────────────
  if (!raw || raw === 'false' || raw === false || rawStr === '') {
    return mkResult(rawDisplay, fallback, 'UTC', 'fallback_null', true);
  }

  // ── Already valid RFC 3339 (has T + timezone) ──────────────────────────────
  if (ISO8601_WITH_TZ.test(rawStr)) {
    const d = new Date(rawStr);
    if (!isNaN(d.getTime())) {
      return mkResult(rawStr, d.toISOString(), 'explicit', 'iso8601_with_timezone', false);
    }
  }

  // ── ISO 8601 T-separator, no timezone ──────────────────────────────────────
  const isoNoTz = ISO8601_NO_TZ.exec(rawStr);
  if (isoNoTz) {
    const timePart = ensureSeconds(isoNoTz[2]);
    const iso = `${isoNoTz[1]}T${timePart}.000Z`;
    const d = new Date(iso);
    if (!isNaN(d.getTime())) {
      return mkResult(
        rawStr, d.toISOString(),
        opts.connectorTimezone ?? 'UTC',
        'iso8601_no_timezone', false,
      );
    }
  }

  // ── Odoo space-separated: "YYYY-MM-DD HH:mm:ss" ────────────────────────────
  const spaceMatch = ODOO_SPACE_DATETIME.exec(rawStr);
  if (spaceMatch) {
    const timePart = ensureSeconds(spaceMatch[2]);
    const iso = `${spaceMatch[1]}T${timePart}.000Z`;
    const d = new Date(iso);
    if (!isNaN(d.getTime())) {
      return mkResult(
        rawStr, d.toISOString(),
        opts.connectorTimezone ?? 'UTC',
        'yyyy-MM-dd_HH:mm:ss', false,
      );
    }
  }

  // ── Date only: "YYYY-MM-DD" ────────────────────────────────────────────────
  if (DATE_ONLY.test(rawStr)) {
    const iso = `${rawStr}T00:00:00.000Z`;
    const d = new Date(iso);
    if (!isNaN(d.getTime())) {
      return mkResult(rawStr, d.toISOString(), 'UTC', 'yyyy-MM-dd', false);
    }
  }

  // ── Slash datetime: "15/01/2026 10:00:00" ─────────────────────────────────
  const slashDt = SLASH_DATETIME.exec(rawStr);
  if (slashDt) {
    const parsedSlash = parseSlashDate(
      slashDt[1], slashDt[2], slashDt[3],
      opts.dateFormat, fallback,
    );
    if (parsedSlash) {
      const timePart = ensureSeconds(slashDt[4]);
      const iso = `${parsedSlash.isoDate}T${timePart}.000Z`;
      const d = new Date(iso);
      if (!isNaN(d.getTime())) {
        return mkResult(rawStr, d.toISOString(), 'UTC', parsedSlash.parserUsed, false);
      }
    }
    return mkResult(rawStr, fallback, 'UTC', 'fallback_ambiguous_slash', true);
  }

  // ── Slash date: "15/01/2026" ───────────────────────────────────────────────
  const slashDate = SLASH_DATE.exec(rawStr);
  if (slashDate) {
    const parsedSlash = parseSlashDate(
      slashDate[1], slashDate[2], slashDate[3],
      opts.dateFormat, fallback,
    );
    if (parsedSlash) {
      const iso = `${parsedSlash.isoDate}T00:00:00.000Z`;
      const d = new Date(iso);
      if (!isNaN(d.getTime())) {
        return mkResult(rawStr, d.toISOString(), 'UTC', parsedSlash.parserUsed, false);
      }
    }
    return mkResult(rawStr, fallback, 'UTC', 'fallback_ambiguous_slash', true);
  }

  // ── Dash DMY: "15-01-2026" ────────────────────────────────────────────────
  const dashDmy = DASH_DMY.exec(rawStr);
  if (dashDmy) {
    const iso = `${dashDmy[3]}-${dashDmy[2]}-${dashDmy[1]}T00:00:00.000Z`;
    const d = new Date(iso);
    if (!isNaN(d.getTime())) {
      return mkResult(rawStr, d.toISOString(), 'UTC', 'dd-MM-yyyy', false);
    }
  }

  // ── Unrecognised ───────────────────────────────────────────────────────────
  return mkResult(rawStr, fallback, 'UTC', 'fallback_unrecognized', true);
}

// ── Helpers ───────────────────────────────────────────────────────────────────

interface SlashParseResult {
  isoDate: string;
  parserUsed: string;
}

function parseSlashDate(
  a: string, b: string, year: string,
  dateFormat: string | undefined,
  _fallback: string,
): SlashParseResult | null {
  const preferMdy = dateFormat?.toUpperCase().startsWith('M') ?? false;
  const aNum = parseInt(a, 10);
  const bNum = parseInt(b, 10);

  if (preferMdy) {
    // MM/DD/YYYY
    return {
      isoDate: `${year}-${a.padStart(2, '0')}-${b.padStart(2, '0')}`,
      parserUsed: 'MM/dd/yyyy',
    };
  }

  // DMY preferred
  if (dateFormat || aNum > 12) {
    // Unambiguous (day > 12) or explicit hint
    return {
      isoDate: `${year}-${b.padStart(2, '0')}-${a.padStart(2, '0')}`,
      parserUsed: 'dd/MM/yyyy',
    };
  }

  // bNum > 12 → definitely MDY (month can't be > 12)
  if (bNum > 12) {
    return {
      isoDate: `${year}-${a.padStart(2, '0')}-${b.padStart(2, '0')}`,
      parserUsed: 'MM/dd/yyyy_inferred',
    };
  }

  // Both <= 12 and no hint → ambiguous
  return null;
}

function ensureSeconds(time: string): string {
  // "10:00" → "10:00:00", "10:00:00" stays
  return time.length === 5 ? `${time}:00` : time;
}

function mkResult(
  original: string,
  normalized: string,
  tz: string,
  parser: string,
  fallbackUsed: boolean,
): DateNormalizationResult {
  return {
    originalValue:   original,
    normalizedValue: normalized,
    assumedTimezone: tz,
    parserUsed:      parser,
    fallbackUsed,
  };
}

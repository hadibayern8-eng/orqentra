import { GraphClientError } from './graph-errors';
import { PROPERTY_NAME_PATTERN, RESERVED_PROPERTY_NAMES } from './graph-vocabulary';

/**
 * S12-G1 FROZEN QUERY BOUNDS. Every value is validated BEFORE anything is sent to the engine; an invalid, negative,
 * fractional or oversized value throws `invalid_request`, it is never clamped silently.
 *
 *   max hops        5      source truth (Master §5.4; enrich / correlate traverse at most 5 hops) — not configurable
 *   result cap      100 default, 500 maximum      implementation-level; the product value is owned by the enrich-mount /
 *                                                 correlate slices, which may only LOWER it without a new decision
 *   timeout         2000 ms default, 4000 ms maximum, 50 ms minimum   kept under the 5-second RCA SLA; enforced in the
 *                                                 engine (AGE: transaction-local statement_timeout)
 */
export const GRAPH_MAX_HOPS = 5;
export const GRAPH_DEFAULT_RESULT_LIMIT = 100;
export const GRAPH_MAX_RESULT_LIMIT = 500;
export const GRAPH_DEFAULT_TIMEOUT_MS = 2000;
export const GRAPH_MIN_TIMEOUT_MS = 50;
export const GRAPH_MAX_TIMEOUT_MS = 4000;

/** element keys (e.g. a registry canonical id `ent_<uuid>`); passed as parameters, bounded and charset-limited anyway */
export const ELEMENT_KEY_PATTERN = /^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$/;
export const MAX_PROPERTY_STRING_LENGTH = 256;

export type GraphScalar = string | number | boolean;

function integerInRange(value: unknown, min: number, max: number): number {
  if (typeof value !== 'number' || !Number.isInteger(value) || value < min || value > max) {
    throw new GraphClientError('invalid_request');
  }
  return value;
}

export function boundHops(value: unknown): number {
  return integerInRange(value, 1, GRAPH_MAX_HOPS);
}

export function boundResultLimit(value: unknown): number {
  return value === undefined ? GRAPH_DEFAULT_RESULT_LIMIT : integerInRange(value, 1, GRAPH_MAX_RESULT_LIMIT);
}

export function boundTimeoutMs(value: unknown): number {
  return value === undefined ? GRAPH_DEFAULT_TIMEOUT_MS : integerInRange(value, GRAPH_MIN_TIMEOUT_MS, GRAPH_MAX_TIMEOUT_MS);
}

export function assertElementKey(value: unknown): string {
  if (typeof value !== 'string' || !ELEMENT_KEY_PATTERN.test(value)) throw new GraphClientError('invalid_request');
  return value;
}

/**
 * Validates caller properties against the label's DECLARED property names. Returns them in a stable (sorted) order so
 * the generated statement text is deterministic. Values are scalars only and always travel as parameters.
 */
export function assertProperties(
  declared: readonly string[],
  value: Readonly<Record<string, GraphScalar>> | undefined,
): [string, GraphScalar][] {
  if (value === undefined) return [];
  if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new GraphClientError('invalid_request');
  const entries = Object.entries(value).sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0));
  for (const [name, v] of entries) {
    if (!PROPERTY_NAME_PATTERN.test(name) || RESERVED_PROPERTY_NAMES.includes(name) || !declared.includes(name)) {
      throw new GraphClientError('invalid_request');
    }
    const ok =
      (typeof v === 'string' && v.length <= MAX_PROPERTY_STRING_LENGTH) ||
      (typeof v === 'number' && Number.isFinite(v)) ||
      typeof v === 'boolean';
    if (!ok) throw new GraphClientError('invalid_request');
  }
  return entries;
}

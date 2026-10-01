/**
 * RUNTIME EVENT-TYPE ENFORCEMENT, E2 — the connector event contract and its stored-declaration parser.
 *
 * NOT MOUNTED. Nothing in the active validate runtime imports this directory yet (pinned by
 * contract-not-mounted.spec.ts); the permissive placeholder in src/connector/ is still the one in use. E3 mounts it.
 *
 * Validate enforces the connector INSTANCE's stored declaration (`connectors.event_type_definitions`), never an
 * adapter's global catalog: no adapter catalog is imported here, and nothing in this file knows any source system.
 */

/** A usable contract: the connector's stored source system and its declared event types, verbatim. */
export interface ConnectorEventContract {
  readonly sourceSystem: string;
  /** Membership is ordinal: exact code-unit equality. Duplicate stored entries collapse into one member. */
  readonly declaredEventTypes: ReadonlySet<string>;
}

/**
 * Why a stored declaration is unusable — a closed code, never the stored value. The first offending entry decides.
 */
export type DeclarationDefect =
  | 'not_array'
  | 'empty'
  | 'entry_not_object'
  | 'event_type_missing'
  | 'event_type_not_string'
  | 'event_type_blank';

export type DeclarationParseResult =
  | { readonly usable: true; readonly declaredEventTypes: ReadonlySet<string> }
  | { readonly usable: false; readonly defect: DeclarationDefect };

/**
 * The closed answer of a contract lookup. Infrastructure failure is deliberately NOT a member: a lookup that could
 * not ask the database THROWS (see ConnectorContractLookupFailed), so it can never be mistaken for a refusal.
 *
 * - `Found`    — the connector is visible in the verified organization and its declaration is usable.
 * - `Unusable` — the connector is visible, but its stored declaration is empty or malformed. The source system is
 *                kept because the decision checks it first (see event-type-contract-decision.ts).
 * - `NotFound` — zero rows. "Does not exist", "belongs to another tenant" and "hidden by RLS" are this one value,
 *                with no detail, so a caller cannot enumerate another tenant's connectors.
 */
export type ConnectorContractLookupResult =
  | { readonly kind: 'Found'; readonly contract: ConnectorEventContract }
  | { readonly kind: 'Unusable'; readonly sourceSystem: string; readonly defect: DeclarationDefect }
  | { readonly kind: 'NotFound' };

/** The lookup boundary E3 will inject: verified organization + body connector id → tenant-scoped contract. */
export interface ConnectorContractLookup {
  lookup(verifiedOrganizationId: string, connectorId: string): Promise<ConnectorContractLookupResult>;
}

/** The one NotFound value — frozen, so every NotFound is the same object with the same (empty) detail. */
export const CONTRACT_NOT_FOUND: ConnectorContractLookupResult = Object.freeze({ kind: 'NotFound' as const });

/**
 * "Blank" exactly as the declaration data gate defines it: .NET `string.IsNullOrWhiteSpace`, the rule of
 * tools/OrqentraEventTypeDeclarationPreflight and connector registration. Spelled out rather than `\s`, which
 * differs from .NET's `char.IsWhiteSpace` (JS `\s` includes U+FEFF and omits U+0085).
 *
 * This is a VALIDITY test only. Nothing is ever trimmed: a non-blank identifier with surrounding whitespace is a
 * distinct, preserved identifier.
 */
const BLANK = /^[\t\n\v\f\r \u0085\u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000]*$/;

const hasOwn = (target: object, key: string): boolean => Object.prototype.hasOwnProperty.call(target, key);

/**
 * Parses a stored `event_type_definitions` value, treated as UNTRUSTED persisted state.
 *
 * Usable means: a JSON array, non-empty, and EVERY entry an object (not an array, not null) with an own
 * `event_type` that is a non-blank string. One invalid entry makes the whole declaration unusable; an empty array
 * is unusable (the historical "empty = accept all" is gone). Other entry properties (default category and so on)
 * are not the enforcement contract and are ignored. Identifiers are kept EXACTLY: no trim, no case folding, no
 * Unicode normalization, no aliasing, no coercion.
 *
 * A failure carries only a closed defect code — never the stored JSON or any part of it.
 */
export function parseStoredDeclaration(stored: unknown): DeclarationParseResult {
  if (!Array.isArray(stored)) return unusable('not_array');
  if (stored.length === 0) return unusable('empty');

  const declared = new Set<string>();
  for (const entry of stored as unknown[]) {
    if (typeof entry !== 'object' || entry === null || Array.isArray(entry)) return unusable('entry_not_object');
    if (!hasOwn(entry, 'event_type')) return unusable('event_type_missing');
    const eventType = (entry as Record<string, unknown>)['event_type'];
    if (typeof eventType !== 'string') return unusable('event_type_not_string');
    if (BLANK.test(eventType)) return unusable('event_type_blank');
    declared.add(eventType);
  }
  return Object.freeze({ usable: true as const, declaredEventTypes: declared });
}

function unusable(defect: DeclarationDefect): DeclarationParseResult {
  return Object.freeze({ usable: false as const, defect });
}

/** Builds the lookup result for a VISIBLE connector row from its two contract columns. */
export function contractFromRow(sourceSystem: string, storedDeclaration: unknown): ConnectorContractLookupResult {
  const parsed = parseStoredDeclaration(storedDeclaration);
  if (!parsed.usable) return Object.freeze({ kind: 'Unusable' as const, sourceSystem, defect: parsed.defect });
  return Object.freeze({
    kind: 'Found' as const,
    contract: Object.freeze({ sourceSystem, declaredEventTypes: parsed.declaredEventTypes }),
  });
}

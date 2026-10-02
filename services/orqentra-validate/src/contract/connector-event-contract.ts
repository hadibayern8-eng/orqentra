/**
 * RUNTIME EVENT-TYPE ENFORCEMENT, E2 / H1c-F5 — the connector event contract and its stored-declaration parser.
 *
 * Validate enforces the connector INSTANCE's declaration, never an adapter's global catalog: no adapter catalog is
 * imported here, and nothing in this file knows any source system.
 *
 * Since H1c-F5 the declaration is the IMMUTABLE history row of the event's own fencing generation
 * (`connector_event_type_declaration_generations.event_type_definitions`, V042) — never the connector's CURRENT
 * declaration and never its current generation. An event ingest accepted under generation G stays judged under G
 * however the declaration has moved since. The parser below is the one strict parser for either source.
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
 * - `Found`             — the connector is visible in the verified organization, it has a history row for the
 *                         event's generation, and that row's declaration is usable.
 * - `Unusable`          — the connector and its generation row are visible, but that declaration is empty or
 *                         malformed. The source system is kept because the decision checks it first.
 * - `GenerationUnknown` — the connector is visible in the verified organization, but it has NO history row for the
 *                         event's generation. Old, future and corrupt are one value: no chronology, no generation
 *                         number and no declaration is carried. The source system is kept for the same reason.
 * - `NotFound`          — zero rows. "Does not exist", "belongs to another tenant" and "hidden by RLS" are this one
 *                         value, with no detail, so a caller cannot enumerate another tenant's connectors — or ask
 *                         whether a foreign connector has some generation.
 */
export type ConnectorContractLookupResult =
  | { readonly kind: 'Found'; readonly contract: ConnectorEventContract }
  | { readonly kind: 'Unusable'; readonly sourceSystem: string; readonly defect: DeclarationDefect }
  | { readonly kind: 'GenerationUnknown'; readonly sourceSystem: string }
  | { readonly kind: 'NotFound' };

/**
 * The lookup boundary: verified organization + body connector id + the raw event's VERIFIED fencing generation (its
 * canonical decimal text) → the tenant-scoped contract of exactly that generation.
 */
export interface ConnectorContractLookup {
  lookup(verifiedOrganizationId: string, connectorId: string, fenceGeneration: string): Promise<ConnectorContractLookupResult>;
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

/** Builds the GenerationUnknown result: a visible connector with no history row for the requested generation. */
export function generationUnknown(sourceSystem: string): ConnectorContractLookupResult {
  return Object.freeze({ kind: 'GenerationUnknown' as const, sourceSystem });
}

/** Builds the lookup result for a VISIBLE connector and generation row from its two contract values. */
export function contractFromRow(sourceSystem: string, storedDeclaration: unknown): ConnectorContractLookupResult {
  const parsed = parseStoredDeclaration(storedDeclaration);
  if (!parsed.usable) return Object.freeze({ kind: 'Unusable' as const, sourceSystem, defect: parsed.defect });
  return Object.freeze({
    kind: 'Found' as const,
    contract: Object.freeze({ sourceSystem, declaredEventTypes: parsed.declaredEventTypes }),
  });
}

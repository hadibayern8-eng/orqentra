/**
 * BUILD ORDER STEP 13, S13-3 — THE APPROVED ENTITY TYPE VOCABULARY (D-S13-2), resolver side.
 *
 * NOT MOUNTED (see entity-registry-not-mounted.spec.ts). Byte-for-byte the literals V044's
 * `entity_canonical_type_check` CHECK enforces and the S13-1 connector catalog (`EntitySubjectTypes.cs`) maps onto.
 *
 * Closed and ordinal: there is no `customer`, `vendor`, `company`, `inventory_item` and no free-form adapter string.
 * `unknown` is NOT a persisted canonical type — the placeholder path's `type: 'unknown'` never reaches the registry.
 */
export const ENTITY_TYPES = Object.freeze([
  'equipment',
  'team',
  'location',
  'system',
  'person',
  'party',
  'product',
] as const);

export type EntityType = (typeof ENTITY_TYPES)[number];

const APPROVED: ReadonlySet<string> = new Set(ENTITY_TYPES);

/** Exact, case-sensitive membership: `Party`, ` party` or `party ` are not the approved literal. */
export function isEntityType(value: unknown): value is EntityType {
  return typeof value === 'string' && APPROVED.has(value);
}

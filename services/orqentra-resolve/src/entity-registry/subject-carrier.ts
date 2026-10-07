import { EntityType, isEntityType } from './entity-vocabulary';
import { entityNameKey } from './name-key';
import { EntityRegistryFailure } from './registry-errors';

/**
 * BUILD ORDER STEP 13, S13-3 — THE ONE ENTITY SUBJECT READER (D-S13-1 / D-S13-3). NOT MOUNTED.
 *
 * Reads a structurally verified validated event (header organization == body organization). Its exact identity is
 *
 *     (organization_id, connector_id, source_model, source_id)
 *
 * - organization_id: the VERIFIED tenant, passed by the caller and required to equal the body's;
 * - connector_id:    the body's server-bound connector (ingest binding), canonical lowercase UUID;
 * - source_model:    payload._source_record_model, verbatim;
 * - source_id:       payload._source_record_id, verbatim (no trim, case fold or numeric parse);
 * - entity type:     payload._source_entity_type, one of the approved vocabulary literals;
 * - subject name:    payload._source_entity_name, verbatim (normalization happens in the core, never here).
 *
 * source_system is carried for metadata only — it is NOT identity (it is not instance-unique). The display name,
 * source_raw, the event type and the event id are never identity and never a fallback: there is no fallback of any kind.
 *
 * Same rules as validate's source-event-type carrier: OWN property, string, non-empty, verbatim. Bounds (D-S13-1),
 * counted in Unicode code points as PostgreSQL's char_length does: source_record_id 1–256, source_record_model 1–128,
 * entity name 1–256. A carrier must also be storable text: no U+0000 (PostgreSQL text cannot hold it, so it would be an
 * endlessly redelivered statement failure) and no lone surrogate. A name with nothing but whitespace is blank.
 *
 * Outcomes:
 * - `subject`                 every carrier valid;
 * - `no_entity_subject`       neither entity carrier is present (every ineligible model, every pre-S13-1 event), or
 *                             the payload is not an object;
 * - `entity_subject_invalid`  anything else: a half carrier pair, an unsupported type, a missing / blank / oversized /
 *                             malformed value, or a connector id that is not a canonical UUID.
 * Neither of the last two is a refusal; the mounted path (S13-4) defines the no-entity output.
 */
export const ENTITY_TYPE_CARRIER = '_source_entity_type';
export const ENTITY_NAME_CARRIER = '_source_entity_name';
export const RECORD_MODEL_CARRIER = '_source_record_model';
export const RECORD_ID_CARRIER = '_source_record_id';

export const SOURCE_MODEL_MAX_CODE_POINTS = 128;
export const SOURCE_ID_MAX_CODE_POINTS = 256;
export const ENTITY_NAME_MAX_CODE_POINTS = 256;

export interface EntitySubject {
  readonly organizationId: string;
  readonly connectorId: string;
  /** metadata only — never part of identity */
  readonly sourceSystem: string;
  readonly sourceModel: string;
  readonly sourceId: string;
  readonly entityType: EntityType;
  /** the raw display name, verbatim */
  readonly subjectName: string;
}

export type EntitySubjectRead =
  | { readonly status: 'subject'; readonly subject: EntitySubject }
  | { readonly status: 'no_entity_subject' }
  | { readonly status: 'entity_subject_invalid' };

const NO_SUBJECT: EntitySubjectRead = Object.freeze({ status: 'no_entity_subject' as const });
const INVALID: EntitySubjectRead = Object.freeze({ status: 'entity_subject_invalid' as const });

export const CANONICAL_UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const LONE_SURROGATE = /[\ud800-\udbff](?![\udc00-\udfff])|(?<![\ud800-\udbff])[\udc00-\udfff]/;

const isPlainObject = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

const own = (object: Record<string, unknown>, key: string): boolean =>
  Object.prototype.hasOwnProperty.call(object, key);

function codePointLength(value: string): number {
  let n = 0;
  for (const _ of value) n++;
  return n;
}

/** A present carrier: an own string of 1..max code points, storable as PostgreSQL text. */
function boundedText(object: Record<string, unknown>, key: string, max: number): string | null {
  if (!own(object, key)) return null;
  const value = object[key];
  if (typeof value !== 'string' || value.length === 0) return null;
  if (value.includes('\u0000') || LONE_SURROGATE.test(value)) return null;
  const length = codePointLength(value);
  return length >= 1 && length <= max ? value : null;
}

/**
 * @param event the validated event body, structurally verified by the caller
 * @param verifiedOrganizationId the envelope organization the caller verified equal to the body's
 * @throws EntityRegistryFailure('subject_not_canonical') when the caller's organization is not canonical or the body
 *         does not name it — a caller defect, never a "no subject" outcome.
 */
export function readEntitySubject(event: unknown, verifiedOrganizationId: string): EntitySubjectRead {
  if (typeof verifiedOrganizationId !== 'string' || !CANONICAL_UUID.test(verifiedOrganizationId)) {
    throw new EntityRegistryFailure('subject_not_canonical');
  }
  if (!isPlainObject(event) || event['organization_id'] !== verifiedOrganizationId) {
    throw new EntityRegistryFailure('subject_not_canonical');
  }

  const payload = own(event, 'payload') ? event['payload'] : undefined;
  if (!isPlainObject(payload)) return NO_SUBJECT;

  const hasType = own(payload, ENTITY_TYPE_CARRIER);
  const hasName = own(payload, ENTITY_NAME_CARRIER);
  if (!hasType && !hasName) return NO_SUBJECT;
  if (!hasType || !hasName) return INVALID;

  const entityType = payload[ENTITY_TYPE_CARRIER];
  if (!isEntityType(entityType)) return INVALID;

  const subjectName = boundedText(payload, ENTITY_NAME_CARRIER, ENTITY_NAME_MAX_CODE_POINTS);
  if (subjectName === null || entityNameKey(subjectName).length === 0) return INVALID;

  const sourceModel = boundedText(payload, RECORD_MODEL_CARRIER, SOURCE_MODEL_MAX_CODE_POINTS);
  const sourceId = boundedText(payload, RECORD_ID_CARRIER, SOURCE_ID_MAX_CODE_POINTS);
  if (sourceModel === null || sourceId === null) return INVALID;

  const connectorId = event['connector_id'];
  if (typeof connectorId !== 'string' || !CANONICAL_UUID.test(connectorId)) return INVALID;
  const sourceSystem = event['source_system'];
  if (typeof sourceSystem !== 'string' || sourceSystem.length === 0) return INVALID;

  return Object.freeze({
    status: 'subject' as const,
    subject: Object.freeze({
      organizationId: verifiedOrganizationId,
      connectorId,
      sourceSystem,
      sourceModel,
      sourceId,
      entityType,
      subjectName,
    }),
  });
}

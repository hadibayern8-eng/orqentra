import { createHash } from 'crypto';
import type { EntityType } from './entity-vocabulary';
import { MATCHING_POLICY_VERSION } from './matching-policy';

/**
 * BUILD ORDER STEP 13, S13-3 — THE TWO EVIDENCE DIGESTS (D-S13-16.3 / 16.4), exactly as frozen. NOT MOUNTED.
 *
 * Construction (both): unkeyed SHA-256 over a fixed sequence of fields, each UTF-8 encoded and length-prefixed as
 * `<decimal byte length>:<bytes>;`, concatenated in order. The length prefix leaves no escaping or delimiter
 * ambiguity, and no JSON serializer is involved. The first field is the domain tag, the second the policy version.
 * Stored form: `v<policy>:` + 64 lowercase hex — what V044's `^v[1-9][0-9]*:[0-9a-f]{64}$` CHECKs.
 *
 * NEITHER digest is identity, NEITHER is ever logged, returned by an API, placed in Kafka, the DLQ or audit_log, and
 * NEITHER depends on event_id, Kafka coordinates, request_id, timestamps, source_raw, source_idempotency_key, the
 * pg_trgm similarity, the Jaro-Winkler score or any payload field other than the entity carriers: none of those is a
 * parameter here.
 */
export const PROPOSAL_EVIDENCE_DOMAIN = 'orqentra.entity-merge-evidence';
export const SUBJECT_EVIDENCE_DOMAIN = 'orqentra.entity-subject-evidence';

/** The V044 stored-form pattern for both columns. */
export const EVIDENCE_DIGEST_PATTERN = /^v[1-9][0-9]*:[0-9a-f]{64}$/;

/** The canonical length-prefixed serialization. Exported so the vectors pin the exact bytes, not just the hash. */
export function lengthPrefixed(fields: readonly string[]): Buffer {
  const parts: Buffer[] = [];
  for (const field of fields) {
    const bytes = Buffer.from(field, 'utf8');
    parts.push(Buffer.from(`${bytes.length}:`, 'utf8'), bytes, Buffer.from(';', 'utf8'));
  }
  return Buffer.concat(parts);
}

function versioned(fields: readonly string[], policyVersion: number): string {
  return `v${policyVersion}:` + createHash('sha256').update(lengthPrefixed(fields)).digest('hex');
}

/**
 * D-S13-16.4 — the per-alias "last evaluated evidence" marker (`entity_aliases.subject_evidence_digest`).
 *
 * Fields, in order: domain tag, policy version, organization_id, connector_id, source_model, source_id, the alias's
 * REGISTRY entity type (on drift the registry type wins, so drift alone never changes it) and the normalized subject
 * name. source_system is not a field: it is not identity.
 */
export interface SubjectEvidence {
  readonly organizationId: string;
  readonly connectorId: string;
  readonly sourceModel: string;
  readonly sourceId: string;
  readonly registryEntityType: EntityType;
  readonly nameKey: string;
}

export function subjectEvidenceDigest(
  evidence: SubjectEvidence,
  policyVersion: number = MATCHING_POLICY_VERSION,
): string {
  return versioned(
    [
      SUBJECT_EVIDENCE_DOMAIN,
      String(policyVersion),
      evidence.organizationId,
      evidence.connectorId,
      evidence.sourceModel,
      evidence.sourceId,
      evidence.registryEntityType,
      evidence.nameKey,
    ],
    policyVersion,
  );
}

/**
 * D-S13-16.3 — the pair evidence fingerprint (`entity_merge_proposals.evidence_fingerprint`).
 *
 * Fields, in order: domain tag, policy version, organization_id, entity type, pair_low, pair_high, the normalized name
 * of the pair_low side, the normalized name of the pair_high side. The pair is UNORDERED: low / high are the ordinal
 * (COLLATE "C") order of the two canonical ids, and each name is bound to its id's POSITION, never to the proposal's
 * direction — so A→B and B→A under the same evidence give the same fingerprint. Source identity and the score are
 * excluded.
 */
export interface PairSide {
  readonly canonicalId: string;
  readonly nameKey: string;
}

export function proposalEvidenceFingerprint(
  organizationId: string,
  entityType: EntityType,
  one: PairSide,
  other: PairSide,
  policyVersion: number = MATCHING_POLICY_VERSION,
): string {
  if (one.canonicalId === other.canonicalId) {
    throw new Error('A merge proposal pair needs two distinct canonical entities.');
  }
  const [low, high] = one.canonicalId < other.canonicalId ? [one, other] : [other, one];
  return versioned(
    [
      PROPOSAL_EVIDENCE_DOMAIN,
      String(policyVersion),
      organizationId,
      entityType,
      low.canonicalId,
      high.canonicalId,
      low.nameKey,
      high.nameKey,
    ],
    policyVersion,
  );
}

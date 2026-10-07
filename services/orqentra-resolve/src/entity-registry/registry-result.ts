import type { EntityResolutionMethod } from '../resolution/interfaces/resolved-entity.interface';
import type { EntityResolutionStatus } from '../resolution/interfaces/resolved-event.interface';
import type { EntityType } from './entity-vocabulary';

/**
 * BUILD ORDER STEP 13, S13-3 — THE CORE'S RESULT, shaped for the future mount (S13-4). NOT MOUNTED.
 *
 * Type-only references to the EXISTING resolved-event vocabulary (`resolved | unresolved | new`,
 * `exact | fuzzy | proposed`): nothing is added to the Kafka wire contract here, and nothing here is published.
 *
 * It carries ids, closed codes and the score only — never a normalized key, source_id, digest or fingerprint. The
 * canonical NAME is the registry's founding display name (D-S13-4: the event entity's `name`), returned for the
 * resolved event, never for a log line.
 */

/** D-S13-13 decision codes for the event's resolution. */
export type RegistryDecision = 'exact_cache' | 'exact_db' | 'auto_linked' | 'created' | 'created_with_proposal';

/** D-S13-13 codes for an exact hit whose subject evidence digest differed (D-S13-16.7 / D-S13-17.7). */
export type ReevaluationOutcome =
  /** under the alias lock the stored digest was already current: a concurrent worker or a replay did it */
  | 'evidence_unchanged'
  | 'reevaluated_proposal'
  | 'reevaluated_proposal_not_inserted'
  | 'reevaluated_autolink_band'
  | 'reevaluated_new_band';

export type ProposalOutcome =
  | 'none'
  | 'created'
  /** U1 / U2 / U3 suppressed the insert (ON CONFLICT DO NOTHING) — a correct outcome, never an error */
  | 'suppressed'
  /** re-evaluation produced exactly the alias's existing pending proposal (same pair, same fingerprint) */
  | 'kept';

export interface EntityRegistryResolution {
  readonly canonicalId: string;
  readonly canonicalType: EntityType;
  readonly canonicalName: string;
  readonly status: EntityResolutionStatus;
  readonly method: EntityResolutionMethod;
  /** the unrounded Jaro-Winkler score — fuzzy auto-links only */
  readonly similarity?: number;
  readonly decision: RegistryDecision;
  readonly proposal: ProposalOutcome;
  readonly reevaluation: ReevaluationOutcome | null;
  /** this transaction moved the alias's stale pending proposal to superseded (evidence_changed) */
  readonly supersededPendingProposal: boolean;
  /** an exact hit whose registry type differs from the carrier type: the registry type won (entity_type_drift) */
  readonly entityTypeDrift: boolean;
}

/** What the PostgreSQL core returns: the committed resolution plus the alias's committed digest, for the cache only. */
export interface RegistryOutcome {
  readonly resolution: EntityRegistryResolution;
  readonly subjectEvidenceDigest: string;
}

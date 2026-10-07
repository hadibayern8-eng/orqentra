import { jaroWinkler } from './jaro-winkler';

/**
 * BUILD ORDER STEP 13, S13-3 — THE MATCHING POLICY (D-S13-4 … D-S13-6, D-S13-16.2). NOT MOUNTED.
 *
 * ONE version names the whole policy: the name-key normalizer and its vectors, Jaro-Winkler over code points
 * (p = 0.1, max prefix 4), the thresholds, same-organization / same-type / active-only candidates, the
 * same-connector and tie rules, the carrier bounds and the LIMIT 50 candidate bound. ANY change to any of them
 * increments it; it participates in every evidence digest, so a new policy never collides with an old fingerprint.
 *
 * The thresholds are CONSTANTS. The placeholder registry's FUZZY_* environment overrides are not read here: an identity
 * rule must not be widened by configuration (D-S13-6).
 */
export const MATCHING_POLICY_VERSION = 1;

/** Auto-link requires a score STRICTLY above this. Exactly 0.92 is a proposal. */
export const AUTO_LINK_THRESHOLD = 0.92;
/** A proposal requires a score at or above this (inclusive). Exactly 0.75 is a proposal; below it is a new canonical. */
export const PROPOSAL_THRESHOLD = 0.75;
/** The approved candidate bound (D-S13-12). */
export const CANDIDATE_LIMIT = 50;
/** pg_trgm's `%` pre-filter threshold (D-S13-4 step 4) — candidate retrieval only, never a match score. */
export const TRIGRAM_PREFILTER_THRESHOLD = '0.3';

/** One candidate canonical as PostgreSQL returned it: never carries the pg_trgm similarity. */
export interface CandidateRow {
  readonly id: string;
  readonly nameKey: string;
}

export interface ScoredCandidate {
  readonly id: string;
  readonly nameKey: string;
  readonly score: number;
}

/**
 * Jaro-Winkler on normalized keys, ranked `score DESC, canonical id ASC` (ordinal; ids are ASCII `ent_<uuid>`).
 * SQL row order is never relied on: any permutation of the same rows ranks identically.
 */
export function rankCandidates(subjectKey: string, candidates: readonly CandidateRow[]): ScoredCandidate[] {
  return candidates
    .map((c) => ({ id: c.id, nameKey: c.nameKey, score: jaroWinkler(subjectKey, c.nameKey) }))
    .sort((x, y) => (x.score !== y.score ? y.score - x.score : x.id < y.id ? -1 : x.id > y.id ? 1 : 0));
}

/**
 * The only candidate that could be auto-linked: exactly ONE ranked candidate scores strictly above 0.92. Two or more
 * above it (a tie or any high-score ambiguity) means none — the classifier then proposes, never chooses arbitrarily.
 */
export function uniqueAutoLinkCandidate(ranked: readonly ScoredCandidate[]): ScoredCandidate | null {
  const above = ranked.filter((c) => c.score > AUTO_LINK_THRESHOLD);
  return above.length === 1 ? above[0] : null;
}

export type MatchDecision =
  | { readonly band: 'auto_link'; readonly candidate: ScoredCandidate }
  | { readonly band: 'proposal'; readonly candidate: ScoredCandidate }
  | { readonly band: 'new' };

const NEW_BAND: MatchDecision = Object.freeze({ band: 'new' as const });

/**
 * THE classifier — the same at canonical birth and at evidence-change re-evaluation (D-S13-4 step 6, D-S13-16.7).
 *
 * - AUTO-LINK only when exactly one candidate scores > 0.92 AND that candidate holds no alias from the subject's own
 *   connector (same-source distinctness: two records of one source are distinct by that source's authority).
 * - otherwise PROPOSAL when the top-ranked candidate scores >= 0.75 — this covers 0.75–0.92, a tie above 0.92 and a
 *   same-connector candidate above 0.92. The proposal's target is always the top-ranked candidate.
 * - otherwise NEW (< 0.75, or no candidate).
 *
 * `uniqueCandidateHasSameConnectorAlias` must be the database answer for `uniqueAutoLinkCandidate(ranked)`; it is
 * ignored when there is no unique candidate.
 */
export function classifyMatch(
  ranked: readonly ScoredCandidate[],
  uniqueCandidateHasSameConnectorAlias: boolean,
): MatchDecision {
  if (ranked.length === 0) return NEW_BAND;
  const unique = uniqueAutoLinkCandidate(ranked);
  if (unique !== null && !uniqueCandidateHasSameConnectorAlias) {
    return { band: 'auto_link', candidate: unique };
  }
  const top = ranked[0];
  if (top.score >= PROPOSAL_THRESHOLD) return { band: 'proposal', candidate: top };
  return NEW_BAND;
}

/**
 * The PUBLIC entity-registry wire contract the dashboard consumes (S13-6, `docs/05_API_SPEC.md` → "S13-6 — the
 * contract as implemented"). Field for field what `orqentra-api` serializes — and nothing more.
 *
 * DELIBERATELY ABSENT, and never to be added: the proposal evidence fingerprint, the alias evidence digest, the
 * triggering (attributed) alias id, the founding canonical id and alias row ids. The backend does not expose them, so
 * the browser has no model for them, cannot render them and cannot store them.
 */

/** The frozen V044 canonical type vocabulary (EntityVocabulary.Types). */
export const ENTITY_TYPES = ['equipment', 'team', 'location', 'system', 'person', 'party', 'product'] as const;
export type EntityType = (typeof ENTITY_TYPES)[number];

export const ENTITY_STATUSES = ['active', 'merged'] as const;
export type EntityStatus = (typeof ENTITY_STATUSES)[number];

export const PROPOSAL_STATUSES = ['pending', 'approved', 'rejected', 'superseded'] as const;
export type ProposalStatus = (typeof PROPOSAL_STATUSES)[number];

export interface EntityListItem {
  id: string;
  name: string;
  type: string;
  status: string;
  alias_count: number;
  source_systems: string[];
  created_at: string;
}

export interface EntityAlias {
  connector_id: string;
  source_system: string;
  source_model: string;
  source_id: string;
  link_method: string;
  confidence_score: number;
  created_at: string;
}

export interface EntityDetail {
  id: string;
  name: string;
  type: string;
  status: string;
  merged_into_id: string | null;
  merged_at: string | null;
  created_at: string;
  aliases: EntityAlias[];
  alias_count: number;
  aliases_truncated: boolean;
  pending_proposal_count: number;
}

export interface EntitySummary {
  id: string;
  name: string;
  type: string;
  status: string;
  alias_count: number;
  source_systems: string[];
}

export interface MergeProposal {
  id: string;
  status: string;
  origin: string;
  confidence_score: number;
  evidence_type: string;
  created_at: string;
  reviewed_at: string | null;
  reviewed_by: string | null;
  superseded_at: string | null;
  superseded_reason: string | null;
  stale: boolean;
  /** The entity that would be RETIRED: merged into `target`. */
  source: EntitySummary;
  /** The entity that SURVIVES an approval and keeps its id. */
  target: EntitySummary;
}

/** One page of a cursor list. `nextCursor` is opaque: it is sent back verbatim and never decoded. */
export interface EntityPage<T> {
  items: T[];
  nextCursor: string | null;
}

export interface EntityListFilters {
  type?: EntityType;
  status?: EntityStatus;
  q?: string;
}

export interface ProposalApproved {
  proposal_id: string;
  status: 'approved';
  survivor_entity_id: string;
  retired_entity_id: string;
}

export interface ProposalRejected {
  proposal_id: string;
  status: 'rejected';
}

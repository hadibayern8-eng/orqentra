import type { EntityDetail, EntityListItem, EntitySummary, MergeProposal } from '@/types/entity';

/** Synthetic S13-7 fixtures. Every value is invented; nothing resembles a real tenant, vendor or record. */

export const SENTINEL = {
  fingerprint: 'SENTINEL-EVIDENCE-FINGERPRINT-unit',
  digest: 'SENTINEL-SUBJECT-EVIDENCE-DIGEST-unit',
  subjectAlias: 'SENTINEL-SUBJECT-ALIAS-ID-unit',
  secret: 'SENTINEL-CONNECTOR-SECRET-unit',
} as const;

export const entId = (n: number) => `ent_00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
export const propId = (n: number) => `9e9e9e9e-0000-4000-8000-${String(n).padStart(12, '0')}`;

export function listItem(n: number, name: string, over: Partial<EntityListItem> = {}): EntityListItem {
  return {
    id: entId(n), name, type: 'party', status: 'active', alias_count: 1, source_systems: ['odoo'],
    created_at: '2026-10-01T10:00:00Z', ...over,
    // Never sent by the real API; present here to prove the UI ignores it.
    ...({ evidence_fingerprint: SENTINEL.fingerprint } as object),
  };
}

export function summary(n: number, name: string, over: Partial<EntitySummary> = {}): EntitySummary {
  return { id: entId(n), name, type: 'party', status: 'active', alias_count: 2, source_systems: ['odoo'], ...over };
}

export function proposal(n: number, source: EntitySummary, target: EntitySummary, over: Partial<MergeProposal> = {}): MergeProposal {
  return {
    id: propId(n), status: 'pending', origin: 'canonical_birth', confidence_score: 0.87, evidence_type: 'name_similarity',
    created_at: '2026-10-07T09:00:00Z', reviewed_at: null, reviewed_by: null, superseded_at: null, superseded_reason: null,
    stale: false, source, target, ...over,
    ...({ evidence_fingerprint: SENTINEL.fingerprint, subject_alias_id: SENTINEL.subjectAlias } as object),
  };
}

export function detail(n: number, name: string, over: Partial<EntityDetail> = {}): EntityDetail {
  return {
    id: entId(n), name, type: 'party', status: 'active', merged_into_id: null, merged_at: null,
    created_at: '2026-10-01T10:00:00Z', alias_count: 1, aliases_truncated: false, pending_proposal_count: 0,
    aliases: [{
      connector_id: 'c0c0c0c0-0000-4000-8000-0000000000a5', source_system: 'odoo', source_model: 'res.partner',
      source_id: `${n}-source-record`, link_method: 'created', confidence_score: 1, created_at: '2026-10-01T10:00:00Z',
      ...({ subject_evidence_digest: SENTINEL.digest, connector_secret: SENTINEL.secret } as object),
    }],
    ...over,
  };
}

/** A promise the test resolves or rejects by hand, to observe in-flight state. */
export function deferred<T>() {
  let resolve!: (v: T) => void;
  let reject!: (e: unknown) => void;
  const promise = new Promise<T>((res, rej) => { resolve = res; reject = rej; });
  return { promise, resolve, reject };
}

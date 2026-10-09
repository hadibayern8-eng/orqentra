import type { MockApi, MockReply, RecordedCall } from './harness';

/**
 * S13-7 — A SYNTHETIC, STATEFUL ENTITY REGISTRY behind the five S13-6 routes, for the real-browser proofs.
 *
 * Every name, id and value is synthetic. The world mimics the as-built wire contract (the standard envelope, `items` +
 * opaque `next_cursor`, `pagination.total = null`) and applies a confirmed approval the way the server does: the
 * TARGET survives, the source becomes merged. Nothing here is shared with production code.
 *
 * SENTINELS: every response also carries internal fields the real API never sends (fingerprint, digest, attributed
 * alias, a connector secret). The UI must ignore them; the tests prove none of them reaches the DOM, the console or
 * browser storage.
 */

export const SENTINEL = {
  fingerprint: 'SENTINEL-EVIDENCE-FINGERPRINT-7f3a',
  digest: 'SENTINEL-SUBJECT-EVIDENCE-DIGEST-91c2',
  subjectAlias: 'SENTINEL-SUBJECT-ALIAS-ID-55d0',
  secret: 'SENTINEL-CONNECTOR-SECRET-c4e8',
} as const;

const CONNECTOR = 'c0c0c0c0-0000-4000-8000-0000000000a5';

export interface WorldEntity {
  id: string;
  name: string;
  type: string;
  status: 'active' | 'merged';
  merged_into_id: string | null;
  merged_at: string | null;
  created_at: string;
  source_systems: string[];
  aliasCount: number;
  aliasesTruncated?: boolean;
}

export interface WorldProposal {
  id: string;
  status: 'pending' | 'approved' | 'rejected' | 'superseded';
  origin: string;
  confidence_score: number;
  created_at: string;
  reviewed_at: string | null;
  reviewed_by: string | null;
  superseded_at: string | null;
  superseded_reason: string | null;
  stale: boolean;
  sourceId: string;
  targetId: string;
}

export type DecisionMode = 'success' | 'conflict' | 'not_found' | 'server_error' | 'network';

export function gate() {
  let release!: () => void;
  const promise = new Promise<void>(r => { release = r; });
  return { promise, release };
}

export const entId = (n: number) => `ent_00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
export const propId = (n: number) => `9e9e9e9e-0000-4000-8000-${String(n).padStart(12, '0')}`;

/** An opaque token: the UI must send it back verbatim and never interpret it. */
function opaque(n: number): string {
  return Buffer.from(`world-cursor:${n}:${SENTINEL.secret.length}`).toString('base64url');
}
function fromOpaque(token: string): number {
  const m = /^world-cursor:(\d+):/.exec(Buffer.from(token, 'base64url').toString());
  if (!m) throw new Error(`the UI sent a cursor the world never issued: ${token}`);
  return Number(m[1]);
}

export class EntityWorld {
  readonly entities: WorldEntity[] = [];
  readonly proposals: WorldProposal[] = [];
  pageSize = 50;
  approveMode: DecisionMode = 'success';
  rejectMode: DecisionMode = 'success';
  approveHold: Promise<void> | null = null;
  rejectHold: Promise<void> | null = null;

  constructor(private readonly api: MockApi) {}

  entity(e: Partial<WorldEntity> & { id: string; name: string }): WorldEntity {
    const rec: WorldEntity = {
      type: 'party', status: 'active', merged_into_id: null, merged_at: null,
      created_at: `2026-10-0${1 + (this.entities.length % 8)}T10:00:00Z`, source_systems: ['odoo'], aliasCount: 1, ...e,
    };
    this.entities.push(rec);
    return rec;
  }

  proposal(p: Partial<WorldProposal> & { id: string; sourceId: string; targetId: string }): WorldProposal {
    const rec: WorldProposal = {
      status: 'pending', origin: 'canonical_birth', confidence_score: 0.87, created_at: '2026-10-07T09:00:00Z',
      reviewed_at: null, reviewed_by: null, superseded_at: null, superseded_reason: null, stale: false, ...p,
    };
    this.proposals.push(rec);
    return rec;
  }

  private find(id: string) {
    const e = this.entities.find(x => x.id === id);
    if (!e) throw new Error(`world has no entity ${id}`);
    return e;
  }

  private summary(e: WorldEntity) {
    return { id: e.id, name: e.name, type: e.type, status: e.status, alias_count: e.aliasCount, source_systems: e.source_systems };
  }

  private proposalWire(p: WorldProposal) {
    return {
      id: p.id, status: p.status, origin: p.origin, confidence_score: p.confidence_score, evidence_type: 'name_similarity',
      created_at: p.created_at, reviewed_at: p.reviewed_at, reviewed_by: p.reviewed_by, superseded_at: p.superseded_at,
      superseded_reason: p.superseded_reason, stale: p.stale,
      source: this.summary(this.find(p.sourceId)), target: this.summary(this.find(p.targetId)),
      // Never sent by the real API; the UI must not use them.
      evidence_fingerprint: SENTINEL.fingerprint, subject_alias_id: SENTINEL.subjectAlias,
    };
  }

  private page<T>(rows: T[], call: RecordedCall): MockReply {
    const params = new URLSearchParams(call.search);
    const start = params.has('cursor') ? fromOpaque(params.get('cursor')!) : 0;
    const items = rows.slice(start, start + this.pageSize);
    const next = start + this.pageSize < rows.length ? opaque(start + this.pageSize) : null;
    return {
      json: {
        data: { items, next_cursor: next },
        meta: { request_id: 'req-world', api_version: '1' },
        pagination: { total: null, limit: Number(params.get('limit') ?? 50), cursor: next, has_more: next !== null },
        errors: [],
      },
    };
  }

  private error(status: number, code: string): MockReply {
    return { status, json: { data: null, errors: [{ code, message: 'synthetic error' }] } };
  }

  private async decide(mode: DecisionMode, hold: Promise<void> | null, apply: () => MockReply): Promise<MockReply> {
    if (hold) await hold;
    switch (mode) {
      case 'success': return apply();
      case 'conflict': return this.error(409, 'ENTITY_MERGE_CONFLICT');
      case 'not_found': return this.error(404, 'ENTITY_PROPOSAL_NOT_FOUND');
      case 'server_error': return { status: 500, json: { data: null, errors: [{ code: 'INTERNAL_ERROR', message: 'SENTINEL raw postgres: relation entity_merge_proposals' }] } };
      case 'network': return { abort: true };
    }
  }

  install(role: string) {
    const api = this.api;
    api.signInAs(role);

    api.api('GET', '/v1/entities', call => {
      const params = new URLSearchParams(call.search);
      const status = params.get('status') ?? 'active';
      const type = params.get('type');
      const q = params.get('q')?.toLowerCase();
      const rows = this.entities
        .filter(e => e.status === status && (!type || e.type === type) && (!q || e.name.toLowerCase().includes(q)))
        .map(e => ({
          id: e.id, name: e.name, type: e.type, status: e.status, alias_count: e.aliasCount,
          source_systems: e.source_systems, created_at: e.created_at, evidence_fingerprint: SENTINEL.fingerprint,
        }));
      return this.page(rows, call);
    });

    api.api('GET', '/v1/entities/proposals', call => {
      const status = new URLSearchParams(call.search).get('status') ?? 'pending';
      return this.page(this.proposals.filter(p => p.status === status).map(p => this.proposalWire(p)), call);
    });

    api.api('GET', /^\/v1\/entities\/ent_[0-9a-f-]+$/, call => {
      const id = call.path.split('/').pop()!;
      const e = this.entities.find(x => x.id === id);
      if (!e) return this.error(404, 'ENTITY_NOT_FOUND');
      const shown = Math.min(e.aliasCount, e.aliasesTruncated ? 3 : e.aliasCount);
      return {
        json: {
          data: {
            id: e.id, name: e.name, type: e.type, status: e.status, merged_into_id: e.merged_into_id, merged_at: e.merged_at,
            created_at: e.created_at, alias_count: e.aliasCount, aliases_truncated: !!e.aliasesTruncated,
            pending_proposal_count: this.proposals.filter(p => p.status === 'pending' && (p.sourceId === e.id || p.targetId === e.id)).length,
            aliases: Array.from({ length: shown }, (_, i) => ({
              connector_id: CONNECTOR, source_system: e.source_systems[0] ?? 'odoo', source_model: 'res.partner',
              source_id: `${e.name.toLowerCase().replace(/[^a-z]+/g, '-')}-${i + 1}`, link_method: i === 0 ? 'created' : 'auto_linked',
              confidence_score: i === 0 ? 1 : 0.95, created_at: e.created_at,
              subject_evidence_digest: SENTINEL.digest, connector_secret: SENTINEL.secret,
            })),
          },
          errors: [],
        },
      };
    });

    api.api('POST', /^\/v1\/entities\/proposals\/[0-9a-f-]+\/approve$/, call =>
      this.decide(this.approveMode, this.approveHold, () => {
        const p = this.proposals.find(x => call.path.includes(x.id));
        if (!p || p.status !== 'pending') return this.error(409, 'ENTITY_MERGE_CONFLICT');
        p.status = 'approved';
        p.reviewed_at = '2026-10-09T12:00:00Z';
        p.reviewed_by = '0b0b0b0b-0000-4000-8000-0000000000a5';
        const source = this.find(p.sourceId);
        source.status = 'merged';
        source.merged_into_id = p.targetId;
        source.merged_at = '2026-10-09T12:00:00Z';
        return { json: { data: { proposal_id: p.id, status: 'approved', survivor_entity_id: p.targetId, retired_entity_id: p.sourceId }, errors: [] } };
      }));

    api.api('POST', /^\/v1\/entities\/proposals\/[0-9a-f-]+\/reject$/, call =>
      this.decide(this.rejectMode, this.rejectHold, () => {
        const p = this.proposals.find(x => call.path.includes(x.id));
        if (!p || p.status !== 'pending') return this.error(409, 'ENTITY_MERGE_CONFLICT');
        p.status = 'rejected';
        p.reviewed_at = '2026-10-09T12:00:00Z';
        p.reviewed_by = '0b0b0b0b-0000-4000-8000-0000000000a5';
        return { json: { data: { proposal_id: p.id, status: 'rejected' }, errors: [] } };
      }));
  }

  /** A small standard world: three active parties, one pending pair, one of each history status. */
  seedStandard() {
    this.entity({ id: entId(1), name: 'Northwind Traders', source_systems: ['odoo'], aliasCount: 2 });
    this.entity({ id: entId(2), name: 'Northwind Trading', source_systems: ['dynamics365_business_central'], aliasCount: 1 });
    this.entity({ id: entId(3), name: 'Contoso Supplies', type: 'party', aliasCount: 1 });
    this.entity({ id: entId(4), name: 'Fabrikam Old', status: 'merged', merged_into_id: entId(3), merged_at: '2026-10-05T10:00:00Z', aliasCount: 1 });
    this.entity({ id: entId(5), name: 'Litware Pump', type: 'equipment', aliasCount: 7, aliasesTruncated: true });
    this.entity({ id: entId(6), name: 'Adatum East', aliasCount: 1 });
    this.entity({ id: entId(7), name: 'Adatum Eastern', aliasCount: 1 });
    // Pending: SOURCE "Northwind Trading" merges INTO TARGET "Northwind Traders". Listed target-name-first alphabetically
    // would reverse it — the UI must follow the fields, not the alphabet.
    this.proposal({ id: propId(1), sourceId: entId(2), targetId: entId(1), confidence_score: 0.87 });
    this.proposal({ id: propId(2), sourceId: entId(7), targetId: entId(6), confidence_score: 0.81, origin: 'evidence_change' });
    this.proposal({ id: propId(3), sourceId: entId(4), targetId: entId(3), status: 'approved', reviewed_at: '2026-10-05T10:00:00Z', reviewed_by: '0b0b0b0b-0000-4000-8000-0000000000a5' });
    this.proposal({ id: propId(4), sourceId: entId(6), targetId: entId(3), status: 'rejected', reviewed_at: '2026-10-04T10:00:00Z', reviewed_by: '0b0b0b0b-0000-4000-8000-0000000000a5' });
    this.proposal({ id: propId(5), sourceId: entId(7), targetId: entId(6), status: 'superseded', superseded_at: '2026-10-03T10:00:00Z', superseded_reason: 'evidence_changed' });
    this.proposal({ id: propId(6), sourceId: entId(4), targetId: entId(1), status: 'superseded', superseded_at: '2026-10-05T10:00:00Z', superseded_reason: 'entity_merged' });
  }
}

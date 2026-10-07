import type { PoolClient } from 'pg';
import { proposalEvidenceFingerprint, subjectEvidenceDigest } from './evidence-digest';
import { entityNameKey } from './name-key';
import { ALIAS_IDENTITY_CONSTRAINT, ENTITY_REGISTRY_SQL, PgEntityRegistry } from './pg-entity-registry';
import { EntityRegistryFailure } from './registry-errors';
import { EntitySubject } from './subject-carrier';

/**
 * S13-3 — PgEntityRegistry against a SCRIPTED client: the exact statement set, its order, bound parameters, the
 * transaction / release discipline and every failure class. The same core is proved against real PostgreSQL, RLS and
 * the real orqentra_resolve role by pg-entity-registry.integration.spec.ts.
 */

const ORG = '5e130000-0000-4000-8000-0000000000a1';
const CONNECTOR = '5e13c000-0000-4000-8000-0000000000a1';
const NEW_ID = 'ent_5e13e000-0000-4000-8000-00000000000f';
const ALIAS_ID = '5e13a000-0000-4000-8000-00000000000f';
const C1 = 'ent_5e13e000-0000-4000-8000-0000000000c1';
const C2 = 'ent_5e13e000-0000-4000-8000-0000000000c2';
const S = 'ent_5e13e000-0000-4000-8000-0000000000a1';
const OLD_DIGEST = 'v1:' + '0'.repeat(64);

const subject: EntitySubject = {
  organizationId: ORG,
  connectorId: CONNECTOR,
  sourceSystem: 'odoo',
  sourceModel: 'res.partner',
  sourceId: '7',
  entityType: 'party',
  subjectName: 'Acme Trading',
};
const KEY = entityNameKey(subject.subjectName);
const digestFor = (type: EntitySubject['entityType'] = 'party', s: EntitySubject = subject) =>
  subjectEvidenceDigest({
    organizationId: s.organizationId,
    connectorId: s.connectorId,
    sourceModel: s.sourceModel,
    sourceId: s.sourceId,
    registryEntityType: type,
    nameKey: entityNameKey(s.subjectName),
  });

type SqlName = keyof typeof ENTITY_REGISTRY_SQL;
type Result = { rows?: Record<string, unknown>[]; rowCount?: number };
type Handler = (values: unknown[], tx: number) => Result | Error;

const NAME_BY_TEXT = new Map<string, SqlName>(
  (Object.entries(ENTITY_REGISTRY_SQL) as [SqlName, string][]).map(([name, text]) => [text, name]),
);

const canonicalRow = (id: string, name: string, type = 'party', merged?: { survivor: string; name: string; status?: string }) => ({
  canonical_id: id,
  canonical_name: name,
  canonical_type: type,
  canonical_status: merged ? 'merged' : 'active',
  merged_into_id: merged ? merged.survivor : null,
  survivor_id: merged ? merged.survivor : null,
  survivor_name: merged ? merged.name : null,
  survivor_type: merged ? type : null,
  survivor_status: merged ? merged.status ?? 'active' : null,
});

const DEFAULTS: Partial<Record<SqlName, Handler>> = {
  setTenant: (v) => ({ rows: [{ organization_id: v[0] }] }),
  setTrigramThreshold: () => ({ rows: [{ threshold: '0.3' }] }),
  exactLookup: () => ({ rows: [] }),
  candidates: () => ({ rows: [] }),
  sameConnectorAlias: () => ({ rows: [{ present: false }] }),
  insertCanonical: () => ({ rowCount: 1 }),
  insertAlias: () => ({ rowCount: 1 }),
  insertProposal: () => ({ rows: [{ id: 'p-new' }] }),
  lockPendingForAlias: () => ({ rows: [] }),
  supersedePending: () => ({ rowCount: 1 }),
  updateDigest: () => ({ rowCount: 1 }),
};

function scripted(overrides: Partial<Record<SqlName, Handler>> = {}, connectFails = false) {
  const log: Array<{ name: SqlName; values: unknown[]; tx: number }> = [];
  const releases: boolean[] = [];
  let tx = 0;
  const pool = {
    async connect(): Promise<PoolClient> {
      if (connectFails) throw Object.assign(new Error('connect ECONNREFUSED 10.0.0.1:5432'), { code: 'ECONNREFUSED' });
      const myTx = ++tx;
      const client = {
        async query(text: string, values: unknown[] = []) {
          const name = NAME_BY_TEXT.get(text);
          if (name === undefined) throw new Error(`unexpected SQL: ${text}`);
          log.push({ name, values, tx: myTx });
          const handler: Handler = overrides[name] ?? DEFAULTS[name] ?? (() => ({ rows: [] }));
          const result = handler(values, myTx);
          if (result instanceof Error) throw result;
          return { rows: result.rows ?? [], rowCount: result.rowCount ?? result.rows?.length ?? 0 };
        },
        release(destroy?: boolean) {
          releases.push(Boolean(destroy));
        },
      };
      return client as unknown as PoolClient;
    },
  };
  const registry = new PgEntityRegistry(pool, () => NEW_ID, () => ALIAS_ID);
  const names = () => log.map((e) => e.name);
  const values = (name: SqlName) => log.filter((e) => e.name === name).map((e) => e.values);
  return { registry, log, names, values, releases, transactions: () => tx };
}

const pgError = (code: string, constraint?: string) =>
  Object.assign(new Error(`duplicate key value violates unique constraint "${constraint}" Key (x)=(secret)`), { code, constraint });

async function failure(promise: Promise<unknown>): Promise<EntityRegistryFailure> {
  try {
    await promise;
  } catch (error) {
    expect(error).toBeInstanceOf(EntityRegistryFailure);
    return error as EntityRegistryFailure;
  }
  throw new Error('expected an EntityRegistryFailure');
}

// ─────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

describe('ENTITY_REGISTRY_SQL — the frozen statement text', () => {
  it('exact identity is (organization, connector, model, source id) — never source_system', () => {
    expect(ENTITY_REGISTRY_SQL.exactLookup).toContain(
      'WHERE a.organization_id = $1 AND a.connector_id = $2 AND a.source_model = $3 AND a.source_id = $4',
    );
    expect(ENTITY_REGISTRY_SQL.exactLookup).not.toMatch(/source_system|source_raw|name_key|\bname\b =/);
  });

  it('candidate retrieval: same org, same type, active, trigram pre-filter, subject excluded, deterministic, LIMIT 50', () => {
    const sql = ENTITY_REGISTRY_SQL.candidates;
    expect(sql.startsWith('SELECT c.id, c.name_key FROM public.entity_canonical c ')).toBe(true);
    expect(sql).toContain("c.organization_id = $1 AND c.type = $2 AND c.status = 'active' AND c.name_key % $3");
    expect(sql).toContain('c.id IS DISTINCT FROM $4::text');
    expect(sql).toContain('ORDER BY similarity(c.name_key, $3) DESC, c.id COLLATE "C" ASC');
    expect(sql.endsWith('LIMIT 50')).toBe(true);
  });

  it('the tenant context and the trigram threshold are TRANSACTION-LOCAL', () => {
    expect(ENTITY_REGISTRY_SQL.setTenant).toBe("SELECT set_config('app.current_organization_id', $1, true) AS organization_id");
    expect(ENTITY_REGISTRY_SQL.setTrigramThreshold).toContain(', $1, true)');
  });

  it('the resolver only ever UPDATEs the alias digest and the pending → superseded (evidence_changed) transition', () => {
    const updates = Object.values(ENTITY_REGISTRY_SQL).filter((s) => /^UPDATE/.test(s));
    expect(updates).toEqual([ENTITY_REGISTRY_SQL.supersedePending, ENTITY_REGISTRY_SQL.updateDigest]);
    expect(ENTITY_REGISTRY_SQL.updateDigest).toMatch(/^UPDATE public\.entity_aliases SET subject_evidence_digest = \$1 WHERE/);
    expect(ENTITY_REGISTRY_SQL.supersedePending).toContain("superseded_reason = 'evidence_changed'");
    expect(ENTITY_REGISTRY_SQL.supersedePending).toContain("AND status = 'pending'");
    expect(Object.values(ENTITY_REGISTRY_SQL).join('\n')).not.toMatch(/\bDELETE\b|\bTRUNCATE\b|canonical_id =\s*\$\d+\s*,|SET canonical_id|reviewed_|approved|rejected/);
  });

  it('proposal inserts suppress only through ON CONFLICT DO NOTHING (unique indexes), attributed and system-proposed', () => {
    expect(ENTITY_REGISTRY_SQL.insertProposal).toContain('ON CONFLICT DO NOTHING RETURNING id');
    expect(ENTITY_REGISTRY_SQL.insertProposal).toContain("'system', 'name_similarity'");
    expect(ENTITY_REGISTRY_SQL.insertProposal).toContain('subject_alias_id');
  });
});

describe('PgEntityRegistry — canonical birth (exact miss)', () => {
  it('below threshold: one transaction, canonical + alias, every value bound, nothing interpolated', async () => {
    const s = scripted();
    const { resolution, subjectEvidenceDigest } = await s.registry.resolve(subject);

    expect(s.names()).toEqual(['begin', 'setTenant', 'exactLookup', 'setTrigramThreshold', 'candidates', 'insertCanonical', 'insertAlias', 'commit']);
    expect(s.values('setTenant')).toEqual([[ORG]]);
    expect(s.values('exactLookup')).toEqual([[ORG, CONNECTOR, 'res.partner', '7']]);
    expect(s.values('candidates')).toEqual([[ORG, 'party', KEY, null]]);
    expect(s.values('insertCanonical')).toEqual([[NEW_ID, ORG, 'Acme Trading', 'acme trading', 'party']]);
    expect(s.values('insertAlias')).toEqual([[ALIAS_ID, NEW_ID, ORG, CONNECTOR, 'odoo', 'res.partner', '7', 1, 'created', digestFor()]]);
    expect(resolution).toMatchObject({ canonicalId: NEW_ID, canonicalType: 'party', canonicalName: 'Acme Trading', status: 'new', method: 'proposed', decision: 'created', proposal: 'none' });
    expect(resolution.similarity).toBeUndefined();
    expect(subjectEvidenceDigest).toBe(digestFor());
    expect(s.releases).toEqual([false]);
  });

  it('proposal band: a new canonical, its alias and ONE attributed canonical_birth proposal, all in one transaction', async () => {
    const s = scripted({ candidates: () => ({ rows: [{ id: C1, name_key: 'acme traders' }] }) });
    const { resolution } = await s.registry.resolve(subject);

    const fp = proposalEvidenceFingerprint(ORG, 'party', { canonicalId: NEW_ID, nameKey: KEY }, { canonicalId: C1, nameKey: 'acme traders' });
    expect(s.values('insertProposal')).toEqual([[ORG, NEW_ID, C1, ALIAS_ID, 0.9, fp, 'canonical_birth']]);
    expect(s.names().slice(-4)).toEqual(['insertCanonical', 'insertAlias', 'insertProposal', 'commit']);
    expect(new Set(s.log.map((e) => e.tx))).toEqual(new Set([1]));
    expect(resolution).toMatchObject({ canonicalId: NEW_ID, status: 'unresolved', method: 'proposed', decision: 'created_with_proposal', proposal: 'created' });
  });

  it('a unique-index suppression (zero rows returned) is a correct outcome, not an error', async () => {
    const s = scripted({ candidates: () => ({ rows: [{ id: C1, name_key: 'acme traders' }] }), insertProposal: () => ({ rows: [] }) });
    expect((await s.registry.resolve(subject)).resolution.proposal).toBe('suppressed');
  });

  it('auto-link: an alias to the unique > 0.92 candidate — no canonical, no proposal', async () => {
    const s = scripted({
      candidates: () => ({ rows: [{ id: C1, name_key: 'acme trading gmbh' }, { id: C2, name_key: 'zeta pumps' }] }),
      canonical: (v) => ({ rows: [canonicalRow(v[1] as string, 'Acme Trading GmbH')] }),
    });
    const { resolution } = await s.registry.resolve(subject);

    expect(s.values('sameConnectorAlias')).toEqual([[ORG, C1, CONNECTOR]]);
    expect(s.values('insertAlias')).toEqual([[ALIAS_ID, C1, ORG, CONNECTOR, 'odoo', 'res.partner', '7', 0.9411764705882353, 'auto_linked', digestFor()]]);
    expect(s.names()).not.toContain('insertCanonical');
    expect(s.names()).not.toContain('insertProposal');
    expect(resolution).toMatchObject({ canonicalId: C1, canonicalName: 'Acme Trading GmbH', status: 'resolved', method: 'fuzzy', decision: 'auto_linked', similarity: 0.9411764705882353 });
  });

  it('same-connector candidate above 0.92 → proposal, never auto-link', async () => {
    const s = scripted({
      candidates: () => ({ rows: [{ id: C1, name_key: 'acme trading gmbh' }] }),
      sameConnectorAlias: () => ({ rows: [{ present: true }] }),
    });
    const { resolution } = await s.registry.resolve(subject);
    expect(resolution.decision).toBe('created_with_proposal');
    expect(s.values('insertAlias')[0][1]).toBe(NEW_ID);
  });

  it('two candidates above 0.92 → proposal against the lowest id, whatever the database order', async () => {
    for (const order of [[C2, C1], [C1, C2]]) {
      const s = scripted({ candidates: () => ({ rows: order.map((id) => ({ id, name_key: 'acme trading' })) }) });
      await s.registry.resolve(subject);
      expect(s.names()).not.toContain('sameConnectorAlias');
      expect(s.values('insertProposal')[0][2]).toBe(C1);
    }
  });
});

describe('PgEntityRegistry — exact hits', () => {
  const hit = (digest: string, row = canonicalRow(S, 'Acme Trading')) => () => ({
    rows: [{ alias_id: ALIAS_ID, subject_evidence_digest: digest, ...row }],
  });

  it('unchanged evidence: authoritative canonical, no fuzzy work, no write', async () => {
    const s = scripted({ exactLookup: hit(digestFor()) });
    const { resolution } = await s.registry.resolve(subject);
    expect(s.names()).toEqual(['begin', 'setTenant', 'exactLookup', 'commit']);
    expect(resolution).toMatchObject({ canonicalId: S, status: 'resolved', method: 'exact', decision: 'exact_db', reevaluation: null });
  });

  it('a merged canonical resolves one hop to its ACTIVE survivor', async () => {
    const s = scripted({ exactLookup: hit(digestFor(), canonicalRow(C2, 'Old Acme', 'party', { survivor: S, name: 'Acme Trading' })) });
    expect((await s.registry.resolve(subject)).resolution).toMatchObject({ canonicalId: S, canonicalName: 'Acme Trading' });
  });

  it('a merged canonical whose survivor is not active is an invalid state — it THROWS, never resolves or creates', async () => {
    const s = scripted({ exactLookup: hit(digestFor(), canonicalRow(C2, 'Old', 'party', { survivor: S, name: 'X', status: 'merged' })) });
    expect((await failure(s.registry.resolve(subject))).failure).toBe('invalid_state');
    expect(s.names()).toEqual(['begin', 'setTenant', 'exactLookup', 'rollback']);
  });

  it('entity type drift: the registry type wins, the digest uses it, the drift is reported', async () => {
    const s = scripted({ exactLookup: hit(digestFor('person'), canonicalRow(S, 'Acme Trading', 'person')) });
    const { resolution } = await s.registry.resolve(subject);
    expect(resolution).toMatchObject({ canonicalType: 'person', entityTypeDrift: true, reevaluation: null });
    expect(s.names()).not.toContain('candidates');
  });

  it('findExact returns the active canonical, or null only when no alias exists', async () => {
    expect(await scripted().registry.findExact(subject)).toBeNull();
    expect(await scripted({ exactLookup: hit(digestFor()) }).registry.findExact(subject)).toEqual({
      aliasId: ALIAS_ID, canonicalId: S, canonicalType: 'party', canonicalName: 'Acme Trading',
    });
  });
});

describe('PgEntityRegistry — the evidence-change transaction (D-S13-17.7)', () => {
  const renamed: EntitySubject = { ...subject, subjectName: 'Acme Trading' };
  const exactWithOldDigest = () => ({ rows: [{ alias_id: ALIAS_ID, subject_evidence_digest: OLD_DIGEST, ...canonicalRow(S, 'Acme Trading') }] });
  const base = (extra: Partial<Record<SqlName, Handler>> = {}) =>
    scripted({
      exactLookup: exactWithOldDigest,
      lockAlias: () => ({ rows: [{ id: ALIAS_ID, canonical_id: S, subject_evidence_digest: OLD_DIGEST }] }),
      canonical: (v) => ({ rows: [canonicalRow(v[1] as string, 'Acme Trading')] }),
      ...extra,
    });
  const pendingRow = (target: string, fp: string) => () => ({
    rows: [{ id: 'p-old', source_entity_id: S, target_entity_id: target, evidence_fingerprint: fp }],
  });

  it('runs in the frozen order: lock alias → candidates → lock pending → supersede → replace → digest LAST → commit', async () => {
    const s = base({
      candidates: () => ({ rows: [{ id: C1, name_key: 'acme traders' }] }),
      lockPendingForAlias: pendingRow(C2, 'v1:' + 'a'.repeat(64)),
    });
    const { resolution } = await s.registry.resolve(renamed);

    const order = s.names();
    expect(order).toEqual([
      'begin', 'setTenant', 'exactLookup', 'lockAlias', 'canonical', 'setTrigramThreshold', 'candidates',
      'lockPendingForAlias', 'supersedePending', 'insertProposal', 'updateDigest', 'commit',
    ]);
    expect(s.values('lockAlias')).toEqual([[ORG, ALIAS_ID]]);
    expect(s.values('candidates')).toEqual([[ORG, 'party', KEY, S]]);
    expect(s.values('supersedePending')).toEqual([[ORG, 'p-old']]);
    const fp = proposalEvidenceFingerprint(ORG, 'party', { canonicalId: S, nameKey: KEY }, { canonicalId: C1, nameKey: 'acme traders' });
    expect(s.values('insertProposal')).toEqual([[ORG, S, C1, ALIAS_ID, 0.9, fp, 'evidence_change']]);
    expect(s.values('updateDigest')).toEqual([[digestFor(), ORG, ALIAS_ID, OLD_DIGEST]]);
    expect(resolution).toMatchObject({ canonicalId: S, status: 'resolved', method: 'exact', reevaluation: 'reevaluated_proposal', proposal: 'created', supersededPendingProposal: true });
  });

  it('auto-link band: the stale pending row is superseded, NOTHING is inserted and the alias is NOT re-pointed', async () => {
    const s = base({
      candidates: () => ({ rows: [{ id: C1, name_key: 'acme trading gmbh' }] }),
      lockPendingForAlias: pendingRow(C2, 'v1:' + 'a'.repeat(64)),
    });
    const { resolution } = await s.registry.resolve(renamed);
    expect(s.names()).not.toContain('insertAlias');
    expect(s.names()).not.toContain('insertProposal');
    expect(s.names()).toContain('supersedePending');
    expect(resolution).toMatchObject({ canonicalId: S, reevaluation: 'reevaluated_autolink_band', proposal: 'none' });
  });

  it('new band: the stale pending row is superseded and nothing replaces it', async () => {
    const s = base({ lockPendingForAlias: pendingRow(C2, 'v1:' + 'a'.repeat(64)) });
    const { resolution } = await s.registry.resolve(renamed);
    expect(s.names()).not.toContain('insertProposal');
    expect(resolution).toMatchObject({ reevaluation: 'reevaluated_new_band', supersededPendingProposal: true });
  });

  it('an IDENTICAL pending row (same pair, same fingerprint) is kept: no supersede, no insert, digest updated', async () => {
    const fp = proposalEvidenceFingerprint(ORG, 'party', { canonicalId: S, nameKey: KEY }, { canonicalId: C1, nameKey: 'acme traders' });
    const s = base({ candidates: () => ({ rows: [{ id: C1, name_key: 'acme traders' }] }), lockPendingForAlias: pendingRow(C1, fp) });
    const { resolution } = await s.registry.resolve(renamed);
    expect(s.names()).not.toContain('supersedePending');
    expect(s.names()).not.toContain('insertProposal');
    expect(s.names()).toContain('updateDigest');
    expect(resolution).toMatchObject({ proposal: 'kept', supersededPendingProposal: false });
  });

  it('a digest already current under the lock is a no-op (a concurrent worker or a replay did it)', async () => {
    const s = base({ lockAlias: () => ({ rows: [{ id: ALIAS_ID, canonical_id: S, subject_evidence_digest: digestFor() }] }) });
    const { resolution } = await s.registry.resolve(renamed);
    expect(s.names()).toEqual(['begin', 'setTenant', 'exactLookup', 'lockAlias', 'canonical', 'commit']);
    expect(resolution.reevaluation).toBe('evidence_unchanged');
  });

  it('a supersede that touches no row under the lock THROWS and the digest is never written', async () => {
    const s = base({ lockPendingForAlias: pendingRow(C2, 'v1:' + 'a'.repeat(64)), supersedePending: () => ({ rowCount: 0 }) });
    expect((await failure(s.registry.resolve(renamed))).failure).toBe('invalid_state');
    expect(s.names()).not.toContain('updateDigest');
    expect(s.names().at(-1)).toBe('rollback');
  });

  it('a digest update that touches no row THROWS and rolls everything back', async () => {
    const s = base({ updateDigest: () => ({ rowCount: 0 }) });
    expect((await failure(s.registry.resolve(renamed))).failure).toBe('invalid_state');
    expect(s.names().at(-1)).toBe('rollback');
  });
});

describe('PgEntityRegistry — concurrency on the alias identity (23505)', () => {
  it('a lost race rolls back and retries EXACTLY ONCE through exact lookup, returning the winner', async () => {
    const s = scripted({
      insertAlias: (_v, tx) => (tx === 1 ? pgError('23505', ALIAS_IDENTITY_CONSTRAINT) : { rowCount: 1 }),
      exactLookup: (_v, tx) =>
        tx === 1 ? { rows: [] } : { rows: [{ alias_id: 'winner', subject_evidence_digest: digestFor(), ...canonicalRow(S, 'Acme Trading') }] },
    });
    const { resolution } = await s.registry.resolve(subject);
    expect(s.transactions()).toBe(2);
    expect(s.log.filter((e) => e.tx === 1).map((e) => e.name).at(-1)).toBe('rollback');
    expect(resolution).toMatchObject({ canonicalId: S, decision: 'exact_db' });
    expect(s.releases).toEqual([false, false]);
  });

  it('a second loss THROWS alias_conflict_unresolved — never a loop', async () => {
    const s = scripted({ insertAlias: () => pgError('23505', ALIAS_IDENTITY_CONSTRAINT) });
    const error = await failure(s.registry.resolve(subject));
    expect(error.failure).toBe('alias_conflict_unresolved');
    expect(s.transactions()).toBe(2);
  });

  it('a 23505 on any OTHER constraint is a statement failure with no retry', async () => {
    const s = scripted({ insertCanonical: () => pgError('23505', 'entity_canonical_pkey') });
    const error = await failure(s.registry.resolve(subject));
    expect(error).toMatchObject({ failure: 'statement', sqlState: '23505' });
    expect(s.transactions()).toBe(1);
  });
});

describe('PgEntityRegistry — infrastructure failure is NEVER "not found" (D-S13-9)', () => {
  it('connect failure', async () => {
    const s = scripted({}, true);
    expect((await failure(s.registry.resolve(subject))).failure).toBe('connect');
  });

  it('BEGIN failure destroys the client', async () => {
    const s = scripted({ begin: () => new Error('terminating connection') });
    expect((await failure(s.registry.resolve(subject))).failure).toBe('begin');
    expect(s.releases).toEqual([true]);
  });

  it('tenant-context failure (error or a wrong echo) rolls back and throws', async () => {
    for (const setTenant of [() => new Error('permission denied'), () => ({ rows: [{ organization_id: '' }] })] as Handler[]) {
      const s = scripted({ setTenant });
      expect((await failure(s.registry.resolve(subject))).failure).toBe('tenant_context');
      expect(s.names()).not.toContain('exactLookup');
      expect(s.names().at(-1)).toBe('rollback');
    }
  });

  it('an exact-lookup query error THROWS — no candidates, no canonical, no alias', async () => {
    const s = scripted({ exactLookup: () => Object.assign(new Error('relation does not exist'), { code: '42P01' }) });
    const error = await failure(s.registry.resolve(subject));
    expect(error).toMatchObject({ failure: 'statement', sqlState: '42P01' });
    expect(s.names()).toEqual(['begin', 'setTenant', 'exactLookup', 'rollback']);
    expect(s.releases).toEqual([false]);
    await expect(scripted({ exactLookup: () => new Error('boom') }).registry.findExact(subject)).rejects.toBeInstanceOf(EntityRegistryFailure);
  });

  it('a candidate-query error THROWS instead of creating a canonical', async () => {
    const s = scripted({ candidates: () => new Error('canceling statement due to statement timeout') });
    await failure(s.registry.resolve(subject));
    expect(s.names()).not.toContain('insertCanonical');
  });

  it('a proposal insert error other than a unique conflict (FK / RLS / check) THROWS', async () => {
    const s = scripted({
      candidates: () => ({ rows: [{ id: C1, name_key: 'acme traders' }] }),
      insertProposal: () => Object.assign(new Error('new row violates row-level security policy'), { code: '42501' }),
    });
    expect(await failure(s.registry.resolve(subject))).toMatchObject({ failure: 'statement', sqlState: '42501' });
  });

  it('ROLLBACK failure destroys the client; COMMIT failure destroys the client', async () => {
    const r = scripted({ exactLookup: () => new Error('x'), rollback: () => new Error('y') });
    expect((await failure(r.registry.resolve(subject))).failure).toBe('rollback');
    expect(r.releases).toEqual([true]);
    const c = scripted({ commit: () => new Error('could not serialize') });
    expect((await failure(c.registry.resolve(subject))).failure).toBe('commit');
    expect(c.releases).toEqual([true]);
  });

  it('the failure carries a closed code and SQLSTATE only — never the driver text', async () => {
    const s = scripted({ insertAlias: () => pgError('23505', 'some_other_key') });
    const error = await failure(s.registry.resolve(subject));
    expect(error.message).toBe('Entity registry operation failed.');
    expect(JSON.stringify(error)).not.toContain('secret');
    expect((error as { cause?: unknown }).cause).toBeUndefined();
  });

  it('a subject that did not come from the reader is refused before any connection', async () => {
    let connects = 0;
    const registry = new PgEntityRegistry({ connect: async () => { connects++; throw new Error(); } });
    for (const bad of [
      { ...subject, organizationId: ORG.toUpperCase() },
      { ...subject, connectorId: 'odoo' },
      { ...subject, entityType: 'customer' as never },
    ]) {
      expect((await failure(registry.resolve(bad))).failure).toBe('subject_not_canonical');
    }
    expect(connects).toBe(0);
  });
});
